using Application.Shared.Models;
using Application.Shared.Net;
using Application.Shared.Servers;
using Application.Utility.Exceptions;
using Application.Utility.Extensions;
using DotNetty.Codecs;
using DotNetty.Handlers.Timeout;
using DotNetty.Transport.Channels;
using Microsoft.Extensions.Logging;

namespace Application.Shared.Client
{
    public abstract class SocketClient : SimpleChannelInboundHandler<InPacket>, ISocketClient
    {
        public virtual ISocketServer CurrentServerBase { get; protected set; }
        public long SessionId { get; }

        public IChannel NettyChannel { get; protected set; }
        public string RemoteAddress { get; }
        public Hwid? Hwid { get; set; }

        protected ILogger<ISocketClient> log;
        public DateTimeOffset LastPacket { get; protected set; }
        public DateTimeOffset LastPong { get; protected set; }
        public abstract bool IsOnlined { get; }
        public bool IsActive { get; protected set; }

        protected string _clientInfo;
        protected SocketClient(long sessionId, IChannel nettyChannel, ISocketServer server, ILogger<ISocketClient> log)
        {
            SessionId = sessionId;
            NettyChannel = nettyChannel;
            RemoteAddress = NettyChannel.RemoteAddress.GetIPAddressString();
            CurrentServerBase = server;

            _clientInfo = $"{SessionId}_{RemoteAddress}";

            this.log = log;
        }

        public override string ToString()
        {
            return _clientInfo;
        }

        private SemaphoreSlim actionsSemaphore = new(7, 7);

        public Task tryacquireClient()
        {
            return actionsSemaphore.WaitAsync();
        }

        public void releaseClient()
        {
            actionsSemaphore.Release();
        }

        public async Task SendPacket(Packet p)
        {
            // 连接已经关闭时绝不能再往里写：DotNetty 会把失败写放进返回的 Task，
            // await 时抛 ClosedChannelException，并顺着调用栈冒上去
            // （例如登出流程 releaseControlledMonsters → SendPacket），这是正常的「发不出去」，不是错误。
            // 用 IsActive + NettyChannel.Active 双重判断，IsActive 为 false 但 channel 还活着的窗口期也能覆盖到。
            if (!IsActive || !NettyChannel.Active)
                return;

            await NettyChannel.WriteAndFlushAsync(p);
        }
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            var channel = ctx.Channel;
            if (!CurrentServerBase.IsRunning)
            {
                channel.CloseAsync();
                return;
            }

            IsActive = true;
            this.NettyChannel = channel;
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            // 先复位再 CloseSession：close 会触发登出清理，其中可能有 SendPacket，
            // 提前置 false 才能保证那一刻不会再往死连接写包。
            IsActive = false;
            CloseSession();
        }

        public abstract Task ProcessPacket(InPacket packet);
        protected override void ChannelRead0(IChannelHandlerContext ctx, InPacket msg)
        {
            LastPacket = DateTimeOffset.UtcNow;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
#if !DEBUG
            if (evt is IdleStateEvent idleEvent)
            {
                _ = CheckIfIdle(idleEvent);
            }
#endif
        }

        private async Task CheckIfIdle(IdleStateEvent evt)
        {
            var pingedAt = DateTimeOffset.UtcNow;
            await SendPacket(PacketCommon.getPing());
            await Task.Delay(15000);
            try
            {
                if (LastPong < pingedAt)
                {
                    if (NettyChannel.Active)
                    {
                        log.LogInformation("Disconnected {IP} due to idling. Reason: {State}", RemoteAddress, evt.State);

                        await CloseSessionAsync();
                    }
                }
            }
            catch (NullReferenceException e)
            {
                log.LogError(e.ToString());
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            _ = HandleExceptionAsync(cause);
        }

        private async Task HandleExceptionAsync(Exception cause)
        {
            if (cause is not DecoderException)
                log.LogError(cause, "Exception caught by {ClientInfo}", this);

            if (cause is BusinessException && cause is not BusinessFatalException)
            {
                await SendPacket(PacketCommon.serverNotice(5, cause.Message));
            }
            else
            {
                await CloseSessionAsync();
            }
        }

        /// <summary>
        /// 处理包，异常按 ExceptionCaught 的规则处理。
        /// 该方法不会向外抛出异常，可以安全地 fire-and-forget 调用。
        /// </summary>
        protected async Task ProcessPacketAsync(InPacket packet)
        {
            try
            {
                await ProcessPacket(packet);
            }
            catch (Exception ex)
            {
                await HandleExceptionAsync(ex);
            }
        }

        protected abstract Task CloseSessionInternal();


        public void CloseSession()
        {
            _ = CloseSessionAsync();
        }

        protected async Task CloseSessionAsync()
        {
            try
            {
                await CloseSessionInternal();
            }
            catch (Exception t)
            {
                log.LogWarning(t, "Account stuck");
            }
            finally
            {
                await CloseSocket();
            }
        }

        public abstract Task ForceDisconnect();

        public string GetSessionRemoteHost()
        {
            if (Hwid != null)
            {
                return $"{RemoteAddress}-{Hwid.hwid}";
            }
            else
            {
                return RemoteAddress;
            }
        }

        public Task CloseSocket()
        {
            return NettyChannel.CloseAsync();
        }

        public virtual async ValueTask DisposeAsync()
        {
            await CloseSocket();
        }

        public void PongReceived()
        {
            LastPong = DateTimeOffset.UtcNow;
        }
    }
}
