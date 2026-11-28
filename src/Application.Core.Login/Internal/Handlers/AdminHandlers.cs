using Application.Core.Login.Services;
using Application.Shared.Message;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

namespace Application.Core.Login.Internal.Handlers
{
    internal class AdminHandlers
    {
        // 注意：SetGmLevel / Ban / Unban / WarpPlayer / SummonPlayer 已迁移到
        // AdminService 的一元 gRPC（见 AdminGrpcService），Jail / Unjail 见 JailGrpcService。
        // 不再走「消息 + 双向流」。

        // 注意：SendReport 已迁移到 ReportService 的一元 gRPC（见 ReportGrpcService）。
        // 注意：SetMonitor / SetAutobanIgnore 已迁移到 AdminService 的一元 gRPC。

        internal class ReloadWorldEventsHandler : InternalSessionMasterHandler<ProtoService.ReloadEventsRequest>
        {
            public ReloadWorldEventsHandler(MasterServer server) : base(server)
            { }

            public override int MessageId => (int)ChannelSendCode.ReloadWorldEvents;

            protected override Task HandleMessage(ProtoService.ReloadEventsRequest message)
            {
                return _server.Transport.BroadcastMessageN(ChannelRecvCode.HandleWorldEventReload, message);
            }

            protected override ProtoService.ReloadEventsRequest Parse(ByteString content) => ProtoService.ReloadEventsRequest.Parser.ParseFrom(content);
        }

        internal class SetTimerHandler : InternalSessionMasterHandler<ProtoModel.SetTimer>
        {
            public SetTimerHandler(MasterServer server) : base(server)
            { }

            public override int MessageId => (int)ChannelSendCode.SetTimer;

            protected override Task HandleMessage(ProtoModel.SetTimer message)
            {
                return _server.Transport.BroadcastMessageN(ChannelRecvCode.HandleSetTimer, message);
            }

            protected override ProtoModel.SetTimer Parse(ByteString content) => ProtoModel.SetTimer.Parser.ParseFrom(content);
        }

        internal class RemoveTimerHandler : InternalSessionMasterEmptyHandler
        {
            public RemoveTimerHandler(MasterServer server) : base(server)
            { }

            public override int MessageId => (int)ChannelSendCode.RemoveTimer;

            protected override Task HandleMessage(Empty message)
            {
                return _server.Transport.BroadcastMessageN(ChannelRecvCode.HandleRemoveTimer);
            }
        }

        internal class AntiMacroNotifyHandler : InternalSessionMasterHandler<ProtoModel.AntiMacroNotifyMessageProto>
        {
            public AntiMacroNotifyHandler(MasterServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelSendCode.AntiMacroNotify;

            protected override Task HandleMessage(ProtoModel.AntiMacroNotifyMessageProto message)
            {
                return _server.ProcessAntiMacroPenalty(message);
            }

            protected override ProtoModel.AntiMacroNotifyMessageProto Parse(ByteString content) => ProtoModel.AntiMacroNotifyMessageProto.Parser.ParseFrom(content);
        }
    }
}
