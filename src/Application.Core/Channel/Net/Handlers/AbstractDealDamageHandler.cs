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
using Application.Core.Server.life;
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
    /// 当前处理器对应的客户端攻击包类型，决定 <see cref="AttackPacketDecoder"/> 的包体布局
    /// </summary>
    protected abstract AttackPacketType AttackType { get; }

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

        var attack = await AttackPacketDecoder.Decode(p, chr, AttackType);
        await attack.Validate();
        attack.ResolveMastery();
        await AttackDamageValidator.Validate(chr, attack);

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
        bool skipInnerCooldown = false;
        if (attack.skill == Cleric.HEAL)
        {
            // 2301002 的 0x5B SPECIAL_MOVE 已经完成技能/消耗校验并提交内置 CD；
            // 这里只接受由该次 0x5B 授权的跟随 MAGIC_ATTACK，避免同一施放被 CD 误拦或无 0x5B 伪造伤害
            skipInnerCooldown = chr.TryConsumeHealFollowUpAttack(now);
            if (!skipInnerCooldown)
            {
                await chr.getAutobanManager().AddPoint(AutobanFactory.PACKET_EDIT, "Heal 攻击包缺少对应的 SPECIAL_MOVE");
                return;
            }
        }

        if (CheckSkillInnerCooldown && !skipInnerCooldown && !chr.CheckInnerCooldown(now, attack.RawAttackEffect))
        {
            await chr.getAutobanManager().AddPoint(AutobanFactory.FAST_ATTACK, $"无视了内置CD");
            return;
        }

        // 3. 技能释放（消耗、计算CD）
        if (!await ApplyAttackSkill(chr, attack))
        {
            await chr.getAutobanManager().AddPoint(AutobanFactory.PACKET_EDIT, $"释放技能未通过服务端校验");
            return;
        }

        if (ApplyAttackSideEffects)
        {
            await chr.BeforeApplySkillWhenAttack(attack);
        }
        if (CheckSkillInnerCooldown && !skipInnerCooldown)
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
                // 治疗与 MP 消耗已由同一施放的 0x5B SPECIAL_MOVE 应用，这里只放行后续攻击广播和伤害结算
                return true;
            }
            else if (attack.skill == Aran.BODY_PRESSURE || attack.skill == Marauder.ENERGY_CHARGE || attack.skill == ThunderBreaker.ENERGY_CHARGE)
            {
                // thanks IxianMace for noticing Energy Charge skills refreshing on touch
                // prevent touch dmg skills refreshing
                return true;
            }
            else if (attack.skill == DawnWarrior.FINAL_ATTACK || attack.skill == WindArcher.FINAL_ATTACK)
            {
                // prevent cygnus FA refreshing
                return true;
            }
            else
            {
                return await attackEffect.applyTo(player, attack);
            }
        }
        else if (attack.RawAttackEffect is PlayerAttackEffect normalAttackEffect)
        {
            return await normalAttackEffect.ApplyTo(attack);
        }
        return false;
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
                                    await map.spawnMesoDrop(meso, position, monster, player, true, DropType.OwnerWithTeam, delay);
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
                            await monster.RegisterDebuff(hamstringBuff.Effect, hamstringBuff.Effect.ToMonsterDebuff(monster, player, now, hamstringBuff.Effect.getY() * 1000));
                        }
                    }
                    var evanSlowBuff = player.GetBuffStatValue(BuffStat.SLOW);
                    if (evanSlowBuff != null)
                    {
                        if (evanSlowBuff.Effect.makeChanceResult())
                        {
                            await monster.RegisterDebuff(evanSlowBuff.Effect, evanSlowBuff.Effect.ToMonsterDebuff(monster, player, now, evanSlowBuff.Effect.getY() * 60 * 1000));
                        }
                    }
                    var blindBuff = player.GetBuffStatValue(BuffStat.BLIND);
                    if (blindBuff != null)
                    {
                        if (blindBuff.Effect.makeChanceResult())
                        {
                            await monster.RegisterDebuff(blindBuff.Effect, blindBuff.Effect.ToMonsterDebuff(monster, player, now, blindBuff.Effect.getY() * 1000));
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
                                await monster.RegisterDebuff(wkChargeBuff.Effect, wkChargeBuff.Effect.ToMonsterDebuff(monster, player, now, duration));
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
                                    await monster.RegisterDebuff(venomEffect, venomEffect.ToMonsterDebuff(monster, player, now));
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
                                await monster.RegisterDebuff(attackEffect, attackEffectStati);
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

}
