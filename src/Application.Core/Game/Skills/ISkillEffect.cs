namespace Application.Core.Game.Skills;

public interface ISkillEffect
{
    int SkillId { get; }
    int SkillLevel { get; }
    int InnerCooldown { get; }
    bool IgnoreGlobalIntervalCheck();
    bool IgnoreIntervalCheck();
}
