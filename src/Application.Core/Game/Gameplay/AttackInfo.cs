using Application.Core.Game.Skills;
using Application.Core.Server;
using Application.Core.Server.life;
using Application.Shared.Battle.Skills;
using client.autoban;

namespace Application.Core.Game.Gameplay
{
    public class AttackInfo
    {
        public Player Attacker { get; }
        /// <summary>
        /// 攻击包类型
        /// </summary>
        public AttackPacketType AttackType { get; }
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
        public int stance, direction, charge, display;
        public Dictionary<int, AttackTarget?> targets = new();
        public bool ranged, magic;
        public int speed = 4;
        /// <summary>
        /// 技能目标坐标（Poison Bomb 包尾可选坐标 / Magic 包尾可选坐标）
        /// </summary>
        public Point position = new Point();
        /// <summary>
        /// 攻击者发包时的角色坐标（各类攻击包尾的 char.x / char.y）
        /// </summary>
        public Point AttackerPosition { get; set; } = new Point();
        public List<int> explodedMesos = [];
        public short attackDelay;
        public AttackRangedInfo? RangedInfo { get; set; }
        /// <summary>
        /// 武器精通档位（广播包 v61），对应客户端 sub_764795 的返回值，
        /// 用于 Character/Afterimage/&lt;武器残影名&gt;/&lt;档位&gt; 的残影路径。
        /// </summary>
        public int MasteryTier { get; private set; }

        public AttackInfo(Player attacker, AttackPacketType attackType, sbyte numAttackedAndDamage, int skillId)
        {
            Attacker = attacker;
            AttackType = attackType;

            this.numAttackedAndDamage = numAttackedAndDamage;
            this.numAttacked = (int)((uint)numAttackedAndDamage >> 4) & 0xF;
            this.numDamage = numAttackedAndDamage & 0xF;

            this.skill = skillId;
            this.targets = new();

            int serverSkillLevel = Attacker.getSkillLevel(this.skill);
            if (serverSkillLevel == 0 && GameConstants.isPqSkillMap(Attacker.getMapId()) && GameConstants.isPqSkill(this.skill))
            {
                serverSkillLevel = 1;
            }

            this.skilllevel = serverSkillLevel;

            ranged = attackType == AttackPacketType.Ranged;
            magic = attackType == AttackPacketType.Magic;
            RawAttackEffect = PlayerAttackEffect.Default;
        }
        /// <summary>
        /// 默认普通攻击
        /// </summary>
        public ISkillEffect RawAttackEffect { get; private set; }

        /// <summary>
        /// 在 <see cref="Validate"/> 通过后计算广播包 v61 武器精通档位（客户端 sub_764795）。
        /// 放在构造之后而不是构造里：构造时尚无技能校验，且通过校验后的技能/等级才确定。
        /// </summary>
        public void ResolveMastery()
        {
            MasteryTier = AttackMasteryResolver.Resolve(Attacker, skill, ranged);
        }

        public async Task Validate()
        {
            if (skill > 0)
            {
                var mySkill = SkillFactory.getSkill(skill);
                if (mySkill == null)
                {
                    await Attacker.getAutobanManager().Autoban(AutobanFactory.PACKET_EDIT, "未知技能，Info: " + ToString());
                    throw new BusinessFatalException();
                }

                if (this.skilllevel == 0)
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

                if (!Attacker.isGM() && !Attacker.JobModel.CheckSkill(skill))
                {
                    await Attacker.getAutobanManager().Autoban(AutobanFactory.PACKET_EDIT, $"非当前职业可用的技能，Info: " + ToString());
                    throw new BusinessFatalException();
                }

                RawAttackEffect = mySkill.getEffect(this.skilllevel);
            }
        }

        public override string ToString()
        {
            return $"SkillId={skill}, SkillLevel={skilllevel}";
        }
    }
}
