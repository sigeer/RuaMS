using Application.Core.Game.Relation;
using Application.Resources.Messages;
using Application.Shared.Constants.Buddy;
using Application.Shared.Message;
using Google.Protobuf;
using tools;

namespace Application.Core.Channel.Internal.Handlers
{
    internal class BuddyHandlers
    {
        // 注意：加好友 / 删好友 / 查询位置都已迁移到 BuddyService 的一元 gRPC，
        // 处理逻辑收敛到 Channel/ServerData/BuddyManager，这里不再需要对应的推送 handler。
        // 只剩「私聊」还是 master → channel 的推送（接收者可能是别的频道，无法一元返回）。

        internal class Whisper : InternalSessionChannelHandler<ProtoService.SendWhisperMessageResponse>
        {
            public Whisper(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.OnWhisper;

            protected override async Task HandleMessage(ProtoService.SendWhisperMessageResponse res)
            {
                if (res.Code == 0)
                {
                    await _server.SendToPlayerAsync(res.ReceiverId, async chr =>
                    {
                        await chr.SendPacket(PacketCreator.getWhisperResult(res.Request.TargetName, true));
                        await chr.SendPacket(PacketCreator.getWhisperReceive(res.FromName, res.FromChannel - 1, res.IsFromGM, res.Request.Text));
                    });
                }
                else
                {
                    await _server.SendToPlayerAsync(res.Request.FromId, async chr =>
                    {
                        await chr.SendPacket(PacketCreator.getWhisperResult(res.Request.TargetName, false));
                    });
                }
            }

            protected override ProtoService.SendWhisperMessageResponse Parse(ByteString data) => ProtoService.SendWhisperMessageResponse.Parser.ParseFrom(data);
        }
    }
}
