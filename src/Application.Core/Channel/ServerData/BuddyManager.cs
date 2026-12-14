using Application.Core.Game.Relation;
using Application.Core.ServerTransports;
using Application.Resources.Messages;
using Application.Shared.Constants.Buddy;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.ServerData
{
    public class BuddyManager
    {
        readonly ILogger<BuddyManager> _logger;
        readonly IMapper _mapper;
        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;

        public BuddyManager(ILogger<BuddyManager> logger, IMapper mapper, IChannelServerTransport transport, WorldChannelServer server)
        {
            _logger = logger;
            _mapper = mapper;
            _transport = transport;
            _server = server;
        }


        /// <summary>
        /// 加好友。一元拿到结果后，就地更新发起者和目标玩家。
        /// <para>
        /// 旧实现是 master 用 <c>BroadcastMessageN</c> 把响应广播到所有频道，
        /// 再由 <c>InvokeBuddyAddHandler</c> 推送 handler 处理，逻辑散落在推送端。
        /// </para>
        /// </summary>
        public async Task AddBuddy(Player player, string addName, string addGroup)
        {
            if (player.BuddyList.isFull())
            {
                await player.Popup(ClientMessage.Buddy_Full);
                return;
            }

            var ble = player.BuddyList.GetByName(addName);
            if (ble != null && addGroup == ble.Group)
            {
                await player.Popup(ClientMessage.Buddy_Exsited, ble.Name);
                return;
            }

            var res = await _transport.SendAddBuddyRequest(new ProtoService.AddBuddyRequest
            {
                MasterId = player.Id,
                TargetName = addName,
                GroupName = addGroup,
            });

            await ApplyBuddyAddResult(res);
        }

        /// <summary>
        /// 把加好友的结果应用到双方玩家身上（发起者更新列表，目标收到请求或更新列表）。
        /// </summary>
        async Task ApplyBuddyAddResult(ProtoService.AddBuddyResponse res)
        {
            if (res.Code != 0)
            {
                await _server.SendToPlayerAsync(res.MasterId, chr => chr.Popup(ClientMessage.PlayerNotFound, res.TargetName));
                return;
            }

            await _server.SendToPlayersAsync([res.MasterId, res.TargetId], async chr =>
            {
                if (chr.Id == res.MasterId)
                {
                    chr.BuddyList.Set(_mapper.Map<BuddyCharacter>(res.Buddy));
                    await chr.SendPacket(PacketCreator.updateBuddylist(chr.BuddyList.getBuddies()));
                }
                else if (chr.Id == res.TargetId)
                {
                    if (chr.BuddyList.Contains(res.Buddy.Id))
                    {
                        chr.BuddyList.Set(_mapper.Map<BuddyCharacter>(res.Buddy));
                        await chr.SendPacket(PacketCreator.updateBuddylist(chr.BuddyList.getBuddies()));
                    }
                    else
                    {
                        await chr.SendPacket(PacketCreator.requestBuddylistAdd(res.Buddy.Id, res.MasterId, res.Buddy.Name, res.Buddy.ActualChannel));
                    }
                }
            });
        }

        internal async Task AnswerInvite(Player chr, int fromId)
        {
            if (chr.BuddyList.isFull())
            {
                await chr.dropMessage(1, "好友位已满");
                return;
            }

            if (chr.BuddyList.Contains(fromId))
            {
                await chr.dropMessage(1, "已经是你的好友了");
                return;
            }

            var res = await _transport.SendAddBuddyRequest(new ProtoService.AddBuddyByIdRequest { MasterId = chr.Id, TargetId = fromId });
            await ApplyBuddyAddResult(res);
        }

        /// <summary>
        /// 删除好友。一元拿到结果后就地更新双方界面。
        /// </summary>
        public async Task DeleteBuddy(Player chr, int targetId)
        {
            var res = await _transport.SendDeleteBuddy(new ProtoService.DeleteBuddyRequest { MasterId = chr.Id, Buddyid = targetId });

            await _server.SendToPlayersAsync([res.MasterId, res.Buddyid], async target =>
            {
                if (res.MasterId == target.Id)
                {
                    target.BuddyList.Remove(res.Buddyid);
                    await target.SendPacket(PacketCreator.updateBuddylist(target.BuddyList.getBuddies()));
                }
                else if (res.Buddyid == target.Id)
                {
                    if (target.BuddyList.Contains(res.MasterId))
                    {
                        await target.SendPacket(PacketCreator.updateBuddyChannel(res.Buddyid, -1));
                    }
                }
            });
        }

        internal Task SendWhisper(Player chr, string targetName, string message)
        {
            return _transport.SendWhisper(new ProtoService.SendWhisperMessageRequest { FromId = chr.Id, TargetName = targetName, Text = message });
        }

        /// <summary>
        /// 查询玩家位置。同频道直接本地查，跨频道走一元 gRPC 拿结果后就地回包。
        /// </summary>
        internal async Task GetLocation(Player chr, string name)
        {
            var sameChannelSearch = chr.Client.CurrentServer.Players.getCharacterByName(name);
            if (sameChannelSearch != null)
            {
                await chr.SendPacket(PacketCreator.GetSameChannelFindResult(sameChannelSearch, WhisperFlag.LOCATION));
                return;
            }

            var res = await _transport.GetLocation(new ProtoService.GetLocationRequest { MasterId = chr.Id, TargetName = name });

            switch ((WhisperLocationResponseCode)res.Code)
            {
                case WhisperLocationResponseCode.NotFound:
                case WhisperLocationResponseCode.NotOnlined:
                case WhisperLocationResponseCode.NoAccess:
                    await chr.SendPacket(PacketCreator.getWhisperResult(res.TargetName, false));
                    break;
                case WhisperLocationResponseCode.AwayWorld:
                    await chr.SendPacket(PacketCreator.GetFindResult(res.TargetName, WhisperType.RT_CASH_SHOP, -1, WhisperFlag.LOCATION));
                    break;
                case WhisperLocationResponseCode.DiffChannel:
                    await chr.SendPacket(PacketCreator.GetFindResult(res.TargetName, WhisperType.RT_DIFFERENT_CHANNEL, res.Field, WhisperFlag.LOCATION));
                    break;
                default:
                    break;
            }
        }
    }
}
