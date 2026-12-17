using Application.Core.Game.Skills;

namespace Application.Core.Server.life;

public class PlayerAttackEffect : ISkillEffect
{
    public int SkillId { get; }
    public int SkillLevel { get; } = 1;
    public int InnerCooldown { get; } = GameConstants.AttackInnerCooldown;

    public static readonly PlayerAttackEffect Default = new PlayerAttackEffect();

    public bool IgnoreGlobalIntervalCheck() => false;
    public bool IgnoreIntervalCheck() => false;
}
