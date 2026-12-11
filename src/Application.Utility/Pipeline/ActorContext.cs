namespace Application.Utility.Pipeline;

internal static class ActorContext
{
    /// <summary>
    /// 逻辑执行流当前所处的所有者。异步延续会继承该值。
    /// </summary>
    public static readonly AsyncLocal<ActorFrame?> Current = new();
}
