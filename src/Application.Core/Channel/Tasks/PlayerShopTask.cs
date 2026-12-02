using Application.Core.Channel.Commands;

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
            _server.Broadcast(async w =>
            {
                var r = await w.PlayerShopManager.CheckExpired();

                // 频道(L1) → 节点(L0) 是向上调用。Broadcast 的委托跑在频道命令循环里，
                // 这里若 await 节点循环会构成「后代等待祖先」的等待边，被 CommandLoop 直接拒绝。
                w.NodeActor.Post(new InvokeSyncPlayerShopCommand(r));
            });
        }
    }
}
