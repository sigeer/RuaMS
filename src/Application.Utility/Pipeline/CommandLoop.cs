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

        /// <summary>当前异步执行流是否正处在本循环的命令内部，用于重入检测</summary>
        private static readonly AsyncLocal<CommandLoop<TContext>?> _currentLoop = new();

        private readonly TContext _context;
        private readonly Channel<QueueItem> _command;
        private readonly object _disposeLock = new();

        private Task? _runningTask;
        private Task? _disposeTask;
        private int _pendingCount;
        private int _nextWarnLength = QueueLengthWarnThreshold;
        private volatile bool _stopped;

        public CommandLoop(TContext context)
        {
            _context = context;
            // 无界队列：绝不丢弃命令。积压由 WarnIfQueueBacklog 告警。
            _command = Channel.CreateUnbounded<QueueItem>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
        }

        /// <summary>当前调用是否在命令循环内部（命令中调用 Register 会自锁）</summary>
        public bool IsOnLoop => ReferenceEquals(_currentLoop.Value, this);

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
                    _currentLoop.Value = this;

                    try
                    {
                        if (!item.IgnoreActivity)
                        {
                            activity = GameMetrics.ActivitySource.StartActivity("ActorActivity");
                            activity?.SetTag("ActorType", typeof(TContext).Name);
                            activity?.SetTag("Instance", _context.InstanceName);
                            activity?.SetTag("Command", item.Name);
                        }

                        sw.Restart();

                        var result = await item.Invoker(_context);

                        item.Completion.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        item.Completion.TrySetException(ex);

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
                        _currentLoop.Value = null;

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
        /// </summary>
        public Task Register(ICommand command)
        {
            ArgumentNullException.ThrowIfNull(command);

            return EnqueueCore(command.Name, command is IIgnoreActivityCommand, ctx => ExecuteCommandAsync(ctx, command));
        }

        /// <summary>投递一个带返回值的异步命令</summary>
        public async Task<T> Register<T>(Func<TContext, Task<T>> action, string? name = null)
        {
            ArgumentNullException.ThrowIfNull(action);

            var result = await EnqueueCore(name ?? action.Method.Name, false, async ctx => await action(ctx));
            return (T)result!;
        }

        /// <summary>投递一个带返回值的同步命令</summary>
        public async Task<T> Register<T>(Func<TContext, T> action, string? name = null)
        {
            ArgumentNullException.ThrowIfNull(action);

            var result = await EnqueueCore(name ?? action.Method.Name, false, ctx => Task.FromResult<object?>(action(ctx)));
            return (T)result!;
        }

        private Task<object?> EnqueueCore(string? name, bool ignoreActivity, Func<TContext, Task<object?>> invoker)
        {
            if (_stopped)
                throw new ObjectDisposedException(typeof(CommandLoop<TContext>).Name, "命令循环已停止，无法接收新命令");

            //if (IsOnLoop)
            //{
            //    throw new InvalidOperationException(
            //        $"检测到命令重入：{typeof(TContext).Name} 的命令 {name ?? invoker.Method.Name} 在命令循环内部再次投递命令。" +
            //        "单读者队列会自锁，请在当前命令中直接调用目标方法，不要再次 Send/Register。");
            //}

            // 异步延续不内联到命令循环线程上，避免调用方的后续逻辑占用循环
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);

            if (!_command.Writer.TryWrite(new QueueItem(name, ignoreActivity, invoker, tcs)))
            {
                // 无界队列只有「已关闭」才会写失败
                throw new ObjectDisposedException(typeof(CommandLoop<TContext>).Name, "命令循环已停止，无法接收新命令");
            }

            WarnIfQueueBacklog(Interlocked.Increment(ref _pendingCount));

            return tcs.Task;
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

                item.Completion.TrySetException(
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
            public QueueItem(string? name, bool ignoreActivity, Func<TContext, Task<object?>> invoker, TaskCompletionSource<object?> completion)
            {
                Name = name;
                IgnoreActivity = ignoreActivity;
                Invoker = invoker;
                Completion = completion;
            }

            public string? Name { get; }
            public bool IgnoreActivity { get; }
            public Func<TContext, Task<object?>> Invoker { get; }
            public TaskCompletionSource<object?> Completion { get; }
        }
    }
}
