using Application.Core.Login.Shared;
using Application.EF;
using Application.Shared.Message;
using Application.Shared.NewYear;
using Application.Utility;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Core.Login.ServerData
{
    public class NewYearCardManager : DataStorageBase<int, ProtoModel.NewYearCardProto, NewYearCardEntity>
    {
        readonly MasterServer _server;

        public NewYearCardManager(MasterServer server, IDbContextFactory<DBContext> dbContextFactory, IMapper mapper, ILogger<NewYearCardManager> logger)
            : base(StorageCategory.NewYearCard, dbContextFactory, mapper, logger)
        {
            _server = server;
        }

        protected override int GetKey(ProtoModel.NewYearCardProto model) => model.Id;

        protected override ProtoModel.NewYearCardProto MapModel(NewYearCardEntity entities)
        {
            var item = base.MapModel(entities);
            item.SenderName = _server.CharacterManager.GetPlayerName(item.SenderId);
            item.ReceiverName = _server.CharacterManager.GetPlayerName(item.ReceiverId);
            return item;
        }

        public ProtoModel.NewYearCardProto? GetDataById(int id)
        {
            return Find(id);
        }


        public List<ProtoModel.NewYearCardProto> LoadPlayerNewYearCard(int chrId)
        {
            return Query(x => (x.SenderId == chrId || x.ReceiverId == chrId) && !x.ReceiverDiscard && !x.SenderDiscard,
                x => (x.SenderId == chrId || x.ReceiverId == chrId) && !x.ReceiverDiscard && !x.SenderDiscard);
        }


        /// <summary>
        /// 寄新年卡。结果码与卡片数据直接回给寄件人（一元），不再推送。
        /// </summary>
        public Task<ProtoService.SendNewYearCardResponse> SendNewYearCard(ProtoService.SendNewYearCardRequest request)
        {
            var fromPlayer = _server.CharacterManager.FindPlayerById(request.FromId)!;

            var toPlayer = _server.CharacterManager.FindPlayerByName(request.ToName);
            if (toPlayer == null)
            {
                return Task.FromResult(new ProtoService.SendNewYearCardResponse { Code = 0x13, Request = request });
            }

            if (toPlayer.Character.Id == request.FromId)
            {
                return Task.FromResult(new ProtoService.SendNewYearCardResponse { Code = 0xF, Request = request });
            }

            var newCard = new ProtoModel.NewYearCardProto()
            {
                Id = Interlocked.Increment(ref _localId),
                Message = request.Message,
                SenderId = request.FromId,
                SenderName = fromPlayer.Character.Name,
                ReceiverId = toPlayer.Character.Id,
                ReceiverName = toPlayer.Character.Name,
                TimeSent = _server.getCurrentTime(),
            };

            SetDirty(newCard);

            var res = new ProtoService.SendNewYearCardResponse
            {
                Code = 0,
                Request = request,
                Model = newCard
            };

            // 不再推回频道：寄件人通过一元响应直接拿到结果，
            // 推送会和返回值重复执行（重复扣卡片、重复 addNewYearRecord）。
            return Task.FromResult(res);
        }

        /// <summary>
        /// 领取新年卡。结果码回给领卡人（一元）；成功时也推一份给寄件人。
        /// </summary>
        public async Task<ProtoService.ReceiveNewYearCardResponse> ReceiveNewYearCard(ProtoService.ReceiveNewYearCardRequest request)
        {
            var res = new ProtoService.ReceiveNewYearCardResponse { Request = request };
            var card = GetDataById(request.CardId);
            if (card == null || card.SenderDiscard)
            {
                res.Code = (int)NewYearCardResponseCode.Receive_AlreadyDiscard;
                return res;
            }

            if (card.ReceiverId != request.MasterId)
            {
                res.Code = (int)NewYearCardResponseCode.Receive_AlreadyDiscard;
                return res;
            }

            if (card.Received)
            {
                res.Code = (int)NewYearCardResponseCode.Receive_AlreadReceived;
                return res;
            }

            card.Received = true;
            card.TimeReceived = _server.getCurrentTime();

            SetDirty(card);
            res.Model = card;
            res.Code = (int)NewYearCardResponseCode.Success;

            // 寄件人需要知道卡片已被领取，可能在别的频道
            await _server.Transport.SendMessageN(ChannelRecvCode.OnNewYearCardReceived, res, [res.Model.SenderId]);

            return res;
        }

        internal async Task NotifyNewYearCard()
        {
            var allData = Query(
                x => !x.Received && !x.SenderDiscard && !x.ReceiverDiscard,
                x => !x.Received && !x.SenderDiscard && !x.ReceiverDiscard);

            var allUnReceivedCards = allData
                .GroupBy(x => x.ReceiverId)
                .ToDictionary(x => x.Key, x => x.ToList());
            var response = new ProtoModel.NewYearCardNotifyProto();
            foreach (var data in allUnReceivedCards)
            {
                var item = new ProtoModel.NewYearCardNotifyItemProto { MasterId = data.Key };
                item.List.AddRange(data.Value);
                response.List.Add(item);
            }

            await _server.Transport.SendNewYearCardNotify(response);
        }

        /// <summary>
        /// 丢弃新年卡。更新列表直接返回给发起者（一元），不再推回频道。
        /// </summary>
        public Task<ProtoService.DiscardNewYearCardResponse> DiscardNewYearCard(ProtoService.DiscardNewYearCardRequest request)
        {
            var response = new ProtoService.DiscardNewYearCardResponse { Code = 0 };

            var cards = LoadPlayerNewYearCard(request.MasterId);

            List<ProtoModel.NewYearCardProto> toRemove = [];
            foreach (var card in cards)
            {
                if (request.IsSender && card.SenderId == request.MasterId)
                {
                    card.SenderDiscard = true;
                    card.Received = false;
                    toRemove.Add(card);
                }

                if (!request.IsSender && card.ReceiverId == request.MasterId)
                {
                    card.ReceiverDiscard = true;
                    card.Received = false;
                    toRemove.Add(card);
                }
            }

            foreach (var item in toRemove)
            {
                SetDirty(item);
            }
            response.UpdateList.AddRange(toRemove);

            return Task.FromResult(response);
        }
    }
}
