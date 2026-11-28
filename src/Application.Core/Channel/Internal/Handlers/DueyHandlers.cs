using Application.Core.Channel.DueyService;
using Application.Core.Channel.Net.Packets;
using Application.Core.Channel.Services;
using Application.Shared.Message;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

namespace Application.Core.Channel.Internal.Handlers
{
    internal class DueyHandlers
    {
        internal class CreateHandler : InternalSessionChannelHandler<ProtoService.CreatePackageNotifyResponse>
        {
            public CreateHandler(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.CreateDueyPackage;

            protected override Task HandleMessage(ProtoService.CreatePackageNotifyResponse data)
            {
                return _server.SendToPlayerAsync(data.Package.ReceiverId, chr =>
                {
                    return chr.SendPacket(DueyPacketCreator.sendDueyParcelReceived(data.Package.SenderName, data.Package.Type));
                });
            }

            protected override ProtoService.CreatePackageNotifyResponse Parse(ByteString content) => ProtoService.CreatePackageNotifyResponse.Parser.ParseFrom(content);
        }

        internal class LoginNotifyHandler : InternalSessionChannelHandler<ProtoModel.DueyNotifyProto>
        {
            public LoginNotifyHandler(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.LoginNotifyDueyPackage;

            protected override Task HandleMessage(ProtoModel.DueyNotifyProto data)
            {
                return _server.SendToPlayerAsync(data.ReceiverId, chr =>
                {
                    return chr.SendPacket(DueyPacketCreator.sendDueyParcelNotification(data.Type));
                });
            }

            protected override ProtoModel.DueyNotifyProto Parse(ByteString content) => ProtoModel.DueyNotifyProto.Parser.ParseFrom(content);
        }
    }
}
