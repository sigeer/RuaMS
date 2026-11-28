using Application.Core.Models;
using Application.Core.ServerTransports;
using tools;

namespace Application.Core.Channel.ServerData
{
    public class NewYearCardService
    {
        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;
        readonly IMapper _mapper;

        public NewYearCardService(IChannelServerTransport transport, WorldChannelServer server, IMapper mapper)
        {
            _transport = transport;
            _server = server;
            _mapper = mapper;
        }

        /// <summary>
        /// 寄新年卡。一元拿到结果后就地扣/发卡片；成功时收件人通知由 master 推送。
        /// </summary>
        public async Task SendNewYearCard(Player from, string toName, string message)
        {
            var res = await _transport.SendNewYearCard(new ProtoService.SendNewYearCardRequest
            {
                FromId = from.Id,
                ToName = toName,
                Message = message,
            });

            if (res.Code == 0)
            {
                await from.GainItem(ItemId.NEW_YEARS_CARD, -1, show: GainItemShow.ShowInChat);
                await from.GainItem(ItemId.NEW_YEARS_CARD_SEND, 1, show: GainItemShow.ShowInChat);

                var model = _mapper.Map<NewYearCardObject>(res.Model);
                from.addNewYearRecord(model);
                await from.SendPacket(PacketCreator.onNewYearCardRes(from, model, 4, 0));    // successfully sent
            }
            else
            {
                await from.SendPacket(PacketCreator.onNewYearCardRes(from, null, 5, res.Code));
            }
        }

        /// <summary>
        /// 领取新年卡。一元拿到结果后就地发奖；寄件人通知由 master 推送。
        /// </summary>
        public async Task AcceptNewYearCard(Player receiver, int cardId)
        {
            var res = await _transport.ReceiveNewYearCard(new ProtoService.ReceiveNewYearCardRequest
            {
                MasterId = receiver.Id,
                CardId = cardId,
            });

            if (res.Code != 0)
            {
                await receiver.LightBlue("[New Year] The sender of the New Year card already dropped it. Nothing to receive.");
                return;
            }

            var newCard = _mapper.Map<NewYearCardObject>(res.Model);

            await receiver.GainItem(ItemId.NEW_YEARS_CARD_RECEIVED, 1, show: GainItemShow.ShowInChat);
            if (!string.IsNullOrEmpty(newCard.Message))
            {
                await receiver.dropMessage(6, "[New Year] " + newCard.SenderName + ": " + newCard.Message);
            }
            receiver.addNewYearRecord(newCard);
            await receiver.SendPacket(PacketCreator.onNewYearCardRes(receiver, newCard, 6, 0));    // successfully rcvd

            await receiver.getMap().broadcastMessage(PacketCreator.onNewYearCardRes(receiver, newCard, 0xD, 0));
        }

        /// <summary>
        /// 丢弃新年卡。一元拿回需要移除的列表后就地刷新双方界面。
        /// </summary>
        public async Task DiscardNewYearCard(Player chr, bool isSender)
        {
            var res = await _transport.SendDiscardNewYearCard(new ProtoService.DiscardNewYearCardRequest
            {
                MasterId = chr.Id,
                IsSender = isSender,
            });

            var cardList = _mapper.Map<NewYearCardObject[]>(res.UpdateList);

            foreach (var item in cardList)
            {
                chr.RemoveNewYearRecord(item.Id);
                await chr.getMap().broadcastMessage(PacketCreator.onNewYearCardRes(chr, item, 0xE, 0));

                // 通知对方（可能在本频道，也可能在别的频道）
                var otherId = isSender ? item.ReceiverId : item.SenderId;
                await _server.SendToPlayerAsync(otherId, async other =>
                {
                    other.RemoveNewYearRecord(item.Id);
                    await other.getMap().broadcastMessage(PacketCreator.onNewYearCardRes(other, item, 0xE, 0));

                    await other.dropMessage(6, "[New Year] " + (isSender ? item.SenderName : item.ReceiverName) + " threw away the New Year card.");
                });
            }
        }
    }
}
