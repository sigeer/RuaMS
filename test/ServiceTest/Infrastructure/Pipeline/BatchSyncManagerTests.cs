using Application.Utility;

namespace ServiceTest.Infrastructure.Pipeline;

/// <summary>
/// 批量同步队列的刷出与摘除语义。
/// <para>
/// 关键不变量：刷出是<b>可等待</b>的，且 <c>DiscardAndWaitAsync</c> 返回之后，
/// 该 key 不会再有旧快照在途中 —— 登出请求才能确定排在所有旧快照之后。
/// </para>
/// </summary>
public class BatchSyncManagerTests
{
    sealed class Item
    {
        public Item(int id)
        {
            Id = id;
        }

        public int Id { get; }
    }

    [Test]
    public async Task Remove_PreventsPendingItemFromBeingFlushed()
    {
        var flushed = new List<int>();
        var flushedOnce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var manager = new BatchSyncManager<int, Item>(50, 100, x => x.Id, list =>
        {
            lock (flushed)
            {
                flushed.AddRange(list.Select(x => x.Id));
            }

            flushedOnce.TrySetResult();
            return Task.CompletedTask;
        });

        manager.Enqueue(new Item(1));
        manager.Enqueue(new Item(2));
        manager.Remove(1);

        await flushedOnce.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(flushed, Is.EqualTo(new[] { 2 }));
    }

    [Test]
    public async Task Remove_AllItems_CancelsPendingFlush()
    {
        var flushed = false;

        var manager = new BatchSyncManager<int, Item>(50, 100, x => x.Id, _ =>
        {
            flushed = true;
            return Task.CompletedTask;
        });

        manager.Enqueue(new Item(1));
        manager.Remove(1);

        await Task.Delay(200);

        Assert.That(flushed, Is.False);
    }

    /// <summary>
    /// 核心回归：刷出已经开始（已离开 map、交给传输层），此时 DiscardAndWaitAsync 必须等它落地，
    /// 否则登出会抢在旧快照之前到达中心服。
    /// </summary>
    [Test]
    public async Task DiscardAndWait_waits_for_in_flight_flush()
    {
        var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFlush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        var manager = new BatchSyncManager<int, Item>(10, 100, x => x.Id, async list =>
        {
            flushStarted.TrySetResult();
            // 模拟慢速 gRPC：未放行前一直占着这批数据
            await releaseFlush.Task.ConfigureAwait(false);
            lock (order)
            {
                order.Add($"flush:{list.Count}");
            }
        });

        // 攒满一批触发立即刷出；此时刷出已脱离 map
        for (int i = 1; i <= 100; i++)
        {
            manager.Enqueue(new Item(i));
        }

        await flushStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 摘除并等待：还没放行之前不该完成
        var discard = manager.DiscardAndWaitAsync(1);
        await Task.Delay(100);
        Assert.That(discard.IsCompleted, Is.False,
            "DiscardAndWaitAsync 必须等到在途批次落地，不能立刻返回");

        releaseFlush.TrySetResult();
        await discard.WaitAsync(TimeSpan.FromSeconds(5));

        lock (order)
        {
            order.Add("discard-returned");
        }

        // 批次的副作用必须在「登出」之前完成
        Assert.That(order, Is.EqualTo(new[] { "flush:100", "discard-returned" }));
    }

    [Test]
    public async Task Flush_failure_does_not_block_later_batches()
    {
        var calls = 0;
        var secondFlushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var manager = new BatchSyncManager<int, Item>(10, 1, x => x.Id, _ =>
        {
            var n = Interlocked.Increment(ref calls);
            if (n == 1)
                throw new InvalidOperationException("模拟发送失败");

            secondFlushed.TrySetResult();
            return Task.CompletedTask;
        });

        manager.Enqueue(new Item(1));   // 第一批，抛异常
        await Task.Delay(50);
        manager.Enqueue(new Item(2));   // 第二批，必须照常发出

        await secondFlushed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task Batches_are_flushed_in_order()
    {
        var order = new List<int>();

        var manager = new BatchSyncManager<int, Item>(10, 1, x => x.Id, async list =>
        {
            // 故意让先发的慢：串行化后仍然必须按发出顺序落实
            await Task.Delay(list[0].Id == 1 ? 80 : 1).ConfigureAwait(false);
            lock (order)
            {
                order.Add(list[0].Id);
            }
        });

        manager.Enqueue(new Item(1));
        manager.Enqueue(new Item(2));

        await manager.WaitForPendingFlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(order, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public async Task Enqueue_after_dispose_is_ignored()
    {
        var flushed = 0;

        var manager = new BatchSyncManager<int, Item>(10, 100, x => x.Id, _ =>
        {
            Interlocked.Increment(ref flushed);
            return Task.CompletedTask;
        });

        await manager.DisposeAsync();
        manager.Enqueue(new Item(1));

        await Task.Delay(150);

        Assert.That(flushed, Is.Zero);
    }
}
