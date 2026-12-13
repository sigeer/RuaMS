using Serilog;

namespace Application.Utility.Pipeline;

/// <summary>
/// 启动一段「会等待外部输入」的异步逻辑（典型是脚本对话要等玩家回包），
/// 但**不**让当前命令循环 await 它。
/// <para>
/// 回包本身由同一个单读者命令循环处理；如果在循环里 await 对话，循环被占住，
/// 回包命令永远排不上队，形成自锁。
/// </para>
/// <para>
/// 实现要点：<see cref="Start"/> 同步调用 <paramref name="action"/> 直到它遇到第一个未完成的
/// await。因此对话的「占锁 / 判重」（如 <c>c.NPCConversationManager = talk</c>）仍然在
/// 调用线程上、由命令循环串行执行，不会出现两个对话同时通过检查的竞态。
/// 同时把 <see cref="ActorContext"/> 置空后再调用，使脱离出去的续体不会误判自己仍在循环内
/// ——否则它对同一所有者的 <c>Send</c> 会就地执行，绕过串行化。
/// </para>
/// </summary>
public static class ActorDetach
{
    /// <summary>
    /// 在当前线程上同步启动，返回底层任务（调用方不得 await 它，只用于观察完成状态）。
    /// 异常不会向外抛，失败时记日志。
    /// </summary>
    public static Task Start(Func<Task> action, string name)
    {
        ArgumentNullException.ThrowIfNull(action);

        var previousFrame = ActorContext.Current.Value;
        // 清空帧：action 内部及它之后的所有续体都不再被视为「在命令循环内」。
        ActorContext.Current.Value = null;
        try
        {
            var task = action();
            if (task.IsFaulted)
            {
                Log.Logger.Error(task.Exception!.GetBaseException(), "异步逻辑失败：{Name}", name);
            }
            else if (!task.IsCompleted)
            {
                _ = task.ContinueWith(
                    t => Log.Logger.Error(t.Exception!.GetBaseException(), "异步逻辑失败：{Name}", name),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            return task;
        }
        catch (Exception ex)
        {
            Log.Logger.Error(ex, "异步逻辑启动失败：{Name}", name);
            return Task.CompletedTask;
        }
        finally
        {
            // 只恢复调用方自己的执行上下文；已启动任务的续体已捕获空帧。
            ActorContext.Current.Value = previousFrame;
        }
    }

    /// <summary>同步启动，不等待完成。</summary>
    public static void Forget(Func<Task> action, string name)
    {
        _ = Start(action, name);
    }
}
