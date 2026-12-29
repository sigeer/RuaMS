using Application.Core.Game.Players;
using Application.Utility.Performance;
using client.inventory;
using System.Diagnostics;

namespace Application.Core.Client.inventory;

/// <summary>
/// 物品归属与数量的变化统一从 Item 的挂载、摘除和改数量处记录，不依赖调用方走哪个高层方法。
/// </summary>
public static class ItemFlow
{
    private static readonly AsyncLocal<ItemFlowScope?> _current = new();

    public static ItemFlowScope? Begin(Player owner, ItemFlowKind kind, string cause)
    {
        var current = _current.Value;
        for (var scope = current; scope != null; scope = scope.Parent)
        {
            if (scope.Owner.Id == owner.Id && scope.Kind == kind)
            {
                return null;
            }
        }

        if (!GameMetrics.ActivitySource.HasListeners())
        {
            return null;
        }

        var activity = GameMetrics.ActivitySource.StartActivity(GetName(kind), ActivityKind.Internal);
        if (activity == null || !activity.Recorded || !activity.IsAllDataRequested)
        {
            activity?.Dispose();
            return null;
        }

        activity.SetTag("player.id", owner.Id);
        activity.SetTag("item.flow", GetFlowTag(kind));
        activity.SetTag("item.cause", cause);

        var newScope = new ItemFlowScope(owner, kind, activity, current);
        _current.Value = newScope;
        return newScope;
    }

    internal static void Leave(ItemFlowScope scope)
    {
        if (ReferenceEquals(_current.Value, scope))
        {
            _current.Value = scope.Parent;
        }
    }

    internal static void RecordAttached(AbstractInventory inventory, Item item)
    {
        var quantity = item.getQuantity();
        if (quantity > 0)
        {
            RecordChange(inventory, item, quantity, "add");
        }
    }

    internal static void RecordDetached(AbstractInventory inventory, Item item, int quantity)
    {
        if (quantity > 0)
        {
            RecordChange(inventory, item, -quantity, "remove");
        }
    }

    internal static void RecordQuantityChanged(AbstractInventory inventory, Item item, int delta)
    {
        if (delta != 0)
        {
            RecordChange(inventory, item, delta, "quantity");
        }
    }

    private static void RecordChange(AbstractInventory inventory, Item item, int delta, string change)
    {
        for (var scope = _current.Value; scope != null; scope = scope.Parent)
        {
            if (scope.Owner.Id == inventory.Owner.Id)
            {
                scope.Activity.AddEvent(CreateEvent(inventory, item, delta, change));
                return;
            }
        }

        if (!GameMetrics.ActivitySource.HasListeners())
        {
            return;
        }

        var kind = delta >= 0 ? ItemFlowKind.Gain : ItemFlowKind.Loss;
        using var activity = GameMetrics.ActivitySource.StartActivity(GetName(kind), ActivityKind.Internal);
        if (activity == null || !activity.Recorded || !activity.IsAllDataRequested)
        {
            return;
        }

        activity.SetTag("player.id", inventory.Owner.Id);
        activity.SetTag("item.flow", GetFlowTag(kind));
        activity.SetTag("item.cause", "unscoped");
        activity.AddEvent(CreateEvent(inventory, item, delta, change));
    }

    private static ActivityEvent CreateEvent(AbstractInventory inventory, Item item, int delta, string change)
    {
        return new ActivityEvent(
            "ItemChanged",
            tags: new ActivityTagsCollection
            {
                ["item.change"] = change,
                ["item.id"] = item.getItemId(),
                ["item.uid"] = item.UniqueId,
                ["item.delta"] = delta,
                ["item.quantity"] = item.getQuantity(),
                ["inventory.type"] = inventory.Type.ToString(),
                ["inventory.slot"] = item.getPosition(),
            });
    }

    private static string GetName(ItemFlowKind kind) => kind switch
    {
        ItemFlowKind.Gain => "ItemFlow.Gain",
        ItemFlowKind.Loss => "ItemFlow.Loss",
        ItemFlowKind.Move => "ItemFlow.Move",
        _ => "ItemFlow",
    };

    private static string GetFlowTag(ItemFlowKind kind) => kind switch
    {
        ItemFlowKind.Gain => "gain",
        ItemFlowKind.Loss => "loss",
        ItemFlowKind.Move => "move",
        _ => "unknown",
    };
}
