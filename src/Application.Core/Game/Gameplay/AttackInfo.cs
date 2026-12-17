using Application.Core.Game.Skills;
using Application.Core.Server;
using Application.Core.Server.life;
using Application.Shared.Battle.Skills;
using client.autoban;

namespace Application.Core.Game.Gameplay
{
    public class AttackInfo
    {
        private Player Attacker { get; }
        /// <summary>
        /// 攻击到的怪物数量
        /// </summary>
        public int numAttacked { get; set; }
        /// <summary>
        /// 伤害段数
        /// </summary>
        public int numDamage { get; set; }
        public int numAttackedAndDamage { get; set; }
        public int skill { get; private set; }
        public int skilllevel { get; set; }
        public int stance, direction, rangedirection, charge, display;
        public Dictionary<int, AttackTarget?> targets = new();
        public bool ranged, magic;
        public int speed = 4;
        public Point position = new Point();
        public List<int> explodedMesos = [];
        public short attackDelay;

        public AttackInfo(Player attacker)
        {
            Attacker = attacker;
            RawAttackEffect = PlayerAttackEffect.Default;
        }
        /// <summary>
        /// 默认普通攻击
        /// </summary>
        public ISkillEffect RawAttackEffect { get; private set; }

        public async Task SetSkill(int skillId)
        {
            skill = skillId;
            var mySkill = SkillFactory.getSkill(skill);
            if (mySkill == null)
            {
                if (skillId == 0)
                {
                    return;
                }

                await Attacker.getAutobanManager().Autoban(AutobanFactory.PACKET_EDIT, "未知技能，Info: " + ToString());
                throw new BusinessFatalException();
            }

            int serverSkillLevel = Attacker.getSkillLevel(mySkill);
            if (serverSkillLevel == 0 && GameConstants.isPqSkillMap(Attacker.getMapId()) && GameConstants.isPqSkill(mySkill.getId()))
            {
                serverSkillLevel = 1;
            }

            skilllevel = serverSkillLevel;

            if (serverSkillLevel == 0)
            {
                await Attacker.getAutobanManager().Autoban(AutobanFactory.PACKET_EDIT, "超出实际技能等级，Info: " + ToString());
                throw new BusinessFatalException();
            }

            if (display > 80)
            {
                //Hmm
                if (!mySkill.getAction())
                {
                    await Attacker.getAutobanManager().Autoban(AutobanFactory.FAST_ATTACK, "WZ Edit; adding action to a skill: " + display);
                    throw new BusinessFatalException();
                }
            }

            if (!Attacker.isGM() && !Attacker.JobModel.CheckSkill(skillId))
            {
                await Attacker.getAutobanManager().Autoban(AutobanFactory.PACKET_EDIT, $"非当前职业可用的技能，Info: " + ToString());
                throw new BusinessFatalException();
            }
            RawAttackEffect = mySkill.getEffect(serverSkillLevel);
        }

        public override string ToString()
        {
            return $"SkillId={skill}, SkillLevel={skilllevel}";
        }
    }
}
