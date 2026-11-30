namespace Application.Utility.Pipeline;

/// <summary>
/// 当前正在执行的命令所属的所有者。用于判断"同所有者"和跨所有者的调用方向。
/// 不依赖 <see cref="CommandLoop{TContext}"/> 的泛型参数，因此不同层级的循环可以互相看见。
/// </summary>
internal sealed class ActorFrame
{
    public ActorFrame(object owner, int level, bool enforceDirection)
    {
        Owner = owner;
        Level = level;
        EnforceDirection = enforceDirection;
    }

    public object Owner { get; }

    public int Level { get; }

    public bool EnforceDirection { get; }
}
