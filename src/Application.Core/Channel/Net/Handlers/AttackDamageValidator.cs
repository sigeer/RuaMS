using Application.Core.Channel.DataProviders;
using Application.Core.Game.Gameplay;
using Application.Core.Game.Life;
using Application.Core.Game.Maps;
using Application.Core.Game.Skills;
using Application.Core.Server;
using client.autoban;
using tools;

namespace Application.Core.Channel.Net.Handlers;

/// <summary>
/// 攻击包解码之后的伤害校验与修正。
/// <para>
/// 与 <see cref="AttackPacketDecoder"/> 分离：解码器只负责按包结构把字段读出来，
/// 这里负责按职业/技能公式推算最大伤害、推断暴击、检测伤害修改（Autoban），
/// 以及按怪物免疫/Dojo 上限重写最终伤害值。
/// </para>
/// </summary>
public static class AttackDamageValidator
{
    /// <summary>
    /// 校验并重写 <see cref="AttackInfo.targets"/> 中的伤害行。
    /// </summary>
    public static async Task Validate(Player chr, AttackInfo attackInfo)
    {
        // Meso Explosion 属于固定伤害爆炸，原逻辑只做免疫/上限重写，不做公式与 Autoban 校验
        if (attackInfo.skill == ChiefBandit.MESO_EXPLOSION)
        {
            List<KeyValuePair<int, AttackTarget?>> mesoTargets = attackInfo.targets.ToList();
            foreach (var target in mesoTargets)
            {
                if (target.Value == null)
                {
                    continue;
                }
                var mob = chr.getMap().getMonsterByOid(target.Key);
                List<AttackDamage> damageLines = new(target.Value.damageLines.Count);
                foreach (var line in target.Value.damageLines)
                {
                    damageLines.Add(ResetDamageValue(chr, attackInfo.magic, attackInfo.skill, mob, line.Damage, line.IsCrit, line.HasCritFlag));
                }
                attackInfo.targets[target.Key] = new AttackTarget(target.Value.delay, damageLines);
            }
            return;
        }

        // Find the base damage to base futher calculations on.
        // Several skills have their own formula in this section.
        double calcDmgMax;

        if (attackInfo.magic && attackInfo.skill != 0)
        {
            // thanks onechord for noticing a few false positives stemming from maxdmg as 0
            calcDmgMax = (Math.Ceiling((chr.getTotalMagic() * Math.Ceiling(chr.getTotalMagic() / 1000.0) + chr.getTotalMagic()) / 30.0) + Math.Ceiling(chr.getTotalInt() / 200.0));
        }
        else if (attackInfo.skill == Rogue.LUCKY_SEVEN || attackInfo.skill == NightWalker.LUCKY_SEVEN || attackInfo.skill == NightLord.TRIPLE_THROW)
        {
            calcDmgMax = ((chr.getTotalLuk() * 5) * Math.Ceiling(chr.getTotalWatk() / 100.0));
        }
        else if (attackInfo.skill == DragonKnight.DRAGON_ROAR)
        {
            calcDmgMax = ((chr.getTotalStr() * 4 + chr.getTotalDex()) * Math.Ceiling(chr.getTotalWatk() / 100.0));
        }
        else if (attackInfo.skill == NightLord.VENOMOUS_STAR || attackInfo.skill == Shadower.VENOMOUS_STAB)
        {
            calcDmgMax = (Math.Ceiling((18.5 * (chr.getTotalStr() + chr.getTotalLuk()) + chr.getTotalDex() * 2) / 100.0) * chr.calculateMaxBaseDamage(chr.getTotalWatk()));
        }
        else
        {
            calcDmgMax = chr.calculateMaxBaseDamage(chr.getTotalWatk());
        }

        StatEffect? effect = attackInfo.RawAttackEffect as StatEffect;
        if (effect != null)
        {
            if (attackInfo.magic)
            {
                // Since the skill is magic based, use the magic formula
                if (chr.getJob() == Job.IL_ARCHMAGE || chr.getJob() == Job.IL_MAGE)
                {
                    int skillLvl = chr.getSkillLevel(ILMage.ELEMENT_AMPLIFICATION);
                    if (skillLvl > 0)
                    {
                        calcDmgMax = calcDmgMax * SkillFactory.GetSkillTrust(ILMage.ELEMENT_AMPLIFICATION).getEffect(skillLvl).getY() / 100;
                    }
                }
                else if (chr.getJob() == Job.FP_ARCHMAGE || chr.getJob() == Job.FP_MAGE)
                {
                    int skillLvl = chr.getSkillLevel(FPMage.ELEMENT_AMPLIFICATION);
                    if (skillLvl > 0)
                    {
                        calcDmgMax = calcDmgMax * SkillFactory.GetSkillTrust(FPMage.ELEMENT_AMPLIFICATION).getEffect(skillLvl).getY() / 100;
                    }
                }
                else if (chr.getJob() == Job.BLAZEWIZARD3 || chr.getJob() == Job.BLAZEWIZARD4)
                {
                    int skillLvl = chr.getSkillLevel(BlazeWizard.ELEMENT_AMPLIFICATION);
                    if (skillLvl > 0)
                    {
                        calcDmgMax = calcDmgMax * SkillFactory.GetSkillTrust(BlazeWizard.ELEMENT_AMPLIFICATION).getEffect(skillLvl).getY() / 100;
                    }
                }
                else if (chr.getJob() == Job.EVAN7 || chr.getJob() == Job.EVAN8 || chr.getJob() == Job.EVAN9 || chr.getJob() == Job.EVAN10)
                {
                    int skillLvl = chr.getSkillLevel(Evan.MAGIC_AMPLIFICATION);
                    if (skillLvl > 0)
                    {
                        calcDmgMax = calcDmgMax * SkillFactory.GetSkillTrust(Evan.MAGIC_AMPLIFICATION).getEffect(skillLvl).getY() / 100;
                    }
                }

                calcDmgMax *= effect.getMatk();
                if (attackInfo.skill == Cleric.HEAL)
                {
                    // This formula is still a bit wonky, but it is fairly accurate.
                    calcDmgMax = Math.Round((chr.getTotalInt() * 4.8 + chr.getTotalLuk() * 4) * chr.getTotalMagic() / 1000);
                    calcDmgMax = calcDmgMax * effect.getHp() / 100;

                    attackInfo.speed = 7;
                }
            }
            else if (attackInfo.skill == Hermit.SHADOW_MESO)
            {
                // Shadow Meso also has its own formula
                calcDmgMax = effect.getMoneyCon() * 10;
                calcDmgMax = Math.Floor(calcDmgMax * 1.5);
            }
            else
            {
                // Normal damage formula for skills
                calcDmgMax = calcDmgMax * effect.getDamage() / 100;
            }
        }

        var comboBuff = chr.getBuffedValue(BuffStat.COMBO);
        if (comboBuff > 0)
        {
            int oid = chr.isCygnus() ? DawnWarrior.COMBO : Crusader.COMBO;
            int advcomboid = chr.isCygnus() ? DawnWarrior.ADVANCED_COMBO : Hero.ADVANCED_COMBO;

            if (comboBuff > 6)
            {
                // Advanced Combo
                var skillEfect = chr.GetPlayerSkillEffect(advcomboid);
                if (skillEfect != null)
                {
                    calcDmgMax = Math.Floor(calcDmgMax * (skillEfect.getDamage() + 50) / 100 + 0.20 + (comboBuff.Value - 5) * 0.04);
                }
            }
            else
            {
                // Normal Combo
                int skillLv = chr.getSkillLevel(oid);
                if (skillLv <= 0 || chr.isGM())
                {
                    skillLv = SkillFactory.GetSkillTrust(oid).getMaxLevel();
                }

                if (skillLv > 0)
                {
                    StatEffect ceffect = SkillFactory.GetSkillTrust(oid).getEffect(skillLv);
                    calcDmgMax = Math.Floor(calcDmgMax * (ceffect.getDamage() + 50) / 100 + Math.Floor((double)(comboBuff.Value - 1) * (skillLv / 6d)) / 100);
                }
            }

            if (GameConstants.isFinisherSkill(attackInfo.skill))
            {
                // Finisher skills do more damage based on how many orbs the player has.
                int orbs = comboBuff.Value - 1;
                if (orbs == 2)
                {
                    calcDmgMax = (calcDmgMax * 1.2);
                }
                else if (orbs == 3)
                {
                    calcDmgMax = (calcDmgMax * 1.54);
                }
                else if (orbs == 4)
                {
                    calcDmgMax *= 2;
                }
                else if (orbs >= 5)
                {
                    calcDmgMax = (calcDmgMax * 2.5);
                }
            }
        }

        if (chr.getEnergyBar() == 15000)
        {
            int energycharge = chr.isCygnus() ? ThunderBreaker.ENERGY_CHARGE : Marauder.ENERGY_CHARGE;
            var ceffect = chr.GetPlayerSkillEffect(energycharge);
            if (ceffect != null)
            {
                calcDmgMax = (calcDmgMax * (100 + ceffect.getDamage()) / 100d);
            }
        }

        int bonusDmgBuff = 100;
        foreach (var pbvh in chr.ActiveEffects)
        {
            int bonusDmg = pbvh.Value.Effect.getDamage() - 100;
            bonusDmgBuff += bonusDmg;
        }

        if (bonusDmgBuff != 100)
        {
            float dmgBuff = bonusDmgBuff / 100.0f;
            calcDmgMax = Math.Ceiling(calcDmgMax * dmgBuff);
        }

        if (chr.getMapId() >= MapId.ARAN_TUTORIAL_START && chr.getMapId() <= MapId.ARAN_TUTORIAL_MAX)
        {
            calcDmgMax += 80000; // Aran Tutorial.
        }

        bool canCrit = chr.getJob().isA((Job.BOWMAN))
            || chr.getJob().isA(Job.THIEF)
            || chr.getJob().isA(Job.NIGHTWALKER1)
            || chr.getJob().isA(Job.WINDARCHER1)
            || chr.getJob() == Job.ARAN3
            || chr.getJob() == Job.ARAN4
            || chr.getJob() == Job.MARAUDER
            || chr.getJob() == Job.BUCCANEER;

        if (chr.HasBuff(BuffStat.SHARP_EYES))
        {
            // Any class that has sharp eyes can crit. Also, since it stacks with normal crit go ahead
            // and calc it in.

            canCrit = true;
            calcDmgMax = (calcDmgMax * 1.4);
        }

        bool shadowPartner = chr.HasBuff(BuffStat.SHADOWPARTNER);

        if (attackInfo.RawAttackEffect is StatEffect skillEffect)
        {
            int fixedValue = skillEffect.getFixDamage();
            if (fixedValue > 0)
            {
                calcDmgMax = fixedValue;
            }
        }

        List<KeyValuePair<int, AttackTarget?>> targetEntries = attackInfo.targets.ToList();
        foreach (var target in targetEntries)
        {
            int oid = target.Key;
            var monster = chr.getMap().getMonsterByOid(oid);
            if (target.Value == null)
            {
                continue;
            }
            short delay = target.Value.delay;

            var wkCharge = chr.GetBuffStatValue(BuffStat.WK_CHARGE);
            if (wkCharge != null)
            {
                // Charge, so now we need to check elemental effectiveness
                int sourceID = wkCharge.Effect.getSourceId();
                var level = wkCharge.Value;
                if (monster != null)
                {
                    if (sourceID == WhiteKnight.BW_FIRE_CHARGE || sourceID == WhiteKnight.SWORD_FIRE_CHARGE)
                    {
                        if (monster.getMonsterEffectiveness(Element.FIRE) == ElementalEffectiveness.WEAK)
                        {
                            calcDmgMax = (calcDmgMax * (1.05 + level * 0.015));
                        }
                    }
                    else if (sourceID == WhiteKnight.BW_ICE_CHARGE || sourceID == WhiteKnight.SWORD_ICE_CHARGE)
                    {
                        if (monster.getMonsterEffectiveness(Element.ICE) == ElementalEffectiveness.WEAK)
                        {
                            calcDmgMax = (calcDmgMax * (1.05 + level * 0.015));
                        }
                    }
                    else if (sourceID == WhiteKnight.BW_LIT_CHARGE || sourceID == WhiteKnight.SWORD_LIT_CHARGE)
                    {
                        if (monster.getMonsterEffectiveness(Element.LIGHTING) == ElementalEffectiveness.WEAK)
                        {
                            calcDmgMax = (calcDmgMax * (1.05 + level * 0.015));
                        }
                    }
                    else if (sourceID == Paladin.BW_HOLY_CHARGE || sourceID == Paladin.SWORD_HOLY_CHARGE)
                    {
                        if (monster.getMonsterEffectiveness(Element.HOLY) == ElementalEffectiveness.WEAK)
                        {
                            calcDmgMax = (calcDmgMax * (1.2 + level * 0.015));
                        }
                    }
                }
                else
                {
                    // Since we already know the skill has an elemental attribute, but we dont know if the monster is weak or not, lets
                    // take the safe approach and just assume they are weak.
                    calcDmgMax = (calcDmgMax * 1.5);
                }
            }

            if (effect != null)
            {
                var skill = SkillFactory.GetSkillTrust(attackInfo.skill);
                if (skill.getElement() != Element.NEUTRAL && chr.getBuffedValue(BuffStat.ELEMENTAL_RESET) == null)
                {
                    // The skill has an element effect, so we need to factor that in.
                    if (monster != null)
                    {
                        ElementalEffectiveness eff = monster.getMonsterEffectiveness(skill.getElement());
                        if (eff == ElementalEffectiveness.WEAK)
                        {
                            calcDmgMax = (calcDmgMax * 1.5);
                        }
                        else if (eff == ElementalEffectiveness.STRONG)
                        {
                            //calcDmgMax *= 0.5;
                        }
                    }
                    else
                    {
                        // Since we already know the skill has an elemental attribute, but we dont know if the monster is weak or not, lets
                        // take the safe approach and just assume they are weak.
                        calcDmgMax = (calcDmgMax * 1.5);
                    }
                }
                if (attackInfo.skill == FPWizard.POISON_BREATH || attackInfo.skill == FPMage.POISON_MIST || attackInfo.skill == FPArchMage.FIRE_DEMON || attackInfo.skill == ILArchMage.ICE_DEMON)
                {
                    if (monster != null)
                    {
                        // Turns out poison is completely server side, so I don't know why I added this. >.<
                        //calcDmgMax = monster.getHp() / (70 - chr.getSkillLevel(skill));
                    }
                }
                else if (attackInfo.skill == Hermit.SHADOW_WEB)
                {
                    if (monster != null)
                    {
                        calcDmgMax = monster.getHp() / (50 - chr.getSkillLevel(skill));
                    }
                }
                else if (attackInfo.skill == Hermit.SHADOW_MESO)
                {
                    if (monster != null)
                    {
                        await monster.RemoveBuffBySkillId(Hermit.SHADOW_MESO);
                    }
                }
                else if (attackInfo.skill == Aran.BODY_PRESSURE)
                {
                    if (monster != null)
                    {
                        int bodyPressureDmg = (int)Math.Ceiling(monster.getMaxHp() * effect!.getDamage() / 100.0);
                        if (bodyPressureDmg > calcDmgMax)
                        {
                            calcDmgMax = bodyPressureDmg;
                        }
                    }
                }
            }

            if (effect != null)
            {
                int maxattack = Math.Max(1, Math.Max(effect.getBulletCount(), effect.getAttackCount()));
                if (shadowPartner)
                {
                    maxattack = maxattack * 2;
                }
                if (attackInfo.numDamage > maxattack)
                {
                    await chr.getAutobanManager().AddPoint(AutobanFactory.DAMAGE_HACK,
                        "Too many lines: " + attackInfo.numDamage + " Max lines: " + maxattack + " SID: " + attackInfo.skill + " MobID: " + (monster != null ? monster.getId() : "null") + " Map: " + chr.getMap().getMapName() + " (" + chr.getMapId() + ")");
                }
            }

            List<AttackDamage> damageLines = new(attackInfo.numDamage);
            for (int j = 0; j < attackInfo.numDamage; j++)
            {
                var line = target.Value.damageLines[j];
                // 解码器保留的原始信息：打过补丁的客户端通过 bit31 写入暴击标记；
                // 原版客户端伤害恒 >= 0，没有暴击信息，下面退回按伤害推断。
                bool hasCritFlag = line.HasCritFlag;
                bool isCrit = line.IsCrit;
                int damage = line.Damage;

                double hitDmgMax = calcDmgMax;
                if (attackInfo.skill == Buccaneer.BARRAGE || attackInfo.skill == ThunderBreaker.BARRAGE)
                {
                    if (j > 3)
                    {
                        hitDmgMax *= Math.Pow(2, (j - 3));
                    }
                }
                if (shadowPartner)
                {
                    // For shadow partner, the second half of the hits only do 50% damage. So calc that
                    // in for the crit effects.
                    if (j >= attackInfo.numDamage / 2)
                    {
                        hitDmgMax = (hitDmgMax * 0.5);
                    }
                }

                if (attackInfo.skill == Marksman.SNIPE)
                {
                    if (!hasCritFlag)
                    {
                        // 原版客户端：SNIPE 的伤害是 195000~200000 的固定值，服务端无法从
                        // 数值判断，沿用旧做法自行生成。补丁客户端已经发来真实伤害与暴击位，
                        // 不能覆盖。
                        damage = 195000 + Randomizer.nextInt(5000);
                    }
                    hitDmgMax = 200000;
                }
                else if (attackInfo.skill == Beginner.BAMBOO_RAIN || attackInfo.skill == Noblesse.BAMBOO_RAIN || attackInfo.skill == Evan.BAMBOO_THRUST || attackInfo.skill == Legend.BAMBOO_THRUST)
                {
                    hitDmgMax = 82569000; // 30% of Max HP of strongest Dojo boss
                }

                double maxWithCrit = hitDmgMax;
                if (canCrit) // They can crit, so up the max.
                {
                    maxWithCrit *= 2;
                }

                // Warn if the damage is over 1.5x what we calculated above.
                if (damage > maxWithCrit * 1.5)
                {
                    chr.getAutobanManager().Alert(AutobanFactory.DAMAGE_HACK,
                        $"DMG: {damage} MaxDMG: {maxWithCrit} SID: {attackInfo.skill} MobID: " + (monster != null ? monster.getId() : "null") + $" Map: {chr.getMap().getMapName()} ({chr.getMapId()})");
                }

                // Add a ab point if its over 5x what we calculated.
                if (damage > maxWithCrit * 5)
                {
                    await chr.getAutobanManager().AddPoint(AutobanFactory.DAMAGE_HACK,
                        "DMG: " + damage + " MaxDMG: " + maxWithCrit + " SID: " + attackInfo.skill + " MobID: " + (monster != null ? monster.getId() : "null") + " Map: " + chr.getMap().getMapName() + " (" + chr.getMapId() + ")");
                }

                if (!hasCritFlag && (attackInfo.skill == Marksman.SNIPE || (canCrit && damage > hitDmgMax)))
                {
                    // 原版客户端：没有暴击信息，只能按伤害推断。
                    // 该判据只会漏标，不会错标。
                    isCrit = true;
                }

                damageLines.Add(ResetDamageValue(chr, attackInfo.magic, attackInfo.skill, monster, damage, isCrit, hasCritFlag));
            }
            attackInfo.targets[oid] = new AttackTarget(delay, damageLines);
        }
    }

    static AttackDamage ResetDamageValue(Player chr, bool isMagic, int skill, Monster? monster, int damage, bool isCrit = false, bool hasCritFlag = false)
    {
        if (monster != null && monster.isAlive())
        {
            if (isMagic && monster.isBuffed(MonsterStatus.MAGIC_IMMUNITY) && !chr.HasBuff(BuffStat.RESPECT_MIMMUNE))
            {
                damage = damage > 0 ? 1 : 0;
            }
            if (!isMagic && monster.isBuffed(MonsterStatus.WEAPON_IMMUNITY) && !chr.HasBuff(BuffStat.RESPECT_PIMMUNE))
            {
                damage = damage > 0 ? 1 : 0;
            }

            if (MobId.isDojoBoss(monster.getId()))
            {
                if (skill == Beginner.BAMBOO_RAIN || skill == Noblesse.BAMBOO_RAIN || skill == Legend.BAMBOO_THRUST)
                {
                    int dmgLimit = (int)Math.Ceiling(0.3 * monster.getMaxHp());
                    damage = Math.Min(dmgLimit, damage);
                }
            }
        }

        return new AttackDamage(damage, isCrit, hasCritFlag);
    }
}
