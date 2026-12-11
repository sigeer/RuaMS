using Grpc.Core;

namespace Application.Core.Login.Servers
{
    /// <summary>
    /// 聊天室（信使）的 channel → master 一元调用。
    /// <para>
    /// 原本三个方法都是「频道发消息 → master 处理 → 双向流推回频道」，而且用的是
    /// <c>BroadcastMessageN</c>（广播到**所有**频道），连失败响应都全频道发一遍。
    /// 改成一元后：结果码直接返回；需要通知房间成员的，改为只推给房间成员。
    /// </para>
    /// </summary>
    internal class ChatRoomGrpcService : ProtoService.ChatRoomService.ChatRoomServiceBase
    {
        readonly MasterServer _server;

        public ChatRoomGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override async Task<ProtoService.CreateChatRoomResponse> CreateChatRoom(
            ProtoService.CreateChatRoomRequest request, ServerCallContext context)
        {
            var roomId = await _server.Send(
                ctx => ctx.ChatRoomManager.CreateChatRoom(request),
                nameof(CreateChatRoom));

            return new ProtoService.CreateChatRoomResponse { RoomId = roomId };
        }

        public override async Task<ProtoService.JoinChatRoomResponse> JoinChatRoom(
            ProtoService.JoinChatRoomRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.ChatRoomManager.JoinChatRoom(request),
                nameof(JoinChatRoom));
        }

        public override async Task<ProtoService.LeaveChatRoomResponse> LeaveChatRoom(
            ProtoService.LeaveChatRoomRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.ChatRoomManager.LeaveChatRoom(request),
                nameof(LeaveChatRoom));
        }
    }
}
