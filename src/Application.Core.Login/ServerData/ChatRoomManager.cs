using Application.Core.Login.Models.ChatRoom;
using Application.Shared.Constants;
using Application.Shared.Invitations;
using Application.Shared.Message;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Application.Core.Login.ServerData
{
    public class ChatRoomManager : IDisposable
    {
        /// <summary>
        /// Key: ChatRoomId
        /// </summary>
        ConcurrentDictionary<int, ChatRoomModel> _dataSource = new();
        /// <summary>
        /// Key: PlayerId
        /// </summary>
        ConcurrentDictionary<int, ChatRoomModel> _playerMapper = new();
        int _currentId = 1;

        readonly MasterServer _server;
        readonly ILogger<ChatRoomManager> _logger;
        readonly IMapper _mapper;

        public ChatRoomManager(MasterServer server, ILogger<ChatRoomManager> logger, IMapper mapper)
        {
            _server = server;
            _logger = logger;
            _mapper = mapper;
        }

        private ProtoModel.ChatRoomProto MapDto(ChatRoomModel model)
        {
            var roomDto = _mapper.Map<ProtoModel.ChatRoomProto>(model);
            var membersDto = model.Members
                    .Select(_server.CharacterManager.FindPlayerById)
                    .Select((x, idx) => new ProtoModel.ChatRoomMemberProto() { Position = idx, PlayerInfo = _mapper.Map<ProtoModel.PlayerViewProto>(x) }).ToArray();
            roomDto.Members.AddRange(membersDto);
            return roomDto;
        }

        public ChatRoomModel? GetPlayerRoom(int playerId) => _playerMapper.GetValueOrDefault(playerId);

        /// <summary>
        /// 创建聊天室并让创建者加入。
        /// <returns>新房间 id；失败返回 -1。</returns>
        /// </summary>
        public async Task<int> CreateChatRoom(ProtoService.CreateChatRoomRequest request)
        {
            var chr = _server.CharacterManager.FindPlayerById(request.MasterId);
            if (chr == null)
                return -1;

            if (_playerMapper.ContainsKey(request.MasterId))
                return -1;

            var newRoom = new ChatRoomModel(Interlocked.Increment(ref _currentId));
            _dataSource[newRoom.Id] = newRoom;

            var joinResult = await JoinChatRoom(new ProtoService.JoinChatRoomRequest { RoomId = newRoom.Id, MasterId = request.MasterId });
            return joinResult.Code == (int)JoinChatRoomResult.Success ? newRoom.Id : -1;
        }

        /// <summary>
        /// 加入聊天室。结果码 + 房间快照直接返回给发起者（一元）；
        /// 成功时仍要把「谁进来了」推给房间里的其他成员（他们可能在别的频道）。
        /// <para>
        /// 旧实现全部走 <c>BroadcastMessageN</c>——连失败响应都广播给**所有频道**，
        /// 每个频道收到后各自判断，只有发起者那个频道会真正处理。
        /// </para>
        /// </summary>
        public async Task<ProtoService.JoinChatRoomResponse> JoinChatRoom(ProtoService.JoinChatRoomRequest request)
        {
            var response = new ProtoService.JoinChatRoomResponse { Request = request };

            if (_playerMapper.ContainsKey(request.MasterId))
            {
                response.Code = (int)JoinChatRoomResult.AlreadyInChatRoom;
                return response;
            }

            if (!_dataSource.TryGetValue(request.RoomId, out var room))
            {
                response.Code = (int)JoinChatRoomResult.NotFound;
                return response;
            }

            if (!room.TryAddMember(request.MasterId, out var position))
            {
                response.Code = (int)JoinChatRoomResult.CapacityFull;
                return response;
            }

            _playerMapper[request.MasterId] = room;

            var roomDto = MapDto(room);

            response.Room = roomDto;
            response.NewComerPosition = position;
            response.Code = (int)JoinChatRoomResult.Success;
            // 加入聊天室后，删除其他聊天邀请
            await _server.InvitationManager.RemovePlayerInvitation(request.MasterId, InviteTypes.Messenger);

            // 只推给房间成员（含新加入者），不再广播到所有频道
            var roomMembers = room.Members.Where(x => x > 0).ToArray();
            if (roomMembers.Length > 0)
            {
                await _server.Transport.SendMessageN(ChannelRecvCode.OnJoinChatRoom, response, roomMembers);
            }

            return response;
        }

        /// <summary>
        /// 离开聊天室。返回结果码，同时通知房间剩余成员（他们可能在别的频道）。
        /// </summary>
        public async Task<ProtoService.LeaveChatRoomResponse> LeaveChatRoom(ProtoService.LeaveChatRoomRequest request)
        {
            var response = new ProtoService.LeaveChatRoomResponse { Code = 1 };

            if (_playerMapper.TryRemove(request.MasterId, out var room))
            {
                if (room.TryRemoveMember(request.MasterId, out var position))
                {
                    var roomDto = MapDto(room);
                    response = new ProtoService.LeaveChatRoomResponse
                    {
                        Code = 0,
                        Room = roomDto,
                        LeftPosition = position,
                        LeftPlayerID = request.MasterId
                    };

                    // 通知房间里剩下的人 + 离开者自己（他可能在别的频道）
                    var notify = room.Members.Where(x => x > 0).Append(request.MasterId).Distinct().ToArray();
                    await _server.Transport.SendMessageN(ChannelRecvCode.OnLeaveChatRoom, response, notify);
                }
                if (room.Members.Count(x => x > 0) == 0)
                {
                    _dataSource.TryRemove(room.Id, out _);
                }
            }

            return response;
        }

        public async Task SendMessage(ProtoService.SendChatRoomMessageRequest request)
        {
            if (_playerMapper.TryGetValue(request.MasterId, out var room))
            {
                // /invite name
                var res = new ProtoService.SendChatRoomMessageResponse { Code = 0, Text = request.Text };
                res.Members.AddRange(room.Members.Where(x => x != request.MasterId));
                await _server.Transport.BroadcastMessageN(ChannelRecvCode.OnChatRoomMessageReceived, res);
            }
        }
        public void Dispose()
        {
            _dataSource.Clear();
            _playerMapper.Clear();
        }


    }
}
