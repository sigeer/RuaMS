namespace Application.Core.Login.Internal.Handlers
{
    /// <summary>
    /// Duey 相关的跨进程调用都已迁移到 <c>DueyService</c> 的一元 gRPC：
    /// LoadDueyPackage / TakeDueyPackage / RemoveDueyPackage / TakeDueyPackageCallback
    /// 都不再走「消息 + 双向流推送」，因此这里没有需要注册的 handler。
    /// </summary>
    internal class DueyHandlers
    {
    }
}
