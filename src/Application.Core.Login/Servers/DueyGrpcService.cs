using Grpc.Core;

namespace Application.Core.Login.Servers
{
    internal class DueyGrpcService : ProtoService.DueyService.DueyServiceBase
    {
        readonly MasterServer _server;

        public DueyGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override Task<ProtoService.CreatePackageResponse> CreateDueyPackage(ProtoService.CreatePackageRequest request, ServerCallContext context)
        {
            return _server.DueyManager.CreateDueyPackage(request);
        }

        /// <summary>
        /// 拉取玩家包裹列表。
        /// <para>
        /// 原来的路径是：频道发 <c>ChannelSendCode.LoadDueyPackage</c> 消息过来，master 查完再用
        /// <c>SendMessageN(ChannelRecvCode.LoadDueyPackage)</c> 通过双向流推回频道。
        /// 一来一回要占用两条链路，调用方还拿不到结果（只能等推送）。
        /// </para>
        /// <para>
        /// 改成一元调用后：请求和响应在同一次往返里完成，频道侧可以直接 await 到列表，
        /// 既少一次网络跳转，也天然保证了「查询请求 → 查询结果」的顺序。
        /// </para>
        /// </summary>
        public override async Task<ProtoService.GetPlayerDueyPackageResponse> GetPlayerDueyPackage(
            ProtoService.GetPlayerDueyPackageRequest request, ServerCallContext context)
        {
            // 走命令循环：和其它写路径一样串行化在 master actor 上
            return await _server.Send(
                ctx => ctx.DueyManager.GetPlayerDueyPackages(request),
                nameof(GetPlayerDueyPackage));
        }

        /// <summary>
        /// 领取包裹。master 只做校验与加锁，结果随响应返回，发货由频道侧完成。
        /// <para>
        /// 旧路径：频道发消息 → master 校验 → 流推 <c>TakeDueyPackage</c> → 频道推送 handler 发货
        /// → 再发 <c>TakeDueyPackageCommit</c> 汇报结果。一次领取跨越三次跨进程交互。
        /// 现在：一元拿到校验结果 → 频道发货 → <c>TakeDueyPackageCommit</c> 汇报，少一跳且顺序确定。
        /// </para>
        /// </summary>
        public override async Task<ProtoService.TakeDueyPackageResponse> TakeDueyPackage(
            ProtoService.TakeDueyPackageRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.DueyManager.TakeDueyPackage(request),
                nameof(TakeDueyPackage));
        }

        /// <summary>
        /// 移除包裹。结果码直接返回，频道据此决定是否刷新界面。
        /// </summary>
        public override async Task<ProtoService.RemovePackageResponse> RemovePackage(
            ProtoService.RemovePackageRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.DueyManager.RemovePackage(request),
                nameof(RemovePackage));
        }

        /// <summary>
        /// 汇报发货结果。必为一元 + await：频道发完货后要确保 master 真正删掉包裹，
        /// 否则玩家重登会看到已领取的包裹仍在列表里。
        /// </summary>
        public override async Task<ProtoService.TakeDueyPackageCommitResponse> TakeDueyPackageCommit(
            ProtoService.TakeDueyPackageCommitRequest request, ServerCallContext context)
        {
            await _server.Send(
                ctx => ctx.DueyManager.TakeDueyPackageCommit(request),
                nameof(TakeDueyPackageCommit));

            return new ProtoService.TakeDueyPackageCommitResponse();
        }
    }
}
