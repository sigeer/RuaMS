using Application.Core.Game.Skills;

namespace Application.Core.Game.Maps
{
    /// <summary>
    /// 可战斗对象：Player, Mob
    /// </summary>
    public interface ICombatantObject : IMapObject
    {
        /// <summary>
        /// 被造成伤害
        /// </summary>
        /// <param name="attacker"></param>
        /// <param name="damageValue"></param>
        /// <param name="delay"></param>
        /// <param name="stayAlive">true: 不致命</param>
        /// <returns>最终伤害</returns>
        Task<int> DamageBy(ICombatantObject? attacker, int damageValue, short delay, bool stayAlive = false);
        long LastAttackTime { get; set; }
        /// <summary>
        /// 能否使用技能/普通攻击（状态确认）
        /// </summary>
        /// <returns></returns>
        bool CanUseSkill();
        bool CheckInnerCooldown(long now, ISkillEffect usedSkill);
        void CommitInnerCooldown(long now, ISkillEffect usedSkill);
        int getTeam();
    }
}
