using Application.Core.Login.Servers;
using Application.Shared.Servers;
using Google.Protobuf;

namespace Application.Core.Channel.InProgress
{
    public sealed class InProgressNodeServer : AbstractChannelNodeServer
    {
        public InProgressNodeServer(WorldChannelServer worldChannel, List<ChannelConfig> channels)
        {
            ServerName = worldChannel.NodeConfig.ServerName;
            ServerHost = worldChannel.NodeConfig.ServerHost;
            ChannelConfigs = channels;
            ChannelServer = worldChannel;
        }

        public WorldChannelServer ChannelServer { get; }

        public override Task SendMessage<TMessage>(int type, TMessage message)
        {
            return SendMessage(type, message.ToByteString());
        }

        public override Task SendMessage(int type, ByteString data)
        {
            // 与多进程模式的 RemoteChannelNodeServer 一致：只入队，不等待频道命令循环执行完。
            // 否则「频道命令 → 中心服命令 → 广播回频道命令」会互相等待。
            _ = DispatchSafeAsync(type, data);
            return Task.CompletedTask;
        }

        public override Task SendMessage(int type)
        {
            _ = DispatchSafeAsync(type, ByteString.Empty);
            return Task.CompletedTask;
        }

        private async Task DispatchSafeAsync(int type, ByteString data)
        {
            try
            {
                await ChannelServer.MessageDispatcherV.DispatchAsync(type, data);
            }
            catch (Exception ex)
            {
                Serilog.Log.Logger.Error(ex, "处理中心服消息失败 EventId={EventId}", type);
            }
        }
    }
}
