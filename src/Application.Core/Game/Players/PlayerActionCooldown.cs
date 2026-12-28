namespace Application.Core.Game.Players;

/// <summary>
/// 记录玩家各类行为的上次发生时间，用于业务冷却判断。
/// 时间基准统一为本地 UTC 毫秒时间戳（不跨服务器，无需等待服务器同步时间步进）。
/// </summary>
public class PlayerActionCooldown
{
    private readonly long[] _lastUsed;
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public PlayerActionCooldown()
    {
        _lastUsed = new long[Enum.GetValues<ActionCooldownType>().Length];
    }

    public long GetLastUsed(ActionCooldownType type) => _lastUsed[(int)type];

    /// <summary>
    /// 上次记录后尚未经过 <paramref name="cooldownMs"/> 毫秒时返回 true。
    /// </summary>
    public bool IsCoolingDown(ActionCooldownType type, long cooldownMs)
    {
        long last = _lastUsed[(int)type];
        return last > 0 && Now - last < cooldownMs;
    }

    public void Record(ActionCooldownType type)
    {
        _lastUsed[(int)type] = Now;
    }
}
