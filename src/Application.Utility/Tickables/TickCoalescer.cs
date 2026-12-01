namespace Application.Utility.Tickables
{
    /// <summary>
    /// 把高频 tick 请求合并成「至多一条已排队/正在执行的命令」，保证 tick 命令不会堆积。
    /// <para>
    /// 语义：
    /// <list type="bullet">
    /// <item><see cref="Request"/> 只让第一个调用方投递命令，之后到达的 tick 仅更新待执行时间；</item>
    /// <item>命令执行时取用最新时间，慢 tick 不会拿着投递时刻的旧时间去跑；</item>
    /// <item>执行期间到达的 tick 不补投，随下一次定时 tick 一起执行。</item>
    /// </list>
    /// tick 源是周期性的，被合并的那一次由下一轮覆盖；队列因此不会随慢 tick 无限堆积。
    /// </para>
    /// </summary>
    public sealed class TickCoalescer
    {
        /// <summary>没有待执行 tick 时的哨兵值（服务器时间是毫秒时间戳，不会为负）</summary>
        public const long NoPending = -1;

        private long _pendingNow = NoPending;
        private int _scheduled;

        /// <summary>
        /// 登记一次 tick 请求。
        /// </summary>
        /// <returns>
        /// true 表示当前没有已排队/正在执行的命令，调用方应投递命令；
        /// false 表示请求已被合并，由已有命令负责执行（或由下一轮定时 tick 覆盖）。
        /// </returns>
        public bool Request(long now)
        {
            Volatile.Write(ref _pendingNow, now);
            return Interlocked.CompareExchange(ref _scheduled, 1, 0) == 0;
        }

        /// <summary>命令开头调用：取出并清空待执行时间；没有待执行 tick 时返回 <see cref="NoPending"/>。</summary>
        public long Take() => Interlocked.Exchange(ref _pendingNow, NoPending);

        /// <summary>
        /// 命令结束时调用（务必放在 finally 中），解除「已有命令」标记，允许下一轮投递。
        /// </summary>
        public void Complete() => Volatile.Write(ref _scheduled, 0);
    }
}