using Application.Core.Login.Models;
using Application.Shared.Constants;
using Application.Shared.Message;
using System.Collections.Concurrent;

namespace Application.Core.Login.Services
{
    public class CrossServerService
    {
        readonly MasterServer _server;
        readonly IMapper _mapper;

        ConcurrentDictionary<int, List<CallbackModel>> _callbacks = new();

        public CrossServerService(MasterServer server, IMapper mapper)
        {
            _server = server;
            _mapper = mapper;
        }

        /// <summary>
        /// 把目标玩家传送到操作者所在频道。结果只回给操作者（一元），频道的切换也在操作者一侧完成。
        /// </summary>
        public Task<ProtoService.WrapPlayerByNameResponse> WarpPlayerByName(ProtoService.WrapPlayerByNameRequest request)
        {
            var res = new ProtoService.WrapPlayerByNameResponse() { Request = request };
            var targetChr = _server.CharacterManager.FindPlayerByName(request.Victim);
            if (targetChr == null || targetChr.Channel <= 0)
            {
                res.Code = 1;
                return Task.FromResult(res);
            }

            if (!_callbacks.TryGetValue(request.MasterId, out var list))
            {
                list = new List<CallbackModel>();
                _callbacks[request.MasterId] = list;
            }

            list.Add(new CallbackModel
            {
                CallbackName = RemoteCallMethods.WarpPlayerByName,
                Params = [new CallbackParamModel() { Index = 0, Schema = typeof(string).Name, Value = request.Victim }]
            });

            res.TargetChannel = targetChr.Channel;
            return Task.FromResult(res);
        }

        /// <summary>
        /// 把目标玩家召唤到操作者身边。
        /// <para>
        /// 结果码回给操作者（一元）；成功时**目标玩家**需要被传送，他可能在别的频道，
        /// 所以那部分仍由 master 推送 <c>SummonPlayer</c>。
        /// </para>
        /// </summary>
        public async Task<ProtoService.SummonPlayerByNameResponse> SummonPlayerByName(ProtoService.SummonPlayerByNameRequest request)
        {
            var res = new ProtoService.SummonPlayerByNameResponse() { Request = request };
            var targetChr = _server.CharacterManager.FindPlayerByName(request.Victim);
            if (targetChr == null || targetChr.Channel <= 0)
            {
                res.Code = 1;
                return res;
            }

            res.WarpToChannel = targetChr.Channel;
            res.WarpToName = _server.CharacterManager.GetPlayerName(request.MasterId);
            res.VictimId = targetChr.Character.Id;

            // 只推给被召唤者（他要被传走）
            await _server.Transport.SendMessageN(ChannelRecvCode.SummonPlayer, res, [res.VictimId]);

            return res;
        }

        public async Task SummonPlayerById(int operatorId, int targetId)
        {
            await SummonPlayer(operatorId, _server.CharacterManager.FindPlayerById(targetId));
        }

        private async Task SummonPlayer(int operatorId, CharacterLiveObject? targetChr)
        {
            var res = new ProtoService.SummonPlayerByNameResponse() { Request = new ProtoService.SummonPlayerByNameRequest() };
            if (targetChr == null || targetChr.Channel <= 0)
            {
                // 这条是内部调用（无 RPC 调用方），只能推送告知操作者
                await _server.Transport.SendMessageN(ChannelRecvCode.SummonPlayer, res, [operatorId]);
                return;
            }

            res.WarpToChannel = targetChr.Channel;
            res.WarpToName = _server.CharacterManager.GetPlayerName(operatorId);
            res.VictimId = targetChr.Character.Id;
            await _server.Transport.SendMessageN(ChannelRecvCode.SummonPlayer, res, [operatorId, res.VictimId]);
        }


        public ProtoModel.RemoteCallProto[] GetCallback(int chrId)
        {
            if (_callbacks.TryRemove(chrId, out var d))
                return _mapper.Map<ProtoModel.RemoteCallProto[]>(d);
            return [];
        }

        /// <summary>
        /// 断开目标玩家。结果码回给操作者（一元）；目标玩家的实际断线仍由 master 推送
        /// （他可能在别的频道）。
        /// </summary>
        public async Task<ProtoService.DisconnectPlayerByNameResponse> DisconnectPlayerByName(ProtoService.DisconnectPlayerByNameRequest request)
        {
            var res = new ProtoService.DisconnectPlayerByNameResponse() { Request = request };
            var targetChr = _server.CharacterManager.FindPlayerByName(request.Victim);
            if (targetChr == null || targetChr.Channel == 0)
            {
                res.Code = 1;
                return res;
            }

            res.TargetId = targetChr.Character.Id;

            // 只推给被断开者
            await _server.Transport.SendMessageN(ChannelRecvCode.InvokeDisconnectPlayer, res, [res.TargetId]);

            return res;
        }
    }
}
