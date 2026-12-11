using Application.Core.Channel.Net.Packets;
using Application.Core.ServerTransports;
using Application.Shared.Invitations;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.ServerData
{
    public class ChatRoomService
    {
        readonly ILogger<ChatRoomService> _logger;
        readonly IMapper _mapper;
        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;

        public ChatRoomService(ILogger<ChatRoomService> logger, IMapper mapper, IChannelServerTransport transport, WorldChannelServer server)
        {
            _logger = logger;
            _mapper = mapper;
            _transport = transport;
            _server = server;
        }

        /// <summary>
        /// 创建聊天室。内部会顺带完成「创建者入房」，入房结果由 master 推送给房间成员。
        /// </summary>
        public Task CreateChatRoom(Player chr)
        {
            return _transport.SendCreateChatRoom(new ProtoService.CreateChatRoomRequest { MasterId = chr.Id });
        }

        /// <summary>
        /// 加入聊天室。一元拿到房间快照后就地为**自己**刷新界面；
        /// 其他成员由 master 的推送另行处理。
        /// </summary>
        public async Task JoinChatRoom(Player chr, int roomId)
        {
            var res = await _transport.SendPlayerJoinChatRoom(new ProtoService.JoinChatRoomRequest
            {
                MasterId = chr.Id,
                RoomId = roomId,
            });

            if ((JoinChatRoomResult)res.Code != JoinChatRoomResult.Success)
            {
                return;
            }

            chr.ChatRoomId = res.Room.RoomId;

            foreach (var member in res.Room.Members)
            {
                if (member.PlayerInfo == null)
                {
                    continue;
                }

                if (chr.Id != member.PlayerInfo.Character.Id)
                {
                    await chr.SendPacket(ChatRoomPacket.addMessengerPlayer(member.PlayerInfo.Character.Name, member.PlayerInfo, member.Position));
                }
                else
                {
                    await chr.SendPacket(ChatRoomPacket.joinMessenger(member.Position));
                }
            }
        }

        /// <summary>
        /// 离开聊天室。一元拿到结果后就地清理自己的状态；
        /// 房间剩余成员由 master 的推送通知。
        /// </summary>
        public async Task LeftChatRoom(Player chr)
        {
            var res = await _transport.SendPlayerLeaveChatRoom(new ProtoService.LeaveChatRoomRequest { MasterId = chr.Id });
            if (res.Code == 0)
            {
                chr.ChatRoomId = 0;
            }
        }

        public Task SendMessage(Player chr, string text)
        {
            return _transport.SendChatRoomMesage(new ProtoService.SendChatRoomMessageRequest { MasterId = chr.Id, Text = text });
        }

        internal Task CreateInvite(Player player, string input)
        {
            return _server.Transport.SendInvitation(new ProtoService.CreateInviteRequest { FromId = player.Id, Type = InviteTypes.Messenger, ToName = input });
        }

        internal Task AnswerInvite(Player player, int roomId, bool v)
        {
            return _server.Transport.AnswerInvitation(new ProtoService.AnswerInviteRequest { MasterId = player.Id, Ok = v, Type = InviteTypes.Messenger, CheckKey = roomId });
        }
    }
}
