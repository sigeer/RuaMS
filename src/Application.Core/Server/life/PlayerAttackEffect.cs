using Application.Core.Game.Gameplay;
using Application.Core.Game.Skills;
using client.inventory.manipulator;

namespace Application.Core.Server.life;

public class PlayerAttackEffect : ISkillEffect
{
    public int SkillId { get; }
    public int SkillLevel { get; } = 1;
    public int InnerCooldown { get; } = GameConstants.AttackInnerCooldown;

    public static readonly PlayerAttackEffect Default = new PlayerAttackEffect();

    public async Task<bool> ApplyTo(AttackInfo attackInfo)
    {
        if (attackInfo.RangedInfo == null)
        {
            return true;
        }

        // 客户端 CUserLocal::TryDoingShootAttack (0x9537D5) 用 SOULARROW (+0x2B8) / SHADOW_CLAW (+0x654) 的 fuse 值非 0 跳过
        // GetProperBulletPosition 的子弹校验；服务端 SHADOW_CLAW 值恒为 0（StatEffect 中 statups[SHADOW_CLAW] = 0），
        // 所以这里按 buff 是否存在判断，不能用 getBuffedValue(...) != null（值 0 也会返回非 null，恒为真）。
        bool soulArrow = attackInfo.Attacker.HasBuff(BuffStat.SOULARROW);
        bool shadowClaw = attackInfo.Attacker.HasBuff(BuffStat.SHADOW_CLAW);
        int bulletCount = (soulArrow || shadowClaw) ? 0 : 1;

        // GetProperBulletPosition 0x949BF5-0x949C12：SHADOWPARTNER 时 v45 *= 2（普攻 v45 恒为 1，不受 SOULARROW/SHADOW_CLAW 豁免）
        if (bulletCount > 0 && attackInfo.Attacker.HasBuff(BuffStat.SHADOWPARTNER))
        {
            bulletCount *= 2;
        }

        var usedBullet = attackInfo.RangedInfo.GetBulletItem(bulletCount);
        if (usedBullet == null)
        {
            return false;
        }

        if (bulletCount > 0)
        {
            await InventoryManipulator.removeFromSlot(attackInfo.Attacker.Client, InventoryType.USE, usedBullet.getPosition(), (short)bulletCount, false, true);
            await InventoryManipulator.RechargeBalanceFury(attackInfo.Attacker, usedBullet);
        }

        return true;
    }

    public bool IgnoreGlobalIntervalCheck() => false;
    public bool IgnoreIntervalCheck() => false;
}
