using Application.Core.ServerTransports;

namespace Application.Core.Channel.ServerData
{
    public class AutoBanDataManager
    {
        private Dictionary<int, string>? _ignoredData;

        readonly IChannelServerTransport _transport;

        public AutoBanDataManager(IChannelServerTransport transport)
        {
            _transport = transport;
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
    }
}
