using Application.Core.Client.inventory;
using Application.Shared.Constants.Item;
using Application.Utility.Performance;
using client.inventory;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace ServiceTest.Games.Inventory
{
    [NonParallelizable]
    internal class ItemFlowTests
    {
        private const int StackableItemId = 2000006;

        [Test]
        public async Task GainAndMergeAreRecordedAsOneGain()
        {
            var chr = await GameTestGlobal.TestServer.GetPlayer();
            await chr.GainItem(StackableItemId, -short.MaxValue);

            try
            {
                using var capture = new ItemFlowCapture();

                await chr.GainItem(StackableItemId, 1);
                var first = capture.ForPlayer(chr.Id, "ItemFlow.Gain");
                Assert.That(first, Has.Count.EqualTo(1));
                Assert.That(first[0].Events.Select(x => x.GetInt("item.delta")), Is.EqualTo([1]));

                using var mergeCapture = new ItemFlowCapture();
                await chr.GainItem(StackableItemId, 5);
                var merged = mergeCapture.ForPlayer(chr.Id, "ItemFlow.Gain");
                Assert.That(merged, Has.Count.EqualTo(1));
                Assert.That(merged[0].Events.Select(x => x.GetInt("item.delta")), Is.EqualTo([5]));
            }
            finally
            {
                await chr.GainItem(StackableItemId, -short.MaxValue);
            }
        }

        [Test]
        public async Task RemoveFromInventoryRecordsActualRemovedQuantity()
        {
            var chr = await GameTestGlobal.TestServer.GetPlayer();
            await chr.GainItem(StackableItemId, -short.MaxValue);
            await chr.GainItem(StackableItemId, 10);

            try
            {
                var inventory = chr.GetInventory(ItemConstants.getInventoryType(StackableItemId));
                var item = inventory.findById(StackableItemId)!;

                using var capture = new ItemFlowCapture();
                await chr.Bag.RemoveFromInventory(item, 3);

                var spans = capture.ForPlayer(chr.Id, "ItemFlow.Loss");
                Assert.That(spans, Has.Count.EqualTo(1));
                Assert.That(spans[0].Events.Select(x => x.GetInt("item.delta")), Is.EqualTo([-3]));
            }
            finally
            {
                await chr.GainItem(StackableItemId, -short.MaxValue);
            }
        }

        [Test]
        public async Task DirectRemoveItemWithoutScopeStillRecordsLoss()
        {
            var chr = await GameTestGlobal.TestServer.GetPlayer();
            await chr.GainItem(StackableItemId, -short.MaxValue);
            await chr.GainItem(StackableItemId, 5);

            try
            {
                var inventory = chr.GetInventory(ItemConstants.getInventoryType(StackableItemId));
                var item = inventory.findById(StackableItemId)!;

                using var capture = new ItemFlowCapture();
                await inventory.removeItem(item.getPosition(), 5);

                var spans = capture.ForPlayer(chr.Id, "ItemFlow.Loss");
                Assert.That(spans, Has.Count.EqualTo(1));
                Assert.That(spans[0].Events.Select(x => x.GetInt("item.delta")), Is.EqualTo([-5]));
                Assert.That(spans[0].Tags["item.cause"], Is.EqualTo("unscoped"));
            }
            finally
            {
                await chr.GainItem(StackableItemId, -short.MaxValue);
            }
        }

        [Test]
        public async Task InternalMoveIsNotRecordedAsGainOrLoss()
        {
            var chr = await GameTestGlobal.TestServer.GetPlayer();
            await chr.GainItem(StackableItemId, -short.MaxValue);
            await chr.GainItem(StackableItemId, 5, nextSetter: item => item.setOwner("A"));
            await chr.GainItem(StackableItemId, 5, nextSetter: item => item.setOwner("B"));

            try
            {
                var inventory = chr.GetInventory(ItemConstants.getInventoryType(StackableItemId));
                var stacks = inventory.LoadAllItem().Where(x => x.Item.getItemId() == StackableItemId).ToList();
                Assert.That(stacks, Has.Count.EqualTo(2));
                stacks[0].Item.setOwner(stacks[1].Item.getOwner());

                using var capture = new ItemFlowCapture();
                new BagInventorySorter(inventory).Move(stacks[0].Slot, stacks[1].Slot);

                Assert.That(capture.ForPlayer(chr.Id, "ItemFlow.Gain"), Is.Empty);
                Assert.That(capture.ForPlayer(chr.Id, "ItemFlow.Loss"), Is.Empty);
                Assert.That(capture.ForPlayer(chr.Id, "ItemFlow.Move"), Has.Count.EqualTo(1));
            }
            finally
            {
                await chr.GainItem(StackableItemId, -short.MaxValue);
            }
        }

        private sealed class ItemFlowCapture : IDisposable
        {
            private readonly ActivityListener _listener;
            private readonly ConcurrentQueue<ActivitySnapshot> _activities = new();

            public ItemFlowCapture()
            {
                _listener = new ActivityListener
                {
                    ShouldListenTo = source => source.Name == GameMetrics.ActivityName,
                    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                    SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                    ActivityStopped = activity =>
                    {
                        if (activity.OperationName.StartsWith("ItemFlow.", StringComparison.Ordinal))
                        {
                            _activities.Enqueue(ActivitySnapshot.Create(activity));
                        }
                    },
                };
                ActivitySource.AddActivityListener(_listener);
            }

            public List<ActivitySnapshot> ForPlayer(int playerId, string operationName)
            {
                return _activities
                    .Where(x => x.OperationName == operationName
                        && x.Tags.TryGetValue("player.id", out var id)
                        && id is int value && value == playerId)
                    .ToList();
            }

            public void Dispose()
            {
                _listener.Dispose();
            }
        }

        private sealed class ActivitySnapshot
        {
            public string OperationName { get; }
            public Dictionary<string, object?> Tags { get; }
            public List<EventSnapshot> Events { get; }

            private ActivitySnapshot(string operationName, Dictionary<string, object?> tags, List<EventSnapshot> events)
            {
                OperationName = operationName;
                Tags = tags;
                Events = events;
            }

            public static ActivitySnapshot Create(Activity activity)
            {
                var tags = activity.TagObjects.ToDictionary(x => x.Key, x => x.Value);
                var events = activity.Events
                    .Select(e => new EventSnapshot(e.Tags.ToDictionary(x => x.Key, x => x.Value)))
                    .ToList();
                return new ActivitySnapshot(activity.OperationName, tags, events);
            }
        }

        private sealed class EventSnapshot
        {
            private readonly Dictionary<string, object?> _tags;

            public EventSnapshot(Dictionary<string, object?> tags)
            {
                _tags = tags;
            }

            public int GetInt(string key)
            {
                return Convert.ToInt32(_tags[key]);
            }
        }
    }
}
