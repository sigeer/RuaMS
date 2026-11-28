using Serilog;

namespace Application.Utility
{
    /// <summary>
    /// 批量同步队列：按 key 合并，定时或攒够一批后刷出。
    /// <para>
    /// 刷出是**可等待**的：<c>processBatch</c> 返回 <see cref="Task"/>，排队到上一次刷出之后串行执行，
    /// 失败只记日志（不能让一个批次失败把后续批次全部卡死）。
    /// </para>
    /// <para>
    /// <see cref="DiscardAndWaitAsync"/> 会等到「已经发出的批次」处理完才返回。
    /// 否则「摘除待刷数据」只能摘掉还在 map 里的，已经交给传输层的快照照样会
    /// 在登出之后到达中心服，把角色写回在线。
    /// </para>
    /// </summary>
    public class BatchSyncManager<TKey, TModel> where TKey : notnull
    {
        private readonly object _lock = new();
        private readonly Dictionary<TKey, TModel> _itemMap = new();
        private readonly Func<TModel, TKey> _keySelector;
        private readonly int _delayMs;
        private readonly int _maxBatchSize;
        private readonly Func<List<TModel>, Task> _processBatch;

        /// <summary>上一次刷出任务，保证批次串行、也用于等待「已发出的数据」落地</summary>
        private Task _lastFlushTask = Task.CompletedTask;
        private Timer? _timer;
        private bool _disposed;

        public BatchSyncManager(int delayMs, int maxBatchSize, Func<TModel, TKey> keySelector, Func<List<TModel>, Task> processBatch)
        {
            ArgumentNullException.ThrowIfNull(keySelector);
            ArgumentNullException.ThrowIfNull(processBatch);

            _delayMs = delayMs;
            _maxBatchSize = maxBatchSize;
            _keySelector = keySelector;
            _processBatch = processBatch;
        }

        public void Enqueue(TModel item)
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                var key = _keySelector(item);
                _itemMap[key] = item; // 覆盖旧数据，保留最后一次

                if (_itemMap.Count >= _maxBatchSize)
                {
                    FlushNowLocked();
                    return;
                }

                if (_timer == null)
                {
                    _timer = new Timer(_ => FlushNow(), null, _delayMs, Timeout.Infinite);
                }
            }
        }

        /// <summary>
        /// 移除某个 key 的待刷新数据（例如角色已登出，旧快照不能再覆盖中心服状态）。
        /// <para>只摘「还没刷出」的条目；已经交给传输层的那批无法取消，用 <see cref="DiscardAndWaitAsync"/>。</para>
        /// </summary>
        public void Remove(TKey key)
        {
            lock (_lock)
            {
                _itemMap.Remove(key);

                if (_itemMap.Count == 0)
                {
                    _timer?.Dispose();
                    _timer = null;
                }
            }
        }

        /// <summary>
        /// 摘掉待刷新数据，并等待**已经发出的批次**处理完。
        /// <para>
        /// 登出/切服前调用：返回之后，该 key 不会再有任何旧快照在途中，
        /// 随后发起的登出请求一定排在所有旧快照之后。
        /// </para>
        /// </summary>
        public async Task DiscardAndWaitAsync(TKey key)
        {
            Task pending;
            lock (_lock)
            {
                _itemMap.Remove(key);

                if (_itemMap.Count == 0)
                {
                    _timer?.Dispose();
                    _timer = null;
                }

                pending = _lastFlushTask;
            }

            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 刷出失败已在 FlushCoreAsync 内部记录；这里只保证「等过」这件事成立
                Log.Logger.Debug(ex, "等待批量同步落地时遇到已记录的失败");
            }
        }

        /// <summary>
        /// 清空队列并重置状态。**不等待**在途批次（用于关闭流程，
        /// 需要排空请先调用 <see cref="WaitForPendingFlushAsync"/>）。
        /// </summary>
        public void Clear()
        {
            lock (_lock)
            {
                _itemMap.Clear();
                _timer?.Dispose();
                _timer = null;
            }
        }

        /// <summary>等待所有已发出的批次处理完</summary>
        public async Task WaitForPendingFlushAsync()
        {
            Task pending;
            lock (_lock)
            {
                pending = _lastFlushTask;
            }

            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Logger.Debug(ex, "等待批量同步落地时遇到已记录的失败");
            }
        }

        /// <summary>停止接收新数据，并等待在途批次完成</summary>
        public async Task DisposeAsync()
        {
            lock (_lock)
            {
                _disposed = true;
                _timer?.Dispose();
                _timer = null;
            }

            await WaitForPendingFlushAsync().ConfigureAwait(false);
        }

        /// <summary>定时器/外部触发的刷出入口：自行加锁</summary>
        private void FlushNow()
        {
            lock (_lock)
            {
                FlushNowLocked();
            }
        }

        /// <summary>取出当前一批并排队发送。调用方必须持有 <see cref="_lock"/>。</summary>
        private void FlushNowLocked()
        {
            if (_itemMap.Count == 0)
                return;

            var itemsToFlush = new List<TModel>(_itemMap.Values);
            _itemMap.Clear();

            _timer?.Dispose();
            _timer = null;

            // 串到上一次刷出之后：保证批次按取出顺序发送，也保证登出时的「等待」能覆盖到这一批
            _lastFlushTask = _lastFlushTask.ContinueWith(
                _ => FlushCoreAsync(itemsToFlush),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }

        private async Task FlushCoreAsync(List<TModel> items)
        {
            try
            {
                await _processBatch(items).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 一个批次失败不能把后续批次一起卡死：记录后吞掉，_lastFlushTask 保持已完成状态
                Log.Logger.Error(ex, "批量同步发送失败（{Count} 条）", items.Count);
            }
        }
    }
}
