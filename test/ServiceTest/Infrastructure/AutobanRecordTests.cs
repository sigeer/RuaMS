using client.autoban;

namespace ServiceTest.Infrastructure;

/// <summary>
/// Autoban 累计记录的跨频道往返（proto 序列化/反序列化）。
/// </summary>
public class AutobanRecordTests
{
    static ProtoModel.AutobanDataProto Sample()
    {
        var data = new ProtoModel.AutobanDataProto
        {
            Misses = 3,
            LastMisses = 2,
            SameMissCount = 1
        };
        data.Points.Add(new ProtoModel.AutobanEntryProto { Type = nameof(AutobanFactory.DAMAGE_HACK), Points = 4, LastTime = 123456789 });
        data.Points.Add(new ProtoModel.AutobanEntryProto { Type = nameof(AutobanFactory.MPCON), Points = 7, LastTime = 987654321 });
        return data;
    }

    [Test]
    public void ConstructorAndToProto_RoundTripsKnownFactories()
    {
        var manager = new AutobanManager(null!, Sample());

        var exported = manager.ToProto();
        Assert.That(exported.Misses, Is.EqualTo(3));
        Assert.That(exported.LastMisses, Is.EqualTo(2));
        Assert.That(exported.SameMissCount, Is.EqualTo(1));
        Assert.That(exported.Points, Has.Count.EqualTo(2));

        var damage = exported.Points.Single(x => x.Type == nameof(AutobanFactory.DAMAGE_HACK));
        Assert.That(damage.Points, Is.EqualTo(4));
        Assert.That(damage.LastTime, Is.EqualTo(123456789));
        var mpcon = exported.Points.Single(x => x.Type == nameof(AutobanFactory.MPCON));
        Assert.That(mpcon.Points, Is.EqualTo(7));
        Assert.That(mpcon.LastTime, Is.EqualTo(987654321));
    }

    [Test]
    public void Constructor_IgnoresUnknownFactory()
    {
        var data = Sample();
        data.Points.Add(new ProtoModel.AutobanEntryProto { Type = "NO_SUCH_FACTORY", Points = 99, LastTime = 1 });

        AutobanManager manager = null!;
        Assert.DoesNotThrow(() => manager = new AutobanManager(null!, data));

        var exported = manager.ToProto();
        Assert.That(exported.Points.Select(x => x.Type), Is.EquivalentTo(new[] { nameof(AutobanFactory.DAMAGE_HACK), nameof(AutobanFactory.MPCON) }));
    }

    [Test]
    public void Constructor_Null_KeepsInitialState()
    {
        var manager = new AutobanManager(null!);

        var exported = manager.ToProto();
        Assert.That(exported.Points, Is.Empty);
        Assert.That(exported.Misses, Is.EqualTo(0));
        Assert.That(exported.LastMisses, Is.EqualTo(0));
        Assert.That(exported.SameMissCount, Is.EqualTo(0));
    }
}
