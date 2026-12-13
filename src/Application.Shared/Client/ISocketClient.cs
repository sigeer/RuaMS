using Application.Shared.Models;
using Application.Shared.Net;
using Application.Shared.Servers;
using DotNetty.Transport.Channels;

namespace Application.Shared.Client
{
    public interface ISocketClient: IAsyncDisposable
    {
        ISocketServer CurrentServerBase { get; }
        long SessionId { get; }
        IChannel NettyChannel { get; }

        Hwid? Hwid { get; set; }
        string RemoteAddress { get; }

        DateTimeOffset LastPacket { get; }
        /// <summary>
        /// Netty 连接是否仍可用。<see cref="SendPacket"/> 在它为 false 时直接丢弃包，不会抛异常。
        /// </summary>
        bool IsActive { get; }
        void PongReceived();
        Task ProcessPacket(InPacket packet);
        Task SendPacket(Packet p);
        void CloseSession();
        Task CloseSocket();
        Task ForceDisconnect();
        string GetSessionRemoteHost();

        Task tryacquireClient();
        void releaseClient();
    }
}
