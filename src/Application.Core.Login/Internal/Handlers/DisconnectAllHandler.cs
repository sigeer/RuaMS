using Application.Shared.Message;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

namespace Application.Core.Login.Internal.Handlers
{
    internal class DisconnectAllHandler : InternalSessionMasterEmptyHandler
    {
        public DisconnectAllHandler(MasterServer server) : base(server)
        {
        }

        public override int MessageId => (int)ChannelSendCode.DisconnectAll;

        protected override Task HandleMessage(Empty message)
        {
            return _server.Transport.BroadcastMessageN(ChannelRecvCode.DisconnectAll);
        }
    }

    // 注意：DisconnectOne 已迁移到 AdminService 的一元 gRPC（见 AdminGrpcService.DisconnectPlayer）。
}
