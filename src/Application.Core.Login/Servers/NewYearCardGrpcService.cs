using Grpc.Core;

namespace Application.Core.Login.Servers
{
    /// <summary>
    /// 新年卡的 channel → master 一元调用。
    /// <para>
    /// 三个方法原本都是「频道发消息 → master 处理 → 双向流把 Response 推回频道」。
    /// 其中「操作是否成功」只对发起者有意义，改成一元直接返回；
    /// 需要通知对方（收件人 / 寄件人 / 跨频道玩家）的部分仍由 master 主动推送。
    /// </para>
    /// </summary>
    internal class NewYearCardGrpcService : ProtoService.NewYearCardService.NewYearCardServiceBase
    {
        readonly MasterServer _server;

        public NewYearCardGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override async Task<ProtoService.SendNewYearCardResponse> SendNewYearCard(
            ProtoService.SendNewYearCardRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.NewYearCardManager.SendNewYearCard(request),
                nameof(SendNewYearCard));
        }

        public override async Task<ProtoService.ReceiveNewYearCardResponse> ReceiveNewYearCard(
            ProtoService.ReceiveNewYearCardRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.NewYearCardManager.ReceiveNewYearCard(request),
                nameof(ReceiveNewYearCard));
        }

        public override async Task<ProtoService.DiscardNewYearCardResponse> DiscardNewYearCard(
            ProtoService.DiscardNewYearCardRequest request, ServerCallContext context)
        {
            return await _server.Send(
                ctx => ctx.NewYearCardManager.DiscardNewYearCard(request),
                nameof(DiscardNewYearCard));
        }
    }
}
