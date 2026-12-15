using Application.Core.Channel.Commands;
using Application.Core.Channel.Net.Packets;
using Application.Shared.Message;
using Application.Shared.Team;
using Google.Protobuf;

namespace Application.Core.Channel.Internal.Handlers
{
    internal class TeamHandlers
    {
        /// <summary>
        /// 队伍变更的**成员广播**。
        /// <para>
        /// 发起者现在通过一元 RPC 直接拿到 <c>UpdateTeamResponse</c>（含错误码），
        /// 所以这里只负责把「成功后的新队伍状态」推给其他成员——他们可能在别的频道，
        /// 发起者的 RPC 通道发不到。
        /// </para>
        /// <para>
        /// master 侧只在 <c>errorCode == Success</c> 时才 <c>SendMessageN</c>，
        /// 因此这里不会再收到失败响应；失败提示由 channel 侧调用方就地处理。
        /// </para>
        /// </summary>
        public class Update : InternalSessionChannelHandler<ProtoService.UpdateTeamResponse>
        {
            public Update(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.OnTeamUpdate;

            protected override Task HandleMessage(ProtoService.UpdateTeamResponse res)
            {
                if (res.Code == 0)
                {
                    if (res.Request != null && (PartyOperation)res.Request.Operation == PartyOperation.DISBAND)
                    {
                        _server.TeamManager.ClearTeamCache(res.Request.TeamId);
                    }
                    else
                    {
                        _server.TeamManager.SetTeam(res.Team);
                    }
                }

                return _server.PushChannelCommandAsync(new InvokeTeamUpdateCommand(res));
            }

            protected override ProtoService.UpdateTeamResponse Parse(ByteString data) => ProtoService.UpdateTeamResponse.Parser.ParseFrom(data);
        }

        /// <summary>
        /// 建队通知（推送路径）。
        /// <para>
        /// 玩家主动建队走一元 <c>CreateTeam</c>，不会到这里；
        /// 这条只为「队伍邀请被接受时 master 自动补建队伍」而保留：
        /// 队长可能在别的频道，发起者的 RPC 通道发不到他，只能由 master 推送。
        /// </para>
        /// </summary>
        public class Create : InternalSessionChannelHandler<ProtoService.CreateTeamResponse>
        {
            public Create(WorldChannelServer server) : base(server)
            {
            }

            public override int MessageId => (int)ChannelRecvCode.OnTeamCreated;

            protected override async Task HandleMessage(ProtoService.CreateTeamResponse res)
            {
                if (res.Code != 0)
                {
                    return;
                }

                await _server.TeamManager.ApplyTeamCreated(res.TeamDto);
            }

            protected override ProtoService.CreateTeamResponse Parse(ByteString data) => ProtoService.CreateTeamResponse.Parser.ParseFrom(data);
        }
    }
}
