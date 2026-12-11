using Application.Core.Channel.DataProviders;
using Application.Core.Channel.Net.Packets;
using Application.Core.Channel.Services;
using Application.Core.Game.Trades;
using client.autoban;
using client.inventory;
using client.inventory.manipulator;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.DueyService
{
    public class DueyManager
    {
        readonly IMapper _mapper;
        readonly ILogger<DueyManager> _logger;
        readonly WorldChannelServer _server;
        readonly IItemDistributeService _distributeService;

        public DueyManager(
            WorldChannelServer server, IMapper mapper, ILogger<DueyManager> logger, IItemDistributeService distributeService)
        {
            _server = server;
            _mapper = mapper;
            _logger = logger;
            _distributeService = distributeService;
        }

        private async Task CreateDueyPackage(Player chr, int costMeso, int sendMesos, Item? item, string? sendMessage, string recipient, bool quick)
        {
            var res = await _server.Transport.CreateDueyPackage(new ProtoService.CreatePackageRequest
            {
                SenderId = chr.Id,
                SendMeso = sendMesos,
                SendMessage = sendMessage,
                ReceiverName = recipient,
                Quick = quick,
                Item = _mapper.Map<ProtoModel.ItemProto>(item),
            });
            var dueyResponseCode = (SendDueyItemResponseCode)res.Code;
            if (dueyResponseCode == SendDueyItemResponseCode.Success)
            {
                await chr.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_SEND_SUCCESSFULLY_SENT.getCode()));
                if (quick)
                {
                    await chr.GainItem(ItemId.QUICK_DELIVERY_TICKET, -1);
                    await chr.GainMeso(-costMeso);
                }
            }
            else if (dueyResponseCode == SendDueyItemResponseCode.SameAccount)
            {
                await chr.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_SEND_SAMEACC_ERROR.getCode()));
            }
            else if (dueyResponseCode == SendDueyItemResponseCode.CharacterNotExisted)
            {
                await chr.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_SEND_NAME_DOES_NOT_EXIST.getCode()));
            }
        }


        private async Task<(int, Item?)> RemoveFromInventoryForDuey(IChannelClient c, sbyte invTypeId, short itemPos, short amount)
        {
            if (invTypeId > 0)
            {
                ItemInformationProvider ii = ItemInformationProvider.getInstance();

                InventoryType invType = InventoryTypeUtils.getByType(invTypeId);
                var inv = c.OnlinedCharacter.getInventory(invType);

                Item? item;
                item = inv.getItem(itemPos);
                if (item != null && item.getQuantity() >= amount)
                {
                    if (item.isUntradeable() || ii.isUnmerchable(item.getItemId()))
                    {
                        return (-1, null);
                    }

                    if (ItemConstants.isRechargeable(item.getItemId()))
                    {
                        await InventoryManipulator.removeFromSlot(c, invType, itemPos, item.getQuantity(), true);
                    }
                    else
                    {
                        await InventoryManipulator.removeFromSlot(c, invType, itemPos, amount, true, false);
                    }

                    item = item.copy();
                }
                else
                {
                    return (-2, null);
                }

                KarmaManipulator.toggleKarmaFlagToUntradeable(item);
                item.setQuantity(amount);

                return (0, item);
                //if (!insertPackageItem(packageId, item))
                //{
                //    return 1;
                //}
            }
            // 仅发送金币
            return (0, null);
        }

        public async Task DueySendItemFromInventory(IChannelClient c, sbyte invTypeId, short itemPos, short amount, int sendMesos, string? sendMessage, string recipient, bool quick)
        {
            {
                await c.tryacquireClient();
                try
                {
                    if (c.OnlinedCharacter.isGM() && c.OnlinedCharacter.gmLevel() < YamlConfig.config.server.MINIMUM_GM_LEVEL_TO_USE_DUEY)
                    {
                        await c.OnlinedCharacter.Pink("You cannot use Duey to send items at your GM level.");
                        _logger.LogWarning("GM {GM} tried to send a namespace to {Recipient}", c.OnlinedCharacter.getName(), recipient);
                        await c.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_SEND_INCORRECT_REQUEST.getCode()));
                        return;
                    }

                    if (sendMessage != null && sendMessage.Length > 100)
                    {
                        _server.AutoBanManager.Alert(AutobanFactory.PACKET_EDIT, c.OnlinedCharacter, c.OnlinedCharacter.getName() + " tried to packet edit with Quick Delivery on duey.");
                        _logger.LogWarning("Chr {CharacterName} tried to use duey with too long of a text", c.OnlinedCharacter.getName());
                        await c.Disconnect(true, false);
                        return;
                    }

                    int fee = TradeManager.GetFee(sendMesos);
                    if (!quick)
                    {
                        fee += 5000;
                    }
                    else if (!c.OnlinedCharacter.haveItem(ItemId.QUICK_DELIVERY_TICKET))
                    {
                        _server.AutoBanManager.Alert(AutobanFactory.PACKET_EDIT, c.OnlinedCharacter, c.OnlinedCharacter.getName() + " tried to packet edit with Quick Delivery on duey.");
                        _logger.LogWarning("Chr {CharacterName} tried to use duey with Quick Delivery without a ticket, mesos {Meso} and amount {Amount}", c.OnlinedCharacter.getName(), sendMesos, amount);
                        await c.Disconnect(true, false);
                        return;
                    }

                    long finalcost = (long)sendMesos + fee;
                    if (sendMesos < 0 || finalcost < 0 || finalcost > int.MaxValue || (amount < 1 && sendMesos == 0))
                    {
                        _server.AutoBanManager.Alert(AutobanFactory.PACKET_EDIT, c.OnlinedCharacter, c.OnlinedCharacter.getName() + " tried to packet edit with duey.");
                        _logger.LogWarning("Chr {CharacterName} tried to use duey with mesos {Meso} and amount {Amount}", c.OnlinedCharacter.getName(), sendMesos, amount);
                        await c.Disconnect(true, false);
                        return;
                    }

                    if (c.OnlinedCharacter.getMeso() < finalcost)
                    {
                        await c.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_SEND_NOT_ENOUGH_MESOS.getCode()));
                        return;
                    }

                    var (res, item) = await RemoveFromInventoryForDuey(c, invTypeId, itemPos, amount);
                    if (res == 0)
                    {
                        await CreateDueyPackage(c.OnlinedCharacter, (int)finalcost, sendMesos, item, sendMessage, recipient, quick);
                    }
                    else if (res > 0)
                    {
                        await c.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_SEND_ENABLE_ACTIONS.getCode()));
                    }
                    else
                    {
                        await c.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_SEND_INCORRECT_REQUEST.getCode()));
                    }
                }
                finally
                {
                    c.releaseClient();
                }
            }
        }

        /// <summary>
        /// 移除包裹。一元拿到结果码后再刷新界面。
        /// <para>
        /// 旧实现只发一个消息，删除结果由 master 通过双向流推回 <c>DeleteDueyPackage</c> 推送 handler 处理。
        /// </para>
        /// </summary>
        public async Task RemoveDueyPackage(Player chr, int packageId)
        {
            var res = await _server.Transport.RequestRemovePackage(new ProtoService.RemovePackageRequest
            {
                MasterId = chr.Id,
                PackageId = packageId,
                ByReceived = false,
            });

            if (res.Code == 0)
            {
                await chr.SendPacket(DueyPacketCreator.removeItemFromDuey(!res.Request.ByReceived, res.Request.PackageId));
            }
        }

        /// <summary>
        /// 领取包裹：一元拿到 master 的校验结果（含加锁的包数据），就地发货，最后汇报 commit。
        /// <para>
        /// 旧路径是「channel 发消息 → master 校验 → 流推 <c>TakeDueyPackage</c> → 推送 handler 发货
        /// → 再发 <c>TakeDueyPackageCommit</c> 汇报」，一次领取跨三次进程交互，且发货逻辑散落在推送 handler 里。
        /// 现在收敛到这一个方法，顺序由 await 保证。
        /// </para>
        /// </summary>
        public async Task TakePackage(Player chr, int packageId)
        {
            var data = await _server.Transport.TakeDueyPackage(
                new ProtoService.TakeDueyPackageRequest { MasterId = chr.Id, PackageId = packageId });

            if (data.Code != 0)
            {
                await chr.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_RECV_UNKNOWN_ERROR.getCode()));
                if (data.Code == 1)
                {
                    chr.Log.Warning("Chr {CharacterName} tried to receive package from duey with id {PackageId}", chr.Name, packageId);
                }
                if (data.Code == 2)
                {
                    chr.Log.Warning("Chr {CharacterName} tried to receive package from duey with receiverId {PackageId}", chr.Name, packageId);
                }
                return;
            }

            var dp = _mapper.Map<DueyPackageObject>(data.Package);
            var dpItem = dp.Item;

            if (!chr.canHoldMeso(dp.Mesos))
            {
                await chr.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_RECV_UNKNOWN_ERROR.getCode()));
                await CommitTake(chr, dp.PackageId, false);
                return;
            }

            if (dpItem != null)
            {
                if (!chr.CanHoldUniquesOnly(dpItem.getItemId()))
                {
                    await chr.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_RECV_RECEIVER_WITH_UNIQUE.getCode()));
                    await CommitTake(chr, dp.PackageId, false);
                    return;
                }

                if (!chr.canHold(dpItem.getItemId(), dpItem.getQuantity()))
                {
                    await chr.SendPacket(DueyPacketCreator.sendDueyMSG(DueyProcessorActions.TOCLIENT_RECV_NO_FREE_SLOTS.getCode()));
                    await CommitTake(chr, dp.PackageId, false);
                    return;
                }
            }

            await CommitTake(chr, dp.PackageId, false);
            await _distributeService.Distribute(chr, dpItem == null ? [] : [dpItem], dp.Mesos, "包裹满了");
        }

        Task CommitTake(Player chr, int packageId, bool success)
        {
            return _server.Transport.TakeDueyPackageCommit(new ProtoService.TakeDueyPackageCommitRequest
            {
                MasterId = chr.Id,
                PackageId = packageId,
                Success = success,
            });
        }

        public async Task SendTalk(IChannelClient c)
        {
            await c.tryacquireClient();
            try
            {
                c.OnlinedCharacter.setClickedNPC();

                // 一元调用直接拿到列表，就地发包；不再等 master 通过双向流推回来
                var data = await _server.Transport.GetDueyPackagesByPlayerId(
                    new ProtoService.GetPlayerDueyPackageRequest { ReceiverId = c.OnlinedCharacter.Id });

                var dataList = _server.Mapper.Map<DueyPackageObject[]>(data.List);
                await c.SendPacket(DueyPacketCreator.sendDuey(DueyProcessorActions.TOCLIENT_OPEN_DUEY.getCode(), dataList));
            }
            finally
            {
                c.releaseClient();
            }
        }
    }
}
