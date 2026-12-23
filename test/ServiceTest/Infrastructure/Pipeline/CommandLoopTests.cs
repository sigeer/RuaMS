using Application.Utility.Pipeline;

namespace ServiceTest.Infrastructure.Pipeline;

/// <summary>
/// <see cref="CommandLoop{TContext}"/> 的地基行为：
/// 不丢命令、完成源必达、命令异常不影响后续命令、禁止重入、停止时不留悬挂等待者。
/// 这里只测队列本身，不涉及任何服务器全局状态。
/// </summary>
public class CommandLoopTests
{
    sealed class TestActor : IActorInstance<TestActor>
    {
        public TestActor(int ownerLevel = -1, bool enforceDirection = false)
        {
            CommandLoop = new CommandLoop<TestActor>(this, ownerLevel, enforceDirection);
        }

        public CommandLoop<TestActor> CommandLoop { get; }

        public string InstanceName => "TestActor";

        public Task Send(ICommand command) => CommandLoop.Register(command);

        public Task Send(Func<TestActor, Task> action) => CommandLoop.Register(new AsyncCommand(action));

        public Task Send(Action<TestActor> action) => CommandLoop.Register(new SyncCommand(action));

        public void Post(ICommand command) => CommandLoop.Post(command);

        public void Post(Func<TestActor, Task> action) => CommandLoop.Post(new AsyncCommand(action));

        public void Post(Action<TestActor> action) => CommandLoop.Post(new SyncCommand(action));

        sealed class AsyncCommand : IAsyncCommand<TestActor>
        {
            readonly Func<TestActor, Task> _action;

            public AsyncCommand(Func<TestActor, Task> action)
            {
                _action = action;
            }

            public string? Name => nameof(AsyncCommand);

            public Task Execute(TestActor ctx) => _action(ctx);
        }

        sealed class SyncCommand : ICommand<TestActor>
        {
            readonly Action<TestActor> _action;

            public SyncCommand(Action<TestActor> action)
            {
                _action = action;
            }

            public string? Name => nameof(SyncCommand);

            public void Execute(TestActor ctx) => _action(ctx);
        }
    }

    [Test]
    public async Task Register_ExecutesInOrder_AndReturnsResult()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            var order = new List<int>();

            var first = actor.CommandLoop.Register(async _ =>
            {
                await Task.Yield();
                order.Add(1);
                return 10;
            });

            var second = actor.CommandLoop.Register(_ =>
            {
                order.Add(2);
                return 20;
            });

            Assert.That(await first, Is.EqualTo(10));
            Assert.That(await second, Is.EqualTo(20));
            Assert.That(order, Is.EqualTo(new[] { 1, 2 }));
            Assert.That(actor.CommandLoop.PendingCount, Is.EqualTo(0));
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Send_Commands_Execute()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            int syncCount = 0;
            int asyncCount = 0;

            await actor.Send(_ => syncCount++);
            await actor.Send(async _ =>
            {
                await Task.Yield();
                asyncCount++;
            });

            Assert.That(syncCount, Is.EqualTo(1));
            Assert.That(asyncCount, Is.EqualTo(1));
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    static async Task<TException> ExpectAsync<TException>(Func<Task> action) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException ex)
        {
            return ex;
        }

        Assert.Fail($"期望抛出 {typeof(TException).Name}，但调用正常完成");
        return null!;
    }

    [Test]
    public async Task CommandException_FaultsCaller_AndLoopContinues()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            var ex = await ExpectAsync<InvalidOperationException>(async () =>
                await actor.CommandLoop.Register<int>(async _ =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("boom");
                }));

            Assert.That(ex.Message, Is.EqualTo("boom"));

            // 失败的命令不能把循环带走
            var after = await actor.CommandLoop.Register(_ => 42);
            Assert.That(after, Is.EqualTo(42));
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Register_FromSameOwner_RunsInline_NoDeadlock()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            // 若同 owner 的 Register 仍然入队再等待，单读者会等排在自己后面的命令，永久挂起
            var result = await actor.CommandLoop.Register<int>(async _ =>
            {
                return await actor.CommandLoop.Register(_ => 7).WaitAsync(TimeSpan.FromSeconds(5));
            });

            Assert.That(result, Is.EqualTo(7));
            Assert.That(actor.CommandLoop.PendingCount, Is.EqualTo(0));
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Send_AncestorToDescendant_IsAllowed()
    {
        var parent = new TestActor(ownerLevel: 0, enforceDirection: true);
        var child = new TestActor(ownerLevel: 1, enforceDirection: true);
        parent.CommandLoop.Start();
        child.CommandLoop.Start();

        try
        {
            var value = await parent.CommandLoop.Register<int>(async _ =>
            {
                return await child.CommandLoop.Register(_ => 5).WaitAsync(TimeSpan.FromSeconds(5));
            });

            Assert.That(value, Is.EqualTo(5));
        }
        finally
        {
            await parent.CommandLoop.DisposeAsync();
            await child.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Send_DescendantToAncestor_Throws()
    {
        var parent = new TestActor(ownerLevel: 0, enforceDirection: true);
        var child = new TestActor(ownerLevel: 1, enforceDirection: true);
        parent.CommandLoop.Start();
        child.CommandLoop.Start();

        try
        {
            var ex = await ExpectAsync<InvalidOperationException>(() =>
                child.CommandLoop.Register<int>(async _ =>
                {
                    return await parent.CommandLoop.Register(_ => 1);
                }));

            Assert.That(ex.Message, Does.Contain("Post"));
        }
        finally
        {
            await parent.CommandLoop.DisposeAsync();
            await child.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Send_Sibling_Throws()
    {
        var left = new TestActor(ownerLevel: 1, enforceDirection: true);
        var right = new TestActor(ownerLevel: 1, enforceDirection: true);
        left.CommandLoop.Start();
        right.CommandLoop.Start();

        try
        {
            var ex = await ExpectAsync<InvalidOperationException>(() =>
                left.CommandLoop.Register<int>(async _ =>
                {
                    return await right.CommandLoop.Register(_ => 1);
                }));

            Assert.That(ex.Message, Does.Contain("Post"));
        }
        finally
        {
            await left.CommandLoop.DisposeAsync();
            await right.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Post_FromDescendant_IsDelivered()
    {
        var parent = new TestActor(ownerLevel: 0, enforceDirection: true);
        var child = new TestActor(ownerLevel: 1, enforceDirection: true);
        parent.CommandLoop.Start();
        child.CommandLoop.Start();

        try
        {
            var delivered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            await child.CommandLoop.Register(_ =>
            {
                // 后代 → 祖先只能投递，不能等待
                parent.Post(_ => delivered.TrySetResult(1));
                return 0;
            });

            Assert.That(await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.EqualTo(1));
        }
        finally
        {
            await parent.CommandLoop.DisposeAsync();
            await child.CommandLoop.DisposeAsync();
        }
    }

    /// <summary>
    /// 回归：频道定时任务在频道命令（L1）里先 await 自己的业务逻辑，再向后代/祖先方向投递。
    /// 这正是 PlayerShopTask → InvokeSyncPlayerShopCommand 崩溃的形态：
    /// 频道(L1) 里 await 节点(L0) 的 Send 会抛「跨所有者 await Send 被拒绝」，改用 Post 后必须正常送达。
    /// </summary>
    [Test]
    public async Task Post_FromDescendantAfterAwait_DoesNotThrow_AndIsDelivered()
    {
        var node = new TestActor(ownerLevel: 0, enforceDirection: true);
        var channel = new TestActor(ownerLevel: 1, enforceDirection: true);
        node.CommandLoop.Start();
        channel.CommandLoop.Start();

        try
        {
            var delivered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            // 频道命令：先做一段自己的异步工作（模拟 CheckExpired），再向节点投递
            await channel.CommandLoop.Register<int>(async _ =>
            {
                await Task.Yield();

                node.Post(_ => delivered.TrySetResult(7));
                return 0;
            });

            Assert.That(await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.EqualTo(7));

            // 同形态用 Send 必须被拒绝，且异常信息给出 Post 的修复指引
            var ex = await ExpectAsync<InvalidOperationException>(() =>
                channel.CommandLoop.Register<int>(async _ =>
                {
                    await Task.Yield();
                    return await node.CommandLoop.Register(_ => 1);
                }));

            Assert.That(ex.Message, Does.Contain("Post"));
        }
        finally
        {
            await node.CommandLoop.DisposeAsync();
            await channel.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task IsOnLoop_IsTrueInsideCommandOnly()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            bool? inside = null;
            await actor.CommandLoop.Register(_ =>
            {
                inside = actor.CommandLoop.IsOnLoop;
                return 0;
            });

            Assert.That(inside, Is.True);
            Assert.That(actor.CommandLoop.IsOnLoop, Is.False);
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Queue_DoesNotDropCommands()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        try
        {
            var blockerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var blocker = actor.CommandLoop.Register(async _ =>
            {
                blockerStarted.SetResult();
                await gate.Task;
                return 0;
            });

            await blockerStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // 旧实现是 100_000 容量的 DropOldest：超出的命令会被静默丢弃，且其等待者永久挂起。
            const int count = 100_001;
            var tasks = new List<Task<int>>(count);
            for (int i = 0; i < count; i++)
            {
                tasks.Add(actor.CommandLoop.Register(_ => 0));
            }

            gate.SetResult();

            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60));

            Assert.That(await blocker, Is.EqualTo(0));
            Assert.That(tasks.All(x => x.IsCompletedSuccessfully), Is.True);
            Assert.That(actor.CommandLoop.PendingCount, Is.EqualTo(0));
        }
        finally
        {
            await actor.CommandLoop.DisposeAsync();
        }
    }

    [Test]
    public async Task Dispose_DrainsQueuedCommands()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();

        var executed = 0;
        await actor.CommandLoop.Register(_ => executed = 1);

        await actor.CommandLoop.DisposeAsync();

        Assert.That(executed, Is.EqualTo(1));
    }

    [Test]
    public async Task Dispose_WithoutStart_FaultsPendingCommands()
    {
        var actor = new TestActor();

        var pending = actor.CommandLoop.Register(_ => 1);

        await actor.CommandLoop.DisposeAsync();

        var ex = await ExpectAsync<InvalidOperationException>(async () => await pending);
        Assert.That(ex.Message, Does.Contain("命令循环已停止"));
    }

    [Test]
    public async Task Register_AfterDispose_Throws_InsteadOfHanging()
    {
        var actor = new TestActor();
        actor.CommandLoop.Start();
        await actor.CommandLoop.DisposeAsync();

        await ExpectAsync<ObjectDisposedException>(async () => await actor.CommandLoop.Register(_ => 1));
    }
}
