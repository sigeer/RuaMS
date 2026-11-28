using Application.Core.Login.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Application.Core.Login.Servers
{
    internal class SyncGrpcService : ProtoService.SyncService.SyncServiceBase
    {
        readonly MasterServer _server;
        readonly LoginService _loginService;
        public SyncGrpcService(MasterServer server, LoginService loginService)
        {
            _server = server;
            _loginService = loginService;
        }
        public override Task<Empty> BatchSyncPlayerShop(ProtoService.BatchSyncPlayerShopRequest request, ServerCallContext context)
        {
            foreach (var item in request.List)
            {
                _server.PlayerShopManager.SyncPlayerStorage(item);
            }
            return Task.FromResult(new Empty());
        }

        public override Task<ProtoModel.PlayerBuffProto> GetPlayerBuffers(ProtoService.GetPlayerBufferRequest request, ServerCallContext context)
        {
            return Task.FromResult(_server.BuffManager.Get(request.CharacterId));
        }

        public override Task<ProtoService.GetPlayerByLoginResponse> GetPlayerObject(ProtoService.GetPlayerByLoginRequest request, ServerCallContext context)
        {
            return Task.FromResult(new ProtoService.GetPlayerByLoginResponse { Data = _loginService.PlayerLogin(request.ClientSession, request.CharacterId) });
        }

        public override Task<ProtoModel.BoolWrapper> HasCharacterInTransition(ProtoService.CheckCharacterInTransitionRequest request, ServerCallContext context)
        {
            return Task.FromResult(new ProtoModel.BoolWrapper { Value = _server.HasCharacteridInTransition(request.ClientSession) });
        }

        public override Task<Empty> PushPlayerBuffers(ProtoService.PushPlayerBuffsRequest request, ServerCallContext context)
        {
            _server.BuffManager.SaveBuff(request.CharacterId, request.Data);
            return Task.FromResult(new Empty());
        }

        public override Task<Empty> SetCharacterTransition(ProtoService.SetClientCharacterTransitionRequest request, ServerCallContext context)
        {
            _server.SetCharacteridInTransition(request.ClientSession, request.CharacterId);
            return Task.FromResult(new Empty());
        }

        public override Task<Empty> SyncPlayerShop(ProtoService.SyncPlayerShopRequest request, ServerCallContext context)
        {
            _server.PlayerShopManager.SyncPlayerStorage(request);
            return Task.FromResult(new Empty());
        }

        /// <summary>
        /// 角色快照同步。
        /// <para>
        /// 走命令循环是这里的关键：频道侧的登出是「先 SyncPlayer(LeaveChannel)，再 UpdateAccountState」，
        /// 两次一元调用都是完整往返，并且都在同一个命令循环里串行执行，所以「快照 → 下线」的顺序
        /// 由 await 语义保证，不依赖传输层。若这条改回双向流，写队列与 gRPC 是两条独立连接，
        /// 顺序就只能在 <see cref="CharacterManager.Update"/> 里靠 LoggedOut 标记兜底。
        /// </para>
        /// </summary>
        public override async Task<Empty> SyncPlayer(ProtoService.SyncPlayerRequest request, ServerCallContext context)
        {
            await _server.Send(
                ctx => ctx.CharacterManager.Update(request.Data, (Application.Shared.Events.SyncCharacterTrigger)request.Trigger),
                nameof(SyncPlayer));

            if (request.SaveDb)
            {
                // 命令已提交完，这里只登记落库请求，不占命令循环
                _server.ServerManager.RequestCommit();
            }

            return new Empty();
        }

        /// <summary>
        /// 玩家进入频道（上线/切服完成）。
        /// <para>
        /// 必须与 <see cref="UpdateAccountState"/>、<see cref="SyncPlayer"/> 走同一种传输并进同一个命令循环：
        /// 它负责清除 <c>LoggedOut</c> 标记，如果它比登出更晚被处理，就会把一个已经下线的角色重新标记为在线。
        /// </para>
        /// </summary>
        public override async Task<Empty> CompleteLogin(ProtoService.CompleteLoginRequest request, ServerCallContext context)
        {
            await _server.Send(
                ctx => ctx.CharacterManager.CompleteLogin(request.CharacterId, request.Channel),
                nameof(CompleteLogin));

            return new Empty();
        }

        public override async Task<Empty> BatchSyncPlayer(ProtoService.BatchSyncPlayerRequest request, ServerCallContext context)
        {
            await _server.Send(
                ctx => ctx.CharacterManager.BatchUpdateOrSave(request.List.ToList(), request.SaveDb),
                nameof(BatchSyncPlayer));

            return new Empty();
        }

        public override async Task<ProtoModel.AccountLoginStateProto> UpdateAccountState(ProtoService.UpdateAccountStateRequest request, ServerCallContext context)
        {
            // 这个 gRPC 只由频道服务器调用，所以登出时要连带清理角色在线状态。
            // 走命令循环，避免与频道同步消息并发修改同一个角色。
            var data = await _server.Send(
                ctx => ctx.UpdateAccountStateFromChannel(request.AccId, (sbyte)request.State),
                nameof(UpdateAccountState));
            return new ProtoModel.AccountLoginStateProto { State = data.State, AccId = request.AccId, Time = Timestamp.FromDateTimeOffset(data.ProcessTime) };
        }
    }
}
