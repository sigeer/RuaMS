using Application.Utility.Pipeline;

namespace ServiceTest.Infrastructure.Pipeline;

/// <summary>
/// <see cref="ActorDetach"/> 的地基行为：同步前缀留在调用线程、后续续体脱离循环、
/// 失败不外抛。这些都不涉及服务器全局状态。
/// </summary>
public class ActorDetachTests
{
    sealed class TestActor : IActorInstance<TestActor>
    {
        public TestActor()
        {
            CommandLoop = new CommandLoop<TestActor>(this, ownerLevel: 1, enforceDirection: true);
        }

        public CommandLoop<TestActor> CommandLoop { get; }
        public string InstanceName => "TestActor";
        public Task Send(ICommand command) => CommandLoop.Register(command);
        public Task Send(Func<TestActor, Task> action) => CommandLoop.Register(async _ => await action(this));
        public Task Send(Action<TestActor> action) => CommandLoop.Register<int>(_ => { action(this); return 0; });
        public void Post(ICommand command) => CommandLoop.Post(command);
        public void Post(Func<TestActor, Task> action) => CommandLoop.Post(_ => action(this));
        public void Post(Action<TestActor> action) => CommandLoop.Post(_ => action(this));
    }

    [Test]
    public async Task Start_RunsSyncPrefixBeforeFirstAwait_OnCallerThread()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            var syncDone = false;
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            await actor.CommandLoop.Register(_ =>
            {
                ActorDetach.Forget(async () =>
                {
                    // 第一个 await 之前：仍应同步执行（占锁等需要串行的逻辑放在这里）
                    syncDone = true;
                    await Task.Yield();
                    resumed.TrySetResult();
                }, "test");

                // Start 返回时同步前缀必须已经跑完
                Assert.That(syncDone, Is.True);

                return Task.CompletedTask;
            });

            await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Start_ContinuationNoLongerSeesLoopFrame()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            bool? insideBeforeAwait = null;
            bool? insideAfterAwait = null;
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            await actor.CommandLoop.Register(_ =>
            {
                Assert.That(actor.CommandLoop.IsOnLoop, Is.True);

                ActorDetach.Forget(async () =>
                {
                    insideBeforeAwait = actor.CommandLoop.IsOnLoop;
                    await Task.Yield();
                    insideAfterAwait = actor.CommandLoop.IsOnLoop;
                    resumed.TrySetResult();
                }, "test");

                return Task.CompletedTask;
            });

            await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 脱离出去后不应再被当成循环内，否则对同所有者 Send 会就地执行、绕过串行化
            Assert.That(insideBeforeAwait, Is.False);
            Assert.That(insideAfterAwait, Is.False);
            Assert.That(actor.CommandLoop.IsOnLoop, Is.False);
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Start_DoesNotBlockLoop_AndLoopKeepsDraining()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var detachedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            // 模拟对话：进入后一直等待「玩家回包」（gate）
            await actor.CommandLoop.Register(_ =>
            {
                ActorDetach.Forget(async () =>
                {
                    detachedStarted.SetResult();
                    await gate.Task;
                }, "conversation");
                return Task.CompletedTask;
            });

            await detachedStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 循环没有被对话占住：后续命令仍能执行
            var after = await actor.CommandLoop.Register(_ => 42).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(after, Is.EqualTo(42));

            gate.SetResult();
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Start_FaultDoesNotThrow_AndIsObserved()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            // 脱离后的异常不能冒泡回循环，也不能把循环带走
            await actor.CommandLoop.Register(_ =>
            {
                ActorDetach.Forget(async () =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("boom");
                }, "faulting");
                return Task.CompletedTask;
            });

            var after = await actor.CommandLoop.Register(_ => 7).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(after, Is.EqualTo(7));
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }
}
