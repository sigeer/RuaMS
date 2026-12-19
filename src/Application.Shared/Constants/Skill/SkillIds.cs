namespace Application.Shared.Constants.Skill
{
    public class SkillIds
    {
        public static int[] GuardSkills = new int[] { Hero.GUARDIAN, Paladin.GUARDIAN };
        public static int[] ShadowShifter = [Shadower.SHADOW_SHIFTER, NightLord.SHADOW_SHIFTER];
        public static int[] AllGuardSkills = [.. GuardSkills, .. ShadowShifter];
        public static int[] AchillesSkills = [Hero.ACHILLES, DarkKnight.ACHILLES, Paladin.ACHILLES];

        /// <summary>
        /// 是被动技能
        /// </summary>
        /// <param name="skillId"></param>
        /// <returns></returns>
        public static bool IsPassiveSkill(int skillId)
        {
            return (skillId / 1000) % 10 == 0;
        }

        /// <summary>
        /// 客户端 is_keydown_skill (0x4FB08F)：返回 true 时攻击包头会额外写一个 keydown 持续/蓄力 int。
        /// 不要用 SkillTemplate.HasKeydown 代替：当前 WZ 资源中的 keydown 节点只覆盖 11 个技能，
        /// 缺少 MONSTER_MAGNET ×3 和 Evan 冰/火吐息，而客户端按这个 16 技能硬编码表判断。
        /// </summary>
        public static bool IsKeydownSkill(int skillId)
        {
            return skillId == Brawler.CORKSCREW_BLOW
                || skillId == Gunslinger.GRENADE
                || skillId == Corsair.RAPID_FIRE
                || skillId == WindArcher.HURRICANE
                || skillId == NightWalker.POISON_BOMB
                || skillId == ThunderBreaker.CORKSCREW_BLOW
                || skillId == Evan.ICE_BREATH
                || skillId == Evan.FIRE_BREATH
                || skillId == Hero.MONSTER_MAGNET
                || skillId == Paladin.MONSTER_MAGNET
                || skillId == DarkKnight.MONSTER_MAGNET
                || skillId == FPArchMage.BIG_BANG
                || skillId == ILArchMage.BIG_BANG
                || skillId == Bishop.BIG_BANG
                || skillId == Bowmaster.HURRICANE
                || skillId == Marksman.PIERCING_ARROW;
        }

        /// <summary>
        /// 客户端 TryDoingMagicAttack (0x95571F) 仅对以下 5 个技能写 keydown int (F)。
        /// 广播侧 CUserRemote::OnAttack 也按同一组技能读取末尾 v53 = Decode4。
        /// </summary>
        public static bool IsMagicKeydownSkill(int skillId)
        {
            return skillId == FPArchMage.BIG_BANG
                || skillId == ILArchMage.BIG_BANG
                || skillId == Bishop.BIG_BANG
                || skillId == Evan.ICE_BREATH
                || skillId == Evan.FIRE_BREATH;
        }

        /// <summary>
        /// 对应客户端 sub_7667EE (0x7667EE) / sub_76681D (0x76681D)：这些技能不写远程包的 BulletItemId 字段。
        /// 走了RangedAttack 但是不使用飞镖/子弹/弓箭
        /// </summary>
        public static bool IsProjectileSkillIgnoringBulletItem(int skillId)
        {
            return skillId == Hermit.SHADOW_MESO
                || skillId == WindArcher.STORM_BREAK
                || skillId == NightWalker.VAMPIRE
                || skillId == DawnWarrior.SOUL_BLADE
                || skillId == ThunderBreaker.SPARK
                || skillId == ThunderBreaker.SHARK_WAVE
                || skillId == NightLord.TAUNT
                || skillId == Shadower.TAUNT
                || skillId == Buccaneer.ENERGY_ORB
                || skillId == Aran.COMBO_SMASH
                || skillId == Aran.COMBO_FENRIR
                || skillId == Aran.COMBO_TEMPEST;
        }
    }
}
