using Grpc.Core;

namespace Application.Core.Login.Servers
{
    /// <summary>
    /// 监狱管理的一元调用。
    /// <para>
    /// 原本是「频道发消息 → master 执行 → 双向流把结果推回频道」，
    /// 且推送目标里同时包含操作者和目标玩家。改成一元后：
    /// 操作者从返回值拿结果，只有被关押/释放的目标玩家需要额外推送。
    /// </para>
    /// </summary>
    internal class JailGrpcService : ProtoService.JailService.JailServiceBase
    {
        readonly MasterServer _server;

        public JailGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override async Task<ProtoService.CreateJailResponse> Jail(
            ProtoService.CreateJailRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.CharacterManager.JailPlayer(request),
                nameof(Jail));
        }

        public override async Task<ProtoService.CreateUnjailResponse> Unjail(
            ProtoService.CreateUnjailRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.CharacterManager.UnjailPlayer(request),
                nameof(Unjail));
        }
    }
}
