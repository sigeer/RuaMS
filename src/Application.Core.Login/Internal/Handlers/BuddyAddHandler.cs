using Application.Shared.Message;
using Google.Protobuf;

namespace Application.Core.Login.Internal.Handlers
{
    internal class BuddyHandlers
    {
        // 注意：AddBuddy / AddBuddyById / RemoveBuddy / GetLocation 已迁移到
        // BuddyService 的一元 gRPC（见 BuddyGrpcService），不再走「消息 + 双向流」。

        internal class BuddyNoticeHandler : InternalSessionMasterHandler<ProtoModel.SendBuddyNoticeMessageProto>
        {
            public BuddyNoticeHandler(MasterServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelSendCode.DropBuddyMessage;

            protected override Task HandleMessage(ProtoModel.SendBuddyNoticeMessageProto message)
            {
                return _server.BuddyManager.BroadcastNoticeMessage(message);
            }

            protected override ProtoModel.SendBuddyNoticeMessageProto Parse(ByteString content) => ProtoModel.SendBuddyNoticeMessageProto.Parser.ParseFrom(content);
        }

        internal class WhisperHandler : InternalSessionMasterHandler<ProtoService.SendWhisperMessageRequest>
        {
            public WhisperHandler(MasterServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelSendCode.SendWhisper;

            protected override Task HandleMessage(ProtoService.SendWhisperMessageRequest message)
            {
                return _server.BuddyManager.SendWhisper(message);
            }

            protected override ProtoService.SendWhisperMessageRequest Parse(ByteString content) => ProtoService.SendWhisperMessageRequest.Parser.ParseFrom(content);
        }
    }

}
