using Application.Shared.Team;
using Grpc.Core;

namespace Application.Core.Login.Servers
{
    internal class TeamGrpcService : ProtoService.TeamService.TeamServiceBase
    {
        readonly MasterServer _server;

        public TeamGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override Task<ProtoService.GetTeamResponse> GetTeamModel(ProtoService.GetTeamRequest request, ServerCallContext context)
        {
            return Task.FromResult(new ProtoService.GetTeamResponse { Model = _server.TeamManager.GetTeamDto(request.Id) });
        }

        /// <summary>
        /// 建队。结果（含队伍 DTO）直接返回给发起者。
        /// <para>
        /// 旧实现是频道发 <c>CreateTeam</c> 消息 → master 建队 → 流推 <c>OnTeamCreated</c> 回频道，
        /// 而响应里只有 <c>Request.LeaderId</c> 一个接收者。改成一元后一次往返完成。
        /// </para>
        /// </summary>
        public override async Task<ProtoService.CreateTeamResponse> CreateTeam(
            ProtoService.CreateTeamRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => Task.FromResult(ctx.TeamManager.CreateTeam(request)),
                nameof(CreateTeam));
        }

        /// <summary>
        /// 队伍变更。结果码回给发起者；成功时成员广播仍由 <c>UpdateParty</c> 内部推送。
        /// </summary>
        public override async Task<ProtoService.UpdateTeamResponse> UpdateTeam(
            ProtoService.UpdateTeamRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.TeamManager.UpdateParty(request.TeamId, (PartyOperation)request.Operation, request.FromId, request.TargetId, request.Reason),
                nameof(UpdateTeam));
        }
    }
}
