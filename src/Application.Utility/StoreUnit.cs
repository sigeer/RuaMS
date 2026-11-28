namespace Application.Utility
{
    /// <summary>
    /// 内存缓存的一条数据 + 它的落库状态。
    /// <para>
    /// 提交现在在**独立的后台循环**里跑，与修改这些数据的命令循环并发。
    /// 因此 <see cref="Data"/>、<see cref="Flag"/>、<see cref="Version"/> 三者必须在同一把锁内读写：
    /// 否则会出现「读到旧 Data + 新 Version 并把它标记成已保存」的静默丢数据。
    /// </para>
    /// </summary>
    public sealed class StoreUnit<TRecord>
        where TRecord : class
    {
        private readonly object _lock = new();
        private TRecord _data;
        private StoreFlag _flag;
        private int _version;

        public StoreUnit(StoreFlag method, TRecord data)
        {
            _data = data;
            _flag = method;
            _version = 0;
        }

        public TRecord Data
        {
            get
            {
                lock (_lock)
                    return _data;
            }
            set
            {
                lock (_lock)
                {
                    _data = value;
                    _version++;
                }
            }
        }

        public StoreFlag Flag
        {
            get
            {
                lock (_lock)
                    return _flag;
            }
            set
            {
                lock (_lock)
                {
                    _flag = value;
                    _version++;
                }
            }
        }

        /// <summary>一次性更新数据与状态（两者是一个整体，不能分开读）</summary>
        public void Set(TRecord data, StoreFlag flag)
        {
            lock (_lock)
            {
                _data = data;
                _flag = flag;
                _version++;
            }
        }

        /// <summary>对落库而言一致的一份快照</summary>
        public (TRecord Data, StoreFlag Flag, int Version) Snapshot()
        {
            lock (_lock)
                return (_data, _flag, _version);
        }

        /// <summary>
        /// 落库完成后收尾：只有在此期间没被改过（版本未变）才降级为 <see cref="StoreFlag.Cached"/>。
        /// <para>
        /// 若期间又被更新，保持脏标记，留待下一次提交 —— 否则那次更新永远不会写库。
        /// </para>
        /// </summary>
        /// <returns>true 表示已标记为已保存；false 表示期间有新的修改</returns>
        public bool TryMarkCached(int expectedVersion)
        {
            lock (_lock)
            {
                if (_version != expectedVersion)
                    return false;

                _flag = StoreFlag.Cached;
                _version++;
                return true;
            }
        }
    }

    public enum StoreFlag : byte
    {
        Cached,
        AddOrUpdate,
        Remove
    }

}
