using Application.Core.Channel.DataProviders;
using Application.Core.Client.inventory;
using Application.Core.Game.Items;
using Application.Core.Game.Relation;
using Application.Core.Game.Trades;
using Application.Core.Server;
using Application.Templates.Etc;
using Application.Templates.Item.Consume;
using Application.Utility.Performance;
using client.inventory;
using client.inventory.manipulator;
using System.Diagnostics;
using tools;

namespace Application.Core.Game.Players
{
    public partial class Player
    {
        private int itemEffect;

        public async Task ClearExpiredSkills(long now)
        {
            foreach (var skill in getSkills())
            {
                if (skill.Value.expiration != -1 && skill.Value.expiration < now)
                {
                    await changeSkillLevel(skill.Key, -1, 0, -1);
                }
            }
        }

        public AbstractInventory getInventory(InventoryType type)
        {
            return Bag[type];
        }

        public InventoryEquipped GetEquipped()
        {
            return (Bag[InventoryType.EQUIPPED] as InventoryEquipped) ?? throw new BusinessFatalException("装备栏未初始化");
        }

        public Inventory GetInventory(InventoryType type)
        {
            return (Bag[type] as Inventory) ?? throw new BusinessFatalException($"{type}栏未初始化");
        }

        public byte getSlots(int type)
        {
            return (byte)(type == InventoryType.CASH.getType() ? 96 : Bag[type].getSlotLimit());
        }

        public bool canGainSlots(int type, int slots)
        {
            return Bag[type].CanGainSlot((short)slots);
        }
        public async Task<bool> gainSlots(int type, int slots, bool update)
        {
            int newLimit = gainSlotsInternal(type, slots);
            if (newLimit != -1)
            {
                await SyncCharAsync();
                if (update)
                {
                    await SendPacket(PacketCreator.updateInventorySlotLimit(type, newLimit));
                }
                return true;
            }
            else
            {
                return false;
            }
        }

        private int gainSlotsInternal(int type, int slots)
        {
            if (canGainSlots(type, slots))
            {
                int newLimit = Bag[type].getSlotLimit() + slots;
                Bag[type].setSlotLimit(newLimit);
                return newLimit;
            }
            else
            {
                return -1;
            }
        }

        public int countItem(int itemid)
        {
            return Bag[ItemConstants.getInventoryType(itemid)].countById(itemid);
        }

        public bool CanHold(Dictionary<InventoryType, int> invSlotRequired)
        {
            return invSlotRequired.All(x => Bag[x.Key].getNumFreeSlot() >= x.Value);
        }

        public bool canHold(int itemid, int quantity = 1)
        {
            return Inventory.checkSpots(this, [new ItemQuantity(itemid, quantity)]);
        }

        public bool canHoldUniques(List<int> itemids)
        {
            return itemids.All(x => CanHoldUniquesOnly(x));
        }

        public bool CanHoldUniquesOnly(int itemId)
        {
            return !ItemInformationProvider.getInstance().isPickupRestricted(itemId) || !haveItem(itemId);
        }

        /// <summary>
        /// 是否拥有某个道具（不确定道具类型时）
        /// </summary>
        /// <param name="itemid"></param>
        /// <returns></returns>
        public bool haveItem(int itemid)
        {
            return haveItemWithId(itemid, ItemConstants.isEquipment(itemid));
        }

        /// <summary>
        /// 是否拥有某个道具
        /// </summary>
        /// <param name="itemid"></param>
        /// <param name="checkEquipped"></param>
        /// <returns></returns>
        public bool haveItemWithId(int itemid, bool checkEquipped = true)
        {
            return (Bag[ItemConstants.getInventoryType(itemid)].findById(itemid) != null)
                    || (checkEquipped && Bag[InventoryType.EQUIPPED].findById(itemid) != null);
        }

        public bool haveItemEquipped(int itemid)
        {
            return (Bag[InventoryType.EQUIPPED].findById(itemid) != null);
        }

        public bool hasEmptySlot(sbyte invType)
        {
            return getInventory(InventoryTypeUtils.getByType(invType)).getNextFreeSlot() > -1;
        }

        public int getItemQuantity(int itemid)
        {
            return Bag[ItemConstants.getInventoryType(itemid)].countById(itemid);
        }

        public void setItemEffect(int itemEffect)
        {
            this.itemEffect = itemEffect;
        }

        public int getItemEffect()
        {
            return itemEffect;
        }


        #region meso
        public bool canHoldMeso(int gain)
        {
            // thanks lucasziron for pointing out a need to check space availability for mesos on player transactions
            long nextMeso = (long)MesoValue.get() + gain;
            return nextMeso <= int.MaxValue;
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="delta">修改值</param>
        /// <param name="check">是否验证范围，true且未通过验证时不会修改金币</param>
        /// <returns>实际获取的金币</returns>
        int ChangeMeso(int delta, bool check = false)
        {
            int notGain = 0;
            int actualGain = delta;
            var nextMeso = (long)MesoValue.get() + delta;

            if (nextMeso > int.MaxValue)
            {
                notGain = (int)(nextMeso - int.MaxValue);
                actualGain -= notGain;
            }
            else if (nextMeso < 0)
            {
                notGain = (int)nextMeso;
                actualGain = -MesoValue.get();
            }

            Activity.Current?.AddEvent(
                    new ActivityEvent(
                        "ChangeMeso",
                        tags: new ActivityTagsCollection
                        {
                            ["Gain"] = delta,
                            ["ActualGain"] = actualGain,
                        }));

            if (!check || actualGain == delta)
                MesoValue.addAndGet(actualGain);
            return actualGain;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="gain"></param>
        /// <param name="d"></param>
        /// <param name="enableActions"></param>
        /// <returns>是否成功</returns>
        public async Task<bool> TryGainMeso(int gain, GainItemShow d = GainItemShow.NotShown, bool enableActions = false)
        {
            using var activity = GameMetrics.ActivitySource.StartActivity("PlayerGainMeso");
            activity?.SetTag("PlayerId", Id);
            activity?.SetTag("Player", Name);
            activity?.SetTag("Meso", gain);

            var actualGain = ChangeMeso(gain, true);
            if (actualGain != gain)
            {
                return false;
            }

            await updateSingleStat(Stat.MESO, MesoValue, enableActions);
            await GainMesoShowMessage(actualGain, d);
            return true;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="gain"></param>
        /// <param name="d"></param>
        /// <param name="enableActions"></param>
        /// <returns>超出上限后无法拾取的数量</returns>
        public async Task<int> GainMeso(int gain, GainItemShow d = GainItemShow.NotShown, bool enableActions = false)
        {
            using var activity = GameMetrics.ActivitySource.StartActivity("PlayerGainMeso");
            activity?.SetTag("PlayerId", Id);
            activity?.SetTag("Player", Name);
            activity?.SetTag("Meso", gain);

            var actualGain = ChangeMeso(gain);

            if (actualGain != 0)
            {
                await updateSingleStat(Stat.MESO, MesoValue, enableActions);
                await GainMesoShowMessage(actualGain, d);
            }
            else
            {
                await SendPacket(PacketCreator.enableActions());
            }
            return gain - actualGain;
        }
        #endregion

        public async Task GainItemShowMessage(int itemId, short quantity, GainItemShow d = GainItemShow.NotShown)
        {
            switch (d)
            {
                case Shared.Constants.Item.GainItemShow.NotShown:
                    break;
                case Shared.Constants.Item.GainItemShow.ShowInChat:
                    await SendPacket(PacketCreator.getShowItemGain(itemId, quantity, true));
                    break;
                case Shared.Constants.Item.GainItemShow.ShowInMessage:
                    await SendPacket(PacketCreator.getShowItemGain(itemId, quantity, false));
                    break;
                default:
                    break;
            }
        }

        async Task GainMesoShowMessage(int meso, GainItemShow d = GainItemShow.NotShown)
        {
            switch (d)
            {
                case Shared.Constants.Item.GainItemShow.NotShown:
                    break;
                case Shared.Constants.Item.GainItemShow.ShowInChat:
                    await SendPacket(PacketCreator.getShowMesoGain(meso, true));
                    break;
                case Shared.Constants.Item.GainItemShow.ShowInMessage:
                    await SendPacket(PacketCreator.getShowMesoGain(meso, false));
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="itemId">道具Id</param>
        /// <param name="quantity">数量，负数表示移除</param>
        /// <param name="randomStats">随机属性，仅在item为装备时有效</param>
        /// <param name="show">显示方式</param>
        /// <param name="expires">道具有效时长。单位ms， -1不会过期</param>
        /// <param name="nextSetter">设置其他道具属性，不能对返回值修改属性（要在传客户端前修改）</param>
        /// <returns>获得的道具，尽量不使用：如果是可叠放物品，不会与背包物品对应，</returns>
        public async Task<Item?> GainItem(int itemId, int quantity, bool randomStats = false, GainItemShow show = GainItemShow.NotShown, long expires = -1, Action<Item>? nextSetter = null)
        {
            if (quantity == 0)
            {
                return null;
            }

            if (itemId > 0 && quantity > short.MaxValue)
            {
                quantity = short.MaxValue;
            }

            using var activity = GameMetrics.ActivitySource.StartActivity("PlayerGainItem");
            activity?.SetTag("PlayerId", Id);
            activity?.SetTag("Player", Name);
            activity?.SetTag("ItemId", itemId);
            activity?.SetTag("Quantity", quantity);

            if (itemId <= 0)
            {
                if (itemId == ItemId.Meso)
                {
                    await TryGainMeso(quantity, show);
                }
                else if (itemId == ItemId.NxCredit)
                {
                    TryGainCash(CashShopServer.NX_CREDIT, quantity);
                }
                else if (itemId == ItemId.MaplePoint)
                {
                    TryGainCash(CashShopServer.MAPLE_POINT, quantity);
                }
                else if (itemId == ItemId.NxPrepare)
                {
                    TryGainCash(CashShopServer.NX_PREPAID, quantity);
                }
                else if (itemId == ItemId.Exp)
                {
                    await gainExp(quantity, show != GainItemShow.NotShown, show == GainItemShow.ShowInChat);
                }
                return null;
            }


            Item? item = null;

            var invType = ItemConstants.getInventoryType(itemId);
            if (quantity >= 0)
            {
                if (!InventoryManipulator.checkSpace(Client, itemId, quantity, ""))
                {
                    await dropMessage(1, "Your inventory is full. Please remove an item from your " + invType.ToString() + " inventory.");
                    return null;
                }

                ItemInformationProvider ii = ItemInformationProvider.getInstance();

                item = ii.GenerateVirtualItemById(itemId, quantity);

                if (item is Equip it)
                {
                    if (ItemConstants.isAccessory(item.getItemId()) && it.EmptySlot <= 0)
                    {
                        it.EmptySlot = 3;
                    }

                    // 手工制作时，使用提升属性（通过不消耗升级次数的混沌卷）
                    if (YamlConfig.config.server.USE_ENHANCED_CRAFTING == true && getCS() == true)
                    {
                        ItemInformationProvider.getInstance().scrollEquipWithId(it,
                            ItemInformationProvider.getInstance().GetScrollTemplate(ItemId.CHAOS_SCROll_60), true, 0, true, true);
                    }

                    else if (randomStats)
                    {
                        ii.randomizeStats(it);
                    }
                }
                else if (item is Pet pet)
                {
                    pet.Name = Client.CurrentCulture.GetItemName(itemId) ?? "";
                }

                if (expires > 0)
                {
                    item.setExpiration(Client.CurrentServer.Node.getCurrentTime() + expires);
                }

                if (nextSetter != null)
                {
                    nextSetter(item);
                }

                var addItemResult = await InventoryManipulator.addFromDrop(Client, item!, false);
                if (addItemResult)
                    await GainItemShowMessage(itemId, (short)quantity, show);

                if (!addItemResult)
                    return null;
            }
            else
            {
                await Bag.RemoveFromInventory(invType, -quantity, i => i.getItemId() == itemId, show: show);
            }
            return item;
        }

        public Ring? GetRingFromTotal(RingSourceModel? ring)
        {
            if (ring == null)
                return null;

            if (Id == ring.CharacterId1)
                return new Ring(ring.Id, ring.RingId1, ring.RingId2, ring.CharacterId2, ring.ItemId, ring.CharacterName2);
            if (Id == ring.CharacterId2)
                return new Ring(ring.Id, ring.RingId2, ring.RingId1, ring.CharacterId1, ring.ItemId, ring.CharacterName1);

            Log.Fatal("Character{CharacterId} 加载了不属于他的RingSourceId = {RingSourceId}", Id, ring.Id);
            return null;
        }

        /// <summary>
        /// 增减点数。账本在中心服，这里只是转发；余额不再落在频道侧。
        /// <para>
        /// 三种点数一次提交：礼包经常同时发点券和抵用券，分几次请求既慢又可能出现
        /// 「发了点券、抵用券失败」的中间态。三者都是可选项，全为 0 时不发请求。
        /// </para>
        /// </summary>
        public void GainCash(int nxCredit = 0, int maplePoint = 0, int nxPrepaid = 0)
        {
            if (nxCredit == 0 && maplePoint == 0 && nxPrepaid == 0)
            {
                return;
            }

            Client.CurrentServer.Node.Transport.GainCash(new ProtoService.GainCashRequest
            {
                MasterId = Id,
                NxCredit = nxCredit,
                MaplePoint = maplePoint,
                NxPrepaid = nxPrepaid,
            });
        }

        /// <summary>
        /// 增减单一类型的点数。内部转成一次三字段请求。
        /// </summary>
        public void TryGainCash(int cashType, int cashValue)
        {
            switch (cashType)
            {
                case CashShopServer.NX_CREDIT:
                    GainCash(nxCredit: cashValue);
                    break;
                case CashShopServer.MAPLE_POINT:
                    GainCash(maplePoint: cashValue);
                    break;
                case CashShopServer.NX_PREPAID:
                    GainCash(nxPrepaid: cashValue);
                    break;
            }
        }

        /// <summary>
        /// 获取可用的飞镖/子弹，返回 itemId（0 表示没有）。
        /// 对应客户端 sub_949F5C (0x949F5C)：按 USE 槽位 1→limit 扫描，对同一完整 itemId 的多个槽累计数量，
        /// 达到 useCount（4121006 的 bulletConsume=200）即返回该 itemId；不要求某个单槽数量单独达到 useCount。
        /// 客户端 sub_949F5C 针对 4121006 要求爪类武器，这里同时服务其它射击武器，武器/弹药匹配仍由
        /// IsShootingWeapon + IsCorrectBulletItem 判断。
        /// </summary>
        /// <returns></returns>
        public int GetProperBulletItem(int useCount)
        {
            var weapon = getInventory(InventoryType.EQUIPPED).getItem(EquipSlot.Weapon);
            if (weapon == null || !ItemId.IsShootingWeapon(weapon.getItemId()))
            {
                return 0;
            }

            var inv = getInventory(InventoryType.USE);
            OrderedDictionary<int, int> allBullets = [];
            for (short i = 1; i <= inv.getSlotLimit(); i++)
            {
                var item = inv.getItem(i);
                if (item != null
                    && item.getQuantity() > 0
                    && item.SourceTemplate is BulletItemTemplate bulletItemTemplate
                    && Level >= bulletItemTemplate.ReqLevel
                    && ItemId.IsCorrectBulletItem(weapon.getItemId(), item.getItemId())
                    && !ItemId.IsIcePelletItem(item.getItemId())
                    && !ItemId.IsFirePelletItem(item.getItemId()))
                {
                    allBullets[item.getItemId()] = allBullets.TryGetValue(item.getItemId(), out var total) ? total + item.getQuantity() : item.getQuantity();
                }
            }

            return allBullets.Where(x => x.Value >= useCount).Select(x => x.Key).FirstOrDefault();
        }
    }
}
