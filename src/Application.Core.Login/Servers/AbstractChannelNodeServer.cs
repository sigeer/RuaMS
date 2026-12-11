using Application.Shared.Servers;
using Application.Utility.Exceptions;
using Google.Protobuf;
using Grpc.Core;
using Serilog;
using System.Threading.Channels;

namespace Application.Core.Login.Servers
{
    public abstract class AbstractChannelNodeServer: INodeServer
    {
        public string ServerHost { get; protected set; } = null!;
        public string ServerName { get; protected set; } = null!;
        public List<ChannelConfig> ChannelConfigs { get; protected set; } = null!;

        public ProtoModel.MonitorData? MonitorData { get; protected set; }
        public DateTimeOffset LastPingTime { get; set; }

        public void HealthCheck(ProtoModel.MonitorData data)
        {
            LastPingTime = DateTimeOffset.Now;
            MonitorData = data;
        }
        public abstract Task SendMessage<TMessage>(int type, TMessage message) where TMessage : IMessage;

        /// <summary>
        /// 已序列化的出站消息。广播时先 <c>ToByteString()</c> 一次再逐个节点投递，
        /// 避免同一条消息在每个节点上重复序列化（广播发生在中心服命令循环里，成本是串行的）。
        /// </summary>
        public abstract Task SendMessage(int type, ByteString data);

        public abstract Task SendMessage(int type);
    }


    public class RemoteChannelNodeServer : AbstractChannelNodeServer
    {
        private readonly IServerStreamWriter<ProtoModel.PacketWrapper> _writer;
        private readonly MasterServer _server;

        // 出站消息统一排队，由单个写循环写入 gRPC 流：
        // 1. IServerStreamWriter 不支持并发写；2. 顺序必须与入队顺序一致。
        private readonly System.Threading.Channels.Channel<ProtoModel.PacketWrapper> _outbound;
        private readonly Task _writerTask;
        private volatile bool _closed;

        /// <summary>出站队列容量</summary>
        private const int OutboundCapacity = 10_000;

        public RemoteChannelNodeServer(
            MasterServer server,
            IServerStreamWriter<ProtoModel.PacketWrapper> writer,
            ProtoService.RegisterServerRequest request)
        {
            _server = server;
            _writer = writer;

            ServerHost = request.ServerHost;
            ServerName = request.ServerName;
            ChannelConfigs = request.Channels.Select(x => new ChannelConfig { Port = x.Port, MaxSize = x.MaxSize }).ToList();

            // 出站消息统一排队，由单个写循环写入 gRPC 流：
            // 1. IServerStreamWriter 不支持并发写；2. 顺序必须与入队顺序一致。
            // FullMode 用 DropWrite 而不是 Wait：调用方大多在中心服的命令循环里（广播、字段变更等），
            // 一旦这里阻塞，一个卡住的频道进程就会把整个中心服冻住。宁可丢广播，也不能拖垮 master。
            _outbound = System.Threading.Channels.Channel.CreateBounded<ProtoModel.PacketWrapper>(new BoundedChannelOptions(OutboundCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });
            _writerTask = Task.Run(WriteLoopAsync);
        }


        public void HandleAsync(ProtoModel.PacketWrapper packet)
        {
            try
            {
                _server.MessageDispatcherV.DispatchAsync(packet.EventId, packet.Data);
            }
            catch (Exception ex)
            {
                // 单条未知/异常消息不能中断整条流的读取
                Log.Logger.Error(ex, "处理频道消息失败 EventId={EventId}", packet.EventId);
            }
        }

        public override Task SendMessage<TMessage>(int type, TMessage message)
        {
            return SendMessage(type, message.ToByteString());
        }

        public override Task SendMessage(int type, ByteString data)
        {
            return EnqueueAsync(new ProtoModel.PacketWrapper
            {
                EventId = type,
                Data = data
            });
        }

        public override Task SendMessage(int type)
        {
            return EnqueueAsync(new ProtoModel.PacketWrapper
            {
                EventId = type
            });
        }

        /// <summary>连接结束时停止写循环（已入队的消息会先写完）</summary>
        public async Task ShutdownAsync()
        {
            _closed = true;
            _outbound.Writer.TryComplete();

            try
            {
                await _writerTask;
            }
            catch
            {
                // 写循环内部已记录日志
            }
        }

        /// <summary>
        /// 入队一条出站消息。
        /// <para>
        /// 用 <c>TryWrite</c> 而不是 <c>WriteAsync</c>：队列满时立刻丢弃并记日志，
        /// 而不是把调用方（通常是中心服命令循环）挂在这里等一个慢/挂掉的频道。
        /// </para>
        /// </summary>
        private Task EnqueueAsync(ProtoModel.PacketWrapper message)
        {
            if (_outbound.Writer.TryWrite(message))
                return Task.CompletedTask;

            // 写失败/连接结束会让 TryWrite 也返回 false；这种情况要明确告知调用方
            if (_closed || _outbound.Reader.Completion.IsCompleted)
                throw new BusinessServerOfflineException();

            // 队列满：丢这条消息。累计丢弃数按梯度告警，避免刷屏
            WarnIfDropping();
            return Task.CompletedTask;
        }

        private int _droppedCount;

        private void WarnIfDropping()
        {
            var dropped = Interlocked.Increment(ref _droppedCount);
            if (dropped < DropWarnThreshold || dropped % DropWarnStep != 0)
                return;

            Log.Logger.Warning(
                "频道 {ServerName} 出站队列已满（容量 {Capacity}），累计丢弃 {Dropped} 条消息。该频道可能已卡住。",
                ServerName, OutboundCapacity, dropped);
        }

        /// <summary>开始告警的丢弃条数</summary>
        private const int DropWarnThreshold = 100;
        /// <summary>之后每丢弃这么多条再告警一次</summary>
        private const int DropWarnStep = 1000;

        private async Task WriteLoopAsync()
        {
            try
            {
                await foreach (var message in _outbound.Reader.ReadAllAsync())
                {
                    await _writer.WriteAsync(message);
                }
            }
            catch (Exception ex)
            {
                // 写失败后拒绝后续入队，避免调用方永远等在一个不会有人消费的队列上
                _outbound.Writer.TryComplete(ex);

                if (!_closed)
                    Log.Logger.Warning(ex, "向频道服务器 {ServerName} 写入消息失败", ServerName);
            }
        }
    }
}
