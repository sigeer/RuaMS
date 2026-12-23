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


        /// <summary>
        /// 把中心服消息排到频道节点命令循环的队尾，不等待 handler 完成。
        /// <para>
        /// 不用 <c>_server.Send(Func)</c>（内部是 <c>CommandLoop.Register</c> 的 await 语义）：
        /// 调用方可能本身就在频道（L0）或频道/地图（L1/L2）命令循环里，后代→同辈/祖先的
        /// await Send 会被方向校验拒绝；而且 handler 通常要 <c>BroadcastAsync</c> 到频道（L1），
        /// 在频道循环里 await 它还可能成环。节点循环是单读者，按入队顺序串行执行，
        /// handler 仍是 await 到完成的（不游离），异常由循环统一记录。
        /// </para>
        /// </summary>
        public void Dispatch(int msgId, ByteString content)
        {
            if (_handlers.TryGetValue(msgId, out var handler))
            {
                _server.Post(async s =>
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
