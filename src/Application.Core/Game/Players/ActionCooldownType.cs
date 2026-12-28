namespace Application.Core.Game.Players;

/// <summary>
/// 玩家短时行为冷却类型（仅频道内有效，不跨频道迁移）。
/// </summary>
public enum ActionCooldownType
{
    HealOverTimeHP,
    HealOverTimeMP,
    PetFood,
    ItemMove,
    Chat,
    CatchItem,
    CashItem,
    Expression,
}
