namespace Application.Core.Game.Gameplay;

/// <summary>
/// 客户端 → 服务端攻击包类型，对应 RecvOpcode 0x2C ~ 0x2F。
/// </summary>
public enum AttackPacketType
{
    CloseRange,
    Ranged,
    Magic,
    TouchMonster
}
