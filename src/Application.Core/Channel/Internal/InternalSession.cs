using Application.Shared.Message;
using Application.Utility.Exceptions;
using Google.Protobuf;
using Grpc.Core;
using Serilog;

namespace Application.Core.Channel.Internal
{
    /// <summary>
    /// 频道 → 中心服务器的双向流。
    /// <para>
    /// 这条流只承担 master → channel 的推送，以及上行「不需要返回值」的写操作。
    /// </para>
    /// <para>
    /// 需要返回值的调用、以及任何与「角色在线状态」相关的写（<c>SyncPlayer</c>、<c>BatchSyncPlayer</c>、
    /// <c>CompleteLogin</c>、<c>UpdateAccountState</c>）一律走一元 gRPC：一元的 <c>await</c> 是完整往返，
    /// 保证「前一次已处理完才发下一次」，顺序由语义保证而不是由传输层保证。这里也不再维护 requestId / pending 表。
    /// </para>
    /// </summary>
    public class InternalSession : IDisposable, IAsyncDisposable
    {
        private readonly Func<int, ByteString, Task> _dispatch;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        private AsyncDuplexStreamingCall<ProtoModel.PacketWrapper, ProtoModel.PacketWrapper>? _streamingCall;
        private Task? _readerTask;
        private volatile bool _connected;
        private bool _disposed;

        public InternalSession(WorldChannelServer server) : this((type, data) =>
        {
            server.MessageDispatcherV.Dispatch(type, data);
            return Task.CompletedTask;
        })
        {
        }

        /// <summary>供测试注入推送分发逻辑</summary>
        internal InternalSession(Func<int, ByteString, Task> dispatch)
        {
            _dispatch = dispatch;
        }

        public bool IsConnected => _connected;

        public void Connect(AsyncDuplexStreamingCall<ProtoModel.PacketWrapper, ProtoModel.PacketWrapper> call)
        {
            ArgumentNullException.ThrowIfNull(call);

            if (_disposed)
                throw new ObjectDisposedException(nameof(InternalSession));

            if (_streamingCall != null)
                return;

            _streamingCall = call;
            _connected = true;

            _readerTask = Task.Run(ReadLoopAsync);
        }

        /// <summary>单向发送。等待消息写入传输层，不等待对端处理。</summary>
        public Task SendAsync(int type, IMessage message, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);

            return WriteAsync(new ProtoModel.PacketWrapper
            {
                EventId = type,
                Data = message.ToByteString()
            }, cancellationToken);
        }

        /// <summary>发送一条空消息</summary>
        public Task SendAsync(int type, CancellationToken cancellationToken = default)
        {
            return WriteAsync(new ProtoModel.PacketWrapper
            {
                EventId = type
            }, cancellationToken);
        }

        public Task SendAsync(ChannelSendCode type, IMessage message, CancellationToken cancellationToken = default)
            => SendAsync((int)type, message, cancellationToken);

        public Task SendAsync(ChannelSendCode type, CancellationToken cancellationToken = default)
            => SendAsync((int)type, cancellationToken);

        /// <summary>优雅关闭：结束请求流（允许在途推送继续回来）→ 释放连接</summary>
        public async Task DisconnectAsync()
        {
            var call = _streamingCall;
            if (call == null)
                return;

            try
            {
                await call.RequestStream.CompleteAsync();
            }
            catch
            {
                // 连接已断时忽略
            }

            Dispose();

            if (_readerTask != null)
            {
                try
                {
                    await _readerTask;
                }
                catch
                {
                    // 读取循环内部已记录日志
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _connected = false;

            _streamingCall?.Dispose();
            _streamingCall = null;

            GC.SuppressFinalize(this);
        }

        public async ValueTask DisposeAsync()
        {
            await DisconnectAsync();
        }

        private async Task WriteAsync(ProtoModel.PacketWrapper message, CancellationToken cancellationToken)
        {
            // gRPC 客户端请求流不支持并发写：同一时刻只允许一个写入者
            var call = _streamingCall;
            if (call == null || !_connected)
                throw new BusinessServerOfflineException();

            await _writeLock.WaitAsync(cancellationToken);
            try
            {
                await call.RequestStream.WriteAsync(message, cancellationToken);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                await foreach (var message in _streamingCall!.ResponseStream.ReadAllAsync())
                {
                    // 推送不 await：频道命令循环可能正卡在等待中心服的调用上，
                    // 这里如果等它执行完，就没人继续读这条流了。
                    _ = DispatchPushAsync(message);
                }
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled)
            {
                Log.Logger.Debug("内部消息通道读取结束（已取消）");
            }
            catch (ObjectDisposedException)
            {
                Log.Logger.Debug("内部消息通道读取结束（已释放）");
            }
            catch (Exception ex)
            {
                Log.Logger.Error(ex, "内部消息通道读取失败");
            }
            finally
            {
                _connected = false;
            }
        }

        private async Task DispatchPushAsync(ProtoModel.PacketWrapper message)
        {
            try
            {
                await _dispatch(message.EventId, message.Data);
            }
            catch (Exception ex)
            {
                // 单条推送处理失败不能终止整条流的读取
                Log.Logger.Error(ex, "处理中心服推送消息失败 EventId={EventId}", message.EventId);
            }
        }
    }
}
