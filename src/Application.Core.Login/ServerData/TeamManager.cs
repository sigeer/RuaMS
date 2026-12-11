using Application.Core.Login.Models;
using Application.Shared.Message;
using Application.Shared.Team;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Application.Core.Login.ServerData
{
    public class TeamManager : IDisposable
    {
        ConcurrentDictionary<int, TeamModel> _dataSource = new();
        private int _currentId = 1000000001;

        readonly MasterServer _server;
        IMapper _mapper;
        ILogger<TeamManager> _logger;

        public TeamManager(MasterServer server, IMapper mapper, ILogger<TeamManager> logger)
        {
            _server = server;
            _mapper = mapper;
            _logger = logger;
        }

        public ProtoModel.TeamProto? GetTeamDto(int teamId)
        {
            var data = GetTeamModel(teamId);
            if (data == null)
                return null;

            return MapTeamDto(data);
        }

        public ProtoModel.TeamProto? MapTeamDto(TeamModel data)
        {
            var response = new ProtoModel.TeamProto();
            response.Id = data.Id;
            response.LeaderId = data.LeaderId;
            response.Members.AddRange(_mapper.Map<ProtoModel.TeamMemberProto[]>(data.GetMembers().Select(_server.CharacterManager.FindPlayerById)));
            return response;
        }
        public TeamModel? GetTeamModel(int teamId) => _dataSource.GetValueOrDefault(teamId);

        public ProtoService.CreateTeamResponse CreateTeam(ProtoService.CreateTeamRequest request)
        {
            var res = new ProtoService.CreateTeamResponse() { Request = request };
            var chrFrom = _server.CharacterManager.FindPlayerById(request.LeaderId)!;
            if (chrFrom.Character.Party > 0)
            {
                res.Code = 1;
                return res;
            }

            var newTeam = new TeamModel(Interlocked.Increment(ref _currentId), chrFrom);
            _dataSource[newTeam.Id] = newTeam;

            chrFrom.Character.Party = newTeam.Id;

            res.TeamDto = MapTeamDto(newTeam);
            return res;
        }
        bool RemoveTeam(int leaderId, int teamId)
        {
            if (_dataSource.TryGetValue(teamId, out var d) && leaderId == d.LeaderId)
                return _dataSource.TryRemove(teamId, out _);
            return false;
        }
        /// <summary>
        /// 队伍变更（加入/离开/踢出/转让/解散等）。
        /// <para>
        /// 结果码回给**发起者**（一元响应）；成功时仍然把最新队伍状态推给**全体成员**，
        /// 因为其他成员可能分布在别的频道，发起者的 RPC 通道发不到他们。
        /// </para>
        /// <para>
        /// 旧实现把成功结果也一并推给 `party.GetMembers() + [fromId, toId]`，
        /// 于是发起者会收到两份（推送一份 + 自己那次调用没有任何返回）；现在发起者直接用返回值。
        /// </para>
        /// </summary>
        public async Task<ProtoService.UpdateTeamResponse> UpdateParty(int partyid, PartyOperation operation, int fromId, int toId, int reason = 0)
        {
            var response = new ProtoService.UpdateTeamResponse()
            {
                Request = new ProtoService.UpdateTeamRequest
                {
                    TeamId = partyid,
                    Operation = (int)operation,
                    FromId = fromId,
                    TargetId = toId,
                    Reason = reason
                }
            };
            UpdateTeamCheckResult errorCode = UpdateTeamCheckResult.Success;

            var party = GetTeamModel(partyid);
            if (party == null)
            {
                response.Code = (int)UpdateTeamCheckResult.TeamNotExsited;
                return response;
            }

            var chrFrom = fromId > 0 ? _server.CharacterManager.FindPlayerById(fromId) : null;
            var chrTo = fromId == toId ? chrFrom : _server.CharacterManager.FindPlayerById(toId)!;
            switch (operation)
            {
                case PartyOperation.JOIN:
                    party.TryAddMember(chrTo!, out errorCode);
                    break;
                case PartyOperation.EXPEL:
                    party.TryExpel(fromId, chrTo!, out errorCode);
                    break;
                case PartyOperation.LEAVE:
                    if (fromId == party.LeaderId)
                    {
                        operation = PartyOperation.DISBAND;
                        response.Request.Operation = (int)operation;
                        goto case PartyOperation.DISBAND;
                    }
                    party.TryRemoveMember(chrFrom!, out errorCode);
                    break;
                case PartyOperation.DISBAND:
                    if (fromId != party.LeaderId)
                        errorCode = UpdateTeamCheckResult.Disband_NotLeader;
                    else if (!RemoveTeam(fromId, partyid))
                        errorCode = UpdateTeamCheckResult.Leave_InnerError;
                    else
                        party.Disband();
                    break;
                case PartyOperation.SILENT_UPDATE:
                case PartyOperation.LOG_ONOFF:
                    break;
                case PartyOperation.CHANGE_LEADER:
                    party.TryChangeLeader(fromId, chrTo!, out errorCode);
                    break;
                default:
                    _logger.LogWarning("Unhandled updateParty operation: {PartyOperation}", operation.ToString());
                    break;
            }


            response.Code = (int)errorCode;

            if (errorCode == UpdateTeamCheckResult.Success)
            {
                response.Team = MapTeamDto(party);
                response.TargetName = chrTo!.Character.Name;

                // 成功才广播给全体成员（他们可能在别的频道，必须走推送）
                await _server.Transport.SendMessageN(ChannelRecvCode.OnTeamUpdate, response, party.GetMembers().Concat([fromId, toId]));
            }

            // 无论成败都返回给发起者；错误分支不再额外推一份（见 SendError 已删除）
            return response;
        }

        public async Task SendTeamChatAsync(string nameFrom, string chatText)
        {
            var sender = _server.CharacterManager.FindPlayerByName(nameFrom);
            if (sender != null)
            {
                if (_dataSource.TryGetValue(sender.Character.Party, out var team))
                {
                    await _server.Transport.SendMultiChatAsync(1, nameFrom, team.GetMemberObjectss(), chatText);
                }
            }
        }

        public void Dispose()
        {
            _dataSource.Clear();
        }
    }
}
