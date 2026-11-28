using Application.Core.Managers;
using Application.Core.ServerTransports;
using client.autoban;
using Microsoft.Extensions.Logging;

namespace Application.Core.Channel.ServerData
{
    public class AutoBanDataManager
    {
        private Dictionary<int, string>? _ignoredData;

        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;
        readonly ILogger<AutoBanDataManager> _logger;

        public AutoBanDataManager(IChannelServerTransport transport, WorldChannelServer server, ILogger<AutoBanDataManager> logger)
        {
            _transport = transport;
            _server = server;
            _logger = logger;
        }

        public Dictionary<int, string> GetAutobanIngores()
        {
            // 快路径：避免进入锁
            var snapshot = Volatile.Read(ref _ignoredData);
            if (snapshot != null)
                return snapshot;

            // 慢路径：首次加载
            if (_ignoredData == null)
            {
                _ignoredData = GetDataFromRemote();
            }
            return _ignoredData;
        }

        public void ReloadData()
        {
            var newSet = GetDataFromRemote();
            // 原子交换引用，确保其他线程读到的是完整的新对象
            Interlocked.Exchange(ref _ignoredData, newSet);
        }

        private Dictionary<int, string> GetDataFromRemote()
        {
            return _transport.LoadAutobanIgnoreData().List.ToDictionary(x => x.Id, x => x.Name);
        }


        /// <summary>
        /// 开关自动封号忽略。一元拿回结果后就地提示操作者。
        /// </summary>
        public async Task ToggleIgnore(Player chr, string name)
        {
            var res = await _transport.SetAutoBanIgnored(new ProtoService.ToggleAutoBanIgnoreRequest
            {
                MasterId = chr.Id,
                TargetName = name,
            });

            if (res.Code == 0)
            {
                await chr.Yellow(name + " is " + (res.IsIgnored ? "now being ignored." : "no longer being ignored."));
            }
            else
            {
                await chr.Pink($"未找到玩家：{name}");
            }
        }

        public async Task AddPoint(AutobanFactory type, Player chr, string reason)
        {
            await chr.getAutobanManager().addPoint(type, reason);
        }


        public async Task Autoban(AutobanFactory type, Player chr, string value)
        {
            if (YamlConfig.config.server.USE_AUTOBAN)
            {
                await chr.Autoban("Autobanned for (" + type.name() + " : " + value + ")");
                //chr.sendPolice("You will be disconnected for(" + this.name() + " : " + value + ")");
            }
        }

        public void Alert(AutobanFactory type, Player chr, string reason)
        {
            if (YamlConfig.config.server.USE_AUTOBAN)
            {
                if (chr == null || GetAutobanIngores().ContainsKey(chr.getId()))
                {
                    return;
                }
                chr.Client.CurrentServer.NodeService.SendDropMessage(-1, (chr != null ? CharacterManager.makeMapleReadable(chr.getName()) : "") + " caused " + type.name() + " " + reason, true);
            }
            if (YamlConfig.config.server.USE_AUTOBAN_LOG)
            {
                string chrName = chr != null ? CharacterManager.makeMapleReadable(chr.getName()) : "";
                _logger.LogInformation("Autoban alert - chr {CharacterName} caused {AutoBanType}-{AutoBanReason}", chrName, type.name(), reason);
            }
        }
    }
}
