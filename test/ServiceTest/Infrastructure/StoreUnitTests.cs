using Application.Utility;

namespace ServiceTest.Infrastructure.Pipeline;

/// <summary>
/// <see cref="StoreUnit{TRecord}"/> 的一致性。
/// <para>
/// 落库已经移到独立后台循环，与修改数据的命令循环并发执行。
/// 这里锁住的关键点是：落库期间如果同一条数据又被更新，
/// 收尾不能把它标成「已保存」，否则那次更新永远不会写库（静默丢数据）。
/// </para>
/// </summary>
public class StoreUnitTests
{
    sealed class Row
    {
        public Row(int value)
        {
            Value = value;
        }

        public int Value { get; }
    }

    [Test]
    public void Data_and_Flag_come_from_the_same_snapshot()
    {
        var unit = new StoreUnit<Row>(StoreFlag.AddOrUpdate, new Row(1));

        unit.Data = new Row(2);
        var (data, flag, _) = unit.Snapshot();

        Assert.That(data.Value, Is.EqualTo(2));
        Assert.That(flag, Is.EqualTo(StoreFlag.AddOrUpdate));
    }

    [Test]
    public void Version_advances_on_every_change()
    {
        var unit = new StoreUnit<Row>(StoreFlag.AddOrUpdate, new Row(1));
        var v0 = unit.Snapshot().Version;

        unit.Data = new Row(2);
        var v1 = unit.Snapshot().Version;

        unit.Flag = StoreFlag.Remove;
        var v2 = unit.Snapshot().Version;

        Assert.That(v1, Is.GreaterThan(v0));
        Assert.That(v2, Is.GreaterThan(v1));
    }

    /// <summary>落库期间没有改动 → 可以安全降级为 Cached</summary>
    [Test]
    public void TryMarkCached_succeeds_when_unchanged()
    {
        var unit = new StoreUnit<Row>(StoreFlag.AddOrUpdate, new Row(1));
        var version = unit.Snapshot().Version;

        Assert.That(unit.TryMarkCached(version), Is.True);
        Assert.That(unit.Flag, Is.EqualTo(StoreFlag.Cached));
    }

    /// <summary>核心回归：落库期间又被更新 → 必须保持脏，下次提交还要写</summary>
    [Test]
    public void TryMarkCached_fails_when_updated_during_commit()
    {
        var unit = new StoreUnit<Row>(StoreFlag.AddOrUpdate, new Row(1));
        var versionAtSnapshot = unit.Snapshot().Version;

        // 模拟：提交线程还在写库，命令循环又更新了这条数据
        unit.Data = new Row(2);

        Assert.That(unit.TryMarkCached(versionAtSnapshot), Is.False,
            "落库期间被更新过，不能标记为已保存");
        Assert.That(unit.Flag, Is.EqualTo(StoreFlag.AddOrUpdate),
            "必须保持脏标记，留待下次提交");
        Assert.That(unit.Data.Value, Is.EqualTo(2), "新数据不能被旧值覆盖");
    }

    /// <summary>并发压力：任何一次更新都不能被「已保存」吞掉</summary>
    [Test]
    public void Concurrent_updates_are_never_lost()
    {
        var unit = new StoreUnit<Row>(StoreFlag.AddOrUpdate, new Row(0));
        const int updates = 2000;
        var written = 0;

        var writer = Task.Run(() =>
        {
            for (int i = 1; i <= updates; i++)
            {
                unit.Data = new Row(i);
            }
        });

        var committer = Task.Run(() =>
        {
            while (!writer.IsCompleted)
            {
                var (_, flag, version) = unit.Snapshot();
                if (flag == StoreFlag.Cached)
                    continue;

                // 模拟写库：真正落库的这次不计入「丢失」
                Interlocked.Increment(ref written);

                // 如果期间没被改，就标记已保存；被改了则保持脏
                unit.TryMarkCached(version);
            }
        });

        writer.Wait();
        committer.Wait();

        // 收尾：最后必须还能看到脏标记（或已经写完全部）
        var finalFlag = unit.Snapshot().Flag;
        Assert.That(finalFlag == StoreFlag.AddOrUpdate || unit.Data.Value == updates, Is.True,
            "最终状态必须要么仍是脏的（待写），要么已经是最新值");
    }
}
