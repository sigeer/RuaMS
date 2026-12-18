using Application.Core.Game.Maps.AnimatedObjects;
using Application.Core.Game.Skills;

namespace Application.Core.Server.life;

public class SummonAttackEffect : ISkillEffect
{
    public int SkillId { get; }
    public int SkillLevel { get; } = 1;
    public int InnerCooldown { get; } = GameConstants.AttackInnerCooldown;

    public static readonly SummonAttackEffect Default = new SummonAttackEffect();

    public bool IgnoreGlobalIntervalCheck() => false;
    public bool IgnoreIntervalCheck() => false;
}
