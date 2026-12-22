using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Relation;
using Application.Core.scripting.Events.Instances;
using Application.Core.ServerTransports;
using Application.Resources.Messages;
using Application.Shared.Invitations;
using Application.Shared.Team;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Application.Core.Channel.ServerData
{
    public class TeamManager
    {
        static readonly MemoryCacheEntryOptions TeamCacheOptions = new()
        {
            SlidingExpiration = TimeSpan.FromMinutes(30)
        };
        static readonly MemoryCacheEntryOptions MissingTeamCacheOptions = new()
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(15)
        };

        /// <summary>
        /// 缓存条目：同时保存 proto 与映射后的 <see cref="Team"/>，避免每次 getParty() 都重新映射。
        /// <see cref="Timestamp"/> 用于判断拉取期间是否已有更新的推送写入。
        /// </summary>
        sealed class TeamCacheEntry
        {
            public ProtoModel.TeamProto? Dto { get; }
            public Team? Team { get; }
            public long Timestamp { get; }

            public TeamCacheEntry(ProtoModel.TeamProto? dto, Team? team, long timestamp)
            {
                Dto = dto;
                Team = team;
                Timestamp = timestamp;
            }
        }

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
                await leader.HandleTeamMemberCountChanged([leader], true);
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
            var team = GetTeamDto(updatePlayer.Party);
            if (team != null)
            {
                var csrv = updatePlayer.getChannelServer();

                foreach (var item in team.Members)
                {
                    var chrActor = csrv.getPlayerStorage().GetCharacterActor(item.Id);
                    // 该方法可能从地图 loop（如门销毁、进图）调用，目标可能是同层其他地图；
                    // 只投递，不等待，避免跨所有者 await Send 被拒绝
                    chrActor?.Post(async m =>
                    {
                        var chr = m.getCharacterById(item.Id);
                        if (chr != null)
                        {
                            await chr.SendPacket(TeamPacketCreator.UpdateParty(csrv, team, PartyOperation.SILENT_UPDATE, updatePlayer.Id, updatePlayer.Name));

                            if (chr.Id != updatePlayer.Id && chr.MapModel == updatePlayer.MapModel)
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
                // 发起变更的频道直接用一元响应刷新缓存，不必等 master 推送回来
                var operationDone = res.Request != null ? (PartyOperation)res.Request.Operation : operation;
                if (operationDone == PartyOperation.DISBAND)
                {
                    ClearTeamCache(teamId);
                }
                else if (res.Team != null)
                {
                    SetTeam(res.Team);
                }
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

        public void SetTeam(ProtoModel.TeamProto? dto)
        {
            if (dto == null)
                return;

            var entry = new TeamCacheEntry(dto, MapTeam(dto), Stopwatch.GetTimestamp());
            _cache.Set(GetTeamCacheKey(dto.Id), entry, TeamCacheOptions);
        }

        public void ClearTeamCache(int teamId)
        {
            // 用短期空条目覆盖而不是直接 Remove：正在进行的 GetTeam 拉取回来后不会把旧队伍写回缓存
            _cache.Set(GetTeamCacheKey(teamId), new TeamCacheEntry(null, null, Stopwatch.GetTimestamp()), MissingTeamCacheOptions);
        }

        internal ProtoModel.TeamProto? GetTeamDto(int party) => GetTeamEntry(party)?.Dto;

        internal Team? ForcedGetTeam(int party) => GetTeamEntry(party)?.Team;

        TeamCacheEntry? GetTeamEntry(int party)
        {
            if (party <= 0)
                return null;

            var cacheKey = GetTeamCacheKey(party);
            if (_cache.TryGetValue(cacheKey, out TeamCacheEntry? entry))
                return entry;

            var fetchStart = Stopwatch.GetTimestamp();
            _logger.LogDebug("队伍 {TeamId} 缓存未命中，从中心服加载", party);

            var dto = _transport.GetTeam(party).Model;

            // 拉取期间如果已经收到推送/清理，以较新的缓存条目为准，避免旧响应覆盖新状态
            if (_cache.TryGetValue(cacheKey, out entry) && entry != null && entry.Timestamp >= fetchStart)
                return entry;

            entry = new TeamCacheEntry(dto, dto == null ? null : MapTeam(dto), Stopwatch.GetTimestamp());
            _cache.Set(cacheKey, entry, dto == null ? MissingTeamCacheOptions : TeamCacheOptions);
            return entry;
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
