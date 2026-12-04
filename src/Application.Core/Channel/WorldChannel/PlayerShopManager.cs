using Application.Core.Game.Maps.MiniRoom;
using Application.Core.Game.Trades;
using Application.Resources.Messages;
using client.autoban;
using client.inventory;
using client.inventory.manipulator;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using tools;

namespace Application.Core.Channel
{
    public class PlayerShopManager : IAsyncDisposable
    {
        private ConcurrentDictionary<int, IPlayerShop> activeMerchants = new();
        private ConcurrentDictionary<int, IPlayerShop> playerShopData = new();

        readonly IMapper _mapper;
        readonly ILogger<PlayerShopManager> _logger;
        readonly WorldChannel _worldChannel;
        public PlayerShopManager(IMapper mapper, ILogger<PlayerShopManager> logger, WorldChannel worldChannel)
        {
            _mapper = mapper;
            _logger = logger;
            _worldChannel = worldChannel;
        }

        /// <summary>
        /// 只做「关闭过期商店 + 生成同步请求」，不向上投递任何命令。
        /// 设计上用于在节点循环(L0)内被 await 调用：节点遍历频道，频道侧不产生「子→父」的等待边。
        /// </summary>
        public async Task<List<ProtoService.SyncPlayerShopRequest>> CollectExpired()
        {
            List<ProtoService.SyncPlayerShopRequest> requests = [];

            var currentTime = _worldChannel.Node.getCurrentTime();
            var allShops = GetAllShops().Where(x => x.ExpirationTime < currentTime).ToArray();

            foreach (var item in allShops)
            {
                try
                {
                    await item.Close(PlayerShopCloseReason.Expiration);
                }
                catch (Exception ex)
                {
                    // 关闭失败：商店仍留在注册表里，下一轮 tick 会重试。
                    // 逐项隔离，避免一个商店的异常让同批次的其他商店既关不掉也上报不了。
                    _logger.LogError(ex, "关闭过期商店失败：OwnerId={OwnerId}", item.OwnerId);
                    continue;
                }

                // 先生成上报数据再移除注册：反过来的话，映射一旦抛异常，
                // 商店已从注册表消失却永远不会被上报，master/Fredrick 侧会留下僵尸数据。
                ProtoService.SyncPlayerShopRequest request;
                try
                {
                    request = GenrateSyncRequest(item, SyncPlayerShopOperation.Close);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "生成过期商店同步数据失败：OwnerId={OwnerId}", item.OwnerId);
                    continue;
                }

                RemoveFromRegistry(item);
                requests.Add(request);
            }
            return requests;
        }

        /// <summary>保留旧名称，语义与 <see cref="CollectExpired"/> 一致。</summary>
        public Task<List<ProtoService.SyncPlayerShopRequest>> CheckExpired() => CollectExpired();

        private void RemoveFromRegistry(IPlayerShop item)
        {
            if (item.Type == PlayerShopType.PlayerShop)
                playerShopData.TryRemove(item.OwnerId, out var _);

            if (item.Type == PlayerShopType.HiredMerchant)
                activeMerchants.TryRemove(item.OwnerId, out var _);
        }

        public bool RegisterShop(IPlayerShop shop)
        {
            if (shop.Type == PlayerShopType.PlayerShop)
                return playerShopData.TryAdd(shop.OwnerId, shop);

            if (shop.Type == PlayerShopType.HiredMerchant)
                return activeMerchants.TryAdd(shop.OwnerId, shop);

            throw new BusinessNotsupportException($"不支持的ShopType{shop.Type}");
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="shop"></param>
        /// <param name="needStore">需要保存到弗兰德里</param>
        public void UnregisterShop(IPlayerShop shop, bool needStore = true)
        {
            if (shop.Type == PlayerShopType.PlayerShop)
            {
                if (playerShopData.TryRemove(shop.OwnerId, out var hm))
                {
                    SyncPlayerShop(hm, SyncPlayerShopOperation.Close);
                }
                return;
            }

            if (shop.Type == PlayerShopType.HiredMerchant)
            {
                if (activeMerchants.TryRemove(shop.OwnerId, out var hm))
                {
                    SyncPlayerShop(hm, needStore ? SyncPlayerShopOperation.Close : SyncPlayerShopOperation.CloseWithoutStore);
                }
                return;
            }

        }

        public List<IPlayerShop> GetAllShops()
        {
            return activeMerchants.Values.Concat(playerShopData.Values).ToList();
        }

        public List<IPlayerShop> GetAllOpeningShops()
        {
            return activeMerchants.Values.Where(x => x.Status.Is(PlayerShopStatus.Opening)).Concat(playerShopData.Values).ToList();
        }

        public IPlayerShop? GetPlayerShop(PlayerShopType type, int ownerid)
        {
            if (type == PlayerShopType.PlayerShop)
                return playerShopData.TryGetValue(ownerid, out var value) ? value : null;
            if (type == PlayerShopType.HiredMerchant)
                return activeMerchants.TryGetValue(ownerid, out var value) ? value : null;
            return null;
        }

        public async Task<bool> RemoveCommodity(Player chr, int slotIndex)
        {
            var shop = chr.VisitingShop;
            if (shop == null)
                return false;

            if (shop.OwnerId != chr.Id)
                return false;

            if (!shop.Status.Is(PlayerShopStatus.Maintenance))
            {
                await chr.Popup(ClientMessage.PlayerShop_CannotManage);
                return false;
            }

            if (slotIndex >= shop.Commodity.Count || slotIndex < 0)
            {
                _worldChannel.NodeService.AutoBanManager.Alert(AutobanFactory.PACKET_EDIT, chr, chr.getName() + " tried to packet edit with a player shop.");
                _logger.LogWarning("Chr {CharacterName} tried to remove item at slot {Slot}", chr.getName(), slotIndex);
                await chr.Client.Disconnect(true, false);
                return false;
            }

            await shop.takeItemBack(slotIndex, chr);
            return true;
        }

        public async Task<bool> AddCommodity(Player chr, InventoryType ivType, Item ivItem, short perBundle, short bundles, int price)
        {
            var shop = chr.VisitingShop;
            if (shop == null)
                return false;

            if (shop.OwnerId != chr.Id)
                return false;

            Item sellItem = ivItem.copy();
            if (!ItemConstants.isRechargeable(ivItem.getItemId()))
            {
                sellItem.setQuantity(perBundle);
            }
            PlayerShopItem shopItem = new PlayerShopItem(sellItem, bundles, price);
            if (!shop.Status.Is(PlayerShopStatus.Maintenance) || !shop.AddCommodity(shopItem))
            {
                // thanks Vcoc for pointing an exploit with unlimited shop slots
                await chr.Popup(ClientMessage.PlayerShop_CannotSold);
                return false;
            }

            if (ItemConstants.isRechargeable(shopItem.getItem().getItemId()))
            {
                await InventoryManipulator.removeFromSlot(chr.Client, ivType, ivItem.getPosition(), ivItem.getQuantity(), true);
            }
            else
            {
                await InventoryManipulator.removeFromSlot(chr.Client, ivType, ivItem.getPosition(), (short)(bundles * perBundle), true);
            }

            if (shop is PlayerShop ps)
                await chr.SendPacket(PacketCreator.getPlayerShopItemUpdate(ps));
            else if (shop is HiredMerchant hm)
                await chr.SendPacket(PacketCreator.updateHiredMerchant(hm, chr));
            return true;
        }

        public async Task BuyItem(Player buyer, int itemIndex, int quantity)
        {
            var shop = buyer.VisitingShop;
            if (shop == null)
                return;

            if (buyer.Id == shop.OwnerId)
            {
                await buyer.SendPacket(PacketCreator.enableActions());
                return;
            }

            PlayerShopItem pItem = shop.Commodity.get(itemIndex);

            if (quantity < 1 || !pItem.isExist() || pItem.getBundles() < quantity)
            {
                await buyer.SendPacket(PacketCreator.enableActions());
                return;
            }

            Item newItem = pItem.getItem().copy();

            newItem.setQuantity((short)(pItem.getItem().getQuantity() * quantity));
            if (newItem.getInventoryType().Equals(InventoryType.EQUIP) && newItem.getQuantity() > 1)
            {
                await buyer.SendPacket(PacketCreator.enableActions());
                return;
            }


            KarmaManipulator.toggleKarmaFlagToUntradeable(newItem);

            int price = Math.Min(pItem.getPrice() * quantity, int.MaxValue);
            var mesoCheck = shop.MesoCheck(price);
            if (mesoCheck != null)
            {
                await buyer.dropMessage(1, mesoCheck);
                await buyer.SendPacket(PacketCreator.enableActions());
                return;
            }

            if (buyer.getMeso() >= price)
            {
                if (InventoryManipulator.checkSpace(buyer.Client, newItem.getItemId(), newItem.getQuantity(), newItem.getOwner())
                    && await InventoryManipulator.addFromDrop(buyer.Client, newItem, false))
                {
                    await buyer.GainMeso(-price);
                    price -= TradeManager.GetFee(price);  // thanks BHB for pointing out trade fees not applying here

                    await shop.GainMeso(price);

                    await shop.InsertSoldHistory(itemIndex, new SoldItem(buyer.getName(), pItem.getItem().getItemId(), newItem.getQuantity(), price));

                    pItem.setBundles((short)(pItem.getBundles() - quantity));
                    if (pItem.getBundles() < 1)
                    {
                        pItem.setDoesExist(false);

                        await shop.OnCommoditySellout();
                    }

                    //if (shop is HiredMerchant hm)
                    //{
                    //    if (hm.SoldNotify)
                    //        hm.announceItemSold(newItem, price, hm.getQuantityLeft(pItem.getItem().getItemId()));
                    //}

                    await shop.BroadcastShopItemUpdate();
                }
                else
                {
                    await buyer.dropMessage(1, "Your inventory is full. Please clear a slot before buying this item.");
                    await buyer.SendPacket(PacketCreator.enableActions());
                    return;
                }
            }
            else
            {
                await buyer.dropMessage(1, "You don't have enough mesos to purchase this item.");
                await buyer.SendPacket(PacketCreator.enableActions());
                return;
            }

            SyncPlayerShop(shop, SyncPlayerShopOperation.UpdateByTrade);
        }

        public void NewPlayerShop(IPlayerShop? shop)
        {
            if (shop == null)
                return;

            if (shop.ChannelServer.PlayerShopManager.RegisterShop(shop))
            {
                SyncPlayerShop(shop);
            }
        }

        public async Task<bool> CloseByPlayer(Player chr)
        {
            var shop = chr.VisitingShop;
            if (shop == null)
                return false;

            if (shop.OwnerId != chr.Id)
                return false;

            await shop.Close(PlayerShopCloseReason.Normal);

            bool needStore = true;
            if (shop.Type == PlayerShopType.HiredMerchant)
                needStore = !await shop.Retrieve(chr);

            shop.ChannelServer.PlayerShopManager.UnregisterShop(shop, needStore);
            return true;
        }


        /// <summary>
        /// 每过一段时间同步所有数据到master供搜索
        /// </summary>
        /// <param name="shop"></param>
        public void SyncPlayerShop(IPlayerShop shop, SyncPlayerShopOperation operation = SyncPlayerShopOperation.Update)
        {
            _worldChannel.Node.Transport.SyncPlayerShop(GenrateSyncRequest(shop, operation));
        }

        private ProtoService.SyncPlayerShopRequest GenrateSyncRequest(IPlayerShop shop, SyncPlayerShopOperation operation = SyncPlayerShopOperation.Update)
        {
            var request = new ProtoService.SyncPlayerShopRequest()
            {
                OwnerId = shop.OwnerId,
                Operation = (int)operation,
                Channel = shop.Channel,
                MapId = shop.getMap().Id,
                Title = shop.Title,
                Meso = shop.Mesos,
                Type = (int)shop.Type,
                MapObjectId = shop.getObjectId()
            };
            request.Items.AddRange(_mapper.Map<ProtoModel.PlayerShopItemProto[]>(shop.Commodity.Where(x => x.getBundles() > 0)));
            return request;
        }

        //public void OnHiredMerchantItemBuy(ProtoService.NotifyItemPurchasedResponse data)
        //{
        //    var owner = _worldChannel.Container.FindPlayerById(data.OwnerId);
        //    if (owner != null)
        //    {
        //        string qtyStr = data.Quantity > 1 ? " x " + data.Quantity : "";
        //        owner.dropMessage(6,
        //            $"[Hired Merchant] Item '{owner.Client.CurrentCulture.GetItemName(data.ItemId)}'{qtyStr} has been sold for {data.GainedMeso} mesos. ({data.Left} left)");
        //    }

        //}

        public async ValueTask DisposeAsync()
        {
            List<ProtoService.SyncPlayerShopRequest> requests = [];

            var allShops = GetAllShops();

            foreach (var item in allShops)
            {
                await item.Close(PlayerShopCloseReason.Admin);

                if (item.Type == PlayerShopType.PlayerShop)
                    playerShopData.TryRemove(item.OwnerId, out var _);

                if (item.Type == PlayerShopType.HiredMerchant)
                    activeMerchants.TryRemove(item.OwnerId, out var _);

                requests.Add(GenrateSyncRequest(item, SyncPlayerShopOperation.Close));
            }

            var request = new ProtoService.BatchSyncPlayerShopRequest();
            request.List.AddRange(requests);
            await _worldChannel.Node.Transport.BatchSyncPlayerShop(request);
        }
    }
}
