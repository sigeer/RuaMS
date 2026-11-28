using Application.Core.Models;
using Application.Shared.Internal;
using Application.Shared.Message;
using Google.Protobuf;
using tools;

namespace Application.Core.Channel.Internal.Handlers
{
    internal class NewYearCardHandlers
    {
        /// <summary>
        /// 领卡成功后通知**寄件人**（可能在别的频道），并处理寄件人一侧的表现。
        /// <para>
        /// 领卡人自己的发奖逻辑已移到 <c>NewYearCardService.AcceptNewYearCard</c>（一元返回后执行），
        /// 所以 master 现在只把响应推给 <c>Model.SenderId</c>。
        /// </para>
        /// </summary>
        public class ReceiveCard : InternalSessionChannelHandler<ProtoService.ReceiveNewYearCardResponse>
        {
            public ReceiveCard(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.OnNewYearCardReceived;

            protected override Task HandleMessage(ProtoService.ReceiveNewYearCardResponse res)
            {
                if (res.Code != 0)
                {
                    return Task.CompletedTask;
                }

                var newCard = _server.Mapper.Map<NewYearCardObject>(res.Model);

                return _server.SendToPlayerAsync(res.Model.SenderId, async chr =>
                {
                    await chr.getMap().broadcastMessage(PacketCreator.onNewYearCardRes(chr, newCard, 0xD, 0));
                    await chr.LightBlue("[New Year] Your addressee successfully received the New Year card.");
                });
            }

            protected override ProtoService.ReceiveNewYearCardResponse Parse(ByteString data) => ProtoService.ReceiveNewYearCardResponse.Parser.ParseFrom(data);
        }

        public class Notify : InternalSessionChannelHandler<ProtoModel.NewYearCardNotifyProto>
        {
            readonly IMapper _mapper;
            public Notify(WorldChannelServer server, IMapper mapper) : base(server)
            {
                _mapper = mapper;
            }

            public override int MessageId => (int)ChannelRecvCode.OnNewYearCardNotify;

            protected override async Task HandleMessage(ProtoModel.NewYearCardNotifyProto res)
            {
                var allMembers = res.List.Select(x => x.MasterId);
                await _server.SendToPlayersAsync(allMembers, async chr =>
                {
                    var item = res.List.FirstOrDefault(x => x.MasterId == chr.Id)!;
                    foreach (var obj in item.List)
                    {
                        await chr.SendPacket(PacketCreator.onNewYearCardRes(chr, _mapper.Map<NewYearCardObject>(obj), 0xC, 0));
                    }
                });
            }

            protected override ProtoModel.NewYearCardNotifyProto Parse(ByteString data) => ProtoModel.NewYearCardNotifyProto.Parser.ParseFrom(data);
        }
    }
}
