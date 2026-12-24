using Application.Core.Game.Gameplay;
using Application.Core.Game.Players.PlayerProps;
using Application.Core.Game.Players.Tickables;
using Application.Core.Game.Skills;
using Application.Core.Server;
using Application.Shared.Battle.Skills;
using Application.Shared.KeyMaps;
using net.server;
using tools;

namespace Application.Core.Game.Players
{
    public partial class Player
    {
        public PlayerSkill Skills { get; set; }
        public Dictionary<int, int> TempSkillCache { get; set; } = new();
        /// <summary>
        /// skillId - Cooldown
        /// </summary>
        private Dictionary<int, PlayerCoolDownValueHolder> coolDowns = new();
        /// <summary>
        /// 技能内置CD，skillId - 下次可使用时间
        /// </summary>
        private readonly Dictionary<int, long> _nextSkill = new();
        private long _nextSkillGlobal;
        private long _healFollowUpAttackExpiresAt;

        private const int HealFollowUpAttackWindow = 2000;
        public Dictionary<Skill, SkillEntry> getSkills()
        {
            return Skills.GetDataSource();
        }

        /// <summary>
        /// 玩家技能学习等级
        /// </summary>
        /// <param name="skill"></param>
        /// <returns></returns>
        public int GetPlayerSkillLevel(int skill)
        {
            return getSkillLevel(SkillFactory.getSkill(skill), false);
        }

        public int getSkillLevel(int skill)
        {
            return getSkillLevel(SkillFactory.getSkill(skill));
        }

        /// <summary>
        /// 玩家技能等级
        /// </summary>
        /// <param name="skill"></param>
        /// <param name="final">true: 取最终效果（+装备技能等级）</param>
        /// <returns></returns>
        public sbyte getSkillLevel(Skill? skill, bool final = true)
        {
            if (skill == null)
            {
                return 0;
            }
            return (sbyte)Math.Min(
                (Skills.GetSkill(skill)?.skillevel ?? 0) + (final ? TempSkillCache.GetValueOrDefault(skill.getId()) : 0),
                skill.getMaxLevel());
        }

        /// <summary>
        /// 根据玩家技能等级获取玩家技能效果
        /// </summary>
        /// <param name="skillId"></param>
        /// <param name="checkJob">验证职业。正常途径不会出现跨职业调用技能效果</param>
        /// <returns></returns>
        public StatEffect? GetPlayerSkillEffect(int skillId, int clientSkillLevel = -1, bool checkJob = true)
        {
            var skillObj = SkillFactory.getSkill(skillId);
            if (skillObj == null)
                return null;

            if (!checkJob || JobModel.CheckSkill(skillId))
            {
                var skillLevel = getSkillLevel(skillObj);
                if (skillLevel == 0)
                    return null;

                clientSkillLevel = clientSkillLevel == -1 ? skillLevel : clientSkillLevel;
                if (clientSkillLevel > skillLevel || clientSkillLevel <= 0)
                {
                    return null;
                }

                return skillObj.getEffect(clientSkillLevel);
            }

            return null;
        }

        public async Task changeSkillLevel(Skill skill, sbyte newLevel, int newMasterlevel, long expiration)
        {
            if (newLevel > -1)
            {
                Skills.AddOrUpdate(skill, new SkillEntry(newLevel, newMasterlevel, expiration));
                if (!GameConstants.isHiddenSkills(skill.getId()))
                {
                    await SendPacket(PacketCreator.updateSkill(skill.getId(), newLevel, newMasterlevel, expiration));
                }
            }
            else
            {
                Skills.Remove(skill);
                await SendPacket(PacketCreator.updateSkill(skill.getId(), newLevel, newMasterlevel, -1)); //Shouldn't use expiration anymore :)
            }
        }

        public int getMasterLevel(int skill)
        {
            var skillData = SkillFactory.getSkill(skill);
            if (skillData == null)
            {
                return 0;
            }
            return getMasterLevel(skillData);
        }

        public int getMasterLevel(Skill? skill)
        {
            if (skill == null)
                return 0;

            var characterSkill = Skills.GetSkill(skill);
            if (characterSkill == null)
            {
                return 0;
            }
            return characterSkill.masterlevel;
        }

        public long getSkillExpiration(int skill)
        {
            var skillData = SkillFactory.getSkill(skill);
            if (skillData == null)
                return -1;
            return getSkillExpiration(skillData);
        }

        public long getSkillExpiration(Skill? skill)
        {
            return skill == null ? -1 : (Skills.GetSkill(skill)?.expiration ?? -1);
        }

        #region skill macro
        public SkillMacro?[] SkillMacros { get; set; }
        public async Task sendMacros()
        {
            // Always send the macro packet to fix a Client side bug when switching characters.
            await SendPacket(PacketCreator.getMacros(SkillMacros));
        }

        public SkillMacro?[] getMacros()
        {
            return SkillMacros;
        }

        public void updateMacros(int position, SkillMacro? updateMacro)
        {
            SkillMacros[position] = updateMacro;
        }
        #endregion

        #region skill cooldown
        public List<PlayerCoolDownValueHolder> getAllCooldowns()
        {
            return coolDowns.Values.ToList();
        }
        public bool skillIsCooling(int skillId)
        {
            return coolDowns.ContainsKey(skillId);
        }

        public async Task ClearExpiredSkillCooldown(long now)
        {
            var es = coolDowns.ToHashSet();

            foreach (var bel in es)
            {
                if (bel.Key == Corsair.BATTLE_SHIP_HP)
                {
                    continue;
                }

                var mcdvh = bel.Value;
                if (now >= mcdvh.startTime + mcdvh.length)
                {
                    removeCooldown(mcdvh.skillId);
                    await SendPacket(PacketCreator.skillCooldown(mcdvh.skillId, 0));
                }
            }
        }

        public async Task removeAllCooldownsExcept(int id, bool packet)
        {
            var list = coolDowns.Values.ToList();
            foreach (var mcvh in list)
            {
                if (mcvh.skillId != id)
                {
                    coolDowns.Remove(mcvh.skillId);
                    if (packet)
                    {
                        await SendPacket(PacketCreator.skillCooldown(mcvh.skillId, 0));
                    }
                }
            }
        }

        public void removeCooldown(int skillId)
        {
            this.coolDowns.Remove(skillId);
        }
        public void addCooldown(int skillId, long startTime, long length)
        {
            this.coolDowns.AddOrUpdate(skillId, new(skillId, startTime, length));
        }
        public void giveCoolDowns(int skillid, long starttime, long length)
        {
            if (skillid == Corsair.BATTLE_SHIP_HP)
            {
                this.battleshipHp = (int)length;
                addCooldown(skillid, 0, length);
            }
            else
            {
                long timeNow = Client.CurrentServer.Node.getCurrentTime();
                int time = (int)((length + starttime) - timeNow);
                addCooldown(skillid, timeNow, time);
            }
        }
        #endregion

        public int GetMakerSkillLevel()
        {
            return getSkillLevel((getJob().getId() / 1000) * 10000000 + 1007);
        }

        public async Task<bool> LearnSkill(int skillId, int skillLevel = -1)
        {
            var skill = SkillFactory.getSkill(skillId);
            if (skill == null)
            {
                return false;
            }
            var level = skillLevel == -1 ? skill.getMaxLevel() : skillLevel;
            await changeSkillLevel(skill, (sbyte)level, level, -1);
            changeKeybinding((int)KeyCode.Equal, new KeyBinding(KeyBindingType.Skill, skillId));
            await sendKeymap();
            return true;
        }

        public bool CheckBuff(EffectBuff buff)
        {
            if (!buff.Effect.isSkill())
            {
                return true;
            }
            return JobModel.CheckSkill(buff.Effect.getSourceId());
        }


        /// <summary>
        /// 技能释放检测（玩家状态）
        /// </summary>
        /// <returns></returns>
        public bool CanUseSkill()
        {
            if (!isAlive())
            {
                return false;
            }

            // 无法攻击的变身状态无法使用技能、攻击
            if (IsMorphWithoutAttack())
            {
                return false;
            }

            return true;
        }

        public bool CheckInnerCooldown(long now, ISkillEffect usedSkill)
        {
            // 技能频率检测
            if (!usedSkill.IgnoreIntervalCheck())
            {
                if (now < _nextSkill.GetValueOrDefault(usedSkill.SkillId))
                {
                    return false;
                }
            }

            // 全局检测，不同技能之间也有内置cd
            if (!usedSkill.IgnoreGlobalIntervalCheck())
            {
                if (now < _nextSkillGlobal)
                {
                    return false;
                }
            }

            return true;
        }

        public void CommitInnerCooldown(long now, ISkillEffect usedSkill)
        {
            if (!usedSkill.IgnoreIntervalCheck())
            {
                _nextSkill[usedSkill.SkillId] = now + usedSkill.InnerCooldown;
            }

            if (!usedSkill.IgnoreGlobalIntervalCheck())
            {
                _nextSkillGlobal = now + GameConstants.GlobalSkillInnerCooldown;
            }
        }

        /// <summary>
        /// 2301002 Heal 的 0x5B 成功后，允许紧随其后的 MAGIC_ATTACK 通过并跳过重复的内置 CD 校验
        /// </summary>
        public void MarkHealFollowUpAttack(long now)
        {
            _healFollowUpAttackExpiresAt = now + HealFollowUpAttackWindow;
        }

        public bool TryConsumeHealFollowUpAttack(long now)
        {
            if (_healFollowUpAttackExpiresAt == 0 || now > _healFollowUpAttackExpiresAt)
            {
                _healFollowUpAttackExpiresAt = 0;
                return false;
            }

            _healFollowUpAttackExpiresAt = 0;
            return true;
        }

        public async Task BeforeApplySkillWhenAttack(AttackInfo attackInfo)
        {
            if (HasBuff(BuffStat.DARKSIGHT))
            {
                await CancelBuff(BuffStat.DARKSIGHT);
            }

            if (HasBuff(BuffStat.WIND_WALK))
            {
                await CancelBuff(BuffStat.WIND_WALK);
            }

            if (attackInfo.numAttacked > 0 && MapId.isDojo(MapModel.Id) && (attackInfo.RawAttackEffect is not StatEffect skillEffect || !skillEffect.IsDojoEnergySkill()))
            {
                setDojoEnergy(getDojoEnergy() + +YamlConfig.config.server.DOJO_ENERGY_ATK);
                await SendPacket(PacketCreator.getEnergy(SessionValues.Energy, getDojoEnergy()));
            }
        }
    }
}
