using Application.Shared.Message;

namespace Application.Core.Login.ServerData
{
    public class SystemManager
    {
        HashSet<int> _monitored = new();
        readonly MasterServer _server;

        public SystemManager(MasterServer server)
        {
            _server = server;
        }

        /// <summary>
        /// 开关玩家监视。结果只回给操作者（一元）。
        /// </summary>
        public Task<ProtoService.ToggleMonitorPlayerResponse> ToggleMonitor(ProtoService.ToggleMonitorPlayerRequest request)
        {
            var res = new ProtoService.ToggleMonitorPlayerResponse { Request = request };
            var chr = _server.CharacterManager.FindPlayerByName(request.TargetName);
            if (chr == null)
            {
                res.Code = 1;
                return Task.FromResult(res);
            }

            var master = _server.CharacterManager.FindPlayerById(request.MasterId);
            if (master == null)
            {
                res.Code = 1;
                return Task.FromResult(res);
            }


            if (_monitored.Contains(chr.Character.Id))
            {
                _monitored.Remove(chr.Character.Id);
                res.IsMonitored = false;
            }
            else
            {
                _monitored.Add(chr.Character.Id);
                res.IsMonitored = true;
            }

            _ = _server.DropWorldMessage(5, master.Character.Name + (res.IsMonitored ? " has started monitoring " : " has stopped monitoring ") + request.TargetName + ".", true);

            return Task.FromResult(res);
        }

        public ProtoModel.MonitorDataWrapperProto LoadMonitorData()
        {
            var data = new ProtoModel.MonitorDataWrapperProto();
            data.List.AddRange(_monitored.Select(x => new ProtoModel.PlayerBaseProto()
            {
                Id = x,
                Name = _server.CharacterManager.GetPlayerName(x)
            }));
            return data;
        }


        HashSet<int> _autoBanIgnores = new();
        /// <summary>
        /// 开关玩家的自动封号忽略。结果只回给操作者（一元）。
        /// <para>
        /// 旧实现把响应推给 <c>[MasterId, chr.Character.Id]</c>，但频道侧只对 <c>MasterId</c> 有处理，
        /// 目标玩家收到的那份是空转。
        /// </para>
        /// </summary>
        public Task<ProtoService.ToggleAutoBanIgnoreResponse> ToggleAutoBanIgnored(ProtoService.ToggleAutoBanIgnoreRequest request)
        {
            var res = new ProtoService.ToggleAutoBanIgnoreResponse() { Request = request };
            var chr = _server.CharacterManager.FindPlayerByName(request.TargetName);
            if (chr == null)
            {
                res.Code = 1;
                return Task.FromResult(res);
            }

            var master = _server.CharacterManager.FindPlayerById(request.MasterId);
            if (master == null)
            {
                res.Code = 2;
                return Task.FromResult(res);
            }

            if (_autoBanIgnores.Contains(chr.Character.Id))
            {
                _autoBanIgnores.Remove(chr.Character.Id);
                res.IsIgnored = false;
            }
            else
            {
                _autoBanIgnores.Add(chr.Character.Id);
                res.IsIgnored = true;
            }

            _ = _server.DropWorldMessage(5, master.Character.Name + (res.IsIgnored ? " has started ignoring " : " has stopped ignoring ") + request.TargetName + ".", true);

            return Task.FromResult(res);
        }

        public ProtoModel.AutoBanIgnoredWrapperProto LoadAutobanIgnoreData()
        {
            var data = new ProtoModel.AutoBanIgnoredWrapperProto();
            data.List.AddRange(_autoBanIgnores.Select(x => new ProtoModel.PlayerBaseProto()
            {
                Id = x,
                Name = _server.CharacterManager.GetPlayerName(x)
            }));
            return data;
        }
    }
}
