using Application.Core.Game.Players;
using System.Diagnostics;

namespace Application.Core.Client.inventory;

/// <summary>
/// 一次物品流向操作的作用域。内层同玩家、同方向的操作会加入已有作用域，不重复创建 Activity。
/// </summary>
public sealed class ItemFlowScope : IDisposable
{
    private bool _disposed;

    public Player Owner { get; }
    public ItemFlowKind Kind { get; }
    internal Activity Activity { get; }
    internal ItemFlowScope? Parent { get; }

    internal ItemFlowScope(Player owner, ItemFlowKind kind, Activity activity, ItemFlowScope? parent)
    {
        Owner = owner;
        Kind = kind;
        Activity = activity;
        Parent = parent;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ItemFlow.Leave(this);
        Activity.Dispose();
    }
}
