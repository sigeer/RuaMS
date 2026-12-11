using Application.Core.Channel.Internal;
using Application.Utility.Performance;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;

namespace Application.Core.Channel.Message
{
    public class MessageDispatcherNew
    {
        WorldChannelServer _server;
        Dictionary<int, IInternalSessionChannelHandler> _handlers = new();
        public MessageDispatcherNew(WorldChannelServer server)
        {
            _server = server;

            _handlers = _server.ServiceProvider.GetServices<IInternalSessionChannelHandler>().ToDictionary(x => x.MessageId);
        }


        public Task DispatchAsync(int msgId, ByteString content)
        {
            if (_handlers.TryGetValue(msgId, out var handler))
            {
                // drain 必须 await 到 handler 完成：否则 handler 在第一个 await 之后游离到
                // 线程池，却仍带着频道 owner 标记，会让后续的 Send 误判成「同所有者」而内联执行。
                return _server.Send(async s =>
                {
                    using var activity = GameMetrics.ActivitySource.StartActivity("HandleMasterPacket");
                    activity?.SetTag("Handler", handler.GetType().Name);

                    await handler.Handle(content);
                });
            }
            else
            {
                throw new InvalidOperationException($"未注册的消息: {msgId}");
            }
        }
    }

}
