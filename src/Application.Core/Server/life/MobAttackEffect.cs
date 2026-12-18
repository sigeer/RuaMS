using Application.Core.Game.Life;
using Application.Core.Game.Skills;

namespace Application.Core.Server.life;

public class MobAttackEffect : ISkillEffect
{
    public MobAttackEffect(int attackIndex)
    {
        SkillId = attackIndex;
    }

    public int SkillId { get; }
    public int SkillLevel { get; } = 1;
    public int InnerCooldown { get; } = GameConstants.AttackInnerCooldown;

    public bool IgnoreGlobalIntervalCheck() => false;
    public bool IgnoreIntervalCheck() => false;

    public bool Check(Monster master, long now)
    {
        if (!master.CheckInnerCooldown(now, this))
        {
            return false;
        }

        if (!master.AttackInfoHolders.TryGetValue(SkillId, out var attackInfo))
        {
            return false;
        }

        return master.getMp() - attackInfo.ConMP >= 0;
    }

    public void Commit(Monster master, long now)
    {
        var attackInfo = master.AttackInfoHolders.GetValueOrDefault(SkillId);
        if (attackInfo == null)
        {
            return;
        }

        master.setMp(master.getMp() - attackInfo.ConMP);
        master.CommitInnerCooldown(now, this);
    }
}
