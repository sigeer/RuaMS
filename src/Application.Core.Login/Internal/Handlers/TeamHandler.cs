namespace Application.Core.Login.Internal.Handlers
{
    /// <summary>
    /// 注意：CreateTeam / UpdateTeam 已迁移到 <c>TeamService</c> 的一元 gRPC（见 TeamGrpcService），
    /// 不再走「消息 + 双向流」。队伍成员的广播仍由 master 主动推送，但那是通知他人，不是本次请求的响应。
    /// </summary>
    internal class TeamHandler
    {
    }
}
