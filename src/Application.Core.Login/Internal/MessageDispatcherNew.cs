using Application.Core.Login.Commands;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;

namespace Application.Core.Login.Internal
{
    public class MessageDispatcherNew
    {
        MasterServer _server;
        Dictionary<int, IInternalSessionMasterHandler> _handlers = new();
        public MessageDispatcherNew(MasterServer server)
        {
            _server = server;

            _handlers = _server.ServiceProvider.GetServices<IInternalSessionMasterHandler>().ToDictionary(x => x.MessageId);
        }


        public void DispatchAsync(int msgId, ByteString content)
        {
            if (_handlers.TryGetValue(msgId, out var handler))
            {
                // Post 而不是 Send：这条路径从不等待结果（InterServerTransport §3 规则 1）。
                // 用 Send 会为每条上行消息分配一个没人 await 的 TaskCompletionSource + 闭包。
                _server.Post(new HandleChannelPacketCommand(handler, content));
            }
            else
            {
                throw new InvalidOperationException($"未注册的消息: {msgId}");
            }
        }
    }
}
