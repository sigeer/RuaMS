/*
 This file is part of the OdinMS Maple Story NewServer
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


using Application.Core.Channel.DataProviders;
using Application.Core.Game.Gameplay;
using Application.Core.Game.Life;
using Application.Core.Game.Maps;
using Application.Core.Game.Skills;
using Application.Core.Server;
using client.autoban;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.Net.Handlers;

public abstract class AbstractDealDamageHandler : ChannelHandlerBase
{
    private const int EXPLODED_MESO_SPREAD_DELAY = 100;
    private const int EXPLODED_MESO_MAX_DELAY = 1000;

    protected readonly ILogger<AbstractDealDamageHandler> _logger;
    protected AbstractDealDamageHandler(ILogger<AbstractDealDamageHandler> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// 是否为远程攻击，决定 parseDamage 的包体布局
    /// </summary>
    protected virtual bool IsRangedAttack => false;

    /// <summary>
    /// 是否为魔法攻击，决定伤害公式与包体解析
    /// </summary>
    protected virtual bool IsMagicAttack => false;

    /// <summary>
    /// 是否校验/提交技能内置CD
    /// </summary>
    protected virtual bool CheckSkillInnerCooldown => true;

    /// <summary>
    /// 攻击前是否执行玩家状态副作用（取消隐身类buff、道场能量等）
    /// </summary>
    protected virtual bool ApplyAttackSideEffects => true;

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        var chr = c.OnlinedCharacter;
        if (await chr.MapModel.isOwnershipRestricted(chr))
        {
            return;
        }

        var attack = await parseDamage(p, chr, IsRangedAttack, IsMagicAttack);

        // 1. 玩家状态检测
        if (!chr.CanUseSkill())
        {
            return;
        }

        // 2. 攻击数量校验
        if (!(await CheckAttackMobCount(chr, attack)))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (CheckSkillInnerCooldown && !chr.CheckInnerCooldown(now, attack.RawAttackEffect))
        {
            await chr.getAutobanManager().AddPoint(AutobanFactory.FAST_ATTACK, $"无视了内置CD");
            return;
        }

        // 3. 技能释放（消耗、计算CD）
        if (!await ApplyAttackSkill(chr, attack))
        {
            return;
        }

        if (ApplyAttackSideEffects)
        {
            await chr.BeforeApplySkillWhenAttack(attack);
        }
        if (CheckSkillInnerCooldown)
        {
            chr.CommitInnerCooldown(now, attack.RawAttackEffect);
        }
        // 4. 广播数据包 + 伤害结算
        await HandleAttack(chr, attack);

    }

    protected abstract Task HandleAttack(Player chr, AttackInfo attack);

    /// <summary>
    /// 校验攻击目标数量是否超过技能上限
    /// </summary>
    protected async Task<bool> CheckAttackMobCount(Player player, AttackInfo attack)
    {
        StatEffect? attackEffect = attack.RawAttackEffect as StatEffect;
        if (attackEffect == null)
        {
            return true;
        }

        int mobCount = attackEffect.getMobCount();
        if (attack.skill == DawnWarrior.FINAL_ATTACK || attack.skill == WindArcher.FINAL_ATTACK)
        {
            // prevent cygnus FA refreshing
            mobCount = 15;
        }
        else if (attack.skill == Page.FINAL_ATTACK_BW
            || attack.skill == Page.FINAL_ATTACK_SWORD
            || attack.skill == Fighter.FINAL_ATTACK_SWORD
            || attack.skill == Fighter.FINAL_ATTACK_AXE
            || attack.skill == Spearman.FINAL_ATTACK_SPEAR
            || attack.skill == Spearman.FINAL_ATTACK_POLEARM
            || attack.skill == Hunter.FINAL_ATTACK
            || attack.skill == Crossbowman.FINAL_ATTACK)
        {
            mobCount = 15;//:(
        }
        else if (attack.skill == Aran.HIDDEN_FULL_DOUBLE
            || attack.skill == Aran.HIDDEN_FULL_TRIPLE
            || attack.skill == Aran.HIDDEN_OVER_DOUBLE
            || attack.skill == Aran.HIDDEN_OVER_TRIPLE)
        {
            mobCount = 12;
        }

        if (attack.numAttacked > mobCount)
        {
            await player.getAutobanManager().Autoban(AutobanFactory.MOB_COUNT, "Skill: " + attack.skill + "; Count: " + attack.numAttacked + " Max: " + mobCount);
            return false;
        }
        return true;
    }

    /// <summary>
    /// 技能释放：应用技能效果并提交技能状态（冷却等）
    /// <para>返回 false 时调用方不应广播攻击包、也不应结算伤害</para>
    /// </summary>
    protected async Task<bool> ApplyAttackSkill(Player player, AttackInfo attack)
    {
        if (attack.RawAttackEffect is StatEffect attackEffect)
        {
            if (attack.skill == Cleric.HEAL)
            {

            }
            else if (attack.skill == Aran.BODY_PRESSURE || attack.skill == Marauder.ENERGY_CHARGE || attack.skill == ThunderBreaker.ENERGY_CHARGE)
            {
                // thanks IxianMace for noticing Energy Charge skills refreshing on touch
                // prevent touch dmg skills refreshing
            }
            else if (attack.skill == DawnWarrior.FINAL_ATTACK || attack.skill == WindArcher.FINAL_ATTACK)
            {

            }
            else if (attack.skill == NightWalker.POISON_BOMB)
            {
                return await attackEffect.applyTo(player, new Point(attack.position.X, attack.position.Y));
            }
            else
            {
                return await attackEffect.applyTo(player);
            }
        }
        return true;
    }

    protected async Task applyAttack(AttackInfo attack, Player player)
    {
        var map = player.getMap();
        long now = player.Client.CurrentServer.Node.getCurrentTime();
        StatEffect? attackEffect = attack.RawAttackEffect as StatEffect;
        try
        {
            var eaterSkillEffect = player.GetPlayerSkillEffect((player.getJob().getId() - (player.getJob().getId() % 10)) * 10000);
            //WTF IS THIS F3,1
            /*if (attackCount != attack.numDamage && attack.skill != ChiefBandit.MESO_EXPLOSION && attack.skill != NightWalker.VAMPIRE && attack.skill != WindArcher.WIND_SHOT && attack.skill != Aran.COMBO_SMASH && attack.skill != Aran.COMBO_FENRIR && attack.skill != Aran.COMBO_TEMPEST && attack.skill != NightLord.NINJA_AMBUSH && attack.skill != Shadower.NINJA_AMBUSH) {
                return;
            }*/

            int totDamage = 0;

            if (attack.skill == ChiefBandit.MESO_EXPLOSION)
            {
                await removeExplodedMesos(map, attack);
            }
            foreach (var target in attack.targets)
            {
                var monster = map.getMonsterByOid(target.Key);
                if (monster != null)
                {
                    double distance = player.getPosition().distanceSq(monster.getPosition());
                    double distanceToDetect = 200000.0;

                    if (attack.ranged)
                    {
                        distanceToDetect += 400000;
                    }

                    if (attack.magic)
                    {
                        distanceToDetect += 200000;
                    }

                    if (player.getJob().isA(Job.ARAN1))
                    {
                        distanceToDetect += 200000; // Arans have extra range over normal warriors.
                    }

                    if (attack.skill == Aran.COMBO_SMASH || attack.skill == Aran.BODY_PRESSURE)
                    {
                        distanceToDetect += 40000;
                    }
                    else if (attack.skill == Bishop.GENESIS || attack.skill == ILArchMage.BLIZZARD || attack.skill == FPArchMage.METEOR_SHOWER)
                    {
                        distanceToDetect += 275000;
                    }
                    else if (attack.skill == Hero.BRANDISH || attack.skill == DragonKnight.SPEAR_CRUSHER || attack.skill == DragonKnight.POLE_ARM_CRUSHER)
                    {
                        distanceToDetect += 40000;
                    }
                    else if (attack.skill == DragonKnight.DRAGON_ROAR || attack.skill == SuperGM.SUPER_DRAGON_ROAR)
                    {
                        distanceToDetect += 250000;
                    }
                    else if (attack.skill == Shadower.BOOMERANG_STEP)
                    {
                        distanceToDetect += 60000;
                    }

                    if (distance > distanceToDetect)
                    {
                        player.getAutobanManager().Alert(AutobanFactory.DISTANCE_HACK, "Distance Sq to monster: " + distance + " SID: " + attack.skill + " MID: " + monster.getId());
                        await monster.refreshMobPosition();
                    }

                    int totDamageToOneMonster = 0;
                    var onedList = (target.Value?.damageLines ?? [])
                        .Select(x => x.Damage)
                        .ToArray();

                    totDamageToOneMonster = onedList.Sum();
                    totDamage += totDamageToOneMonster;
                    await monster.aggroMonsterDamage(player, totDamageToOneMonster);

                    #region 主动技能特殊效果
                    if (attack.skill == Marauder.ENERGY_DRAIN
                        || attack.skill == ThunderBreaker.ENERGY_DRAIN
                        || attack.skill == NightWalker.VAMPIRE
                        || attack.skill == Assassin.DRAIN)
                    {

                        await player.UpdateStatsChunk(async () =>
                        {
                            // 按造成伤害的百分比恢复HP，最大不超过Monster血量上限，自身血量上限的50%
                            await player.ChangeHP(
                                Math.Min(monster.getMaxHp(),
                                Math.Min((int)(totDamage * (double)attackEffect!.getX() / 100.0),
                                player.ActualMaxHP / 2)));
                        });
                    }
                    else if (attack.skill == Bandit.STEAL)
                    {
                        var steal = SkillFactory.GetSkillTrust(Bandit.STEAL);
                        if (monster.getStolen().Count < 1)
                        {
                            // One steal per mob <3
                            if (steal.getEffect(player.getSkillLevel(steal)).makeChanceResult())
                            {
                                monster.addStolen(0);

                                MonsterInformationProvider mi = MonsterInformationProvider.getInstance();
                                List<int> dropPool = mi.retrieveDropPool(monster.getId());
                                if (dropPool.Count > 0)
                                {
                                    int rndPool = (int)Math.Floor(Randomizer.nextDouble() * dropPool[dropPool.Count - 1]);

                                    int i = 0;
                                    while (rndPool >= dropPool[i])
                                    {
                                        i++;
                                    }

                                    List<DropEntry> toSteal = new();
                                    toSteal.Add(mi.retrieveDrop(monster.getId())[i]);

                                    await map.DropItemFromMonsterBySteal(toSteal, player, monster, target.Value!.delay);
                                    monster.addStolen(toSteal[0].ItemId);
                                }
                            }
                        }
                    }
                    else if (attack.skill == FPArchMage.FIRE_DEMON)
                    {
                        long duration = (attackEffect!.getDuration());
                        monster.setTempEffectiveness(Element.ICE, ElementalEffectiveness.WEAK, duration);
                    }
                    else if (attack.skill == ILArchMage.ICE_DEMON)
                    {
                        long duration = (attackEffect!.getDuration());
                        monster.setTempEffectiveness(Element.FIRE, ElementalEffectiveness.WEAK, duration);
                    }
                    else if (attack.skill == DragonKnight.SACRIFICE)
                    {
                        await player.safeAddHP(-1 * totDamageToOneMonster * attackEffect!.getX() / 100);
                    }
                    else if (attack.skill == WhiteKnight.CHARGE_BLOW)
                    {
                        bool advcharge_prob = false;
                        var advchargeSkillEffect = player.GetPlayerSkillEffect(Paladin.ADVANCED_CHARGE);
                        if (advchargeSkillEffect != null)
                        {
                            advcharge_prob = advchargeSkillEffect.makeChanceResult();
                        }
                        if (!advcharge_prob)
                        {
                            await player.CancelBuff(BuffStat.WK_CHARGE);
                        }
                    }
                    #endregion

                    #region 临时被动技能效果
                    var pickPocketBuff = player.GetBuffStatValue(BuffStat.PICKPOCKET);
                    if (pickPocketBuff != null
                        && (attack.skill == 0
                            || attack.skill == Rogue.DOUBLE_STAB
                            || attack.skill == Bandit.SAVAGE_BLOW
                            || attack.skill == ChiefBandit.ASSAULTER
                            || attack.skill == ChiefBandit.BAND_OF_THIEVES
                            || attack.skill == Shadower.ASSASSINATE
                            || attack.skill == Shadower.TAUNT
                            || attack.skill == Shadower.BOOMERANG_STEP))
                    {
                        int picklv = pickPocketBuff.Effect.SkillLevel;
                        if (picklv > 0)
                        {
                            short delay = 0;
                            var maxmeso = pickPocketBuff.Value;
                            foreach (var eachd in onedList)
                            {
                                if (eachd > 0 && pickPocketBuff.Effect.makeChanceResult())
                                {
                                    int meso = Math.Min((int)Math.Max((double)((eachd / 20000) * maxmeso), 1), maxmeso);
                                    var position = new Point(monster.getPosition().X + Randomizer.nextInt(100) - 50, monster.getPosition().Y);
                                    await map.spawnMesoDrop(meso, position, monster, player, true, DropType.FreeForAll, delay);
                                    delay += 100;
                                }
                            }
                        }
                    }

                    var hamstringBuff = player.GetBuffStatValue(BuffStat.HAMSTRING);
                    if (hamstringBuff != null)
                    {
                        if (hamstringBuff.Effect.makeChanceResult())
                        {
                            await monster.RegisterDebuff(player, hamstringBuff.Effect, hamstringBuff.Effect.ToMonsterDebuff(monster, player, now, hamstringBuff.Effect.getY() * 1000));
                        }
                    }
                    var evanSlowBuff = player.GetBuffStatValue(BuffStat.SLOW);
                    if (evanSlowBuff != null)
                    {
                        if (evanSlowBuff.Effect.makeChanceResult())
                        {
                            await monster.RegisterDebuff(player, evanSlowBuff.Effect, evanSlowBuff.Effect.ToMonsterDebuff(monster, player, now, evanSlowBuff.Effect.getY() * 60 * 1000));
                        }
                    }
                    var blindBuff = player.GetBuffStatValue(BuffStat.BLIND);
                    if (blindBuff != null)
                    {
                        if (blindBuff.Effect.makeChanceResult())
                        {
                            await monster.RegisterDebuff(player, blindBuff.Effect, blindBuff.Effect.ToMonsterDebuff(monster, player, now, blindBuff.Effect.getY() * 1000));
                        }
                    }

                    var wkChargeBuff = player.GetBuffStatValue(BuffStat.WK_CHARGE);
                    if (wkChargeBuff != null)
                    {
                        if (totDamageToOneMonster > 0)
                        {
                            var sourceSkillId = wkChargeBuff.Effect.getSourceId();
                            var duration = wkChargeBuff.Effect.getY() * 1000;
                            switch (sourceSkillId)
                            {
                                case WhiteKnight.BW_ICE_CHARGE:
                                case WhiteKnight.SWORD_ICE_CHARGE:
                                    monster.setTempEffectiveness(Element.ICE, ElementalEffectiveness.WEAK, duration);
                                    break;
                                case WhiteKnight.BW_FIRE_CHARGE:
                                case WhiteKnight.SWORD_FIRE_CHARGE:
                                    monster.setTempEffectiveness(Element.FIRE, ElementalEffectiveness.WEAK, duration);
                                    break;
                                case Paladin.BW_HOLY_CHARGE:
                                case Paladin.SWORD_HOLY_CHARGE:
                                    monster.setTempEffectiveness(Element.HOLY, ElementalEffectiveness.WEAK, duration);
                                    break;
                                default:
                                    break;
                            }

                            if (!monster.isBoss())
                            {
                                await monster.RegisterDebuff(player, wkChargeBuff.Effect, wkChargeBuff.Effect.ToMonsterDebuff(monster, player, now, duration));
                            }
                        }
                    }


                    #endregion

                    if (attack.ranged && (player.JobModel == Job.NIGHTLORD || player.JobModel == Job.SHADOWER || player.JobModel == Job.NIGHTWALKER3))
                    {
                        Skill type = SkillFactory.GetSkillTrust(player.getJob().getId() == 412 ? 4120005 : (player.getJob().getId() == 1411 ? 14110004 : 4220005));
                        if (player.getSkillLevel(type) > 0)
                        {
                            StatEffect venomEffect = type.getEffect(player.getSkillLevel(type));
                            for (int i = 0; i < attack.numDamage; i++)
                            {
                                if (venomEffect.makeChanceResult())
                                {
                                    if (monster.getVenomMulti() < 3)
                                    {
                                        monster.setVenomMulti((monster.getVenomMulti() + 1));
                                    }
                                    // 刷新buff
                                    await monster.RegisterDebuff(player, venomEffect, venomEffect.ToMonsterDebuff(monster, player, now));
                                }
                            }
                        }
                    }

                    if (player.JobModel.Id >= JobId.RANGER && player.JobModel.Id <= JobId.MARKSMAN)
                    {
                        if (!monster.isBoss())
                        {
                            Skill mortalBlow;
                            if (player.JobModel.Id == JobId.RANGER || player.JobModel.Id == JobId.BOWMASTER)
                            {
                                mortalBlow = SkillFactory.GetSkillTrust(Ranger.MORTAL_BLOW);
                            }
                            else
                            {
                                mortalBlow = SkillFactory.GetSkillTrust(Sniper.MORTAL_BLOW);
                            }

                            int skillLevel = player.getSkillLevel(mortalBlow);
                            if (skillLevel > 0)
                            {
                                StatEffect mortal = mortalBlow.getEffect(skillLevel);
                                if (monster.getHp() <= (int)(monster.getStats().MaxHP * mortal.getX() / 100.0))
                                {
                                    if (Randomizer.rand(1, 100) <= mortal.getY())
                                    {
                                        await monster.DamageBy(player, int.MaxValue, target.Value!.delay);
                                    }
                                }
                            }
                        }
                    }

                    if (attack.skill != 0)
                    {
                        if (attackEffect!.getFixDamage() != -1)
                        {
                            if (totDamageToOneMonster != attackEffect.getFixDamage() && totDamageToOneMonster != 0)
                            {
                                await player.getAutobanManager().Autoban(AutobanFactory.FIX_DAMAGE, totDamageToOneMonster + " damage");
                            }

                            int threeSnailsId = player.getJobType() * 10000000 + 1000;
                            if (attack.skill == threeSnailsId)
                            {
                                if (YamlConfig.config.server.USE_ULTRA_THREE_SNAILS)
                                {
                                    int skillLv = player.getSkillLevel(threeSnailsId);

                                    if (skillLv > 0)
                                    {

                                        int shellId = (skillLv) switch
                                        {
                                            1 => ItemId.SNAIL_SHELL,
                                            2 => ItemId.BLUE_SNAIL_SHELL,
                                            _ => ItemId.RED_SNAIL_SHELL
                                        };

                                        if (player.haveItemWithId(shellId, false))
                                        {
                                            await player.GainItem(shellId, -1);
                                            totDamageToOneMonster *= player.getLevel();
                                        }
                                        else
                                        {
                                            await player.Pink("You have ran out of shells to activate the hidden power of Three Snails.");
                                        }
                                    }
                                    else
                                    {
                                        totDamageToOneMonster = 0;
                                    }
                                }
                            }
                        }
                    }

                    if (totDamageToOneMonster > 0 && attackEffect != null)
                    {
                        // 抗压是buff，是否会触发这里
                        var attackEffectStati = attackEffect.ToMonsterDebuff(monster, player, now);
                        if (attackEffectStati.Count > 0)
                        {
                            if (attackEffect.makeChanceResult())
                            {
                                await monster.RegisterDebuff(player, attackEffect, attackEffectStati);
                            }
                        }

                        // 导航
                        if (attackEffect.getBuffSourceId() == Outlaw.HOMING_BEACON || attackEffect.getBuffSourceId() == Corsair.BULLSEYE)
                        {
                            await attackEffect.applyBeaconBuff(player, monster);
                        }
                    }

                    if (attack.skill == Paladin.HEAVENS_HAMMER)
                    {
                        if (!monster.isBoss())
                        {
                            damageMonsterWithSkill(player, map, monster, monster.getHp() - 1, attack.skill, 1777);
                        }
                        else
                        {
                            var HHDmg = player.calculateMaxBaseDamage(player.getTotalWatk()) * (attackEffect!.getDamage() / 100.0);
                            damageMonsterWithSkill(player, map, monster, (int)(Math.Floor(Randomizer.nextDouble() * (HHDmg / 5) + HHDmg * .8)), attack.skill, 1777);
                        }
                    }
                    else if (attack.skill == Aran.COMBO_TEMPEST)
                    {
                        if (!monster.isBoss())
                        {
                            damageMonsterWithSkill(player, map, monster, monster.getHp(), attack.skill, 0);
                        }
                        else
                        {
                            var TmpDmg = player.calculateMaxBaseDamage(player.getTotalWatk()) * (attackEffect!.getDamage() / 100.0);
                            damageMonsterWithSkill(player, map, monster, (int)(Math.Floor(Randomizer.nextDouble() * (TmpDmg / 5) + TmpDmg * .8)), attack.skill, 0);
                        }
                    }
                    else
                    {
                        if (attack.skill == Aran.BODY_PRESSURE)
                        {
                            await monster.BroadcastMap(PacketCreator.damageMonster(monster.getObjectId(), totDamageToOneMonster));
                        }

                        await monster.DamageBy(player, totDamageToOneMonster, target.Value!.delay);
                    }

                    // 反击（MobSkill 143/144/145）：并没有走TakeDamage，客户端触发伤害数字后没有任何数据包
                    if (monster.AllBuffs.TryGetValue(MonsterStatus.WEAPON_REFLECT, out var weaponReflect) && !attack.magic)
                    {
                        int reflectDamage = weaponReflect.Value;
                        await player.UpdateStatsChunk(async () =>
                        {
                            await player.DamageBy(monster, reflectDamage, attack.attackDelay);
                        });
                        await player.BroadcastMap(PacketCreator.DamagePlayerFromCounter(player.getId(), reflectDamage));
                    }

                    if (monster.AllBuffs.TryGetValue(MonsterStatus.MAGIC_REFLECT, out var magicReflect) && attack.magic)
                    {
                        int reflectDamage = magicReflect.Value;
                        await player.UpdateStatsChunk(async () =>
                        {
                            await player.DamageBy(monster, reflectDamage, attack.attackDelay);
                        });
                        await player.BroadcastMap(PacketCreator.DamagePlayerFromCounter(player.getId(), reflectDamage));
                    }

                    if (attack.magic && eaterSkillEffect != null)
                    {
                        await eaterSkillEffect.ApplyMPEater(player, monster);
                    }

                }
            }

            // 连环吸血
            var comboDrainBuff = player.GetBuffStatValue(BuffStat.COMBO_DRAIN);
            if (comboDrainBuff != null)
            {
                await player.UpdateStatsChunk(async () =>
                {
                    await player.ChangeHP((int)((totDamage * comboDrainBuff.Effect.getX()) / 100.0));
                });
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e.ToString());
        }
    }

    private static void damageMonsterWithSkill(Player attacker, IMap map, Monster monster, int damage, int skillid, int fixedTime)
    {
        int animationTime = fixedTime == 0 ? SkillFactory.GetSkillTrust(skillid).getAnimationTime() : fixedTime;

        var damageCore = () =>
        {
            map.Send(async m =>
            {
                await monster.DamageBy(attacker, damage, 0);
                await monster.BroadcastMap(PacketCreator.damageMonster(monster.getObjectId(), damage));
            });
        };
        if (animationTime > 0)
        {
            // be sure to only use LIMITED ATTACKS with animation time here
            attacker.Client.CurrentServer.TimerManager.schedule(damageCore, animationTime);
        }
        else
        {
            damageCore.Invoke();
        }
    }

    protected async Task<AttackInfo> parseDamage(InPacket p, Player chr, bool ranged, bool magic)
    {
        //2C 00 00 01 91 A1 12 00 A5 57 62 FC E2 75 99 10 00 47 80 01 04 01 C6 CC 02 DD FF 5F 00
        AttackInfo ret = new AttackInfo(chr);
        p.readByte();
        ret.numAttackedAndDamage = p.ReadSByte();
        ret.numAttacked = (int)((uint)ret.numAttackedAndDamage >> 4) & 0xF;
        ret.numDamage = ret.numAttackedAndDamage & 0xF;
        ret.targets = new();
        var skillId = p.readInt();
        ret.ranged = ranged;
        ret.magic = magic;

        if (skillId == Evan.ICE_BREATH
            || skillId == Evan.FIRE_BREATH
            || skillId == FPArchMage.BIG_BANG
            || skillId == ILArchMage.BIG_BANG
            || skillId == Bishop.BIG_BANG
            || skillId == Gunslinger.GRENADE
            || skillId == Brawler.CORKSCREW_BLOW
            || skillId == ThunderBreaker.CORKSCREW_BLOW
            || skillId == NightWalker.POISON_BOMB)
        {
            ret.charge = p.readInt();
        }
        else
        {
            ret.charge = 0;
        }

        p.skip(8);
        ret.display = p.ReadSByte();
        ret.direction = p.ReadSByte();
        ret.stance = p.ReadSByte();

        await ret.SetSkill(skillId);

        if (ret.skill == ChiefBandit.MESO_EXPLOSION)
        {
            return parseMesoExplosion(p, chr, ret);
        }
        if (ranged)
        {
            p.readByte();
            ret.speed = p.ReadSByte();
            p.readByte();
            ret.rangedirection = p.ReadSByte();
            p.skip(7);
            if (ret.skill == Bowmaster.HURRICANE || ret.skill == Marksman.PIERCING_ARROW || ret.skill == Corsair.RAPID_FIRE || ret.skill == WindArcher.HURRICANE)
            {
                p.skip(4);
            }
        }
        else
        {
            p.readByte();
            ret.speed = p.ReadSByte();
            p.skip(4);
        }

        // Find the base damage to base futher calculations on.
        // Several skills have their own formula in this section.
        double calcDmgMax;

        if (magic && ret.skill != 0)
        {
            // thanks onechord for noticing a few false positives stemming from maxdmg as 0
            calcDmgMax = (Math.Ceiling((chr.getTotalMagic() * Math.Ceiling(chr.getTotalMagic() / 1000.0) + chr.getTotalMagic()) / 30.0) + Math.Ceiling(chr.getTotalInt() / 200.0));
        }
        else if (ret.skill == Rogue.LUCKY_SEVEN || ret.skill == NightWalker.LUCKY_SEVEN || ret.skill == NightLord.TRIPLE_THROW)
        {
            calcDmgMax = ((chr.getTotalLuk() * 5) * Math.Ceiling(chr.getTotalWatk() / 100.0));
        }
        else if (ret.skill == DragonKnight.DRAGON_ROAR)
        {
            calcDmgMax = ((chr.getTotalStr() * 4 + chr.getTotalDex()) * Math.Ceiling(chr.getTotalWatk() / 100.0));
        }
        else if (ret.skill == NightLord.VENOMOUS_STAR || ret.skill == Shadower.VENOMOUS_STAB)
        {
            calcDmgMax = (Math.Ceiling((18.5 * (chr.getTotalStr() + chr.getTotalLuk()) + chr.getTotalDex() * 2) / 100.0) * chr.calculateMaxBaseDamage(chr.getTotalWatk()));
        }
        else
        {
            calcDmgMax = chr.calculateMaxBaseDamage(chr.getTotalWatk());
        }

        StatEffect? effect = ret.RawAttackEffect as StatEffect;
        if (effect != null)
        {
            if (magic)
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
                if (ret.skill == Cleric.HEAL)
                {
                    // This formula is still a bit wonky, but it is fairly accurate.
                    calcDmgMax = Math.Round((chr.getTotalInt() * 4.8 + chr.getTotalLuk() * 4) * chr.getTotalMagic() / 1000);
                    calcDmgMax = calcDmgMax * effect.getHp() / 100;

                    ret.speed = 7;
                }
            }
            else if (ret.skill == Hermit.SHADOW_MESO)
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
                    calcDmgMax = Math.Floor(calcDmgMax * (ceffect.getDamage() + 50) / 100 + Math.Floor((double)(comboBuff.Value - 1) * (skillLv / 6)) / 100);
                }
            }

            if (GameConstants.isFinisherSkill(ret.skill))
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

        if (ret.RawAttackEffect is StatEffect skillEffect)
        {
            int fixedValue = skillEffect.getFixDamage();
            if (fixedValue > 0)
            {
                calcDmgMax = fixedValue;
            }
        }
        for (int i = 0; i < ret.numAttacked; i++)
        {
            int oid = p.readInt();
            p.skip(4);
            var curPos = p.readPos();
            var nextPos = p.readPos();
            short delay = p.readShort();
            List<AttackDamage> damageLines = [];
            var monster = chr.getMap().getMonsterByOid(oid);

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
                var skill = SkillFactory.GetSkillTrust(ret.skill);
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
                if (ret.skill == FPWizard.POISON_BREATH || ret.skill == FPMage.POISON_MIST || ret.skill == FPArchMage.FIRE_DEMON || ret.skill == ILArchMage.ICE_DEMON)
                {
                    if (monster != null)
                    {
                        // Turns out poison is completely server side, so I don't know why I added this. >.<
                        //calcDmgMax = monster.getHp() / (70 - chr.getSkillLevel(skill));
                    }
                }
                else if (ret.skill == Hermit.SHADOW_WEB)
                {
                    if (monster != null)
                    {
                        calcDmgMax = monster.getHp() / (50 - chr.getSkillLevel(skill));
                    }
                }
                else if (ret.skill == Hermit.SHADOW_MESO)
                {
                    if (monster != null)
                    {
                        await monster.RemoveBuffBySkillId(Hermit.SHADOW_MESO);
                    }
                }
                else if (ret.skill == Aran.BODY_PRESSURE)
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

            for (int j = 0; j < ret.numDamage; j++)
            {
                int rawDamage = p.readInt();

                // 兼容两种客户端：
                //  * 打过补丁（BeiDou-ijl15 `Client::EnableCritFlagInAttackPacket`）的客户端
                //    会把真实暴击位 OR 进伤害值的 bit31，因此负数即为"带暴击标记"；
                //  * 原版客户端的伤害始终 >= 0（PDamage 0x790586 用 max(1.0, min(raw, cap))
                //    钳制后才写包），所以非负数一定没带标记。
                // 后者仍退回旧的按伤害推断（只会漏标，不会错标）。
                var line = DamageLine.Decode(rawDamage);
                bool hasCritFlag = line.HasCritFlag;
                bool isCrit = line.IsCrit;
                int damage = line.Damage;

                double hitDmgMax = calcDmgMax;
                if (ret.skill == Buccaneer.BARRAGE || ret.skill == ThunderBreaker.BARRAGE)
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
                    if (j >= ret.numDamage / 2)
                    {
                        hitDmgMax = (hitDmgMax * 0.5);
                    }
                }

                if (ret.skill == Marksman.SNIPE)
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
                else if (ret.skill == Beginner.BAMBOO_RAIN || ret.skill == Noblesse.BAMBOO_RAIN || ret.skill == Evan.BAMBOO_THRUST || ret.skill == Legend.BAMBOO_THRUST)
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
                        $"DMG: {damage} MaxDMG: {maxWithCrit} SID: {ret.skill} MobID: " + (monster != null ? monster.getId() : "null") + $" Map: {chr.getMap().getMapName()} ({chr.getMapId()})");
                }

                // Add a ab point if its over 5x what we calculated.
                if (damage > maxWithCrit * 5)
                {
                    await chr.getAutobanManager().AddPoint(AutobanFactory.DAMAGE_HACK,
                        "DMG: " + damage + " MaxDMG: " + maxWithCrit + " SID: " + ret.skill + " MobID: " + (monster != null ? monster.getId() : "null") + " Map: " + chr.getMap().getMapName() + " (" + chr.getMapId() + ")");
                }

                if (!hasCritFlag && (ret.skill == Marksman.SNIPE || (canCrit && damage > hitDmgMax)))
                {
                    // 原版客户端：没有暴击信息，只能按伤害推断。
                    // 该判据只会漏标，不会错标。
                    isCrit = true;
                }

                if (effect != null)
                {
                    int maxattack = Math.Max(effect.getBulletCount(), effect.getAttackCount());
                    if (shadowPartner)
                    {
                        maxattack = maxattack * 2;
                    }
                    if (ret.numDamage > maxattack)
                    {
                        await chr.getAutobanManager().AddPoint(AutobanFactory.DAMAGE_HACK,
"Too many lines: " + ret.numDamage + " Max lines: " + maxattack + " SID: " + ret.skill + " MobID: " + (monster != null ? monster.getId() : "null") + " Map: " + chr.getMap().getMapName() + " (" + chr.getMapId() + ")");
                    }
                }

                damageLines.Add(ResetDamageValue(chr, ret.magic, ret.skill, monster, damage, isCrit));
            }
            if (ret.skill != Corsair.RAPID_FIRE
                || ret.skill != Aran.HIDDEN_FULL_DOUBLE
                || ret.skill != Aran.HIDDEN_FULL_TRIPLE
                || ret.skill != Aran.HIDDEN_OVER_DOUBLE
                || ret.skill != Aran.HIDDEN_OVER_TRIPLE)
            {
                p.skip(4);
            }
            ret.targets[oid] = new(delay, damageLines);
        }
        if (ret.skill == NightWalker.POISON_BOMB)
        {
            // Poison Bomb
            p.skip(4);
            ret.position.X = p.readShort();
            ret.position.Y = p.readShort();
        }
        return ret;
    }

    private AttackInfo parseMesoExplosion(InPacket p, Player chr, AttackInfo attackInfo)
    {
        p.skip(6);
        Dictionary<int, List<AttackDamage>> targetDamage = new();
        for (int i = 0; i < attackInfo.numAttacked; i++)
        {
            int mobOid = p.readInt();
            p.skip(4);
            var curPos = p.readPos();
            var nextPos = p.readPos();
            int damageLines = p.ReadSByte();
            var mob = chr.getMap().getMonsterByOid(mobOid);
            List<AttackDamage> allDamageNumbers = [];
            for (int j = 0; j < damageLines; j++)
            {
                int damage = p.readInt();

                allDamageNumbers.Add(ResetDamageValue(chr, attackInfo.magic, attackInfo.skill, mob, damage));
            }
            p.skip(4);
            targetDamage.AddOrUpdate(mobOid, allDamageNumbers);
        }
        p.skip(4);
        List<int> explodedMesos = [];
        int explodedMesoCount = p.ReadSByte();
        for (int j = 0; j < explodedMesoCount; j++)
        {
            int mesoOid = p.readInt();
            p.skip(1);
            explodedMesos.Add(mesoOid);
        }
        attackInfo.explodedMesos = explodedMesos;
        short attackDelay = p.readShort();
        attackInfo.attackDelay = attackDelay;
        Dictionary<int, AttackTarget?> targets = [];
        foreach (var item in targetDamage)
        {
            targets.AddOrUpdate(item.Key, new AttackTarget(attackDelay, item.Value));
        }
        attackInfo.targets = targets;
        return attackInfo;
    }

    private async Task removeExplodedMesos(IMap map, AttackInfo attack)
    {
        int index = 0;
        foreach (var mesoId in attack.explodedMesos)
        {
            var mapobject = map.getMapObject(mesoId);
            if (mapobject is not MapItem mapItem)
            {
                return;
            }
            if (mapItem.getMeso() == 0)
            {
                return;
            }
            if (mapItem.isPickedUp())
            {
                return;
            }
            int delay = attack.attackDelay + (index++ % 5) * EXPLODED_MESO_SPREAD_DELAY;
            delay = Math.Min(delay, EXPLODED_MESO_MAX_DELAY);
            await map.pickItemDrop(PacketCreator.removeExplodedMesoFromMap(mapItem.getObjectId(), (short)delay), mapItem);
        }
    }

    static AttackDamage ResetDamageValue(Player chr, bool isMagic, int skill, Monster? monster, int damage, bool isCrit = false)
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

        return new AttackDamage(damage, isCrit);
    }
}
