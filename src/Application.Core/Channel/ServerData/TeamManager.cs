using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Relation;
using Application.Core.scripting.Events.Instances;
using Application.Core.ServerTransports;
using Application.Resources.Messages;
using Application.Shared.Invitations;
using Application.Shared.Team;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Application.Core.Channel.ServerData
{
    public class TeamManager
    {
        readonly IMapper _mapper;
        readonly ILogger<TeamManager> _logger;
        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;
        readonly IMemoryCache _cache;

        public TeamManager(IMapper mapper, ILogger<TeamManager> logger, IChannelServerTransport transport, WorldChannelServer server, IMemoryCache cache)
        {
            _mapper = mapper;
            _logger = logger;
            _transport = transport;
            _server = server;
            _cache = cache;
        }

        public async Task CreateTeam(Player leader, bool silentCheck = false)
        {
            if (leader.Level < 10 && !YamlConfig.config.server.USE_PARTY_FOR_STARTERS)
            {
                await leader.SendPacket(TeamPacketCreator.BeginnerCannotCreateTeam());
                return;
            }

            if (leader.getEventInstance() is AriantEventInstanceManager)
            {
                await leader.dropMessage(5, "You cannot request a party creation while participating the Ariant Battle Arena.");
                return;
            }

            if (leader.Party > 0)
            {
                if (!silentCheck)
                {
                    await leader.SendPacket(TeamPacketCreator.AlreadInTeam());
                }
                return;
            }

            var res = await _transport.CreateTeam(new ProtoService.CreateTeamRequest { LeaderId = leader.Id, Method = 0 });

            if (res.Code != 0)
            {
                return;
            }

            await ApplyTeamCreated(res.TeamDto);
        }

        /// <summary>
        /// 建队成功后的落地处理：写入缓存、更新队长状态并回包。
        /// <para>
        /// 两条路径都会走到这里：
        /// ① 玩家主动建队 → <see cref="CreateTeam(Player, bool)"/> 用一元返回值；
        /// ② 队伍邀请被接受时由 master 侧自动补建 → 走 <c>OnTeamCreated</c> 推送
        ///    （队长可能在别的频道，发起者的 RPC 通道发不到他）。
        /// </para>
        /// </summary>
        internal async Task ApplyTeamCreated(ProtoModel.TeamProto teamDto)
        {
            SetTeam(teamDto);

            await _server.SendToPlayerAsync(teamDto.LeaderId, async leader =>
            {
                leader.Party = teamDto.Id;

                await leader.SendPacket(TeamPacketCreator.UpdateParty(leader.getChannelServer(), teamDto, PartyOperation.SILENT_UPDATE, leader.Id, leader.Name));
                await leader.HandleTeamMemberCountChanged(null);
                await leader.SendPacket(TeamPacketCreator.PartyCreated(teamDto.Id, leader));
            });
        }



        public async Task LeaveParty(Player player)
        {
            await UpdateTeam(player.Party, PartyOperation.LEAVE, player, player.Id);
            //MatchCheckerCoordinator mmce = world.getMatchCheckerCoordinator();
            //if (mmce.getMatchConfirmationLeaderid(player.getId()) == player.getId() && mmce.getMatchConfirmationType(player.getId()) == MatchCheckerType.GUILD_CREATION)
            //{
            //    mmce.dismissMatchConfirmation(player.getId());
            //}
        }

        public async Task LeaveStarterParty(Player player)
        {
            await UpdateTeam(player.Party, PartyOperation.LEAVE, player, player.Id, 1);
        }

        public void JoinParty(Player player, int partyid, bool silentCheck)
        {
            _ = UpdateTeam(partyid, PartyOperation.JOIN, player, player.Id);
        }

        public Task ExpelFromParty(Player player, int expelCid)
        {
            return UpdateTeam(player.getPartyId(), PartyOperation.EXPEL, player, expelCid);
        }

        internal Task ChangeLeader(Player player, int newLeader)
        {
            return UpdateTeam(player.getPartyId(), PartyOperation.CHANGE_LEADER, player, newLeader);
        }

        /// <summary>
        /// 同频道内更新队员
        /// </summary>
        /// <param name="updatePlayer"></param>
        public void ChannelNotify(Player updatePlayer)
        {
            if (updatePlayer.Party <= 0)
            {
                return;
            }
            var team = GetTeamDto(updatePlayer.Party, false);
            if (team != null)
            {
                var csrv = updatePlayer.getChannelServer();

                var partyMembers = GetChannelMembers(updatePlayer.getChannelServer(), team);
                foreach (var item in team.Members)
                {
                    var chrActor = csrv.getPlayerStorage().GetCharacterActor(item.Id);
                    chrActor?.Send(async m =>
                    {
                        var chr = m.getCharacterById(item.Id);
                        if (chr != null)
                        {
                            await chr.SendPacket(TeamPacketCreator.UpdateParty(updatePlayer.getChannelServer(), team, PartyOperation.SILENT_UPDATE, updatePlayer.Id, updatePlayer.Name));

                            if (chr.MapModel == updatePlayer.MapModel)
                            {
                                await chr.SendPacket(TeamPacketCreator.updatePartyMemberHP(updatePlayer.Id, updatePlayer.HP, updatePlayer.ActualMaxHP));
                                await updatePlayer.SendPacket(TeamPacketCreator.updatePartyMemberHP(chr.Id, chr.HP, chr.ActualMaxHP));
                            }
                        }
                    });
                }

            }
        }

        /// <summary>
        /// 提交队伍变更。
        /// <para>
        /// 一元拿回结果码：失败时**就地**提示发起者（旧逻辑靠推送 handler 回推）；
        /// 成功时成员广播由 master 另行推送，这里不重复发包。
        /// </para>
        /// </summary>
        async Task UpdateTeam(int teamId, PartyOperation operation, Player? player, int target, int reason = 0)
        {
            var res = await _transport.SendUpdateTeam(teamId, operation, player?.Id ?? -1, target, reason);

            var errorCode = (UpdateTeamCheckResult)res.Code;
            if (errorCode == UpdateTeamCheckResult.Success)
            {
                return;
            }

            if (player == null || operation == PartyOperation.SILENT_UPDATE || operation == PartyOperation.LOG_ONOFF)
            {
                return;
            }

            if (errorCode == UpdateTeamCheckResult.Join_TeamMemberFull)
                await player.SendPacket(TeamPacketCreator.TeamFullCapacity());
            if (errorCode == UpdateTeamCheckResult.TeamNotExsited)
                await player.Pink(ClientMessage.Team_TeamNotFound);
            if (errorCode == UpdateTeamCheckResult.Join_HasTeam)
                await player.SendPacket(TeamPacketCreator.AlreadInTeam());
        }

        static string GetTeamCacheKey(int teamId) => $"Team_{teamId}";
        public void SetTeam(ProtoModel.TeamProto dto)
        {
            if (dto != null)
            {
                _cache.Set(GetTeamCacheKey(dto.Id), dto);
            }
        }

        public void ClearTeamCache(int teamId)
        {
            _cache.Remove(GetTeamCacheKey(teamId));
        }

        internal ProtoModel.TeamProto? GetTeamDto(int party, bool useCache = true)
        {
            var cacheKey = GetTeamCacheKey(party);
            return _cache.GetOrCreate(cacheKey, e =>
            {
                return _transport.GetTeam(party).Model;
            });
        }

        internal Team? ForcedGetTeam(int party, bool useCache = true)
        {
            var res = GetTeamDto(party, useCache);
            if (res == null)
                return null;

            return MapTeam(res);
        }

        Team MapTeam(ProtoModel.TeamProto dto)
        {
            var d = new Team(dto.Id, dto.LeaderId);
            foreach (var member in dto.Members)
            {
                d.addMember(_mapper.Map<TeamMember>(member));
            }
            return d;
        }

        List<Player> GetChannelMembers(WorldChannel channel, ProtoModel.TeamProto team)
        {
            return team.Members.Select(x => channel.getPlayerStorage().getCharacterById(x.Id)).Where(x => x != null && x.isLoggedinWorld()).ToList();
        }

        public Task CreateInvite(Player fromChr, string toName)
        {
            return _transport.SendInvitation(new ProtoService.CreateInviteRequest { FromId = fromChr.Id, ToName = toName, Type = InviteTypes.Party });

        }
        public Task AnswerInvite(Player chr, int partyId, bool answer)
        {
            return _transport.AnswerInvitation(new ProtoService.AnswerInviteRequest { MasterId = chr.Id, Ok = answer, CheckKey = partyId, Type = InviteTypes.Party });
        }
    }
}
