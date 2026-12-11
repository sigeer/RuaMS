using Application.Shared.Message;
using Google.Protobuf;

namespace Application.Core.Login.Internal.Handlers
{
    internal class ChatRoomHandlers
    {
        // 注意：CreateChatRoom / JoinChatRoom / LeaveChatRoom 已迁移到
        // ChatRoomService 的一元 gRPC（见 ChatRoomGrpcService），不再走「消息 + 双向流」。
        // 只剩「发送聊天室消息」，它是真正的群发（房间成员可能分布在多个频道），保留推送。

        internal class ChatRoomMessageSentHandler : InternalSessionMasterHandler<ProtoService.SendChatRoomMessageRequest>
        {
            public ChatRoomMessageSentHandler(MasterServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelSendCode.SendChatRoomMessage;

            protected override Task HandleMessage(ProtoService.SendChatRoomMessageRequest message)
            {
                return _server.ChatRoomManager.SendMessage(message);
            }

            protected override ProtoService.SendChatRoomMessageRequest Parse(ByteString content) => ProtoService.SendChatRoomMessageRequest.Parser.ParseFrom(content);
        }
    }
}
