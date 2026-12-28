namespace client.autoban;

/// <summary>
/// 同一服务器时间片内重复请求的检测类型，用于 <see cref="AutobanManager.CheckFlood"/>。
/// </summary>
public enum AutobanFloodType
{
    PetFood,
    InventoryMerge,
    InventorySort,
    SpecialMove,
    UseCatchItem,
    ChangeChannel,
    HealOverTimeHP,
    HealOverTimeMP,
}
