namespace Application.Core.Login.Internal.Handlers
{
    /// <summary>
    /// 注意：SendNewYearCard / ReceiveNewYearCard / DiscardNewYearCard 已迁移到
    /// <c>NewYearCardService</c> 的一元 gRPC（见 NewYearCardGrpcService），不再走「消息 + 双向流」。
    /// 需要通知对方玩家（收件人 / 寄件人）的部分仍由 master 主动推送。
    /// </summary>
    internal class NewYearCardHandlers
    {
    }
}
