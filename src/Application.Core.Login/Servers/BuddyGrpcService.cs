using Grpc.Core;

namespace Application.Core.Login.Servers
{
    /// <summary>
    /// 好友相关的 channel → master 一元调用。
    /// <para>
    /// 原本这四个方法都是「频道发消息 → master 处理 → 双向流把结果推回频道」：
    /// 响应里明明带着 <c>MasterId</c>（只有发起者会用），却要走 <c>BroadcastMessageN</c>
    /// 或 <c>SendMessageN</c> 再推一遍。改成一元后调用方直接拿到结果，也少一次跨进程跳转。
    /// </para>
    /// </summary>
    internal class BuddyGrpcService : ProtoService.BuddyService.BuddyServiceBase
    {
        readonly MasterServer _server;

        public BuddyGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override async Task<ProtoService.AddBuddyResponse> AddBuddy(
            ProtoService.AddBuddyRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.BuddyManager.AddBuddyByName(request),
                nameof(AddBuddy));
        }

        public override async Task<ProtoService.AddBuddyResponse> AddBuddyById(
            ProtoService.AddBuddyByIdRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.BuddyManager.AddBuddyById(request),
                nameof(AddBuddyById));
        }

        public override async Task<ProtoService.DeleteBuddyResponse> DeleteBuddy(
            ProtoService.DeleteBuddyRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.BuddyManager.DeleteBuddy(request),
                nameof(DeleteBuddy));
        }

        public override async Task<ProtoService.GetLocationResponse> GetLocation(
            ProtoService.GetLocationRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.BuddyManager.GetLocation(request),
                nameof(GetLocation));
        }
    }
}
