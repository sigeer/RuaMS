using Application.Shared.Message;
using Google.Protobuf;

namespace Application.Core.Login.ServerTransports
{
    public abstract class MasterServerTransportBase
    {
        protected readonly MasterServer _server;
        public MasterServerTransportBase(MasterServer masterServer)
        {
            this._server = masterServer;
        }

        public async Task SendMessageN<TMessage>(int messageType, TMessage message, IEnumerable<int> playerIdArray) where TMessage : IMessage
        {
            var serverGroups = _server.GroupPlayer(playerIdArray);
            if (serverGroups.Count == 0)
                return;

            // 序列化一次，所有节点复用：广播发生在命令循环里，重复序列化是串行成本
            var data = message.ToByteString();
            await Task.WhenAll(serverGroups.Select(group => group.SendMessage(messageType, data)));
        }

        public Task SendMessageN<TMessage>(ChannelRecvCode messageType, TMessage message, IEnumerable<int> playerIdArray) where TMessage : IMessage
                => SendMessageN<TMessage>((int)messageType, message, playerIdArray);

        public async Task BroadcastMessageN<TMessage>(int messageType, TMessage message) where TMessage : IMessage
        {
            var data = message.ToByteString();
            await Task.WhenAll(_server.ChannelNodeList.Values.Select(server => server.SendMessage(messageType, data)));
        }

        public Task BroadcastMessageN<TMessage>(ChannelRecvCode messageType, TMessage message) where TMessage : IMessage
            => BroadcastMessageN((int)messageType, message);
        public async Task BroadcastMessageN(int messageType)
        {
            await Task.WhenAll(_server.ChannelNodeList.Values.Select(server => server.SendMessage(messageType)));
        }

        public Task BroadcastMessageN(ChannelRecvCode messageType)
            => BroadcastMessageN((int)messageType);
    }
}
