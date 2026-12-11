using Application.Core.Channel.Net.Packets;
using Application.Shared.Message;
using Google.Protobuf;
using tools;

namespace Application.Core.Channel.Internal.Handlers
{
    /// <summary>
    /// 聊天室（信使）的**成员广播**。
    /// <para>
    /// 发起者（建房 / 入房 / 离房的人）现在通过一元 RPC 直接拿到结果，并在
    /// <c>ChatRoomService</c> 里就地刷新自己的界面。这里只负责通知**房间里的其他人**——
    /// 他们可能在别的频道，发起者的 RPC 通道发不到。
    /// </para>
    /// </summary>
    internal class ChatRoomHandlers
    {
        public class OnJoinChatRoom : InternalSessionChannelHandler<ProtoService.JoinChatRoomResponse>
        {
            public OnJoinChatRoom(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.OnJoinChatRoom;

            protected override async Task HandleMessage(ProtoService.JoinChatRoomResponse data)
            {
                if ((JoinChatRoomResult)data.Code != JoinChatRoomResult.Success)
                {
                    // 失败只对发起者有意义，已由一元返回处理
                    return;
                }

                var newComer = data.Room.Members[data.NewComerPosition];
                if (newComer.PlayerInfo == null)
                {
                    return;
                }

                // 排除新加入者本人（他自己那份由 ChatRoomService.JoinChatRoom 处理）
                var others = data.Room.Members
                    .Where(x => x.PlayerInfo != null && x.PlayerInfo.Character.Id != newComer.PlayerInfo.Character.Id)
                    .Select(x => x.PlayerInfo.Character.Id);

                await _server.SendToPlayersAsync(others, async chr =>
                {
                    chr.ChatRoomId = data.Room.RoomId;
                    await chr.SendPacket(ChatRoomPacket.addMessengerPlayer(newComer.PlayerInfo.Character.Name, newComer.PlayerInfo, data.NewComerPosition));
                });
            }

            protected override ProtoService.JoinChatRoomResponse Parse(ByteString data) => ProtoService.JoinChatRoomResponse.Parser.ParseFrom(data);
        }

        public class OnLeaveChatRoom : InternalSessionChannelHandler<ProtoService.LeaveChatRoomResponse>
        {
            public OnLeaveChatRoom(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.OnLeaveChatRoom;

            protected override async Task HandleMessage(ProtoService.LeaveChatRoomResponse data)
            {
                // 只通知房间剩余成员；离开者自己的状态由一元返回后处理
                var others = data.Room.Members
                    .Where(x => x.PlayerInfo != null && x.PlayerInfo.Character.Id != data.LeftPlayerID)
                    .Select(x => x.PlayerInfo.Character.Id);

                await _server.SendToPlayersAsync(others, chr =>
                {
                    return chr.SendPacket(PacketCreator.removeMessengerPlayer(data.LeftPosition));
                });
            }

            protected override ProtoService.LeaveChatRoomResponse Parse(ByteString data) => ProtoService.LeaveChatRoomResponse.Parser.ParseFrom(data);
        }

        public class ReceiveMessage : InternalSessionChannelHandler<ProtoService.SendChatRoomMessageResponse>
        {
            public ReceiveMessage(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.OnChatRoomMessageReceived;

            protected override async Task HandleMessage(ProtoService.SendChatRoomMessageResponse res)
            {
                await _server.SendToPlayersAsync(res.Members, async chr =>
                {
                    await chr.SendPacket(PacketCreator.messengerChat(res.Text));
                });
            }

            protected override ProtoService.SendChatRoomMessageResponse Parse(ByteString data) => ProtoService.SendChatRoomMessageResponse.Parser.ParseFrom(data);
        }
    }
}
