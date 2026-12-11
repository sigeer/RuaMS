using Application.Core.Channel.AntiMacro;
using Application.Core.Channel.Commands;
using Application.Core.Channel.DataProviders;
using Application.Resources.Messages;
using Application.Shared.Message;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.DependencyInjection;
using tools;

namespace Application.Core.Channel.Internal.Handlers
{
    internal class AdminHandlers
    {
        public class ReloadWorldEvents : InternalSessionChannelHandler<ProtoService.ReloadEventsResponse>
        {
            public ReloadWorldEvents(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.HandleWorldEventReload;

            protected override async Task HandleMessage(ProtoService.ReloadEventsResponse res)
            {
                await _server.BroadcastAsync(w =>
                {
                    w.reloadEventScriptManager();
                    w.getPlayerStorage().GetCharacterClientById(res.Request.MasterId)?.TypedMessage(NoticeType.Pink, "Reloaded Events");
                });
            }

            protected override ProtoService.ReloadEventsResponse Parse(ByteString data) => ProtoService.ReloadEventsResponse.Parser.ParseFrom(data);
        }

        /// <summary>
        /// 召唤的**目标玩家**侧处理：把他传送到操作者身边。
        /// <para>
        /// master 现在只把 <c>SummonPlayer</c> 推给被召唤者（操作者的成败由一元返回处理）。
        /// </para>
        /// </summary>
        public class SummonPlayer : InternalSessionChannelHandler<ProtoService.SummonPlayerByNameResponse>
        {
            public SummonPlayer(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.SummonPlayer;

            protected override Task HandleMessage(ProtoService.SummonPlayerByNameResponse res)
            {
                if (res.Code != 0 || res.VictimId <= 0)
                {
                    return Task.CompletedTask;
                }

                return _server.SendToPlayerAsync(res.VictimId, async chr =>
                {
                    if (chr.getEventInstance() == null)
                    {
                        await _server.AdminService.WarpPlayerByName(chr, res.WarpToName);
                    }
                });
            }

            protected override ProtoService.SummonPlayerByNameResponse Parse(ByteString data) => ProtoService.SummonPlayerByNameResponse.Parser.ParseFrom(data);
        }

        // 注意：WarpPlayer / MonitorChanged / InvokeAutoBanIgnore 已迁移到 AdminService 的一元 gRPC，
        // 操作者提示在各自的业务层（AdminService / MonitorManager / AutoBanDataManager）就地完成。

        /// <summary>
        /// 封号的**目标玩家**处理：收提示 + 5 秒后断开。
        /// <para>
        /// master 现在只把 <c>BanPlayer</c> 推给被处理者（操作者的成败已由一元返回处理）。
        /// </para>
        /// </summary>
        public class Ban : InternalSessionChannelHandler<ProtoService.BanResponse>
        {
            public Ban(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.BanPlayer;

            protected override async Task HandleMessage(ProtoService.BanResponse data)
            {
                if (data.Code != 0 || data.VictimId <= 0)
                {
                    return;
                }

                await _server.SendToPlayerAsync(data.VictimId, async chr =>
                {
                    await chr.SendPacket(PacketCreator.sendPolice(string.Format("You have been blocked by the#b {0} Police for {1}.#k", "RuaMS", data.Request.ReasonDesc)));
                    await chr.Yellow(ClientMessage.Ban_NoticePlayer, data.OperatorName);
                    await chr.Yellow(chr.GetMessageByKey(ClientMessage.BanReason) + data.Request.ReasonDesc);

                    Timer? timer = null;
                    timer = new System.Threading.Timer(async _ =>
                    {
                        await _server.SendToPlayerAsync(data.VictimId, async nChr =>
                        {
                            await nChr.Client.Disconnect(false, false);
                        });
                        timer?.Dispose();
                    }, null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
                });
            }

            protected override ProtoService.BanResponse Parse(ByteString data) => ProtoService.BanResponse.Parser.ParseFrom(data);
        }

        // 注意：Unban 已迁移到 AdminService 的一元 gRPC，
        // 操作者提示在 AdminService.Unban 里就地完成，不再需要推送 handler。

        /// <summary>
        /// 关监狱的**目标玩家**侧处理：延长监狱到期时间。
        /// master 只把 <c>Jail</c> 推给被关押者（操作者的提示由一元返回处理）。
        /// </summary>
        public class Jail : InternalSessionChannelHandler<ProtoService.CreateJailResponse>
        {
            public Jail(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.Jail;

            protected override Task HandleMessage(ProtoService.CreateJailResponse res)
            {
                if (res.Code != 0 || res.TargetId <= 0)
                {
                    return Task.CompletedTask;
                }

                return _server.SendToPlayerAsync(res.TargetId, chr => chr.addJailExpirationTime(res.Request.Minutes * 60000));
            }

            protected override ProtoService.CreateJailResponse Parse(ByteString data) => ProtoService.CreateJailResponse.Parser.ParseFrom(data);
        }

        /// <summary>
        /// 解除监狱的**目标玩家**侧处理：清除到期时间并通知。
        /// master 只把 <c>Unjail</c> 推给被释放者（操作者的提示由一元返回处理）。
        /// </summary>
        public class Unjail : InternalSessionChannelHandler<ProtoService.CreateUnjailResponse>
        {
            public Unjail(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.Unjail;

            protected override Task HandleMessage(ProtoService.CreateUnjailResponse res)
            {
                if (res.Code != 0 || res.TargetId <= 0)
                {
                    return Task.CompletedTask;
                }

                return _server.SendToPlayerAsync(res.TargetId, async chr =>
                {
                    chr.removeJailExpirationTime();
                    await chr.Pink(ClientMessage.Unjail_Notify);
                });
            }

            protected override ProtoService.CreateUnjailResponse Parse(ByteString data) => ProtoService.CreateUnjailResponse.Parser.ParseFrom(data);
        }

        public class AntiMacroNotify : InternalSessionChannelHandler<ProtoModel.AntiMacroNotifyMessageProto>
        {
            AntiMacroService _service;
            public AntiMacroNotify(WorldChannelServer server) : base(server)
            {
                _service = server.ServiceProvider.GetRequiredService<AntiMacroService>();
            }

            public override int MessageId => (int)ChannelRecvCode.AntiMacroNotify;

            protected override Task HandleMessage(ProtoModel.AntiMacroNotifyMessageProto res)
            {
                return _service.PenalizeAsync(res);
            }

            protected override ProtoModel.AntiMacroNotifyMessageProto Parse(ByteString data) => ProtoModel.AntiMacroNotifyMessageProto.Parser.ParseFrom(data);
        }

        public class DropDataRefresh : InternalSessionChannelEmptyHandler
        {
            public DropDataRefresh(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.DropDataUpdated;

            protected override async Task HandleMessage(Empty res)
            {
                MonsterInformationProvider.getInstance().Reload();
            }
        }

        public class ShopDataRefresh : InternalSessionChannelEmptyHandler
        {
            public ShopDataRefresh(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.ShopDataUpdated;

            protected override async Task HandleMessage(Empty res)
            {
                _server.ShopManager.reloadShops();
            }
        }

        public class GachaponRefresh : InternalSessionChannelEmptyHandler
        {
            public GachaponRefresh(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.GachaponDataUpdated;

            protected override async Task HandleMessage(Empty res)
            {
                _server.GachaponManager.Reload();
            }
        }
    }
}
