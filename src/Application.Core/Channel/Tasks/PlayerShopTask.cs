namespace Application.Core.Channel.Tasks
{
    public class PlayerShopTask : AbstractRunnable
    {
        readonly WorldChannelServer _server;

        public PlayerShopTask(WorldChannelServer server) : base(nameof(PlayerShopTask))
        {
            _server = server;
        }

        public override void HandleRun()
        {
            // 定时器线程没有 ActorContext，无法同步等待节点循环，这里只做「投递」。
            // 但整件事（遍历频道 → 关闭过期商店 → 上报中心）全部在节点循环(L0)内完成：
            // 频道侧只被询问，不产生「频道(L1) → 节点(L0)」的向上等待或回传。
            _server.Post(async node =>
            {
                var request = new ProtoService.BatchSyncPlayerShopRequest();

                foreach (var ch in node.Servers.Values)
                {
                    try
                    {
                        // 祖先 → 后代，await 方向合法。
                        // Send 没有「带返回值」的重载（Func<T,Task<T>>），结果通过闭包带出；
                        // 每个频道串行等待，故无需加锁。
                        await ch.Send(async c =>
                        {
                            var expired = await c.PlayerShopManager.CollectExpired();
                            request.List.AddRange(expired);
                        });
                    }
                    catch (Exception ex)
                    {
                        // 单个频道失败不能连累其它频道。已关闭的商店必须仍被上报：
                        // 它们已从该频道的注册表移除，下一轮 CollectExpired 不会再收集，
                        // 丢了上报就会在 master/Fredrick 侧留下永久僵尸数据。
                        log.Error(ex, "收集过期商店失败：Channel={Channel}", ch.Id);
                    }
                }

                if (request.List.Count > 0)
                {
                    await node.Transport.BatchSyncPlayerShop(request);
                }
            });
        }
    }
}
