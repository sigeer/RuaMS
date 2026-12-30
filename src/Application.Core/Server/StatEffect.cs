/*
 This file is part of the OdinMS Maple Story Server
 Copyright (C) 2008 Patrick Huy <patrick.huy@frz.cc>
 Matthias Butz <matze@odinms.de>
 Jan Christian Meyer <vimes@odinms.de>

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU Affero General Public License as
 published by the Free Software Foundation version 3 as published by
 the Free Software Foundation. You may not use, modify or distribute
 this program under any other version of the GNU Affero General Public
 License.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU Affero General Public License for more details.

 You should have received a copy of the GNU Affero General Public License
 along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */


using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Gameplay;
using Application.Core.Game.Items;
using Application.Core.Game.Life;
using Application.Core.Game.Life.Monsters.TemporaryStat;
using Application.Core.Game.Maps;
using Application.Core.Game.Maps.AnimatedObjects;
using Application.Core.Game.Maps.Mists;
using Application.Core.Game.Players.Tickables;
using Application.Core.Game.Skills;
using Application.Core.scripting.Events.Instances;
using Application.Core.Server.life;
using Application.Core.Server.maps;
using Application.Core.Server.partyquest;
using Application.Resources.Messages;
using Application.Shared.Battle.Skills;
using Application.Shared.MapObjects.Summons;
using Application.Templates.Item.Consume;
using Application.Templates.Skill;
using Application.Templates.StatEffectProps;
using client.autoban;
using client.inventory;
using client.inventory.manipulator;
using System.Collections.Immutable;
using tools;
using ZLinq;

namespace Application.Core.Server;

/**
 * @author Matze
 * @author Frz
 * @author Ronan
 */
public class StatEffect : IBuffSource, ISkillEffect
{
    private const int DoorDeployMaxGroundDistance = 42;

    private short watk, matk, wdef, mdef;
    private short hp, mp;
    private double hpR, mpR;
    // private short mhpRRate, mmpRRate;
    private sbyte mhpR, mmpR;
    private short mpCon, hpCon;
    private int duration = -1;
    private bool overTime;
    private int sourceid;
    private ImmutableHashSet<BuffStat> cureDebuffs;
    private bool skill;
    /// <summary>
    /// 当前Effect能够加成的buff。理论上不能存在多个相同BuffStat
    /// </summary>
    public ImmutableDictionary<BuffStat, int> Statups { get; }
    public bool IsBuff { get; private set; }

    public ImmutableDictionary<MonsterStatus, int> MonsterStatuses { get; }
    private int x, y, mobCount = 1, moneyCon, cooldown;
    private int prop = 100;
    private int itemCon, itemConNo;
    private int damage = 100, attackCount = 1, fixdamage = -1;
    private Point? lt, rb;
    private short bulletCount;

    public int SkillLevel { get; set; }
    public int SkillId => getBuffSourceId();
    public int InnerCooldown { get; } = GameConstants.SkillInnerCooldown;

    /// <summary>
    /// 对技能而言，来自技能的各等级属性
    /// </summary>
    public IStatEffectProp EffectTemplate { get; }
    /// <summary>
    /// 对技能而言，来自技能
    /// </summary>
    public IStatEffectSource SourceTemplate { get; }


    public List<ScopedEffect> ScopedEffects { get; } = [];
    public int Prob { get; private set; }
    public char DefenseAttChar { get; private set; }
    public BuffStat? DefenseState { get; private set; }
    public char DefenseStateChar { get; private set; }


    public bool isActive(Player applyto)
    {
        return ScopedEffects.Count == 0 || ScopedEffects.Any(x => x.IsActive(applyto.getMapId(), applyto.Party > 0));
    }

    public int getCardRate(Player chr, int itemid)
    {
        //if (!isActive(chr))
        //{
        //    return 0;
        //}
        if (itemid == 0 && EffectTemplate is IItemStatEffectMesoUp mesoUp)
        {
            return mesoUp.Prob;
        }
        if (itemid > 0 && EffectTemplate is IItemStatEffectItemUp itemUp)
        {
            if (itemUp.ItemUp == 1)
            {
                return itemUp.Prob;
            }

            else if (itemUp.ItemUp == 2 && itemid == itemUp.ItemCode)
            {
                return itemUp.Prob;
            }

            else if (itemUp.ItemUp == 3 && itemid / 10000 == itemUp.ItemRange)
            {
                return itemUp.Prob;
            }
        }

        return 0;
    }


    private static void addBuffStatPairToListIfNotZero(Dictionary<BuffStat, int> dic, BuffStat buffstat, int val)
    {
        if (val != 0)
        {
            dic[buffstat] = val;
        }
    }
    public StatEffect(IStatEffectProp template, IStatEffectSource sourceTemplate, bool isBuff)
    {
        EffectTemplate = template;
        SourceTemplate = sourceTemplate;

        sourceid = sourceTemplate.SourceId;

        bool isSummonProp = false;
        if (sourceTemplate is SkillTemplate skillSource)
        {
            skill = true;
            duration = template.Time > 0 ? template.Time * 1000 : -1;
            overTime = isBuff;

            isSummonProp = skillSource.HasSummonNode;
        }
        else
        {
            duration = template.Time > 0 ? template.Time : -1;
            overTime = duration > -1;
        }
        IsBuff = overTime;

        if (template is IStatEffectHeal heal)
        {
            hp = (short)heal.HP;
            hpR = heal.HPR / 100.0;
            mp = (short)heal.MP;
            mpR = heal.MPR / 100.0;
        }

        var tempCureDebuffs = new HashSet<BuffStat>();
        if (template is IStatEffectCure cure)
        {
            if (cure.Cure_Poison)
                tempCureDebuffs.Add(BuffStat.POISON);
            if (cure.Cure_Seal)
                tempCureDebuffs.Add(BuffStat.SEAL);
            if (cure.Cure_Darkness)
                tempCureDebuffs.Add(BuffStat.DARKNESS);
            if (cure.Cure_Weakness)
            {
                tempCureDebuffs.Add(BuffStat.WEAKEN);
                tempCureDebuffs.Add(BuffStat.SLOW);
            }
            if (cure.Cure_Curse)
                tempCureDebuffs.Add(BuffStat.CURSE);
        }
        this.cureDebuffs = tempCureDebuffs.ToImmutableHashSet();

        var statups = new Dictionary<BuffStat, int>();
        if (template is IStatEffectPower power)
        {
            mhpR = (sbyte)power.MHPR;
            // 不明，通常与mhpR同时出现
            // mhpRRate = (short)(power.MHPRate * 100);
            mmpR = (sbyte)power.MMPR;
            // mmpRRate = (short)(power.MMPRate * 100);

            watk = (short)power.PAD;
            wdef = (short)power.PDD;
            matk = (short)power.MAD;
            mdef = (short)power.MDD;

            var acc = (short)power.ACC;
            var avoid = (short)power.EVA;
            var speed = (short)power.Speed;
            var jump = (short)power.Jump;

            // 强化疾风步
            if (YamlConfig.config.server.USE_ULTRA_NIMBLE_FEET
                    && (sourceid == Beginner.NIMBLE_FEET || sourceid == Noblesse.NIMBLE_FEET || sourceid == Evan.NIMBLE_FEET || sourceid == Legend.AGILE_BODY))
            {
                jump = (short)(speed * 4);
                speed *= 15;
            }

            // 属性可能是使用技能时对技能的临时加成，仅对buff起效（召唤也是overtime 需要排除）
            if (overTime && !isSummonProp)
            {
                // buffstat名字上看是回复，但是属性又是提升上限
                addBuffStatPairToListIfNotZero(statups, BuffStat.HYPERBODYHP, mhpR);
                addBuffStatPairToListIfNotZero(statups, BuffStat.HYPERBODYMP, mmpR);

                addBuffStatPairToListIfNotZero(statups, BuffStat.WATK, watk);
                addBuffStatPairToListIfNotZero(statups, BuffStat.WDEF, wdef);
                addBuffStatPairToListIfNotZero(statups, BuffStat.MATK, matk);
                addBuffStatPairToListIfNotZero(statups, BuffStat.MDEF, mdef);
                addBuffStatPairToListIfNotZero(statups, BuffStat.ACC, acc);
                addBuffStatPairToListIfNotZero(statups, BuffStat.AVOID, avoid);
                addBuffStatPairToListIfNotZero(statups, BuffStat.SPEED, speed);
                addBuffStatPairToListIfNotZero(statups, BuffStat.JUMP, jump);
            }
        }

        if (template is IStatEffectExp exp && exp.ExpBuffRate > 0)
        {
            addBuffStatPairToListIfNotZero(statups, BuffStat.EXP_BUFF, exp.ExpBuffRate);
        }


        if (template is IStatEffectMorphGhost morphGhost)
        {
            addBuffStatPairToListIfNotZero(statups, BuffStat.GHOST_MORPH, morphGhost.Ghost);
        }

        if (template is IStatEffectMorph morphEffect && morphEffect.Valid())
        {
            hp = (short)morphEffect.HP;
            addBuffStatPairToListIfNotZero(statups, BuffStat.MORPH, 1); // 取值不固定，视被附加的人而定
        }

        if (template is PotionItemTemplate other)
        {
            addBuffStatPairToListIfNotZero(statups, BuffStat.AURA, other.Barrier);
            addBuffStatPairToListIfNotZero(statups, BuffStat.BERSERK, other.Berserk);
            addBuffStatPairToListIfNotZero(statups, BuffStat.BOOSTER, other.Booster);
        }

        {
            if (template is MonsterCardItemTemplate mobCard)
            {
                Prob = mobCard.Prob;
                // 客户端计算
                if (mobCard.RespectPimmune)
                {
                    addBuffStatPairToListIfNotZero(statups, BuffStat.RESPECT_PIMMUNE, mobCard.Prob);
                }

                if (mobCard.RespectMimmune)
                {
                    addBuffStatPairToListIfNotZero(statups, BuffStat.RESPECT_MIMMUNE, mobCard.Prob);
                }

                if (!string.IsNullOrEmpty(mobCard.DefenseAtt))
                {
                    DefenseAttChar = mobCard.DefenseAtt[0];
                    addBuffStatPairToListIfNotZero(statups, BuffStat.DEFENSE_ATT, mobCard.Prob);
                }

                if (!string.IsNullOrEmpty(mobCard.DefenseState))
                {
                    DefenseStateChar = mobCard.DefenseState[0];
                    DefenseState = DiseaseInfo.GetByAb(mobCard.DefenseState);

                    addBuffStatPairToListIfNotZero(statups, BuffStat.DEFENSE_STATE, mobCard.Prob);
                }

                foreach (var conData in mobCard.Con)
                {
                    ScopedEffects.Add(new(conData.StartMap, conData.EndMap, conData.InParty));
                }
            }

            if (template is IItemStatEffectMesoUp mesoUp && mesoUp.MesoUp)
            {
                Prob = mesoUp.Prob;
                // 改成prob，当存在多个有效buff时，取用倍率最高的
                addBuffStatPairToListIfNotZero(statups, BuffStat.MESO_UP_BY_ITEM, mesoUp.Prob);
            }

            if (template is IItemStatEffectItemUp itemUp && itemUp.ItemUp > 0)
            {
                Prob = itemUp.Prob;
                addBuffStatPairToListIfNotZero(statups, BuffStat.ITEM_UP_BY_ITEM, itemUp.Prob);
            }
        }

        if (template is IStatEffectMapProtection mapProtect && mapProtect.Thaw != 0)
        {
            // 客户端只检查 THAW 对应掩码位是否存在，不读取 value（无 SecureFuse 消费者），传 WZ 的 thaw 值即可
            addBuffStatPairToListIfNotZero(statups, BuffStat.THAW, mapProtect.Thaw);
        }

        var monsterStatus = new Dictionary<MonsterStatus, int>();
        if (template is SkillLevelData skillData)
        {
            SkillLevel = skillData.Level;
            lt = skillData.LeftTop;
            rb = skillData.RightBottom;

            if (YamlConfig.config.server.USE_MAXRANGE_ECHO_OF_HERO
                && (sourceid == Beginner.ECHO_OF_HERO || sourceid == Noblesse.ECHO_OF_HERO || sourceid == Legend.ECHO_OF_HERO || sourceid == Evan.ECHO_OF_HERO))
            {
                lt = new Point(int.MinValue / 2, int.MinValue / 2);
                rb = new Point(int.MaxValue / 2, int.MaxValue / 2);
            }

            x = skillData.X;

            if (YamlConfig.config.server.USE_ULTRA_RECOVERY
                && (sourceid == Beginner.RECOVERY || sourceid == Noblesse.RECOVERY || sourceid == Evan.RECOVERY || sourceid == Legend.RECOVERY))
            {
                x *= 10;
            }
            y = skillData.Y;

            damage = skillData.Damage;
            fixdamage = skillData.FixDamage;
            attackCount = skillData.AttackCount;
            bulletCount = (short)skillData.BulletCount;
            mobCount = skillData.MobCount;
            prop = skillData.Prop;
            cooldown = skillData.Cooltime;

            moneyCon = skillData.MoneyCon;
            itemCon = skillData.ItemCon;
            itemConNo = skillData.ItemConNo;

            mpCon = (short)skillData.MpCon;
            hpCon = (short)skillData.HpCon;

            if (isMapChair(sourceid))
            {
                addBuffStatPairToListIfNotZero(statups, BuffStat.MAP_CHAIR, 1);
            }


            switch (sourceid)
            {
                // BEGINNER
                case Beginner.RECOVERY:
                case Noblesse.RECOVERY:
                case Legend.RECOVERY:
                case Evan.RECOVERY:
                    statups[BuffStat.RECOVERY] = x;
                    break;
                case Beginner.ECHO_OF_HERO:
                case Noblesse.ECHO_OF_HERO:
                case Legend.ECHO_OF_HERO:
                case Evan.ECHO_OF_HERO:
                    statups[BuffStat.ECHO_OF_HERO] = x;
                    break;
                case Beginner.MONSTER_RIDER:
                case Noblesse.MONSTER_RIDER:
                case Legend.MONSTER_RIDER:
                case Corsair.BATTLE_SHIP:
                case Beginner.SPACESHIP:
                case Noblesse.SPACESHIP:
                case Beginner.YETI_MOUNT1:
                case Beginner.YETI_MOUNT2:
                case Noblesse.YETI_MOUNT1:
                case Noblesse.YETI_MOUNT2:
                case Legend.YETI_MOUNT1:
                case Legend.YETI_MOUNT2:
                case Beginner.WITCH_BROOMSTICK:
                case Noblesse.WITCH_BROOMSTICK:
                case Legend.WITCH_BROOMSTICK:
                case Beginner.BALROG_MOUNT:
                case Noblesse.BALROG_MOUNT:
                case Legend.BALROG_MOUNT:
                    statups[BuffStat.MONSTER_RIDING] = sourceid;
                    break;
                case Beginner.POWER_EXPLOSION:
                case Noblesse.POWER_EXPLOSION:
                case Legend.POWER_EXPLOSION:
                case Evan.POWER_EXPLOSION:
                    // 客户端 CalcDamage::PDamage 把该值当作伤害百分比（damage *= value * 0.01），
                    // 增伤 100% 即总倍率 200%；MDamage 只看是否非零后翻倍。
                    // WZ 中的 x=-3 不参与客户端计算，直接传 -3 会被钳制到 1 伤害。
                    statups[BuffStat.BERSERK_FURY] = 200;
                    break;
                case Beginner.INVINCIBLE_BARRIER:
                case Noblesse.INVINCIBLE_BARRIER:
                case Legend.INVICIBLE_BARRIER:
                case Evan.INVINCIBLE_BARRIER:
                    statups[BuffStat.DIVINE_BODY] = 1;
                    break;
                case Fighter.POWER_GUARD:
                case Page.POWER_GUARD:
                    statups[BuffStat.POWERGUARD] = x;
                    break;
                case Spearman.HYPER_BODY:
                case GM.HYPER_BODY:
                case SuperGM.HYPER_BODY:
                    statups[BuffStat.HYPERBODYHP] = x;
                    statups[BuffStat.HYPERBODYMP] = y;
                    break;
                case Crusader.COMBO:
                case DawnWarrior.COMBO:
                    statups[BuffStat.COMBO] = 1;
                    break;
                case WhiteKnight.BW_FIRE_CHARGE:
                case WhiteKnight.BW_LIT_CHARGE:
                case WhiteKnight.SWORD_FIRE_CHARGE:
                case WhiteKnight.SWORD_LIT_CHARGE:
                case Paladin.BW_HOLY_CHARGE:
                case Paladin.SWORD_HOLY_CHARGE:
                case DawnWarrior.SOUL_CHARGE:
                case ThunderBreaker.LIGHTNING_CHARGE:
                    statups[BuffStat.WK_CHARGE] = x;
                    break;
                case WhiteKnight.BW_ICE_CHARGE:
                case WhiteKnight.SWORD_ICE_CHARGE:
                    statups[BuffStat.WK_CHARGE] = x;
                    monsterStatus[MonsterStatus.FREEZE] = 1;
                    break;
                case DragonKnight.DRAGON_BLOOD:
                    statups[BuffStat.DRAGONBLOOD] = x;
                    break;
                case Hero.STANCE:
                case Paladin.STANCE:
                case DarkKnight.STANCE:
                case Aran.FREEZE_STANDING:
                    statups[BuffStat.STANCE] = prop;
                    break;
                case DawnWarrior.FINAL_ATTACK:
                    statups[BuffStat.WINDBREAKERFINAL] = x;
                    break;
                case WindArcher.FINAL_ATTACK:
                    statups[BuffStat.FINALATTACK] = x;
                    break;
                // MAGICIAN
                case Magician.MAGIC_GUARD:
                case BlazeWizard.MAGIC_GUARD:
                case Evan.MAGIC_GUARD:
                    statups[BuffStat.MAGIC_GUARD] = x;
                    break;
                case Cleric.INVINCIBLE:
                    statups[BuffStat.INVINCIBLE] = x;
                    break;
                case Priest.HOLY_SYMBOL:
                case SuperGM.HOLY_SYMBOL:
                    statups[BuffStat.HOLY_SYMBOL] = x;
                    break;
                case FPArchMage.INFINITY:
                case ILArchMage.INFINITY:
                case Bishop.INFINITY:
                    statups[BuffStat.INFINITY] = x;
                    break;
                case FPArchMage.MANA_REFLECTION:
                case ILArchMage.MANA_REFLECTION:
                case Bishop.MANA_REFLECTION:
                    statups[BuffStat.MANA_REFLECTION] = SkillLevel;
                    break;
                case Bishop.HOLY_SHIELD:
                    statups[BuffStat.HOLY_SHIELD] = x;
                    break;
                case BlazeWizard.ELEMENTAL_RESET:
                case Evan.ELEMENTAL_RESET:
                    statups[BuffStat.ELEMENTAL_RESET] = x;
                    break;
                case Evan.MAGIC_SHIELD:
                    statups[BuffStat.MAGIC_SHIELD] = x;
                    break;
                case Evan.MAGIC_RESISTANCE:
                    statups[BuffStat.MAGIC_RESISTANCE] = x;
                    break;
                case Evan.SLOW:
                    statups[BuffStat.SLOW] = x;
                    break;
                // BOWMAN
                case Priest.MYSTIC_DOOR:
                    statups[BuffStat.MysticDoor] = x;
                    InnerCooldown = 5000;
                    break;
                case Hunter.SOUL_ARROW:
                case Crossbowman.SOUL_ARROW:
                case WindArcher.SOUL_ARROW:
                    statups[BuffStat.SOULARROW] = x;
                    break;
                case Ranger.PUPPET:
                case Sniper.PUPPET:
                case WindArcher.PUPPET:
                case Outlaw.OCTOPUS:
                case Corsair.WRATH_OF_THE_OCTOPI:
                    statups[BuffStat.PUPPET] = 1;
                    break;
                case Bowmaster.CONCENTRATE:
                    statups[BuffStat.CONCENTRATE] = x;
                    break;
                case Bowmaster.HAMSTRING:
                    statups[BuffStat.HAMSTRING] = x;
                    monsterStatus.AddOrUpdate(MonsterStatus.SPEED, x);
                    break;
                case Marksman.BLIND:
                    statups[BuffStat.BLIND] = x;
                    monsterStatus.AddOrUpdate(MonsterStatus.ACC, x);
                    break;
                case Bowmaster.SHARP_EYES:
                case Marksman.SHARP_EYES:
                    statups[BuffStat.SHARP_EYES] = x << 8 | y;
                    break;
                case WindArcher.WIND_WALK:
                    statups[BuffStat.WIND_WALK] = x;
                    statups[BuffStat.DARKSIGHT] = x;
                    break;
                case Rogue.DARK_SIGHT:
                case NightWalker.DARK_SIGHT:
                    statups[BuffStat.DARKSIGHT] = x;
                    break;
                case Hermit.MESO_UP:
                    statups[BuffStat.MESOUP] = x;
                    break;
                case Hermit.SHADOW_PARTNER:
                case NightWalker.SHADOW_PARTNER:
                    statups[BuffStat.SHADOWPARTNER] = x;
                    break;
                case ChiefBandit.MESO_GUARD:
                    statups[BuffStat.MESOGUARD] = x;
                    break;
                case ChiefBandit.PICKPOCKET:
                    statups[BuffStat.PICKPOCKET] = x;
                    break;
                case NightLord.SHADOW_STARS:
                    statups[BuffStat.SHADOW_CLAW] = x;
                    break;
                // PIRATE
                case Pirate.DASH:
                case ThunderBreaker.DASH:
                case Beginner.SPACE_DASH:
                case Noblesse.SPACE_DASH:
                    statups[BuffStat.DASH2] = x;
                    statups[BuffStat.DASH] = y;
                    break;
                case Corsair.SPEED_INFUSION:
                case Buccaneer.SPEED_INFUSION:
                case ThunderBreaker.SPEED_INFUSION:
                    statups[BuffStat.SPEED_INFUSION] = x;
                    break;
                case Outlaw.HOMING_BEACON:
                case Corsair.BULLSEYE:
                    // 客户端（off_AFE644 对象，sub_794018 IsActive）只判断 value != 0：
                    // 0 会导致 OnTemporaryStatSet / CMob::Init 跳过 CMob::SetGuided。
                    // 5211006 的 WZ 没有 x（x=0），补 1 保持标记生效；5220011 的 x 为 1..20 原样传递。
                    statups[BuffStat.HOMING_BEACON] = x != 0 ? x : 1;
                    break;
                case ThunderBreaker.SPARK:
                    statups[BuffStat.SPARK] = x;
                    break;
                // MULTIPLE
                case Aran.POLEARM_BOOSTER:
                case Fighter.AXE_BOOSTER:
                case Fighter.SWORD_BOOSTER:
                case Page.BW_BOOSTER:
                case Page.SWORD_BOOSTER:
                case Spearman.POLEARM_BOOSTER:
                case Spearman.SPEAR_BOOSTER:
                case Hunter.BOW_BOOSTER:
                case Crossbowman.CROSSBOW_BOOSTER:
                case Assassin.CLAW_BOOSTER:
                case Bandit.DAGGER_BOOSTER:
                case FPMage.SPELL_BOOSTER:
                case ILMage.SPELL_BOOSTER:
                case Brawler.KNUCKLER_BOOSTER:
                case Gunslinger.GUN_BOOSTER:
                case DawnWarrior.SWORD_BOOSTER:
                case BlazeWizard.SPELL_BOOSTER:
                case WindArcher.BOW_BOOSTER:
                case NightWalker.CLAW_BOOSTER:
                case ThunderBreaker.KNUCKLER_BOOSTER:
                case Evan.MAGIC_BOOSTER:
                    statups[BuffStat.BOOSTER] = x;
                    break;
                case Hero.MAPLE_WARRIOR:
                case Paladin.MAPLE_WARRIOR:
                case DarkKnight.MAPLE_WARRIOR:
                case FPArchMage.MAPLE_WARRIOR:
                case ILArchMage.MAPLE_WARRIOR:
                case Bishop.MAPLE_WARRIOR:
                case Bowmaster.MAPLE_WARRIOR:
                case Marksman.MAPLE_WARRIOR:
                case NightLord.MAPLE_WARRIOR:
                case Shadower.MAPLE_WARRIOR:
                case Corsair.MAPLE_WARRIOR:
                case Buccaneer.MAPLE_WARRIOR:
                case Aran.MAPLE_WARRIOR:
                case Evan.MAPLE_WARRIOR:
                    statups[BuffStat.MAPLE_WARRIOR] = x;
                    break;
                // SUMMON
                case Ranger.SILVER_HAWK:
                case Sniper.GOLDEN_EAGLE:
                    statups[BuffStat.SUMMON] = 1;
                    monsterStatus.AddOrUpdate(MonsterStatus.STUN, 1);
                    break;
                case FPArchMage.ELQUINES:
                case Marksman.FROST_PREY:
                    statups[BuffStat.SUMMON] = 1;
                    monsterStatus.AddOrUpdate(MonsterStatus.FREEZE, 1);
                    break;
                case Priest.SUMMON_DRAGON:
                case Bowmaster.PHOENIX:
                case ILArchMage.IFRIT:
                case Bishop.BAHAMUT:
                case DarkKnight.BEHOLDER:
                case Outlaw.GAVIOTA:
                case DawnWarrior.SOUL:
                case BlazeWizard.FLAME:
                case WindArcher.STORM:
                case NightWalker.DARKNESS:
                case ThunderBreaker.LIGHTNING:
                case BlazeWizard.IFRIT:
                    statups[BuffStat.SUMMON] = 1;
                    break;
                // ----------------------------- MONSTER STATUS ---------------------------------- //
                case Crusader.ARMOR_CRASH:
                case DragonKnight.POWER_CRASH:
                case WhiteKnight.MAGIC_CRASH:
                    monsterStatus.AddOrUpdate(MonsterStatus.SEAL_SKILL, 1);
                    break;
                case Rogue.DISORDER:
                    monsterStatus.AddOrUpdate(MonsterStatus.WATK, x);
                    monsterStatus.AddOrUpdate(MonsterStatus.WDEF, y);
                    break;
                case Corsair.HYPNOTIZE:
                    monsterStatus.AddOrUpdate(MonsterStatus.INERTMOB, 1);
                    break;
                case NightLord.NINJA_AMBUSH:
                case Shadower.NINJA_AMBUSH:
                    monsterStatus.AddOrUpdate(MonsterStatus.NINJA_AMBUSH, damage);
                    break;
                case Page.THREATEN:
                    monsterStatus.AddOrUpdate(MonsterStatus.WATK, x);
                    monsterStatus.AddOrUpdate(MonsterStatus.WDEF, y);
                    break;
                case DragonKnight.DRAGON_ROAR:
                    hpR = -x / 100.0;
                    monsterStatus.AddOrUpdate(MonsterStatus.STUN, 1);
                    break;
                case Crusader.AXE_COMA:
                case Crusader.SWORD_COMA:
                case Crusader.SHOUT:
                case WhiteKnight.CHARGE_BLOW:
                case Hunter.ARROW_BOMB:
                case ChiefBandit.ASSAULTER:
                case Shadower.BOOMERANG_STEP:
                case Brawler.BACK_SPIN_BLOW:
                case Brawler.DOUBLE_UPPERCUT:
                case Buccaneer.DEMOLITION:
                case Buccaneer.SNATCH:
                case Buccaneer.BARRAGE:
                case Gunslinger.BLANK_SHOT:
                case DawnWarrior.COMA:
                case ThunderBreaker.BARRAGE:
                case Aran.ROLLING_SPIN:
                case Evan.FIRE_BREATH:
                case Evan.BLAZE:
                case Paladin.GUARDIAN:
                case Hero.GUARDIAN:
                    monsterStatus.AddOrUpdate(MonsterStatus.STUN, 1);
                    break;
                case NightLord.TAUNT:
                case Shadower.TAUNT:
                    monsterStatus.AddOrUpdate(MonsterStatus.SHOWDOWN, x);
                    monsterStatus.AddOrUpdate(MonsterStatus.MDEF, x);
                    monsterStatus.AddOrUpdate(MonsterStatus.WDEF, x);
                    break;
                case ILWizard.COLD_BEAM:
                case ILMage.ICE_STRIKE:
                case ILArchMage.BLIZZARD:
                case ILMage.ELEMENT_COMPOSITION:
                case Sniper.BLIZZARD:
                case FPArchMage.PARALYZE:
                case Aran.COMBO_TEMPEST:
                case Evan.ICE_BREATH:
                    monsterStatus.AddOrUpdate(MonsterStatus.FREEZE, 1);
                    break;
                case Outlaw.ICE_SPLITTER:
                    monsterStatus.AddOrUpdate(MonsterStatus.FREEZE, 1);
                    duration *= 2; // freezing skills are a little strange
                    break;
                case FPWizard.SLOW:
                case ILWizard.SLOW:
                case BlazeWizard.SLOW:
                    monsterStatus.AddOrUpdate(MonsterStatus.SPEED, x);
                    break;
                case FPWizard.POISON_BREATH:
                case FPMage.ELEMENT_COMPOSITION:
                    monsterStatus.AddOrUpdate(MonsterStatus.POISON, 1);
                    break;
                case Priest.DOOM:
                    monsterStatus.AddOrUpdate(MonsterStatus.DOOM, 1);
                    break;
                case ILMage.SEAL:
                case FPMage.SEAL:
                case BlazeWizard.SEAL:
                    monsterStatus.AddOrUpdate(MonsterStatus.SEAL, 1);
                    break;
                case Hermit.SHADOW_WEB: // shadow web
                case NightWalker.SHADOW_WEB:
                    monsterStatus.AddOrUpdate(MonsterStatus.SHADOW_WEB, 1);
                    break;
                case FPArchMage.FIRE_DEMON:
                case ILArchMage.ICE_DEMON:
                    monsterStatus.AddOrUpdate(MonsterStatus.POISON, 1);
                    monsterStatus.AddOrUpdate(MonsterStatus.FREEZE, 1);
                    break;
                case Evan.PHANTOM_IMPRINT:
                    monsterStatus.AddOrUpdate(MonsterStatus.PHANTOM_IMPRINT, x);
                    break;
                //ARAN
                case Aran.COMBO_ABILITY:
                    statups[BuffStat.ARAN_COMBO] = 0;
                    break;
                case Aran.COMBO_BARRIER:
                    statups[BuffStat.COMBO_BARRIER] = x;
                    break;
                case Aran.COMBO_DRAIN:
                    statups[BuffStat.COMBO_DRAIN] = x;
                    break;
                case Aran.SMART_KNOCKBACK:
                    statups[BuffStat.SMART_KNOCKBACK] = x;
                    break;
                case Aran.BODY_PRESSURE:
                    statups[BuffStat.BODY_PRESSURE] = x;
                    monsterStatus[MonsterStatus.NEUTRALISE] = 1;
                    break;
                case Aran.FINAL_TOSS:
                    monsterStatus[MonsterStatus.Toss] = x;
                    break;
                case Aran.SNOW_CHARGE:
                    statups[BuffStat.WK_CHARGE] = duration;
                    monsterStatus[MonsterStatus.SPEED] = x;
                    break;
                case ThunderBreaker.ENERGY_CHARGE:
                case Marauder.ENERGY_CHARGE:
                    statups[BuffStat.ENERGY_CHARGE] = 0;
                    break;
                case Outlaw.FLAME_THROWER:
                    monsterStatus[MonsterStatus.POISON] = 1;
                    break;
                case DarkKnight.AURA_OF_BEHOLDER:
                case DarkKnight.HEX_OF_BEHOLDER:
                    // -500 允许误差
                    InnerCooldown = getX() * 1000 - 500;
                    break;
                default:
                    break;
            }
        }
        Statups = statups.ToImmutableDictionary();
        MonsterStatuses = monsterStatus.ToImmutableDictionary();
    }


    public async Task ApplyMPEater(Player applyto, Monster mob)
    {
        if (!mob.isBoss() && makeChanceResult())
        {
            int absorbMp = Math.Min((int)(mob.getMaxMp() * (getX() / 100.0)), mob.getMp());
            if (absorbMp > 0)
            {
                mob.setMp(mob.getMp() - absorbMp);
                await applyto.UpdateStatsChunk(() =>
                {
                    applyto.ChangeMP(absorbMp);
                });

                await applyto.SendPacket(EffectPacket.SkillEffect(sourceid, SkillLevel, applyto.Level));
                await applyto.BroadcastMap(EffectPacket.ForeignSkillEffect(applyto.getId(), sourceid, SkillLevel, applyto.Level), applyto.Id);
            }
        }
    }

    public async Task<bool> applyTo(Player chr, bool useMaxRange = false)
    {
        return await ApplySkill(chr, null, useMaxRange, null);
    }

    public async Task<bool> applyTo(Player chr, Point? pos)
    {
        return await ApplySkill(chr, pos, false);
    }

    public async Task<bool> applyTo(Player chr, AttackInfo? attackInfo)
    {
        return await ApplySkill(chr, attackInfo?.position, false, attackInfo);
    }

    /// <summary>
    /// 释放技能/使用物品
    /// <para>1. 校验施法者是否能够释放；2. 计算能够享受效果的玩家（包含施法者）；3. 对列表释放效果；4. 对施法者扣除消耗</para>
    /// </summary>
    private async Task<bool> ApplySkill(Player applyfrom, Point? pos, bool useMaxRange, AttackInfo? attackInfo = null)
    {
        if (skill && (sourceid == GM.HIDE || sourceid == SuperGM.HIDE))
        {
            await applyfrom.toggleHide(false);
            return true;
        }

        // 1. 校验施法者是否能够释放这个技能


        var checkResult = await CanApply(applyfrom, attackInfo);
        if (checkResult == null)
        {
            return false;
        }

        // 2. 计算能够享受效果的玩家列表（包含施法者）
        List<Player> affectedPlayers = GetAffectedPlayers(applyfrom, useMaxRange);

        // 3. 对列表释放效果
        foreach (Player applyto in affectedPlayers)
        {
            bool isCaster = applyto == applyfrom;
            if (!await ApplyEffect(applyfrom, applyto, isCaster, isCaster ? pos : null, affectedPlayers.Count))
            {
                if (isCaster)
                {
                    return false;
                }
                continue;
            }

            if (!isCaster)
            {
                await applyto.SendPacket(EffectPacket.SkillAffect(sourceid, SkillLevel));
                await applyto.BroadcastMap(EffectPacket.ForeignSkillAffect(applyto.getId(), sourceid, SkillLevel), applyto.Id);
            }
        }

        if (isMonsterBuff())
        {
            await applyMonsterBuff(applyfrom);
        }

        // 4. 对施法者扣除消耗
        await ApplyCasterCost(applyfrom, checkResult);

        return true;
    }
    public class CheckItems()
    {
        public int HpCost;
        public int MpCost;
        public int BulletItemId;
        public int BulletCount;
        public int ItemConsume;
        public int MesoCost;
        public bool AranCombo;
    }
    /// <summary>
    /// 校验施法者是否能够释放这个技能
    /// </summary>
    private async Task<CheckItems?> CanApply(Player applyfrom, AttackInfo? attackInfo = null)
    {

        var checkingItems = new CheckItems();
        if (isMagicDoor())
        {
            if (!applyfrom.canDoor())
            {
                await applyfrom.Pink("Please wait 5 seconds before casting Mystic Door again.");
                return null;
            }

            if (FieldLimit.DOOR.check(applyfrom.getMap().getFieldLimit()))
            {
                await applyfrom.Pink(ClientMessage.MysticDoor_CannotUseHere);
                return null;
            }
        }

        if (itemConNo != 0 && !applyfrom.HasItem(itemCon, itemConNo))
        {
            await applyfrom.SendPacket(PacketCreator.enableActions());
            return null;
        }

        // WZ 技能顶层 weapon 声明了武器类型（45/46/47/49）时，要求施法者当前装备的武器类型一致
        if (SourceTemplate is SkillTemplate { Weapon: > 0 } weaponSkillTemplate)
        {
            int equippedWeaponType = ItemId.GetWeaponType(
                applyfrom.getInventory(InventoryType.EQUIPPED).getItem(EquipSlot.Weapon)?.getItemId() ?? 0);
            if (equippedWeaponType != weaponSkillTemplate.Weapon)
            {
                return null;
            }
        }

        if (EffectTemplate is SkillLevelData skillLevelData)
        {
            if (skillLevelData.ItemConsume > 0)
            {
                if (!applyfrom.HasItem(skillLevelData.ItemConsume))
                {
                    return null;
                }
                checkingItems.ItemConsume = skillLevelData.ItemConsume;
            }

            int bulletCount = 0;
            if (skillLevelData.BulletCount > 0 || skillLevelData.BulletConsume > 0)
            {
                bool soulArrow = applyfrom.HasBuff(BuffStat.SOULARROW);
                bool shadowClaw = applyfrom.HasBuff(BuffStat.SHADOW_CLAW);

                bulletCount += skillLevelData.BulletCount;
                bulletCount += skillLevelData.BulletConsume;

                // 客户端 GetProperBulletPosition (0x949B5D)：SOULARROW / SHADOW_CLAW 跳过消耗校验并需要 1 发；
                // SHADOWPARTNER 时 v45 *= 2。IsBuff 的技能（当前只有 4121006 暗器伤人）走客户端 sub_949F5C：
                // 只要求同一 itemId 的 207xxxx 飞镖总持有量 >= bulletConsume，不乘 SHADOWPARTNER，也不受 SOULARROW / SHADOW_CLAW 影响。
                if (!IsBuff && (soulArrow || shadowClaw))
                {
                    bulletCount = 0;
                }

                if (bulletCount > 0 && !IsBuff && applyfrom.HasBuff(BuffStat.SHADOWPARTNER))
                {
                    bulletCount *= 2;
                }
            }

            if (bulletCount > 0)
            {
                var mainBullet = attackInfo?.RangedInfo != null
                    ? attackInfo.RangedInfo.GetBulletItem(bulletCount)
                    : applyfrom.GetProperBulletItem(bulletCount);
                if (mainBullet == 0)
                {
                    return null;
                }
                checkingItems.BulletItemId = mainBullet;
                checkingItems.BulletCount = bulletCount;
            }

            int money = skillLevelData.MoneyCon;
            if (money != 0)
            {
                int moneyMod = money / 2;
                money += Randomizer.nextInt(moneyMod);
                if (money > applyfrom.getMeso())
                {
                    return null;
                }

                checkingItems.MesoCost = money;
            }

            if (getSourceId() == Aran.COMBO_SMASH || getSourceId() == Aran.COMBO_DRAIN)
            {
                if (applyfrom.getCombo() < 30)
                {
                    return null;
                }
                checkingItems.AranCombo = true;
            }
            if (getSourceId() == Aran.COMBO_FENRIR)
            {
                if (applyfrom.getCombo() < 100)
                {
                    return null;
                }
                checkingItems.AranCombo = true;
            }
            if (getSourceId() == Aran.COMBO_TEMPEST || getSourceId() == Aran.COMBO_BARRIER)
            {
                if (applyfrom.getCombo() < 200)
                {
                    return null;
                }
                checkingItems.AranCombo = true;
            }
        }

        // 武陵道场特殊技能能量检测
        if (MapId.isDojo(applyfrom.MapModel.Id) && IsDojoEnergySkill() && applyfrom.getDojoEnergy() < 10000)
        {
            await applyfrom.SendPacket(PacketCreator.enableActions());
            return null;
        }

        // 技能/物品是否处于CD
        if (getCooldown() > 0 && applyfrom.skillIsCooling(getBuffSourceId()))
        {
            await applyfrom.getAutobanManager().AddPoint(AutobanFactory.FAST_ATTACK, $"技能处于CD SkillId={getBuffSourceId()}");
            await applyfrom.SendPacket(PacketCreator.enableActions());
            return null;
        }

        int mpCost = CalcMpCost(applyfrom);
        if (mpCost > 0)
        {
            // MP 不足时任何玩家（包括 GM）都不能释放
            if (applyfrom.MP - mpCost < 0)
            {
                await applyfrom.SendPacket(PacketCreator.enableActions());
                return null;
            }
            checkingItems.MpCost = mpCost;
        }

        int hpCost = CalcHpCost(applyfrom);
        // HP 不足（GM 由 applyHpMpChange 保底为 1）
        if (!applyfrom.isGM() && hpCost > 0 && applyfrom.HP - hpCost <= 0)
        {
            await applyfrom.SendPacket(PacketCreator.enableActions());
            return null;
        }
        checkingItems.HpCost = hpCost;

        return checkingItems;
    }

    /// <summary>
    /// 计算能够享受效果的玩家列表（包含施法者）
    /// </summary>
    private List<Player> GetAffectedPlayers(Player applyfrom, bool useMaxRange)
    {
        // 一般是组队BUFF，队伍最多6人
        List<Player> affectedPlayers = new(6) { applyfrom };

        if (isPartyBuff() && (applyfrom.Party > 0 || isGmBuff()))
        {
            List<Player> affecteds =
                (useMaxRange 
                ? applyfrom.getMap().getAllPlayers() 
                : applyfrom.getMap().GetPlayersInBox(calculateBoundingBox(applyfrom.getPosition(), applyfrom.isFacingLeft())).ToList());

            foreach (Player affected in affecteds)
            {
                if (affected != applyfrom && (isGmBuff() || applyfrom.getPartyId() == affected.getPartyId()))
                {
                    if (isResurrection() ^ affected.isAlive())
                    {
                        affectedPlayers.Add(affected);
                    }
                }
            }
        }

        return affectedPlayers;
    }

    /// <summary>
    /// 对单个目标释放效果
    /// </summary>
    private async Task<bool> ApplyEffect(Player applyfrom, Player applyto, bool isCaster, Point? pos, int affectedPlayers)
    {
        int hpRecovery = CalcHpRecovery(applyfrom, isCaster, affectedPlayers);
        int mpRecovery = CalcMpRecovery(applyfrom, isCaster);

        if (!isCaster && isResurrection())
        {
            hpRecovery = applyto.ActualMaxHP;
            await applyto.broadcastStance(applyto.isFacingLeft() ? 5 : 4);
        }

        if (hpRecovery != 0 || mpRecovery != 0)
        {
            if (!await applyto.applyHpMpChange(hpRecovery, mpRecovery))
            {
                await applyto.SendPacket(PacketCreator.enableActions());
                return false;
            }
        }

        if (isCaster && isMagicDoor())
        {
            // 一个玩家只能创建一个门
            var map = applyto.getMap();
            var playerPos = applyto.getPosition();
            var doorPosition = map.getGroundBelow(playerPos);

            // 必须站在平地上：脚下要有 foothold、不能是斜坡，且离地面不能超过阈值（防止空中施放）
            var foothold = map.Footholds.FindBelowFoothold(playerPos);
            if (foothold == null
                || foothold.IsSlope()
                || Math.Abs(doorPosition.Y - playerPos.Y) > DoorDeployMaxGroundDistance)
            {
                await applyto.Pink("Mystic Door cannot be cast on a slope, try elsewhere.");
                return false;
            }

            var door = Door.TryCreateDoor(applyto, doorPosition);
            if (door != null)
            {
                if (applyto.HasBuff(BuffStat.MysticDoor))
                {
                    await applyto.CancelBuff(BuffStat.MysticDoor);
                }

                applyto.Door = door;

                await door.Spawn();
            }
            else
            {
                await applyto.Pink("There are no door portals available for the town at this moment. Try again later.");
                return false;
            }
        }

        if (isDispel() && makeChanceResult())
        {
            await applyto.dispelDebuffs();
        }
        else if (isCureAllAbnormalStatus())
        {
            await applyto.purgeDebuffs();
        }

        if (EffectTemplate is IStatEffectExpInc expInc && expInc.ExpInc > 0)
        {
            await applyto.gainExp(expInc.ExpInc);
        }

        if (isCaster && EffectTemplate is TownScrollItemTemplate townScroll)
        {
            if (townScroll.MoveTo != applyto.getMapId())
            {
                IMap target;
                IPortal pt;

                if (townScroll.MoveTo == MapId.NONE)
                {
                    target = applyto.getMap().getReturnMap();
                    pt = target.getRandomPlayerSpawnpoint();
                }
                else
                {
                    target = applyto.getChannelServer().getMapFactory().getMap(townScroll.MoveTo);
                    if (townScroll.IgnoreContinent
                        || (applyto.IsSameContinent(townScroll.MoveTo)))
                    {
                        pt = target.getRandomPlayerSpawnpoint();
                    }
                    else
                    {
                        return false;
                    }
                }

                await applyto.changeMap(target, pt);
            }
            else
            {
                return false;
            }
        }

        SkillSummonData? summonData = SourceTemplate is SkillTemplate skillTemplate ? skillTemplate.SummonNode : null;

        if (overTime || isCygnusFA() || summonData != null)
        {
            if (isCaster && summonData != null && pos != null)
            {
                await applyto.CancelBuff(SummonMovementTypeExtensions.GetSummonMovementType(summonData) == SummonMovementType.STATIONARY ? BuffStat.PUPPET : BuffStat.SUMMON);
                await applyto.SendPacket(PacketCreator.enableActions());
            }

            await applyBuffEffect(applyfrom, applyto, isCaster);
        }

        if (EffectTemplate is MonsterCardItemTemplate monsterCardItem)
        {
            await applyto.Monsterbook.addCard(monsterCardItem.TemplateId);
        }

        if (EffectTemplate is IItemStatEffectMC mc)
        {
            if (mc.CP != 0)
            {
                if (applyto.getEventInstance() is not MonsterCarnivalEventInstanceManager eim)
                {
                    return false;
                }

                await eim.GainCP(applyto, mc.CP);
            }

            if (mc.CPSkill != 0 && applyto.Party > 0 && applyto.getMap().isCPQMap())
            {
                if (applyto.getEventInstance() is not MonsterCarnivalEventInstanceManager eim)
                {
                    return false;
                }

                // added by Drago (Dragohe4rt)
                var skill = CarnivalFactory.getInstance().getSkill(mc.CPSkill);
                if (skill != null)
                {
                    var dis = skill.getDisease();
                    var enemies = eim.GetEnemyMembers(applyto);
                    if (skill.targetsAll)
                    {
                        foreach (var chrApp in enemies)
                        {
                            if (chrApp.IsOnlined && chrApp.getMap().isCPQMap())
                            {
                                if (dis == null)
                                {
                                    await chrApp.dispel();
                                }
                                else
                                {
                                    MobSkill mobSkill = skill.getSkill();
                                    await chrApp.giveDebuff(dis.Value, mobSkill);
                                }
                            }
                        }
                    }
                    else
                    {
                        var chrApp = Randomizer.Select(enemies);
                        if (chrApp != null && chrApp.getMap().isCPQMap())
                        {
                            if (dis == null)
                            {
                                await chrApp.dispel();
                            }
                            else
                            {
                                MobSkill mobSkill = skill.getSkill();
                                await chrApp.giveDebuff(dis.Value, mobSkill);
                            }
                        }
                    }
                }
            }
        }

        if (EffectTemplate is IStatEffectIncMountFatigue mountFatigue && mountFatigue.IncFatigue != 0 && applyto.MountModel != null)
        {
            applyto.MountModel.setTiredness(applyto.MountModel.getTiredness() + mountFatigue.IncFatigue);
        }

        if (isCaster && summonData != null && pos != null)
        {
            Summon tosummon = new Summon(applyfrom, this, pos.Value);
            await applyfrom.getMap().spawnSummon(tosummon);
            applyfrom.addSummon(sourceid, tosummon);
            tosummon.addHP(x);
        }

        if (isMist())
        {
            if (isCaster)
            {
                Rectangle bounds = calculateBoundingBox(sourceid == NightWalker.POISON_BOMB ? pos!.Value : applyfrom.getPosition(), applyfrom.isFacingLeft());
                var mist = new PlayerMist(bounds, applyfrom, this);
                await applyfrom.getMap().spawnMist(mist, getDuration(), false);
            }
        }
        else if (isTimeLeap())
        {
            await applyto.removeAllCooldownsExcept(Buccaneer.TIME_LEAP, true);
        }
        else if (cureDebuffs.Count > 0)
        {
            await applyto.DispelDebuffs(cureDebuffs);
        }
        else if (isCaster && EffectTemplate is IItemStatEffectMobSkill mobSkillEffect && mobSkillEffect.MobSkill != null)
        {
            MobSkillType mobSkillType = MobSkillTypeUtils.from(mobSkillEffect.MobSkill.MobSkill);
            MobSkill ms = MobSkillFactory.getMobSkillOrThrow(mobSkillType, mobSkillEffect.MobSkill.Level);
            var dis = DiseaseInfo.GetBySkillTrust(mobSkillType);

            if (mobSkillEffect.MobSkill.Target > 0)
            {
                foreach (Player chr in applyto.getMap().getAllPlayers())
                {
                    if (chr.getId() != applyto.getId())
                    {
                        await chr.giveDebuff(dis, ms);
                    }
                }
            }
            else
            {
                await applyto.giveDebuff(dis, ms);
            }
        }

        return true;
    }

    /// <summary>
    /// 对施法者扣除消耗（HP/MP、冷却、物品等）
    /// </summary>
    private async Task ApplyCasterCost(Player applyfrom, CheckItems checkItems)
    {
        if (checkItems.HpCost != 0 || checkItems.MpCost != 0)
        {
            await applyfrom.applyHpMpChange(-checkItems.HpCost, -checkItems.MpCost);
        }

        var cooldownTime = getCooldown();
        // 武装 是在被破坏后进入CD
        if (cooldownTime > 0 && getBuffSourceId() != Corsair.BATTLE_SHIP)
        {
            if (isHerosWill(getBuffSourceId()) && YamlConfig.config.server.USE_FAST_REUSE_HERO_WILL)
            {
                cooldownTime /= 60;
            }

            await applyfrom.SendPacket(PacketCreator.skillCooldown(getBuffSourceId(), cooldownTime));
            applyfrom.addCooldown(getBuffSourceId(), applyfrom.Client.CurrentServer.Node.getCurrentTime(), 1000 * cooldownTime);
        }

        // 武陵道场 特殊技能重置能量条
        if (MapId.isDojo(applyfrom.MapModel.Id))
        {
            if (IsDojoEnergySkill())
            {
                applyfrom.setDojoEnergy(0);
                await applyfrom.Pink("As you used the secret skill, your energy bar has been reset.");
                await applyfrom.SendPacket(PacketCreator.getEnergy(SessionValues.Energy, applyfrom.getDojoEnergy()));
            }
        }

        if (itemCon != 0)
        {
            await InventoryManipulator.removeById(applyfrom.Client, ItemConstants.getInventoryType(itemCon), itemCon, itemConNo, false, true);
        }

        if (checkItems.BulletItemId > 0 && checkItems.BulletCount > 0)
        {
            await InventoryManipulator.removeById(applyfrom.Client, ItemConstants.getInventoryType(checkItems.BulletItemId), checkItems.BulletItemId, checkItems.BulletCount, false, true);
        }

        if (checkItems.ItemConsume > 0)
        {
            await InventoryManipulator.removeById(applyfrom.Client, ItemConstants.getInventoryType(checkItems.ItemConsume), checkItems.ItemConsume, 1, false, true);
        }

        if (checkItems.MesoCost > 0)
        {
            await applyfrom.GainMeso(-checkItems.MesoCost);
        }

        if (checkItems.AranCombo)
        {
            await applyfrom.setCombo(0);
        }
    }

    private async Task applyMonsterBuff(Player applyfrom)
    {
        var curPos = applyfrom.getPosition();
        Rectangle bounds = calculateBoundingBox(curPos, applyfrom.isFacingLeft());

        var affected = applyfrom.MapModel.QueryMapObjects()
            .AsValueEnumerable()
            .Where(x => bounds.Contains(x.getPosition()) && x.getType() == MapObjectType.MONSTER)
            .OrderBy(x => x.getPosition().distanceSq(curPos))
            .OfType<Monster>()
            .Take(mobCount)
            .ToList();

        var now = applyfrom.Client.CurrentServer.Node.getCurrentTime();
        foreach (var monster in affected)
        {
            if (isDispel())
            {
                await monster.RemoveBuffBySkillId(sourceid);
            }
            else if (isSeal() && monster.isBoss())
            {  // thanks IxianMace for noticing seal working on bosses
                // do nothing
            }
            else
            {
                if (makeChanceResult())
                {
                    await monster.RegisterDebuff(this, ToMonsterDebuff(monster, applyfrom, now));
                    if (isCrash())
                    {
                        await monster.RemoveBuffBySkillId(sourceid);
                    }
                }
            }
        }
    }

    private Rectangle calculateBoundingBox(Point posFrom, bool facingLeft)
    {
        Point mylt;
        Point myrb;
        if (facingLeft)
        {
            mylt = new Point(lt.Value.X + posFrom.X, lt.Value.Y + posFrom.Y);
            myrb = new Point(rb.Value.X + posFrom.X, rb.Value.Y + posFrom.Y);
        }
        else
        {
            myrb = new Point(-lt.Value.X + posFrom.X, rb.Value.Y + posFrom.Y);  // thanks Conrad, April for noticing a disturbance in AoE skill behavior after a hitched refactor here
            mylt = new Point(-rb.Value.X + posFrom.X, lt.Value.Y + posFrom.Y);
        }
        Rectangle bounds = new Rectangle(mylt.X, mylt.Y, myrb.X - mylt.X, myrb.Y - mylt.Y);
        return bounds;
    }

    public int getBuffLocalDuration()
    {
        return !YamlConfig.config.server.USE_BUFF_EVERLASTING ? duration : int.MaxValue;
    }

    public async Task applyComboBuff(Player applyto, int combo)
    {
        await applyto.UpdateBuff(BuffStat.ARAN_COMBO, holder =>
        {
            holder.Value = combo;
        }, async () =>
        {
            await applyBuffEffect(applyto, applyto, true);
        });
    }

    public async Task applyBeaconBuff(Player applyto, Monster mob)
    {
        var oHolder = applyto.GetBuffStatValue(BuffStat.HOMING_BEACON);
        if (oHolder != null && oHolder is EffectGuideBullet eHolder)
        {
            if (eHolder.MobOId != mob.getObjectId())
            {
                await applyto.CancelBuff(BuffStat.HOMING_BEACON);
                await applyBuffEffect(applyto, applyto, true, mob.getObjectId());
            }
        }
        else
        {
            await applyBuffEffect(applyto, applyto, true, mob.getObjectId());
        }
    }

    public async Task applyBuffEffect(Player applyfrom, Player applyto, bool isCaster, int extra0 = 0)
    {
        // 不需要在这里移除旧BUFF，会通过RegisterEffect处理
        //if (!isMonsterRiding() && !isCouponBuff() && !isMysticDoor() && !isHyperBody() && !isCombo())
        //{     
        //    // last mystic door already dispelled if it has been used before.
        //    await applyto.CancelBuffs(Statups.Keys);
        //}

        Dictionary<BuffStat, int> activeBuffs = Statups.ToDictionary();
        int localDuration = getBuffLocalDuration();

        int activeMorphId = 0;
        Mount? givemount = null;
        if (isMonsterRiding())
        {
            int ridingMountId = 0;

            var mount = applyfrom.getInventory(InventoryType.EQUIPPED).getItem(EquipSlot.Mount);
            if (mount != null)
            {
                ridingMountId = mount.getItemId();
            }

            if (sourceid == Corsair.BATTLE_SHIP)
            {
                ridingMountId = ItemId.BATTLESHIP;
            }
            else if (sourceid == Beginner.SPACESHIP || sourceid == Noblesse.SPACESHIP)
            {
                ridingMountId = 1932000 + applyto.getSkillLevel(sourceid);
            }
            else if (sourceid == Beginner.YETI_MOUNT1 || sourceid == Noblesse.YETI_MOUNT1 || sourceid == Legend.YETI_MOUNT1)
            {
                ridingMountId = 1932003;
            }
            else if (sourceid == Beginner.YETI_MOUNT2 || sourceid == Noblesse.YETI_MOUNT2 || sourceid == Legend.YETI_MOUNT2)
            {
                ridingMountId = 1932004;
            }
            else if (sourceid == Beginner.WITCH_BROOMSTICK || sourceid == Noblesse.WITCH_BROOMSTICK || sourceid == Legend.WITCH_BROOMSTICK)
            {
                ridingMountId = 1932005;
            }
            else if (sourceid == Beginner.BALROG_MOUNT || sourceid == Noblesse.BALROG_MOUNT || sourceid == Legend.BALROG_MOUNT)
            {
                ridingMountId = 1932010;
            }

            // thanks inhyuk for noticing some skill mounts not acting properly for other players when changing maps
            givemount = applyto.mount(ridingMountId, sourceid);

            activeBuffs[BuffStat.MONSTER_RIDING] = ridingMountId;
        }
        else if (EffectTemplate is IStatEffectMorph morph && morph.Valid())
        {
            // 存在随机，实际使用时附加
            activeMorphId = getMorph(applyto);
            activeBuffs[BuffStat.MORPH] = activeMorphId;
        }
        else if (isCombo())
        {
            activeBuffs[BuffStat.COMBO] = 1;
        }

        if (getBuffSourceId() == Aran.COMBO_ABILITY)
        {
            localDuration = int.MaxValue;
        }

        if (isCaster)
        {
            localDuration = alchemistModifyVal(applyfrom, localDuration, false);
            await applyto.BroadcastMap(EffectPacket.ForeignSkillEffect(applyto.Id, sourceid, SkillLevel, applyto.Level), applyto.Id);
        }

        if (activeBuffs.Count > 0)
        {
            long starttime = applyto.Client.CurrentServer.Node.getCurrentTime();
            var expiredAt = localDuration == -1 ? long.MaxValue : starttime + localDuration;
            var holders = activeBuffs.Select(x => Player.GetPlayerBuffStatValueHolder(applyto, x.Key, this, starttime, expiredAt, x.Value, extra0)).ToDictionary(x => x.BuffStat);

            if (isMonsterRiding())
            {
                if (sourceid == Corsair.BATTLE_SHIP)
                {
                    //hp
                    if (applyto.getBattleshipHp() <= 0)
                    {
                        applyto.resetBattleshipHp();
                    }
                }
            }
            else if (isEnrage())
            {
                // 葵花宝典固定消耗10
                await applyto.handleOrbconsume(10);
            }
            //CancelEffectAction cancelAction = new CancelEffectAction(applyto, this, starttime);
            //ScheduledFuture<?> schedule = TimerManager.getInstance().schedule(cancelAction, localDuration);
            await applyto.RegisterEffect(this, holders);
        }
    }

    /// <summary>
    /// 计算 HP 回复量（不含 hpCon 消耗）
    /// </summary>
    private int CalcHpRecovery(Player applyfrom, bool isCaster, int affectedPlayers)
    {
        int hpRecovery = 0;
        if (hp != 0)
        {
            if (!skill)
            {
                hpRecovery += isCaster ? alchemistModifyVal(applyfrom, hp, true) : hp;
                if (applyfrom.hasDisease(BuffStat.ZOMBIFY))
                {
                    hpRecovery /= 2;
                }
            }
            else
            {
                // assumption: this is heal
                float hpHeal = hp;
                if (sourceid == Cleric.HEAL)
                    hpHeal = (applyfrom.ActualMaxHP * (float)hp / (100.0f * affectedPlayers));

                hpRecovery += (int)hpHeal;
                if (applyfrom.hasDisease(BuffStat.ZOMBIFY))
                {
                    hpRecovery = -hpRecovery;
                }
            }
        }
        if (hpR != 0)
        {
            hpRecovery += (int)(applyfrom.ActualMaxHP * hpR) / (applyfrom.hasDisease(BuffStat.ZOMBIFY) ? 2 : 1);
        }
        if (isChakra())
        {
            hpRecovery += makeHealHP(getY() / 100.0, applyfrom.getTotalLuk(), 2.3, 3.5);
        }
        else if (sourceid == SuperGM.HEAL_PLUS_DISPEL)
        {
            hpRecovery += applyfrom.ActualMaxHP;
        }

        return hpRecovery;
    }

    /// <summary>
    /// 计算 HP 消耗量
    /// </summary>
    private int CalcHpCost(Player applyfrom)
    {
        if (hpCon == 0)
        {
            return 0;
        }

        // 治疗技能在僵尸状态下不会消耗 HP
        if (skill && hp != 0 && applyfrom.hasDisease(BuffStat.ZOMBIFY))
        {
            return 0;
        }

        return hpCon;
    }

    private int makeHealHP(double rate, double stat, double lowerfactor, double upperfactor)
    {
        return (int)((Randomizer.nextDouble() * ((int)(stat * upperfactor * rate) - (int)(stat * lowerfactor * rate) + 1)) + (int)(stat * lowerfactor * rate));
    }

    /// <summary>
    /// 计算 MP 回复量（不含 mpCon 消耗）
    /// </summary>
    private int CalcMpRecovery(Player applyfrom, bool isCaster)
    {
        int mpRecovery = 0;
        if (mp != 0)
        {
            mpRecovery += isCaster ? alchemistModifyVal(applyfrom, mp, true) : mp;
        }
        if (mpR != 0)
        {
            mpRecovery += (int)(applyfrom.ActualMaxMP * mpR);
        }
        if (sourceid == SuperGM.HEAL_PLUS_DISPEL)
        {
            mpRecovery += applyfrom.ActualMaxMP;
        }

        return mpRecovery;
    }

    /// <summary>
    /// 计算 MP 消耗量
    /// </summary>
    private int CalcMpCost(Player applyfrom)
    {
        if (mpCon == 0)
        {
            return 0;
        }

        double mod = 1.0;
        bool isAFpMage = applyfrom.getJob().isA(Job.FP_MAGE);
        bool isCygnus = applyfrom.getJob().isA(Job.BLAZEWIZARD2);
        bool isEvan = applyfrom.getJob().isA(Job.EVAN7);
        if (isAFpMage || isCygnus || isEvan || applyfrom.getJob().isA(Job.IL_MAGE))
        {
            Skill amp = isAFpMage ? SkillFactory.GetSkillTrust(FPMage.ELEMENT_AMPLIFICATION) : (isCygnus ? SkillFactory.GetSkillTrust(BlazeWizard.ELEMENT_AMPLIFICATION) : (isEvan ? SkillFactory.GetSkillTrust(Evan.MAGIC_AMPLIFICATION) : SkillFactory.GetSkillTrust(ILMage.ELEMENT_AMPLIFICATION)));
            int ampLevel = applyfrom.getSkillLevel(amp);
            if (ampLevel > 0)
            {
                mod = amp.getEffect(ampLevel).getX() / 100.0;
            }
        }
        int mpCost = (int)(mpCon * mod);

        int? curBuffValue;
        if (applyfrom.HasBuff(BuffStat.INFINITY))
        {
            mpCost = 0;
        }
        else if ((curBuffValue = applyfrom.getBuffedValue(BuffStat.CONCENTRATE)) != null)
        {
            mpCost -= (int)(mpCost * (curBuffValue.Value / 100.0));
        }

        return mpCost;
    }

    private int alchemistModifyVal(Player chr, int val, bool withX)
    {
        if (!skill && (chr.getJob().isA(Job.HERMIT) || chr.getJob().isA(Job.NIGHTWALKER3)))
        {
            var alchemistEffect = getAlchemistEffect(chr);
            if (alchemistEffect != null)
            {
                return (int)(val * ((withX ? alchemistEffect.getX() : alchemistEffect.getY()) / 100.0));
            }
        }
        return val;
    }

    private StatEffect? getAlchemistEffect(Player chr)
    {
        int id = Hermit.ALCHEMIST;
        if (chr.isCygnus())
        {
            id = NightWalker.ALCHEMIST;
        }
        var skill = SkillFactory.GetSkillTrust(id);
        int alchemistLevel = chr.getSkillLevel(skill);
        return alchemistLevel == 0 ? null : skill.getEffect(alchemistLevel);
    }

    private bool isGmBuff()
    {
        switch (sourceid)
        {
            case Beginner.ECHO_OF_HERO:
            case Noblesse.ECHO_OF_HERO:
            case Legend.ECHO_OF_HERO:
            case Evan.ECHO_OF_HERO:
            case SuperGM.HEAL_PLUS_DISPEL:
            case SuperGM.HASTE:
            case SuperGM.HOLY_SYMBOL:
            case SuperGM.BLESS:
            case SuperGM.RESURRECTION:
            case SuperGM.HYPER_BODY:
                return true;
            default:
                return false;
        }
    }

    private bool isMonsterBuff()
    {
        if (!skill)
        {
            return false;
        }
        switch (sourceid)
        {
            case Page.THREATEN:
            case FPWizard.SLOW:
            case ILWizard.SLOW:
            case FPMage.SEAL:
            case ILMage.SEAL:
            case Priest.DOOM:
            case Hermit.SHADOW_WEB:
            case NightLord.NINJA_AMBUSH:
            case Shadower.NINJA_AMBUSH:
            case BlazeWizard.SLOW:
            case BlazeWizard.SEAL:
            case NightWalker.SHADOW_WEB:
            case Crusader.ARMOR_CRASH:
            case DragonKnight.POWER_CRASH:
            case WhiteKnight.MAGIC_CRASH:
            case Priest.DISPEL:
            case SuperGM.HEAL_PLUS_DISPEL:
                return true;
        }
        return false;
    }

    private bool isPartyBuff()
    {
        if (lt == null || rb == null)
        {
            return false;
        }
        // wk charges have lt and rb set but are neither player nor monster buffs
        return (sourceid < 1211003 || sourceid > 1211008) && sourceid != Paladin.SWORD_HOLY_CHARGE && sourceid != Paladin.BW_HOLY_CHARGE && sourceid != DawnWarrior.SOUL_CHARGE;
    }

    private bool isHeal()
    {
        return sourceid == Cleric.HEAL || sourceid == SuperGM.HEAL_PLUS_DISPEL;
    }

    /// <summary>
    /// 复活术
    /// </summary>
    /// <returns></returns>
    private bool isResurrection()
    {
        return sourceid == Bishop.RESURRECTION || sourceid == GM.RESURRECTION || sourceid == SuperGM.RESURRECTION;
    }

    private bool isTimeLeap()
    {
        return sourceid == Buccaneer.TIME_LEAP;
    }

    public bool isDragonBlood()
    {
        return skill && sourceid == DragonKnight.DRAGON_BLOOD;
    }

    public bool isBerserk()
    {
        return skill && sourceid == DarkKnight.BERSERK;
    }

    public bool isRecovery()
    {
        return sourceid == Beginner.RECOVERY || sourceid == Noblesse.RECOVERY || sourceid == Legend.RECOVERY || sourceid == Evan.RECOVERY;
    }

    public bool isMapChair()
    {
        return sourceid == Beginner.MAP_CHAIR || sourceid == Noblesse.MAP_CHAIR || sourceid == Legend.MAP_CHAIR;
    }

    public static bool isMapChair(int sourceid)
    {
        return sourceid == Beginner.MAP_CHAIR || sourceid == Noblesse.MAP_CHAIR || sourceid == Legend.MAP_CHAIR;
    }

    public static bool isHpMpRecovery(int sourceid)
    {
        return sourceid == ItemId.RUSSELLONS_PILLS || sourceid == ItemId.SORCERERS_POTION || sourceid == 2022546;
    }

    public static bool isAriantShield(int sourceid)
    {
        return sourceid == ItemId.ARPQ_SHIELD;
    }

    private bool isDs()
    {
        return skill && (sourceid == Rogue.DARK_SIGHT || sourceid == NightWalker.DARK_SIGHT);
    }

    private bool isWw()
    {
        return skill && (sourceid == WindArcher.WIND_WALK);
    }

    private bool isCombo()
    {
        return skill && (sourceid == Crusader.COMBO || sourceid == DawnWarrior.COMBO);
    }

    private bool isEnrage()
    {
        return skill && sourceid == Hero.ENRAGE;
    }

    public bool isBeholder()
    {
        return skill && sourceid == DarkKnight.BEHOLDER;
    }

    private bool isShadowPartner()
    {
        return skill && (sourceid == Hermit.SHADOW_PARTNER || sourceid == NightWalker.SHADOW_PARTNER);
    }

    private bool isChakra()
    {
        return skill && sourceid == ChiefBandit.CHAKRA;
    }

    private bool isCouponBuff()
    {
        return ItemId.isRateCoupon(sourceid);
    }

    private bool isAriantShield()
    {
        int itemid = sourceid;
        return isAriantShield(itemid);
    }

    public bool isMonsterRiding()
    {
        return skill && (sourceid % 10000000 == 1004 || sourceid == Corsair.BATTLE_SHIP || sourceid == Beginner.SPACESHIP || sourceid == Noblesse.SPACESHIP
                || sourceid == Beginner.YETI_MOUNT1 || sourceid == Beginner.YETI_MOUNT2 || sourceid == Beginner.WITCH_BROOMSTICK || sourceid == Beginner.BALROG_MOUNT
                || sourceid == Noblesse.YETI_MOUNT1 || sourceid == Noblesse.YETI_MOUNT2 || sourceid == Noblesse.WITCH_BROOMSTICK || sourceid == Noblesse.BALROG_MOUNT
                || sourceid == Legend.YETI_MOUNT1 || sourceid == Legend.YETI_MOUNT2 || sourceid == Legend.WITCH_BROOMSTICK || sourceid == Legend.BALROG_MOUNT);
    }

    public bool isMagicDoor()
    {
        return skill && sourceid == Priest.MYSTIC_DOOR;
    }

    public bool isPoison()
    {
        return skill && (sourceid == FPMage.POISON_MIST || sourceid == FPWizard.POISON_BREATH || sourceid == FPMage.ELEMENT_COMPOSITION || sourceid == NightWalker.POISON_BOMB || sourceid == BlazeWizard.FLAME_GEAR);
    }

    private bool isMist()
    {
        return skill
            &&
            (sourceid == FPMage.POISON_MIST
            || sourceid == Shadower.SMOKE_SCREEN
            || sourceid == BlazeWizard.FLAME_GEAR
            || sourceid == NightWalker.POISON_BOMB
            || sourceid == Evan.RECOVERY_AURA);
    }

    private bool isSoulArrow()
    {
        return skill && (sourceid == Hunter.SOUL_ARROW || sourceid == Crossbowman.SOUL_ARROW || sourceid == WindArcher.SOUL_ARROW);
    }

    private bool isCrash()
    {
        return skill && (sourceid == DragonKnight.POWER_CRASH || sourceid == Crusader.ARMOR_CRASH || sourceid == WhiteKnight.MAGIC_CRASH);
    }

    private bool isSeal()
    {
        return skill && (sourceid == ILMage.SEAL || sourceid == FPMage.SEAL || sourceid == BlazeWizard.SEAL);
    }

    private bool isDispel()
    {
        return skill && (sourceid == Priest.DISPEL || sourceid == SuperGM.HEAL_PLUS_DISPEL);
    }

    private bool isCureAllAbnormalStatus()
    {
        return skill && isHerosWill(sourceid);
    }

    public static bool isHerosWill(int skillid)
    {
        switch (skillid)
        {
            case Hero.HEROS_WILL:
            case Paladin.HEROS_WILL:
            case DarkKnight.HEROS_WILL:
            case FPArchMage.HEROS_WILL:
            case ILArchMage.HEROS_WILL:
            case Bishop.HEROS_WILL:
            case Bowmaster.HEROS_WILL:
            case Marksman.HEROS_WILL:
            case NightLord.HEROS_WILL:
            case Shadower.HEROS_WILL:
            case Buccaneer.PIRATES_RAGE:
            case Aran.HEROS_WILL:
                return true;

            default:
                return false;
        }
    }

    private bool isWkCharge()
    {
        if (!skill)
        {
            return false;
        }

        return Statups.ContainsKey(BuffStat.WK_CHARGE);
    }

    private bool isDash()
    {
        return skill && (sourceid == Pirate.DASH || sourceid == ThunderBreaker.DASH || sourceid == Beginner.SPACE_DASH || sourceid == Noblesse.SPACE_DASH);
    }

    private bool isSkillMorph()
    {
        return skill && (sourceid == Buccaneer.SUPER_TRANSFORMATION || sourceid == Marauder.TRANSFORMATION || sourceid == WindArcher.EAGLE_EYE || sourceid == ThunderBreaker.TRANSFORMATION);
    }

    private bool isInfusion()
    {
        return skill && (sourceid == Buccaneer.SPEED_INFUSION || sourceid == Corsair.SPEED_INFUSION || sourceid == ThunderBreaker.SPEED_INFUSION);
    }

    private bool isCygnusFA()
    {
        return skill && (sourceid == DawnWarrior.FINAL_ATTACK || sourceid == WindArcher.FINAL_ATTACK);
    }

    private bool isHyperBody()
    {
        return skill && (sourceid == Spearman.HYPER_BODY || sourceid == GM.HYPER_BODY || sourceid == SuperGM.HYPER_BODY);
    }

    /// <summary>
    /// 武陵道场内的特殊技能
    /// </summary>
    /// <returns></returns>
    public bool IsDojoEnergySkill()
    {
        if (isSkill())
        {
            var tSkill = sourceid % 10000000;
            return tSkill == 1009 || tSkill == 1010 || tSkill == 1011;
        }
        return false;
    }

    private int getMorph(Player chr)
    {
        if (EffectTemplate is IStatEffectMorph morph && morph.Valid())
        {
            if (morph.Morph > 0)
            {
                if (morph.Morph == 1000 || morph.Morph == 1001 || morph.Morph == 1003)
                {
                    return chr.getGender() == 0 ? morph.Morph : morph.Morph + 100;
                }
                return morph.Morph;
            }

            if (morph.MorphRandom.Length > 0)
            {
                var item = new LotteryMachine<MorphRandomData, int>(morph.MorphRandom, x => x.Prob).GetRandomItem();
                return item.Morph;
            }
        }
        return 0;
    }


    [Obsolete]
    private SummonMovementType? getSummonMovementType()
    {
        if (!skill)
        {
            return null;
        }
        return SummonMovementTypeExtensions.GetSummonMovementTypeFromSkillId(sourceid);
    }

    public bool isSkill()
    {
        return skill;
    }

    public int getSourceId()
    {
        return sourceid;
    }

    public int getBuffSourceId()
    {
        return skill ? sourceid : -sourceid;
    }

    public bool makeChanceResult()
    {
        return prop == 100 || Randomizer.nextInt(100) < prop;
    }

    /*
     private static class CancelEffectAction : Runnable {

     private StatEffect effect;
     private WeakReference<Player> target;
     private long startTime;

     public CancelEffectAction(Player target, StatEffect effect, long startTime) {
     this.effect = effect;
     this.target = new WeakReference<>(target);
     this.startTime = startTime;
     }

     public override async Task run() {
     Player realTarget = target.get();
     if (realTarget != null) {
     realTarget.cancelEffect(effect, false, startTime);
     }
     }
     }
     */
    public short getHp()
    {
        return hp;
    }

    public short getMp()
    {
        return mp;
    }

    public double getHpRate()
    {
        return hpR;
    }

    public double getMpRate()
    {
        return mpR;
    }

    public sbyte getHpR()
    {
        return mhpR;
    }

    public sbyte getMpR()
    {
        return mmpR;
    }

    public short getHpCon()
    {
        return hpCon;
    }

    public short getMpCon()
    {
        return mpCon;
    }

    public short getMatk()
    {
        return matk;
    }

    public short getWatk()
    {
        return watk;
    }

    public int getDuration()
    {
        return duration;
    }

    public bool sameSource(StatEffect effect)
    {
        return this.sourceid == effect.sourceid && this.skill == effect.skill;
    }

    public int getX()
    {
        return x;
    }

    public int getY()
    {
        return y;
    }

    public int getDamage()
    {
        return damage;
    }

    public int getAttackCount()
    {
        return attackCount;
    }

    public int getMobCount()
    {
        return mobCount;
    }

    public int getFixDamage()
    {
        return fixdamage;
    }

    public short getBulletCount()
    {
        return bulletCount;
    }

    public int getMoneyCon()
    {
        return moneyCon;
    }

    public int getCooldown()
    {
        return cooldown;
    }

    public Skill? GetSkill() => skill ? SkillFactory.getSkill(sourceid) : null;

    public BuffSourceType Type => isSkill() ? BuffSourceType.Skill : BuffSourceType.Item;
    public int GetEncodeId()
    {
        return getBuffSourceId();
    }

    public Dictionary<MonsterStatus, MonsterDebuff> ToMonsterDebuff(Monster mob, Player chr, long now, long duration = -1)
    {
        duration = duration == -1 ? getDuration() : duration;
        return MonsterStatuses.ToDictionary(x => x.Key, x =>
        {
            if (x.Key == MonsterStatus.POISON)
            {
                var poisonDamage = Math.Min(short.MaxValue, (mob.getMaxHp() / (70.0 - SkillLevel) + 0.999));
                if (getBuffSourceId() == Outlaw.BURST_FIRE)
                {
                    var passive = chr.GetPlayerSkillEffect(Corsair.ELEMENTAL_BOOST);
                    if (passive != null)
                    {
                        poisonDamage += poisonDamage * (passive.getX() / 100.0);
                    }
                }
                return new MonsterPosion(mob, chr.getObjectId(), x.Key, this, (int)poisonDamage, now, now + duration);
            }
            if (x.Key == MonsterStatus.VENOMOUS_WEAPON)
            {
                var matk = getMatk();
                int luk = chr.getLuk();
                int maxDmg = (int)Math.Ceiling(Math.Min(short.MaxValue, 0.2 * luk * matk));
                int minDmg = (int)Math.Ceiling(Math.Min(short.MaxValue, 0.1 * luk * matk));
                int gap = maxDmg - minDmg;
                if (gap == 0)
                {
                    gap = 1;
                }
                int poisonDamage = 0;
                for (int i = 0; i < mob.getVenomMulti(); i++)
                {
                    poisonDamage += (Randomizer.nextInt(gap) + minDmg);
                }
                poisonDamage = Math.Min(short.MaxValue, poisonDamage);
                return new MonsterVenom(mob, chr.getObjectId(), x.Key, this, poisonDamage, now, now + duration);
            }
            if (x.Key == MonsterStatus.NINJA_AMBUSH)
            {
                int damage = (int)((chr.getStr() + chr.getLuk()) * ((3.7 * getDamage()) / 100.0));
                return new MonsterNinja(mob, chr.getObjectId(), x.Key, this, damage, now, now + duration);
            }
            if (x.Key == MonsterStatus.FREEZE)
            {
                if (getBuffSourceId() == Outlaw.ICE_SPLITTER)
                {
                    var passive = chr.GetPlayerSkillEffect(Corsair.ELEMENTAL_BOOST);
                    if (passive != null)
                    {
                        duration += passive.getY() * 1000;
                    }
                }
            }
            return new MonsterDebuff(mob, chr.getObjectId(), x.Key, this, x.Value, now, now + duration);
        });
    }

    public bool IgnoreGlobalIntervalCheck()
    {
        return GetSkill()?.IgnoreGlobalCheck() ?? false;
    }

    public bool IgnoreIntervalCheck()
    {
        return GetSkill()?.SkillTemplate.HasKeydown ?? false;
    }
}
