using Grpc.Core;

namespace Application.Core.Login.Servers
{
    /// <summary>
    /// GM 管理操作的一元调用。
    /// <para>
    /// 原本 Ban / Unban / SetGmLevel 都是「频道发消息 → master 执行 → 双向流把结果推回频道」。
    /// 而且 Ban 与 SetGmLevel 的推送目标里还包含操作者自己，结果就直接从返回值拿，
    /// 只有「被处理的目标玩家」需要额外推送（断线提示 / 权限变更）。
    /// </para>
    /// </summary>
    internal class AdminGrpcService : ProtoService.AdminService.AdminServiceBase
    {
        readonly MasterServer _server;

        public AdminGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override async Task<ProtoService.BanResponse> Ban(
            ProtoService.BanRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.AccountBanManager.Ban(request),
                nameof(Ban));
        }

        public override async Task<ProtoService.UnbanResponse> Unban(
            ProtoService.UnbanRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.AccountBanManager.Unban(request),
                nameof(Unban));
        }

        public override async Task<ProtoService.SetGmLevelResponse> SetGmLevel(
            ProtoService.SetGmLevelRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.AccountManager.SetGmLevel(request),
                nameof(SetGmLevel));
        }

        public override async Task<ProtoService.WrapPlayerByNameResponse> WarpPlayer(
            ProtoService.WrapPlayerByNameRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.CrossServerService.WarpPlayerByName(request),
                nameof(WarpPlayer));
        }

        public override async Task<ProtoService.SummonPlayerByNameResponse> SummonPlayer(
            ProtoService.SummonPlayerByNameRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.CrossServerService.SummonPlayerByName(request),
                nameof(SummonPlayer));
        }

        public override async Task<ProtoService.DisconnectPlayerByNameResponse> DisconnectPlayer(
            ProtoService.DisconnectPlayerByNameRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.CrossServerService.DisconnectPlayerByName(request),
                nameof(DisconnectPlayer));
        }

        public override async Task<ProtoService.ToggleMonitorPlayerResponse> ToggleMonitor(
            ProtoService.ToggleMonitorPlayerRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.SystemManager.ToggleMonitor(request),
                nameof(ToggleMonitor));
        }

        public override async Task<ProtoService.ToggleAutoBanIgnoreResponse> ToggleAutoBanIgnore(
            ProtoService.ToggleAutoBanIgnoreRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.SystemManager.ToggleAutoBanIgnored(request),
                nameof(ToggleAutoBanIgnore));
        }
    }
}
