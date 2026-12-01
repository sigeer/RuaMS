using Application.Utility.Performance;
using Serilog;
using System.Diagnostics;
using System.Threading.Channels;

namespace Application.Utility.Pipeline
{
    public interface ICommandPipeline
    {
        void Start();
    }

    /// <summary>
    /// 单读者命令队列（Actor 串行执行器）。
    /// <para>
    /// 约束与保证：
    /// <list type="number">
    /// <item>不丢弃命令：队列无界，积压超过 10_000 时按梯度告警，
    /// 用来暴露「消费者被某个命令长时间阻塞」，而不是静默丢命令。</item>
    /// <item>每条命令的完成源必定结束：执行成功 → SetResult，执行抛异常 → SetException，
    /// 队列停止/关闭时未执行的命令 → SetException。调用方不会因为命令被丢弃而永久等待。</item>
    /// <item>禁止重入：命令内部再次调用 <see cref="Register(ICommand)"/> 会让单读者自锁，
    /// 检测到后直接抛 <see cref="InvalidOperationException"/>。</item>
    /// </list>
    /// </para>
    /// </summary>
    public class CommandLoop<TContext> : IAsyncDisposable, ICommandPipeline where TContext : IActorInstance<TContext>
    {
        /// <summary>积压到该长度开始告警</summary>
        private const int QueueLengthWarnThreshold = 10_000;
        /// <summary>之后每再积压这么多条再告警一次，避免刷屏</summary>
        private const int QueueLengthWarnStep = 1_000;

        private readonly TContext _context;
        private readonly Channel<QueueItem> _command;
        private readonly object _disposeLock = new();
        private readonly ActorFrame _frame;

        private Task? _runningTask;
        private Task? _disposeTask;
        private int _pendingCount;
        private int _nextWarnLength = QueueLengthWarnThreshold;
        private volatile bool _stopped;

        /// <summary>所有者层级；-1 表示不参与方向校验（例如中心服/测试）。</summary>
        public int OwnerLevel { get; }

        /// <summary>是否参与跨所有者调用方向校验。</summary>
        public bool EnforceDirection { get; }

        public CommandLoop(TContext context, int ownerLevel = -1, bool enforceDirection = false)
        {
            _context = context;
            OwnerLevel = ownerLevel;
            EnforceDirection = enforceDirection && ownerLevel >= 0;
            _frame = new ActorFrame(this, OwnerLevel, EnforceDirection);
            // 无界队列：绝不丢弃命令。积压由 WarnIfQueueBacklog 告警。
            _command = Channel.CreateUnbounded<QueueItem>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
        }

        /// <summary>当前调用是否在命令循环内部（命令中调用 Register 会自锁）</summary>
        public bool IsOnLoop => ActorContext.Current.Value is { } frame && ReferenceEquals(frame.Owner, this);

        /// <summary>待处理命令数，便于监控/测试</summary>
        public int PendingCount => Volatile.Read(ref _pendingCount);

        public void Start()
        {
            if (_stopped)
                throw new ObjectDisposedException(typeof(CommandLoop<TContext>).Name, "命令循环已停止");

            if (_runningTask != null)
                throw new InvalidOperationException("Already running");

            _runningTask = RunLoopAsync();
        }

        private async Task RunLoopAsync()
        {
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                await foreach (var item in _command.Reader.ReadAllAsync())
                {
                    Activity? activity = null;
                    var previousFrame = ActorContext.Current.Value;
                    ActorContext.Current.Value = _frame;

                    try
                    {
                        if (!item.IgnoreActivity)
                        {
                            activity = GameMetrics.ActivitySource.StartActivity("ActorActivity");
                            activity?.SetTag("ActorType", typeof(TContext).Name);
                            activity?.SetTag("Instance", _context.InstanceName);
                            activity?.SetTag("Command", item.Name);
                        }

                        // 排队等待：与执行耗时分开记录，用来区分「环饱和」和「单条命令变慢」
                        if (item.EnqueuedAt != 0)
                        {
                            GameMetrics.CommandQueueWait(_context.InstanceName, item.Name,
                                Stopwatch.GetElapsedTime(item.EnqueuedAt).TotalMilliseconds);
                        }

                        sw.Restart();

                        var result = await item.Invoker(_context);

                        item.Completion?.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        item.Completion?.TrySetException(ex);

                        Log.Logger.Error(ex.ToString());
                        activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                        activity?.AddEvent(new ActivityEvent("exception",
                            tags: new ActivityTagsCollection
                            {
                                ["exception.type"] = ex.GetType().Name,
                                ["exception.message"] = ex.Message,
                                ["exception.stacktrace"] = ex.StackTrace ?? ""
                            }));
                    }
                    finally
                    {
                        ActorContext.Current.Value = previousFrame;

                        if (Interlocked.Decrement(ref _pendingCount) < QueueLengthWarnThreshold)
                            Volatile.Write(ref _nextWarnLength, QueueLengthWarnThreshold);

                        sw.Stop();
                        GameMetrics.GameTick(_context.InstanceName, sw.Elapsed.TotalMilliseconds);
                        activity?.Dispose();
                        activity = null;
                    }
                }
            }
            catch (Exception ex)
            {
                // 读取/调度本身失败（极少数情况）：先让残留命令的调用方拿到异常，再向上抛
                Log.Logger.Error(ex, "命令队列读取失败");
                FaultPendingCommands(ex);
                throw;
            }
        }

        /// <summary>
        /// 投递命令并等待执行完成。<see cref="ICommand"/> 不是 <see cref="ICommand{TContext}"/> /
        /// <see cref="IAsyncCommand{TContext}"/> 时视为空操作（保持原有行为）。
        /// <para>只允许同一所有者内部或祖先→后代方向；后代→祖先/同辈请用 <see cref="Post(ICommand)"/>。</para>
        /// </summary>
        public Task Register(ICommand command)
        {
            ArgumentNullException.ThrowIfNull(command);

            return RegisterCore(command.Name, command is IIgnoreActivityCommand, ctx => ExecuteCommandAsync(ctx, command));
        }

        /// <summary>投递一个带返回值的异步命令</summary>
        public async Task<T> Register<T>(Func<TContext, Task<T>> action, string? name = null)
        {
            ArgumentNullException.ThrowIfNull(action);

            var result = await RegisterCore(name ?? action.Method.Name, false, async ctx => await action(ctx));
            return (T)result!;
        }

        /// <summary>投递一个带返回值的同步命令</summary>
        public async Task<T> Register<T>(Func<TContext, T> action, string? name = null)
        {
            ArgumentNullException.ThrowIfNull(action);

            var result = await RegisterCore(name ?? action.Method.Name, false, ctx => Task.FromResult<object?>(action(ctx)));
            return (T)result!;
        }

        /// <summary>
        /// 投递命令，不等待完成。用于后代→祖先/同辈，或调用方不需要结果的场景。
        /// </summary>
        public void Post(ICommand command)
        {
            ArgumentNullException.ThrowIfNull(command);

            PostCore(command.Name, command is IIgnoreActivityCommand, ctx => ExecuteCommandAsync(ctx, command));
        }

        /// <summary>投递同步委托，不等待完成。</summary>
        public void Post(Action<TContext> action)
        {
            ArgumentNullException.ThrowIfNull(action);

            PostCore(action.Method.Name, false, ctx =>
            {
                action(ctx);
                return Task.FromResult<object?>(null);
            });
        }

        /// <summary>投递异步委托，不等待完成。</summary>
        public void Post(Func<TContext, Task> action)
        {
            ArgumentNullException.ThrowIfNull(action);

            PostCore(action.Method.Name, false, async ctx =>
            {
                await action(ctx);
                return null;
            });
        }

        private async Task<object?> RegisterCore(string? name, bool ignoreActivity, Func<TContext, Task<object?>> invoker)
        {
            if (_stopped)
                throw new ObjectDisposedException(typeof(CommandLoop<TContext>).Name, "命令循环已停止，无法接收新命令");

            // 同一所有者内部：直接在调用栈上执行，绝不入队。
            // 单读者若把命令排到自己后面再等待，会永久自锁。
            if (IsOnLoop)
            {
                return await invoker(_context);
            }

            WarnIfCrossOwnerAwait(name);

            // 异步延续不内联到命令循环线程上，避免调用方的后续逻辑占用循环
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);

            if (!TryWrite(name, ignoreActivity, invoker, tcs))
            {
                // 无界队列只有「已关闭」才会写失败
                throw new ObjectDisposedException(typeof(CommandLoop<TContext>).Name, "命令循环已停止，无法接收新命令");
            }

            return await tcs.Task;
        }

        private void PostCore(string? name, bool ignoreActivity, Func<TContext, Task<object?>> invoker)
        {
            if (!TryWrite(name, ignoreActivity, invoker, null))
            {
                Log.Logger.Debug("命令循环已停止，Post 被丢弃：Actor={Actor}, Command={Command}", typeof(TContext).Name, name);
            }
        }

        private bool TryWrite(string? name, bool ignoreActivity, Func<TContext, Task<object?>> invoker, TaskCompletionSource<object?>? completion)
        {
            if (_stopped)
                return false;

            if (!_command.Writer.TryWrite(new QueueItem(name, ignoreActivity, invoker, completion, Stopwatch.GetTimestamp())))
                return false;

            var pending = Interlocked.Increment(ref _pendingCount);
            GameMetrics.ActorQueueDepth(typeof(TContext).Name, pending);
            WarnIfQueueBacklog(pending);
            return true;
        }

        /// <summary>
        /// 拒绝"后代→祖先/同辈"的 awaited Send：这类等待边会让等待图成环。
        /// 调用方应改用 <see cref="Post(ICommand)"/>。
        /// </summary>
        private void WarnIfCrossOwnerAwait(string? name)
        {
            if (!EnforceDirection)
                return;

            var frame = ActorContext.Current.Value;
            if (frame == null || !frame.EnforceDirection || ReferenceEquals(frame.Owner, this))
                return;

            // 目标层级高于调用方：目标在后代方向，允许等待
            if (OwnerLevel > frame.Level)
                return;

            throw new InvalidOperationException(
                $"跨所有者 await Send 被拒绝：{frame.Owner.GetType().Name}(L{frame.Level}) -> " +
                $"{typeof(TContext).Name}(L{OwnerLevel})，命令={name}。后代→祖先/同辈请改用 Post。");
        }

        private static async Task<object?> ExecuteCommandAsync(TContext ctx, ICommand command)
        {
            switch (command)
            {
                case IAsyncCommand<TContext> asyncCommand:
                    await asyncCommand.Execute(ctx);
                    break;
                case ICommand<TContext> syncCommand:
                    syncCommand.Execute(ctx);
                    break;
            }

            return null;
        }

        private void WarnIfQueueBacklog(int count)
        {
            if (count < QueueLengthWarnThreshold)
                return;

            var observed = Volatile.Read(ref _nextWarnLength);
            if (count < observed)
                return;

            if (Interlocked.CompareExchange(ref _nextWarnLength, count + QueueLengthWarnStep, observed) != observed)
                return;

            Log.Logger.Warning(
                "命令队列积压：Actor={Actor}, 待处理命令数={Count}。消费者可能被某个命令长时间阻塞。",
                typeof(TContext).Name, count);
        }

        /// <summary>让队列中尚未执行的命令的等待者立即失败，避免永久挂起</summary>
        private void FaultPendingCommands(Exception cause)
        {
            while (_command.Reader.TryRead(out var item))
            {
                Interlocked.Decrement(ref _pendingCount);

                item.Completion?.TrySetException(
                    new InvalidOperationException("命令循环已停止，该命令未被处理", cause));
            }
        }

        public ValueTask DisposeAsync()
        {
            lock (_disposeLock)
            {
                _disposeTask ??= DisposeCoreAsync();
            }

            return new ValueTask(_disposeTask);
        }

        private async Task DisposeCoreAsync()
        {
            _stopped = true;

            // 允许已入队的命令继续执行完
            _command.Writer.TryComplete();

            if (_runningTask == null)
            {
                // 从未 Start：残留命令不会有人处理
                FaultPendingCommands(new ObjectDisposedException(typeof(CommandLoop<TContext>).Name));
                return;
            }

            try
            {
                await _runningTask;
            }
            finally
            {
                _runningTask = null;
                // 正常路径上队列已被排空；异常退出时兜底
                FaultPendingCommands(new ObjectDisposedException(typeof(CommandLoop<TContext>).Name));
            }
        }

        private readonly struct QueueItem
        {
            public QueueItem(string? name, bool ignoreActivity, Func<TContext, Task<object?>> invoker, TaskCompletionSource<object?>? completion, long enqueuedAt)
            {
                Name = name;
                IgnoreActivity = ignoreActivity;
                Invoker = invoker;
                Completion = completion;
                EnqueuedAt = enqueuedAt;
            }

            public string? Name { get; }
            public bool IgnoreActivity { get; }
            public Func<TContext, Task<object?>> Invoker { get; }
            public TaskCompletionSource<object?>? Completion { get; }
            /// <summary>入队时刻（<see cref="Stopwatch.GetTimestamp"/>），用于计算排队等待时间</summary>
            public long EnqueuedAt { get; }
        }
    }
}
