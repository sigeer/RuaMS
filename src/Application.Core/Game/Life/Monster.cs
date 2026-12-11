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


using Application.Core.Channel;
using Application.Core.Channel.Commands;
using Application.Core.Channel.DataProviders;
using Application.Core.Channel.Events;
using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Life.Monsters;
using Application.Core.Game.Life.Monsters.TemporaryStat;
using Application.Core.Game.Maps;
using Application.Core.Game.Maps.AnimatedObjects;
using Application.Core.Server;
using Application.Core.Server.life;
using Application.Resources.Messages;
using Application.Shared.Battle.Skills;
using Application.Shared.MapObjects.Summons;
using Application.Templates.Mob;
using Application.Templates.Reader;
using Application.Templates.UI;
using Application.Utility.Tickables;
using net.server.coordinator.world;
using net.server.services.task.channel;
using tools;
using ZLinq;
using static Application.Templates.Mob.MobTemplate;

namespace Application.Core.Game.Life;

public class Monster : AbstractLifeObject, ICombatantObject, ILoopTickable
{
    private ILogger log;

    private MonsterStats stats;
    private AtomicInteger hp = new AtomicInteger(1);
    private AtomicLong maxHpPlusHeal = new AtomicLong(1);
    private int mp;
    private WeakReference<Player?> controller = new(null);
    private bool controllerHasAggro, controllerKnowsAboutAggro, controllerHasPuppet;

    public Dictionary<MonsterStatus, MonsterBuffBase> AllBuffs { get; } = new();
    private HashSet<MonsterStatus> alreadyBuffed = new();

    private int VenomMultiplier = 0;
    private bool fake = false;
    private bool _dropsDisabled = false;

    /// <summary>
    /// 技能cd
    /// </summary>
    private Dictionary<MobSkillId, long> usedSkills = new();
    /// <summary>
    /// 攻击cd，value为冷却结束时间
    /// </summary>
    private Dictionary<int, long> usedAttacks = new();

    private HashSet<int>? calledMobOids = null;
    private WeakReference<Monster?> callerMob = new(null);
    private List<int> stolenItems = new(5);
    private int team;
    private int parentMobOid = 0;
    private int spawnEffect = 0;
    public int ChaindMobOId { get; set; }
    /// <summary>
    /// 玩家对其造成的伤害记录
    /// </summary>
    private Dictionary<int, AtomicLong> takenDamage = new();

    public long LastAttackTime { get; set; }
    private bool availablePuppetUpdate = true;

    /// <summary>
    /// 临时元素抗性覆盖，到期后自动失效并回退到 <see cref="stats"/> 中的模板值
    /// </summary>
    private readonly Dictionary<Element, (ElementalEffectiveness Effect, long ExpiredAt)> _tempEffectiveness = new();

    /// <summary>
    /// 自定义掉落，为null时走默认的drop_data
    /// </summary>
    public List<DropEntry>? CustomeDrops { get; set; }

    /// <summary>
    /// 地图上生成
    /// </summary>
    public event EventHandler? OnSpawned;
    /// <summary>
    /// 被击杀。死亡动画延迟
    /// </summary>
    public event EventHandler<MonsterKilledEventArgs>? OnKilled;
    public event EventHandler<MonsterDamagedEventArgs>? OnDamaged;
    public event EventHandler<int>? OnHealed;
    /// <summary>
    /// 被击杀后，衍生物生成时触发。生成的衍生物
    /// </summary>
    public event EventHandler<MonsterReviveEventArgs>? OnRevive;
    /// <summary>
    /// 被击杀时无衍生物，或者所有衍生物被击杀后触发
    /// </summary>
    public event EventHandler? OnLifeCleared;
    /// <summary>
    /// X死亡时生成
    /// </summary>
    public Monster? RevivedFrom { get; set; }
    /// <summary>
    /// 死亡时生成
    /// </summary>
    public List<Monster> RevivingMonsters { get; }

    public IReadOnlyDictionary<int, MobAttackTemplate> AttackInfoHolders { get; }
    public HashSet<int> HasSaid { get; }
    public long Period { get; private set; } = -1;

    /// <summary>
    /// removeAfter
    /// </summary>
    public long Next { get; private set; } = long.MaxValue;
    int _autoRemoveAction = -1;

    public TickableStatus Status { get; private set; }

    public MobTemplate SourceTemplate { get; }
    /// <summary>
    /// 只允许被该列表中的玩家攻击， null 表示能被所有玩家攻击
    /// </summary>
    public List<int>? AllowedAttacker { get; set; }

    public Monster(IMap map, Point pos, MobTemplate mobTemplate) : base(mobTemplate.TemplateId, map, pos, 5)
    {
        SourceTemplate = mobTemplate;
        this.stats = LifeFactory.Instance.GetMonsterStats(mobTemplate);
        hp.set(stats.MaxHP);
        mp = stats.MaxMP;

        maxHpPlusHeal.set(hp.get());

        log = LogFactory.GetLogger(LogType.Monster);

        RevivingMonsters = new();
        AttackInfoHolders = mobTemplate.AttackInfoDict;
        HasSaid = new();
    }

    public override void Mount(IMap map)
    {
        base.Mount(map);

        // 这些是纯同步状态初始化，地图加载期间也必须完成；异步的插件 enter-field 通知走 OnMounted
        DispatchMonsterSpawned();
        map.ChannelServer.NodeService.PluginManager.OnMobSpawned(this);
        _recoverMPNext = map.ChannelServer.Node.getCurrentTime() + _recoverMPPeriod;
    }

    public void setSpawnEffect(int effect)
    {
        spawnEffect = effect;
    }

    public int getSpawnEffect()
    {
        return spawnEffect;
    }

    public void disableDrops()
    {
        this._dropsDisabled = true;
    }

    public void enableDrops()
    {
        this._dropsDisabled = false;
    }

    public bool dropsDisabled()
    {
        return _dropsDisabled;
    }

    public int getParentMobOid()
    {
        return parentMobOid;
    }

    public void setParentMobOid(int parentMobId)
    {
        this.parentMobOid = parentMobId;
    }

    public int countAvailableMobSummons(int summonsSize, int skillLimit)
    {
        // limit prop for summons has another conotation, found thanks to MedicOP
        int summonsCount = this.calledMobOids?.Count ?? 0;
        return Math.Min(summonsSize, skillLimit - summonsCount);
    }

    public void addSummonedMob(Monster mob)
    {
        calledMobOids ??= [];

        calledMobOids.Add(mob.getObjectId());
        mob.setSummonerMob(this);
    }

    private void removeSummonedMob(int mobOid)
    {
        calledMobOids?.Remove(mobOid);
    }

    private void setSummonerMob(Monster mob)
    {
        this.callerMob = new(mob);
    }

    private void dispatchClearSummons()
    {
        if (this.callerMob.TryGetTarget(out var caller) && caller != null)
            caller.removeSummonedMob(this.getObjectId());

        this.calledMobOids = null;
    }


    public int getHp()
    {
        return hp.get();
    }

    public void addHp(int hp)
    {
        if (this.hp.get() <= 0)
        {
            return;
        }
        this.hp.addAndGet(hp);
    }

    public void SetStartingHp(int hp)
    {
        stats.SetMaxHP(hp);    // refactored mob stats after non-static HP pool suggestion thanks to twigs
        this.hp.set(hp);
    }

    public int getMaxHp()
    {
        return stats.MaxHP;
    }
    public void SetStartingMP(int mp)
    {
        stats.SetMaxMP(mp);    // refactored mob stats after non-static HP pool suggestion thanks to twigs
        this.mp = mp;
    }

    public int getMp()
    {
        return mp;
    }

    public void setMp(int mp)
    {
        if (mp < 0)
        {
            mp = 0;
        }
        this.mp = mp;
    }

    public int getMaxMp()
    {
        return stats.MaxMP;
    }

    public void SetExp(int exp) => stats.setExp(exp);

    public int getExp()
    {
        return stats.getExp();
    }

    public int getLevel()
    {
        return stats.getLevel();
    }

    public int getCP()
    {
        return stats.getCP();
    }

    public int getTeam()
    {
        return team;
    }

    public void setTeam(int team)
    {
        this.team = team;
    }

    public int getVenomMulti()
    {
        return this.VenomMultiplier;
    }

    public void setVenomMulti(int multiplier)
    {
        this.VenomMultiplier = multiplier;
    }

    public MonsterStats getStats()
    {
        return stats;
    }

    public bool isBoss()
    {
        return stats.isBoss();
    }

    public int getAnimationTime(string name)
    {
        return SourceTemplate.AnimateDelay.GetValueOrDefault(name, 500);
    }


    private byte getTagColor()
    {
        return ProviderSource.Instance.GetProvider<IProvider<MobWithBossHpBarTemplate>>(ProviderType.UIMobWithBossHpBar).LoadAll()
            .Any(x => x.TemplateId == getId())
             ? (byte)SourceTemplate.HpTagColor
             : (byte)0;
    }

    private byte getTagBgColor()
    {
        return ProviderSource.Instance.GetProvider<IProvider<MobWithBossHpBarTemplate>>(ProviderType.UIMobWithBossHpBar).LoadAll()
            .Any(x => x.TemplateId == getId())
             ? (byte)SourceTemplate.HpTagBgColor
             : (byte)0;
    }

    public void setHpZero()
    {
        // force HP = 0
        applyAndGetHpDamage(int.MaxValue, false);
    }

    //private bool applyAnimationIfRoaming(int attackPos, MobSkill skill)
    //{   // roam: not casting attack or skill animations
    //    if (!Monitor.TryEnter(animationLock))
    //    {
    //        return false;
    //    }

    //    try
    //    {
    //        long animationTime;

    //        if (skill == null)
    //        {
    //            animationTime = MonsterInformationProvider.getInstance().getMobAttackAnimationTime(this.getId(), attackPos);
    //        }
    //        else
    //        {
    //            animationTime = MonsterInformationProvider.getInstance().getMobSkillAnimationTime(skill);
    //        }

    //        if (animationTime > 0)
    //        {
    //            MobAnimationService service = MapModel.getChannelServer().MobAnimationService;
    //            return service.registerMobOnAnimationEffect(MapModel.getId(), this.GetHashCode(), animationTime);
    //        }
    //        else
    //        {
    //            return true;
    //        }
    //    }
    //    finally
    //    {
    //        Monitor.Exit(animationLock);
    //    }
    //}

    int? applyAndGetHpDamage(int delta, bool stayAlive)
    {
        int curHp = hp.get();
        if (curHp <= 0)
        {       // this monster is already dead
            return null;
        }

        if (delta >= 0)
        {
            if (stayAlive)
            {
                curHp--;
            }
            int trueDamage = Math.Min(curHp, delta);

            hp.addAndGet(-trueDamage);
            return trueDamage;
        }
        else
        {
            int trueHeal = -delta;
            int hp2Heal = curHp + trueHeal;
            int maxHp = getMaxHp();

            if (hp2Heal > maxHp)
            {
                trueHeal -= (hp2Heal - maxHp);
            }

            hp.addAndGet(trueHeal);
            return trueHeal;
        }
    }

    public void disposeMapObject()
    {     // mob is no longer associated with the map it was in

        hp.set(-1);
    }

    public async Task broadcastMobHpBar(Player from)
    {
        if (hasBossHPBar())
        {
            from.setPlayerAggro(this.GetHashCode());
            await from.getMap().broadcastBossHpMessage(this, this.GetHashCode(), makeBossHPBarPacket(), getPosition());
        }
        else if (!isBoss())
        {
            int remainingHP = (int)Math.Max(1, hp.get() * 100f / getMaxHp());
            Packet packet = PacketCreator.showMonsterHP(getObjectId(), remainingHP);

            var team = from.getParty();
            if (team != null)
            {
                foreach (var mpc in team.GetTeamMembers())
                {
                    var member = from.getMap().getCharacterById(mpc.Id); // god bless
                    if (member != null)
                    {
                        await member.SendPacket(packet);
                    }
                }
            }
            else
            {
                await from.SendPacket(packet);
            }
        }
    }

    public async Task<int> DamageBy(ICombatantObject? attacker, int damageValue, short delay, bool stayAlive = false)
    {
        if (!this.isAlive())
        {
            return 0;
        }

        if (isFake())
        {
            return 0;
        }

        if (AllowedAttacker != null && attacker != null && !AllowedAttacker.Contains(attacker.getObjectId()))
        {
            return 0;
        }

        if (damageValue > 0)
        {
            await this.applyDamage(attacker, damageValue, stayAlive, false);

            var selfDestr = getStats().selfDestruction();
            if (selfDestr != null && selfDestr.Hp > -1)
            {
                // 似乎由客户端触发？
                if (getHp() <= selfDestr.Hp)
                {
                    await MapModel.RemoveMob(this, attacker, true, selfDestr.Action, dropDelay: delay);
                    return damageValue;
                }
            }

            if (!this.isAlive())
            {
                await MapModel.RemoveMob(this, attacker, true, dropDelay: delay);
            }
            return damageValue;
        }
        return damageValue;
    }

    /**
     * @param from      the player that dealt the damage
     * @param damage
     * @param stayAlive
     */
    async Task applyDamage(ICombatantObject? from, int damage, bool stayAlive, bool fake)
    {
        var trueDamage = applyAndGetHpDamage(damage, stayAlive);
        if (trueDamage == null)
        {
            return;
        }

        if (!fake)
        {
            from?.LastAttackTime = MapModel.ChannelServer.Node.getCurrentTime();
            OnDamaged?.Invoke(this, new MonsterDamagedEventArgs(from, trueDamage.Value));
            MapModel.ChannelServer.NodeService.PluginManager.OnMobDamaged(this, trueDamage.Value, from);
        }

        if (SourceTemplate.SpeakInfos.Length == 1)
        {
            var speakInfo = SourceTemplate.SpeakInfos[0];
            if (speakInfo.Messages.Length > 0 && !HasSaid.Contains(speakInfo.Index) && getHp() <= speakInfo.Hp)
            {
                if (Random.Shared.Next(100) < speakInfo.Prob)
                {
                    var msgId = new LotteryMachine<int, int>(speakInfo.Messages, i => i).GetRandomItem();
                    await MapModel.broadcastMessage(MobPackets.MobSpeak(getObjectId(), speakInfo.Index, msgId));
                }
                HasSaid.Add(speakInfo.Index);
            }
        }
        else if (SourceTemplate.SpeakInfos.Length > 1)
        {
            var speakInfo = SourceTemplate.SpeakInfos.FirstOrDefault(x => getHp() <= x.Hp);
            if (speakInfo != null && speakInfo.Messages.Length > 0 && !HasSaid.Contains(speakInfo.Index))
            {
                if (Random.Shared.Next(100) < speakInfo.Prob)
                {
                    var msgId = new LotteryMachine<int, int>(speakInfo.Messages, i => i).GetRandomItem();
                    await MapModel.broadcastMessage(MobPackets.MobSpeak(getObjectId(), speakInfo.Index, msgId));
                }
                HasSaid.Add(speakInfo.Index);
            }
        }


        if (getStats().isFriendly() && MapModel.EventInstanceManager != null)
        {
            await MapModel.EventInstanceManager.friendlyDamaged(this, from, trueDamage.Value);
        }

        if (from is Player chr)
        {
            if (takenDamage.TryGetValue(chr.Id, out var d))
            {
                d.addAndGet(trueDamage.Value);
            }
            else
            {
                takenDamage.Add(chr.Id, new AtomicLong(trueDamage.Value));
            }


            if (YamlConfig.config.server.USE_DEBUG)
                await chr.dropMessage(5, "Hitted MOB " + this.getId() + ", OID " + this.getObjectId());

            await broadcastMobHpBar(chr);
        }
    }

    public async Task applyFakeDamage(ICombatantObject? from, int damage, bool stayAlive)
    {
        await applyDamage(from, damage, stayAlive, true);
    }

    public async Task heal(int hp, int mp)
    {
        var hpHealed = applyAndGetHpDamage(-hp, false);
        if (hpHealed == null)
        {
            return;
        }

        int mp2Heal = getMp() + mp;
        int maxMp = getMaxMp();
        if (mp2Heal >= maxMp)
        {
            mp2Heal = maxMp;
        }
        setMp(mp2Heal);

        if (hp > 0)
        {
            await BroadcastMap(PacketCreator.healMonster(getObjectId(), hp, getHp(), getMaxHp()));
        }

        maxHpPlusHeal.addAndGet(hpHealed.Value);

        OnHealed?.Invoke(this, hpHealed.Value);
        MapModel.ChannelServer.NodeService.PluginManager.OnMobHealed(this, hpHealed.Value);
    }

    public bool isAttackedBy(Player chr)
    {
        return takenDamage.ContainsKey(chr.Id);
    }

    private static bool isWhiteExpGain(Player chr, Dictionary<int, float> personalRatio, double sdevRatio)
    {
        return personalRatio.TryGetValue(chr.getId(), out var pr) && pr >= sdevRatio;
    }

    private static double calcExperienceStandDevThreshold(List<float> entryExpRatio, int totalEntries)
    {
        float avgExpReward = 0.0f;
        foreach (float exp in entryExpRatio)
        {
            avgExpReward += exp;
        }

        // thanks Simon (HarborMS) for finding an issue with solo party player gaining yellow EXP when soloing mobs
        avgExpReward /= totalEntries;

        float varExpReward = 0.0f;
        foreach (float exp in entryExpRatio)
        {
            varExpReward += (float)Math.Pow(exp - avgExpReward, 2);
        }
        varExpReward /= entryExpRatio.Count;

        return avgExpReward + Math.Sqrt(varExpReward);
    }

    private async Task distributePlayerExperience(Player chr, float exp, float partyBonusMod, int totalPartyLevel, bool highestPartyDamager, bool whiteExpGain, bool hasPartySharers)
    {
        float playerExp = (YamlConfig.config.server.EXP_SPLIT_COMMON_MOD * chr.getLevel()) / totalPartyLevel;
        if (highestPartyDamager)
        {
            playerExp += YamlConfig.config.server.EXP_SPLIT_MVP_MOD;
        }

        playerExp *= exp;
        float bonusExp = partyBonusMod * playerExp;

        await this.giveExpToCharacter(chr, playerExp, bonusExp, whiteExpGain, hasPartySharers);
        foreach (var module in MapModel.ChannelServer.NodeService.Modules)
        {
            module.OnMonsterReward(new MonsterRewardEvent(chr, this));
        }
    }

    private async Task distributePartyExperience(Dictionary<Player, long> partyParticipation, float expPerDmg, HashSet<Player> underleveled, Dictionary<int, float> personalRatio, double sdevRatio)
    {
        IntervalBuilder leechInterval = new IntervalBuilder();
        leechInterval.addInterval(this.getLevel() - YamlConfig.config.server.EXP_SPLIT_LEVEL_INTERVAL, this.getLevel() + YamlConfig.config.server.EXP_SPLIT_LEVEL_INTERVAL);

        long maxDamage = 0, partyDamage = 0;
        Player? participationMvp = null;
        foreach (var e in partyParticipation)
        {
            long entryDamage = e.Value;
            partyDamage += entryDamage;

            if (maxDamage < entryDamage)
            {
                maxDamage = entryDamage;
                participationMvp = e.Key;
            }

            // thanks Thora for pointing out leech level limitation
            int chrLevel = e.Key.getLevel();
            leechInterval.addInterval(chrLevel - YamlConfig.config.server.EXP_SPLIT_LEECH_INTERVAL, chrLevel + YamlConfig.config.server.EXP_SPLIT_LEECH_INTERVAL);
        }

        List<Player> expMembers = new();
        int totalPartyLevel = 0;

        // thanks G h o s t, Alfred, Vcoc, BHB for poiting out a bug in detecting party members after membership transactions in a party took place
        if (YamlConfig.config.server.USE_ENFORCE_MOB_LEVEL_RANGE)
        {
            foreach (Player member in partyParticipation.Keys.First().getPartyMembersOnSameMap())
            {
                if (!leechInterval.inInterval(member.getLevel()))
                {
                    underleveled.Add(member);
                    continue;
                }

                totalPartyLevel += member.getLevel();
                expMembers.Add(member);
            }
        }
        else
        {    // thanks Ari for noticing unused server flag after EXP system overhaul
            foreach (Player member in partyParticipation.Keys.First().getPartyMembersOnSameMap())
            {
                totalPartyLevel += member.getLevel();
                expMembers.Add(member);
            }
        }

        int membersSize = expMembers.Count;
        float participationExp = partyDamage * expPerDmg;

        // thanks Crypter for reporting an insufficiency on party exp bonuses
        bool hasPartySharers = membersSize > 1;
        float partyBonusMod = hasPartySharers ? 0.05f * membersSize : 0.0f;

        foreach (Player mc in expMembers)
        {
            await distributePlayerExperience(mc, participationExp, partyBonusMod, totalPartyLevel, mc == participationMvp, isWhiteExpGain(mc, personalRatio, sdevRatio), hasPartySharers);
            foreach (var module in MapModel.ChannelServer.NodeService.Modules)
            {
                module.OnMonsterReward(new MonsterRewardEvent(mc, this));
            }
        }
    }

    private async Task distributeExperience(int killerId)
    {
        if (isAlive())
        {
            return;
        }

        Dictionary<int, Dictionary<Player, long>> partyExpDist = new();
        Dictionary<Player, long> soloExpDist = new();

        Dictionary<int, Player> mapPlayers = MapModel.getMapPlayers();

        int totalEntries = 0;   // counts "participant parties", players who no longer are available in the map is an "independent party"
        foreach (var e in takenDamage)
        {
            var chr = mapPlayers.GetValueOrDefault(e.Key);
            if (chr != null)
            {
                long damage = e.Value;

                var p = chr.getPartyId();
                if (p > 0)
                {
                    var partyParticipation = partyExpDist.GetValueOrDefault(p);
                    if (partyParticipation == null)
                    {
                        partyParticipation = new(6);
                        partyExpDist.AddOrUpdate(p, partyParticipation);

                        totalEntries += 1;
                    }

                    partyParticipation.AddOrUpdate(chr, damage);
                }
                else
                {
                    soloExpDist.AddOrUpdate(chr, damage);
                    totalEntries += 1;
                }
            }
            else
            {
                totalEntries += 1;
            }
        }

        long totalDamage = maxHpPlusHeal.get();
        int mobExp = getExp();
        float expPerDmg = ((float)mobExp) / totalDamage;

        Dictionary<int, float> personalRatio = new();
        List<float> entryExpRatio = new();
        foreach (var e in soloExpDist)
        {
            float ratio = ((float)e.Value) / totalDamage;

            personalRatio.AddOrUpdate(e.Key.getId(), ratio);
            entryExpRatio.Add(ratio);
        }

        foreach (Dictionary<Player, long> m in partyExpDist.Values)
        {
            float ratio = 0.0f;
            foreach (var e in m)
            {
                float chrRatio = ((float)e.Value) / totalDamage;

                personalRatio.AddOrUpdate(e.Key.getId(), chrRatio);
                ratio += chrRatio;
            }

            entryExpRatio.Add(ratio);
        }

        double sdevRatio = calcExperienceStandDevThreshold(entryExpRatio, totalEntries);

        // GMS-like player and party Split calculations found thanks to Russt, KaidaTan, Dusk, AyumiLove - src: https://ayumilovemaple.wordpress.com/maplestory_calculator_formula/
        HashSet<Player> underleveled = new();
        foreach (var chrParticipation in soloExpDist)
        {
            float exp = chrParticipation.Value * expPerDmg;
            Player chr = chrParticipation.Key;

            await distributePlayerExperience(chr, exp, 0.0f, chr.getLevel(), true, isWhiteExpGain(chr, personalRatio, sdevRatio), false);
        }

        foreach (Dictionary<Player, long> partyParticipation in partyExpDist.Values)
        {
            await distributePartyExperience(partyParticipation, expPerDmg, underleveled, personalRatio, sdevRatio);
        }

        var eim = getMap().getEventInstance();
        if (eim != null)
        {
            var chr = mapPlayers.GetValueOrDefault(killerId);
            if (chr != null)
            {
                eim.monsterKilled(chr, this);
            }
        }

        foreach (Player mc in underleveled)
        {
            await mc.showUnderleveledInfo(this);
        }

    }

    private float getStatusExpMultiplier(Player attacker, bool hasPartySharers)
    {
        float multiplier = 1.0f;

        // thanks Prophecy & Aika for finding out Holy Symbol not being applied on party bonuses
        var holySymbol = attacker.getBuffedValue(BuffStat.HOLY_SYMBOL);
        if (holySymbol != null)
        {
            if (YamlConfig.config.server.USE_FULL_HOLY_SYMBOL)
            { // thanks Mordred, xinyifly, AyumiLove, andy33 for noticing HS hands out 20% of its potential on less than 3 players
                multiplier *= (1.0f + (holySymbol.Value / 100.0f));
            }
            else
            {
                multiplier *= (1.0f + (holySymbol.Value / (hasPartySharers ? 100.0f : 500.0f)));
            }
        }

        var mse = AllBuffs.GetValueOrDefault(MonsterStatus.SHOWDOWN);
        if (mse != null)
        {
            multiplier *= (1.0f + (mse.Value / 100.0f));
        }

        return multiplier;
    }

    private static int expValueToInteger(double exp)
    {
        if (exp > int.MaxValue)
        {
            exp = int.MaxValue;
        }
        else if (exp < int.MinValue)
        {
            exp = int.MinValue;
        }

        return (int)Math.Round(exp);    // operations on float point are not point-precise... thanks IxianMace for noticing -1 EXP gains
    }

    private async Task giveExpToCharacter(Player attacker, float? personalExp, float? partyExp, bool white, bool hasPartySharers)
    {
        if (attacker.isAlive())
        {
            var expFromHolySymbol = getStatusExpMultiplier(attacker, hasPartySharers);
            if (personalExp != null)
            {
                personalExp *= expFromHolySymbol;
                personalExp *= attacker.getExpRate();
            }
            else
            {
                personalExp = 0.0f;
            }

            var expBuff = attacker.getBuffedValue(BuffStat.EXP_BUFF);
            if (expBuff != null)
            {
                personalExp *= expBuff.Value / 100;
            }

            int _personalExp = expValueToInteger(personalExp.Value); // assuming no negative xp here

            if (partyExp != null)
            {
                partyExp *= expFromHolySymbol;
                partyExp *= attacker.getExpRate();
                partyExp *= YamlConfig.config.server.PARTY_BONUS_EXP_RATE;
            }
            else
            {
                partyExp = 0.0f;
            }

            int _partyExp = expValueToInteger(partyExp.Value);

            if (attacker.hasDisease(BuffStat.CURSE))
            {
                _personalExp = (int)(_personalExp * 0.5);
                _partyExp = (int)(_partyExp * 0.5);
            }

            await attacker.gainExp(_personalExp, _partyExp, true, false, white);
            await attacker.increaseEquipExp(_personalExp);
            await attacker.raiseQuestMobCount(getId());
        }
    }

    /// <summary>
    /// 只生成造成伤害者可获取的掉落物（看起来同一队伍其他玩家如果没有造成伤害，也不会掉落他们的任务物品）
    /// </summary>
    /// <returns></returns>
    public List<DropEntry> retrieveRelevantDrops()
    {
        if (this.getStats().isFriendly())
        {
            // thanks Conrad for noticing friendly mobs not spawning loots after a recent update
            return MonsterInformationProvider.getInstance().retrieveEffectiveDrop(this.getId());
        }

        Dictionary<int, Player> pchars = MapModel.getMapPlayers();

        List<Player> lootChars = new();
        foreach (int cid in takenDamage.Keys)
        {
            var chr = pchars.GetValueOrDefault(cid);
            if (chr != null && chr.isLoggedinWorld())
            {
                lootChars.Add(chr);
            }
        }

        return MonsterInformationProvider.getInstance().retrieveEffectiveDrop(this.getId())
            .AsValueEnumerable()
            .Where(x => x.QuestId <= 0 || lootChars.Any(chr => chr.needQuestItem(x.QuestId, x.ItemId))).ToList();
    }

    /// <summary>
    /// 分发击杀奖励（经验）
    /// </summary>
    /// <param name="killer"></param>
    /// <returns></returns>
    public async Task<Player?> killBy(Player? killer)
    {
        await distributeExperience(killer != null ? killer.getId() : 0);

        // TODO: 文本大致意思是显示，不太可能用于被击杀时触发
        //var timeMob = reviveMap.TimeMob;
        //if (timeMob != null)
        //{
        //    if (RevivingMonsters.Any(x => x.getId() == timeMob.MobId))
        //    {
        //        reviveMap.dropMessage(6, timeMob.Message);
        //    }
        //}
        return MapModel.getCharacterById(getHighestDamagerId()) ?? killer;
    }

    public async Task FriendlyDrop()
    {
        if (!isAlive())
        {
            return;
        }

        var map = getMap();
        List<Player> chrList = map.getAllPlayers();
        if (chrList.Count > 0)
        {
            Player chr = chrList.get(0);

            var eim = map.getEventInstance();
            if (eim != null)
            {
                await eim.friendlyItemDrop(this);
            }

            await map.dropFromFriendlyMonster(chr, this);
        }
    }

    private async Task dispatchRaiseQuestMobCount()
    {
        var attackerChrids = takenDamage.Keys;
        if (attackerChrids.Count > 0)
        {
            Dictionary<int, Player> mapChars = MapModel.getMapPlayers();
            if (mapChars.Count > 0)
            {
                int mobid = getId();

                foreach (int chrid in attackerChrids)
                {
                    var chr = mapChars.GetValueOrDefault(chrid);

                    if (chr != null && chr.isLoggedinWorld())
                    {
                        await chr.raiseQuestMobCount(mobid);
                    }
                }
            }
        }
    }

    public async Task dispatchMonsterKilled(ICombatantObject? killer)
    {
        await processMonsterKilled(killer);

        var lastController = await aggroRemoveController();

        if (stats.getRevives().Length > 0)
        {
            if (stats.getRevives().Contains(MobId.TRANSPARENT_ITEM) && MapModel.getId() > 925000000 && MapModel.getId() < 926000000)
            {
                await MapModel.broadcastMessage(FieldEffectPacket.Sound("Dojang/clear"));
                await MapModel.broadcastMessage(FieldEffectPacket.Screen("dojang/end/clear"));
            }

            // 立即revive但是延迟显示
            await Revive(killer, lastController);

            await MapModel.ChannelServer.TimerManager.schedule(new NamedRunnable($"Map:{getMap().InstanceName}_MobId:{getId()},{GetHashCode()}_Revive", () =>
            {
                MapModel.Send(async map =>
                {
                    foreach (var revivedMob in RevivingMonsters)
                    {
                        await revivedMob.resetMobPosition(getPosition());
                    }
                });
            }), TimeSpan.FromMilliseconds(getAnimationTime("die1")));
        }
        else
        {
            DispatchMonsterAllKilled();
        }

        if (RevivedFrom != null && RevivedFrom.RevivingMonsters.All(x => !x.isAlive()))
        {
            RevivedFrom.DispatchMonsterAllKilled();
        }

        var eim = getMap().getEventInstance();
        if (eim != null)
        {
            if (!this.getStats().isFriendly())
            {
                await eim.monsterKilled(this, killer);
            }
            else
            {
                await eim.friendlyKilled(this, killer);
            }
        }
    }

    private async Task processMonsterKilled(ICombatantObject? killer)
    {
        if (killer == null)
        {
            // players won't gain EXP from a mob that has no killer, but a quest count they should
            await dispatchRaiseQuestMobCount();
        }

        this.aggroClearDamages();
        this.dispatchClearSummons();

        var dieAni = getAnimationTime("die1");
        OnKilled?.Invoke(this, new MonsterKilledEventArgs(killer, dieAni));
        MapModel.ChannelServer.NodeService.PluginManager.OnMobKilled(this, killer);

        if (getStats().isFriendly())
        {
            switch (getId())
            {
                case MobId.WATCH_HOG:
                    await MapModel.LightBlue(e => e.GetMessageByKey(ClientMessage.FriendMob_Damaged_WatchHog, e.Client.CurrentCulture.GetMobName(getId())));
                    break;
                case MobId.MOON_BUNNY: //moon bunny
                    await MapModel.LightBlue(e => e.GetMessageByKey(ClientMessage.FriendMob_Damaged_MoonBunny, e.Client.CurrentCulture.GetMobName(getId())));
                    break;
                case MobId.TYLUS: //tylus
                    await MapModel.LightBlue(e => e.GetMessageByKey(ClientMessage.FriendMob_Damaged_Tylus, e.Client.CurrentCulture.GetMobName(getId())));
                    break;
                case MobId.JULIET: //juliet
                    await MapModel.LightBlue(e => e.GetMessageByKey(ClientMessage.FriendMob_Damaged_Juliet, e.Client.CurrentCulture.GetMobName(getId())));
                    break;
                case MobId.ROMEO: //romeo
                    await MapModel.LightBlue(e => e.GetMessageByKey(ClientMessage.FriendMob_Damaged_Romeo, e.Client.CurrentCulture.GetMobName(getId())));
                    break;
                case MobId.GIANT_SNOWMAN_LV1_EASY:
                case MobId.GIANT_SNOWMAN_LV1_MEDIUM:
                case MobId.GIANT_SNOWMAN_LV1_HARD:
                    await MapModel.LightBlue(e => e.GetMessageByKey(ClientMessage.FriendMob_Damaged_Snownman));
                    break;
                case MobId.DELLI: //delli
                    await MapModel.LightBlue(e => e.GetMessageByKey(ClientMessage.FriendMob_Damaged_Delli, e.Client.CurrentCulture.GetMobName(getId())));
                    break;
            }
        }

        if (MobId.isZakumArm(getId()))
        {
            var objects = MapModel.GetRequiredMapObjects<Monster>(MapObjectType.MONSTER, x => x.ChaindMobOId == ChaindMobOId);
            if (objects.Count == 0)
            {
                var mainMob = MapModel.getMonsterByOid(ChaindMobOId);
                if (mainMob != null)
                {
                    await MapModel.makeMonsterReal(mainMob);
                }
            }
        }


        AllBuffs.Clear();
        alreadyBuffed.Clear();
        usedAttacks.Clear();
        usedSkills.Clear();
    }


    public int getHighestDamagerId()
    {
        int curId = 0;
        long curDmg = 0;

        foreach (var damage in takenDamage)
        {
            curId = damage.Value.get() >= curDmg ? damage.Key : curId;
            curDmg = damage.Key == curId ? damage.Value.get() : curDmg;
        }

        return curId;
    }

    public bool isAlive()
    {
        return this.hp.get() > 0;
    }


    public Player? getController()
    {
        return controller.TryGetTarget(out var d) ? d : null;
    }

    private void setController(Player? controller)
    {
        this.controller = new(controller);
    }

    public bool isControllerHasAggro()
    {
        return !fake && controllerHasAggro;
    }

    private void setControllerHasAggro(bool controllerHasAggro)
    {
        if (!fake)
        {
            this.controllerHasAggro = controllerHasAggro;
        }
    }

    public bool isControllerKnowsAboutAggro()
    {
        return !fake && controllerKnowsAboutAggro;
    }

    private void setControllerKnowsAboutAggro(bool controllerKnowsAboutAggro)
    {
        if (!fake)
        {
            this.controllerKnowsAboutAggro = controllerKnowsAboutAggro;
        }
    }

    private void setControllerHasPuppet(bool controllerHasPuppet)
    {
        this.controllerHasPuppet = controllerHasPuppet;
    }

    public Packet makeBossHPBarPacket()
    {
        return FieldEffectPacket.ShowBossHP(getId(), getHp(), getMaxHp(), getTagColor(), getTagBgColor());
    }

    public bool hasBossHPBar()
    {
        return isBoss() && getTagColor() > 0;
    }

    public override async Task sendSpawnData(IChannelClient client)
    {
        if (hp.get() <= 0)
        { // mustn't monsterLock this function
            return;
        }
        if (fake)
        {
            await client.SendPacket(PacketCreator.spawnFakeMonster(this, 0));
        }
        else
        {
            await client.SendPacket(PacketCreator.spawnMonster(this, false));

            await aggroUpdateController();
        }

        if (hasBossHPBar())
        {
            await client.OnlinedCharacter.announceBossHpBar(this, this.GetHashCode(), makeBossHPBarPacket());
        }
    }

    public override async Task sendDestroyData(IChannelClient client)
    {
        await client.SendPacket(PacketCreator.killMonster(getObjectId(), false));
    }

    public override MapObjectType getType()
    {
        return MapObjectType.MONSTER;
    }


    public override bool isFacingLeft()
    {
        int fixedStance = stats.getFixedStance();    // thanks DimDiDima for noticing inconsistency on some AOE mobskills
        if (fixedStance != 0)
        {
            return Math.Abs(fixedStance) % 2 == 1;
        }

        return base.isFacingLeft();
    }

    private Player? getActiveController()
    {
        var chr = getController();

        if (chr != null && chr.isLoggedinWorld() && chr.getMap() == this.getMap())
        {
            return chr;
        }
        else
        {
            return null;
        }
    }

    public async Task BroadcastMobStats()
    {
        Packet packet = MobBuffPackets.ApplyMonsterStatus(this);
        await BroadcastMap(packet);
    }

    public async Task<bool> RegisterDebuff(Player from, StatEffect playerEffect, Dictionary<MonsterStatus, MonsterDebuff> buffs)
    {
        var effectSkill = playerEffect.GetSkill()!;
        switch (getMonsterEffectiveness(effectSkill.getElement()))
        {
            case ElementalEffectiveness.IMMUNE:
            case ElementalEffectiveness.STRONG:
            case ElementalEffectiveness.NEUTRAL:
                return false;
            case ElementalEffectiveness.NORMAL:
            case ElementalEffectiveness.WEAK:
                break;
            default:
                {
                    log.Warning("Unknown elemental effectiveness: {MonsterEffectiveness}", getMonsterEffectiveness(effectSkill.getElement()));
                    return false;
                }
        }

        if (effectSkill.getId() == FPMage.ELEMENT_COMPOSITION)
        {
            // fp compo
            ElementalEffectiveness effectiveness = getMonsterEffectiveness(Element.POISON);
            if (effectiveness == ElementalEffectiveness.IMMUNE || effectiveness == ElementalEffectiveness.STRONG)
            {
                return false;
            }
        }
        else if (effectSkill.getId() == ILMage.ELEMENT_COMPOSITION)
        {
            // il compo
            ElementalEffectiveness effectiveness = getMonsterEffectiveness(Element.ICE);
            if (effectiveness == ElementalEffectiveness.IMMUNE || effectiveness == ElementalEffectiveness.STRONG)
            {
                return false;
            }
        }
        else if (effectSkill.getId() == NightLord.VENOMOUS_STAR || effectSkill.getId() == Shadower.VENOMOUS_STAB || effectSkill.getId() == NightWalker.VENOM)
        {
            // venom
            if (getMonsterEffectiveness(Element.POISON) == ElementalEffectiveness.WEAK)
            {
                return false;
            }
        }

        foreach (var buff in buffs)
        {
            if (buff.Key == MonsterStatus.POISON && hp <= 1)
            {
                continue;
            }
            AllBuffs[buff.Key] = buff.Value;
            alreadyBuffed.Add(buff.Key);
        }

        if (stats.isBoss())
        {
            if (!(buffs.ContainsKey(MonsterStatus.SPEED)
                    && buffs.ContainsKey(MonsterStatus.NINJA_AMBUSH)
                    && buffs.ContainsKey(MonsterStatus.WATK)))
            {
                return false;
            }
        }

        await BroadcastMobStats();
        return true;
    }


    public async Task dispelSkill(MobSkill skill)
    {
        List<MonsterStatus> toCancel = new();
        foreach (var effects in AllBuffs)
        {
            if (effects.Value.BuffSource is MobSkill mobSkill && mobSkill.getType() == skill.getType())
            {
                toCancel.Add(effects.Key);
            }
        }

        await debuffMobStat(toCancel);
    }


    public async Task applyMonsterBuff(Dictionary<MonsterStatus, int> stats, long duration, MobSkill skill)
    {
        var now = MapModel.ChannelServer.Node.getCurrentTime();
        var buffs = stats.ToDictionary(x => x.Key, x => new MonsterStatusEffect(this, x.Key, skill, x.Value, now, now + duration));

        foreach (var buff in buffs)
        {
            AllBuffs[buff.Key] = buff.Value;
            alreadyBuffed.Add(buff.Key);
        }

        await BroadcastMobStats();
    }

    public async Task refreshMobPosition()
    {
        await resetMobPosition(getPosition());
    }

    public async Task resetMobPosition(Point newPoint)
    {
        await aggroRemoveController();

        setPosition(newPoint);
        await BroadcastMap(
             PacketCreator.MoveMonsterIdle(this.getObjectId(), false, -1, 0, 0, 0, this.getPosition(), this.GetIdleMovementBytes()));
        await MapModel.MoveMapObject(this);

        await aggroUpdateController();
    }

    private async Task debuffMobStat(IEnumerable<MonsterStatus> buffs)
    {
        foreach (var item in buffs)
        {
            AllBuffs.Remove(item);
        }

        Packet packet = MobBuffPackets.CancelMonsterStatus(getObjectId(), buffs);
        await BroadcastMap(packet);
    }

    public async Task debuffMob(int skillid)
    {
        MonsterStatus[] statups = { MonsterStatus.WEAPON_ATTACK_UP, MonsterStatus.WEAPON_DEFENSE_UP, MonsterStatus.MAGIC_ATTACK_UP, MonsterStatus.MAGIC_DEFENSE_UP };

        if (skillid == Hermit.SHADOW_MESO)
        {
            await debuffMobStat([statups[1], statups[3]]);
        }
        else if (skillid == Priest.DISPEL)
        {
            await debuffMobStat(statups);
        }
        else
        {    // is a crash skill
            int i = (skillid == Crusader.ARMOR_CRASH ? 1 : (skillid == WhiteKnight.MAGIC_CRASH ? 2 : 0));
            await debuffMobStat([statups[i]]);

            if (YamlConfig.config.server.USE_ANTI_IMMUNITY_CRASH)
            {
                if (skillid == Crusader.ARMOR_CRASH)
                {
                    if (!isBuffed(MonsterStatus.WEAPON_REFLECT))
                    {
                        await debuffMobStat([MonsterStatus.WEAPON_IMMUNITY]);
                    }
                    if (!isBuffed(MonsterStatus.MAGIC_REFLECT))
                    {
                        await debuffMobStat([MonsterStatus.MAGIC_IMMUNITY]);
                    }
                }
                else if (skillid == WhiteKnight.MAGIC_CRASH)
                {
                    if (!isBuffed(MonsterStatus.MAGIC_REFLECT))
                    {
                        await debuffMobStat([MonsterStatus.MAGIC_IMMUNITY]);
                    }
                }
                else
                {
                    if (!isBuffed(MonsterStatus.WEAPON_REFLECT))
                    {
                        await debuffMobStat([MonsterStatus.WEAPON_IMMUNITY]);
                    }
                }
            }
        }
    }

    public bool isBuffed(MonsterStatus status)
    {
        return AllBuffs.ContainsKey(status);
    }

    public void setFake(bool fake)
    {
        this.fake = fake;
    }

    public bool isFake()
    {
        return fake;
    }

    public MonsterAggroCoordinator getMapAggroCoordinator()
    {
        return MapModel.getAggroCoordinator();
    }

    public HashSet<MobSkillId> getSkills()
    {
        return stats.getSkills();
    }

    public bool canUseSkill(MobSkill? toUse, long now, bool apply)
    {
        if (toUse == null || isBuffed(MonsterStatus.SEAL_SKILL))
        {
            return false;
        }

        if (isReflectSkill(toUse))
        {
            if (this.isBuffed(MonsterStatus.WEAPON_REFLECT) || this.isBuffed(MonsterStatus.MAGIC_REFLECT))
            {
                return false;
            }
        }

        if (usedSkills.TryGetValue(toUse.getId(), out var cd) && cd > now)
        {
            return false;
        }

        int mpCon = toUse.getMpCon();
        if (mp < mpCon)
        {
            return false;
        }

        if (toUse.getHP() < (int)(((float)getHp() / getMaxHp()) * 100))
        {
            return false;
        }

        /*
        if (!this.applyAnimationIfRoaming(-1, toUse)) {
            return false;
        }
        */

        if (apply)
        {
            mp -= toUse.getMpCon();

            usedSkills[toUse.getId()] = now + toUse.getCoolTime();
        }
        return true;
    }

    private bool isReflectSkill(MobSkill mobSkill)
    {
        return (mobSkill.getType()) switch
        {
            MobSkillType.PHYSICAL_COUNTER or
             MobSkillType.MAGIC_COUNTER or
             MobSkillType.PHYSICAL_AND_MAGIC_COUNTER => true,
            _ => false
        };
    }

    public int canUseAttack(int attackPos, long now, bool isSkill)
    {

        /*
        if (usedAttacks.Contains(attackPos)) {
            return -1;
        }
        */

        var attackInfo = AttackInfoHolders.GetValueOrDefault(attackPos);
        if (attackInfo == null)
        {
            return -1;
        }

        if (usedAttacks.TryGetValue(attackPos, out var cd) && now < cd)
        {
            return -1;
        }

        if (mp < attackInfo.ConMP)
        {
            return -1;
        }

        /*
        if (!this.applyAnimationIfRoaming(attackPos, null)) {
            return -1;
        }
        */

        mp -= attackInfo.ConMP;
        usedAttacks[attackPos] = now + attackInfo.AttackAfter;
        return 1;
    }
    public bool hasAnySkill()
    {
        return this.stats.getNoSkills() > 0;
    }

    public MobSkillId? getRandomSkill()
    {
        HashSet<MobSkillId> skills = stats.getSkills();
        if (skills.Count == 0)
        {
            return null;
        }

        // There is no simple way of getting a random element from a Set. Have to make do with this.
        return Randomizer.Select(skills);
    }

    public int getBuffToGive()
    {
        return this.stats.getBuffToGive();
    }

    //public class DamageTask : AbstractRunnable
    //{

    //    private int dealDamage;
    //    private Player chr;
    //    private MonsterStatusEffect status;
    //    private int type;
    //    private IMap map;
    //    readonly Monster _monster;

    //    public DamageTask(Monster mapleMonster, int dealDamage, Player chr, MonsterStatusEffect status, int type)
    //    {
    //        _monster = mapleMonster;
    //        this.dealDamage = dealDamage;
    //        this.chr = chr;
    //        this.status = status;
    //        this.type = type;
    //        this.map = chr.getMap();
    //    }

    //    public override void HandleRun()
    //    {
    //        chr.Client.CurrentServer.Post(new MonsterApplyDamageCommand(_monster, chr, status, dealDamage, type));
    //    }
    //}

    public string getName()
    {
        return ClientCulture.SystemCulture.GetMobName(getId());
    }

    public void addStolen(int itemId)
    {
        stolenItems.Add(itemId);
    }

    public List<int> getStolen()
    {
        return stolenItems;
    }

    /// <summary>
    /// 怪物当前的元素抗性：未过期的临时覆盖优先，否则取模板值
    /// </summary>
    public ElementalEffectiveness getMonsterEffectiveness(Element e)
    {
        if (AllBuffs.ContainsKey(MonsterStatus.DOOM))
        {
            return ElementalEffectiveness.NORMAL; // like blue snails
        }

        // 未过期的临时覆盖优先，否则回退到模板值
        if (_tempEffectiveness.TryGetValue(e, out var temp) && temp.ExpiredAt > MapModel.ChannelServer.Node.getCurrentTime())
        {
            return temp.Effect;
        }

        return stats.getEffectiveness(e);
    }

    /// <summary>
    /// 在 milli 毫秒内临时覆盖元素的抗性，到期后自动回退到模板值。
    /// 已经处于 WEAK（无论是天生还是临时覆盖）时不再覆盖。
    /// </summary>
    public void setTempEffectiveness(Element e, ElementalEffectiveness ee, long milli)
    {
        _tempEffectiveness[e] = (ee, MapModel.ChannelServer.Node.getCurrentTime() + milli);
    }

    private void ProcessTempEffectiveness(long now)
    {
        if (_tempEffectiveness.Count == 0)
        {
            return;
        }

        foreach (var (e, value) in _tempEffectiveness.ToArray())
        {
            if (value.ExpiredAt <= now)
            {
                _tempEffectiveness.Remove(e);
            }
        }
    }


    public void setBoss(bool boss)
    {
        this.stats.setBoss(boss);
    }

    public int getDropPeriodTime()
    {
        return stats.getDropPeriod();
    }

    public int getPADamage()
    {
        return SourceTemplate.PAD;
    }

    // ---- one can always have fun trying these pieces of codes below in-game rofl ----

    public void changeLevel(int newLevel, bool pqMob = true)
    {
        if (!stats.IsChangeable)
        {
            return;
        }
        var oStats = new ChangeableStats(stats, newLevel, pqMob);
        stats.setLevel(newLevel);
        SetStartingHp(oStats.Mp);
        SetStartingMP(oStats.Mp);
        SetExp(oStats.Exp);
    }

    private float getDifficultyRate(int difficulty)
    {
        switch (difficulty)
        {
            case 6:
                return (7.7f);
            case 5:
                return (5.6f);
            case 4:
                return (3.2f);
            case 3:
                return (2.1f);
            case 2:
                return (1.4f);
            default:
                return 1.0f;
        }
    }

    public void changeDifficulty(int difficulty, bool pqMob)
    {
        if (difficulty > 1)
        {
            changeLevel((int)(this.getLevel() * getDifficultyRate(difficulty)), pqMob);
        }
    }

    // ---------------------------------------------------------------------------------

    private bool isPuppetInVicinity(Summon summon)
    {
        return summon.getPosition().distanceSq(this.getPosition()) < 177777;
    }

    public bool isCharacterPuppetInVicinity(Player chr)
    {
        var mse = chr.GetBuffStatValue(BuffStat.PUPPET);
        if (mse != null)
        {
            var summon = chr.getSummonByKey(mse.Effect.GetEncodeId());

            // check whether mob is currently under a puppet's field of action or not
            if (summon != null)
            {
                return isPuppetInVicinity(summon);
            }
            else
            {
                MapModel.getAggroCoordinator().removePuppetAggro(chr.getId());
            }
        }

        return false;
    }

    public bool isLeadingPuppetInVicinity()
    {
        Player? chrController = this.getActiveController();

        if (chrController != null)
        {
            return this.isCharacterPuppetInVicinity(chrController);
        }

        return false;
    }

    private Player? getNextControllerCandidate()
    {
        int mincontrolled = int.MaxValue;
        Player? newController = null;

        int mincontrolleddead = int.MaxValue;
        Player? newControllerDead = null;

        Player? newControllerWithPuppet = null;

        foreach (Player chr in getMap().getAllPlayers())
        {
            if (!chr.isHidden())
            {
                int ctrlMonsSize = chr.getNumControlledMonsters();

                if (isCharacterPuppetInVicinity(chr))
                {
                    newControllerWithPuppet = chr;
                    break;
                }
                else if (chr.isAlive())
                {
                    if (ctrlMonsSize < mincontrolled)
                    {
                        mincontrolled = ctrlMonsSize;
                        newController = chr;
                    }
                }
                else
                {
                    if (ctrlMonsSize < mincontrolleddead)
                    {
                        mincontrolleddead = ctrlMonsSize;
                        newControllerDead = chr;
                    }
                }
            }
        }

        if (newControllerWithPuppet != null)
        {
            return newControllerWithPuppet;
        }
        else if (newController != null)
        {
            return newController;
        }
        else
        {
            return newControllerDead;
        }
    }

    /**
     * Removes controllability status from the current controller of this mob.
     */
    public async Task<MonsterControllerPair> aggroRemoveController()
    {
        Player? chrController;
        bool hadAggro;

        chrController = getActiveController();
        hadAggro = isControllerHasAggro();

        this.setController(null);
        this.setControllerHasAggro(false);
        this.setControllerKnowsAboutAggro(false);

        if (chrController != null)
        {
            // this can/should only happen when a hidden gm attacks the monster
            if (!this.isFake())
            {
                await chrController.SendPacket(PacketCreator.stopControllingMonster(this.getObjectId()));
            }
            chrController.stopControllingMonster(this);
        }

        return new(chrController, hadAggro);
    }
    public override Player? Controller => getActiveController();
    /**
     * Pass over the mob controllability and updates aggro status on the new
     * player controller.
     */
    public async Task aggroSwitchController(Player? newController, bool immediateAggro)
    {

        var prevController = getController();
        if (prevController == newController)
        {
            return;
        }

        await aggroRemoveController();
        if (!(newController != null && newController.isLoggedinWorld() && newController.getMap() == this.getMap()))
        {
            return;
        }

        this.setController(newController);
        this.setControllerHasAggro(immediateAggro);
        this.setControllerKnowsAboutAggro(false);
        this.setControllerHasPuppet(false);

        this.aggroUpdatePuppetVisibility();
        await aggroMonsterControl(newController.getClient(), this, immediateAggro);
        newController.controlMonster(this);

    }

    public async Task aggroAddPuppet(Player player)
    {
        var mmac = MapModel.getAggroCoordinator();
        mmac.addPuppetAggro(player);

        await aggroUpdatePuppetController(player);

        if (this.isControllerHasAggro())
        {
            this.aggroUpdatePuppetVisibility();
        }
    }

    public async Task aggroRemovePuppet(Player player)
    {
        var mmac = MapModel.getAggroCoordinator();
        mmac.removePuppetAggro(player.getId());

        await aggroUpdatePuppetController(null);

        if (this.isControllerHasAggro())
        {
            this.aggroUpdatePuppetVisibility();
        }
    }

    /**
     * Automagically finds a new controller for the given monster from the chars
     * on the map it is from...
     */
    public async Task aggroUpdateController()
    {
        Player? chrController = this.getActiveController();
        if (chrController != null && chrController.isAlive())
        {
            return;
        }

        Player? newController = getNextControllerCandidate();
        if (newController == null)
        {
            // was a new controller found? (if not no one is on the map)
            return;
        }

        await this.aggroSwitchController(newController, false);
    }

    /**
     * Finds a new controller for the given monster from the chars with deployed
     * puppet nearby on the map it is from...
     */
    private async Task aggroUpdatePuppetController(Player? newController)
    {
        var chrController = this.getActiveController();
        bool updateController = false;

        if (chrController != null && chrController.isAlive())
        {
            if (isCharacterPuppetInVicinity(chrController))
            {
                return;
            }
        }
        else
        {
            updateController = true;
        }

        if (newController == null || !isCharacterPuppetInVicinity(newController))
        {
            var mmac = MapModel.getAggroCoordinator();

            List<int> puppetOwners = mmac.getPuppetAggroList();
            List<int> toRemovePuppets = new();

            foreach (int cid in puppetOwners)
            {
                var chr = MapModel.getCharacterById(cid);

                if (chr != null)
                {
                    if (isCharacterPuppetInVicinity(chr))
                    {
                        newController = chr;
                        break;
                    }
                }
                else
                {
                    toRemovePuppets.Add(cid);
                }
            }

            foreach (int cid in toRemovePuppets)
            {
                mmac.removePuppetAggro(cid);
            }

            if (newController == null)
            {    // was a new controller found? (if not there's no puppet nearby)
                if (updateController)
                {
                    await aggroUpdateController();
                }

                return;
            }
        }
        else if (chrController == newController)
        {
            this.aggroUpdatePuppetVisibility();
        }

        await this.aggroSwitchController(newController, this.isControllerHasAggro());
    }

    /**
     * Ensures controllability removal of the current player controller, and
     * fetches for any player on the map to start controlling in place.
     */
    public async Task aggroRedirectController()
    {
        await this.aggroRemoveController();   // don't care if new controller not found, at least remove current controller
        await this.aggroUpdateController();
    }

    /**
     * Returns the current aggro status on the specified player, or null if the
     * specified player is currently not this mob's controller.
     */
    public bool? aggroMoveLifeUpdate(Player player)
    {
        var chrController = getController();
        if (chrController != null && player.getId() == chrController.getId())
        {
            bool aggro = this.isControllerHasAggro();
            if (aggro)
            {
                this.setControllerKnowsAboutAggro(true);
            }

            return aggro;
        }
        else
        {
            return null;
        }
    }

    /**
     * Refreshes auto aggro for the player passed as parameter, does nothing if
     * there is already an active controller for this mob.
     */
    public async Task aggroAutoAggroUpdate(Player player)
    {
        var chrController = this.getActiveController();

        if (chrController == null)
        {
            await this.aggroSwitchController(player, true);
        }
        else if (chrController.getId() == player.getId())
        {
            this.setControllerHasAggro(true);
            if (!YamlConfig.config.server.USE_AUTOAGGRO_NEARBY)
            {
                // thanks Lichtmager for noticing autoaggro not updating the player properly
                await aggroMonsterControl(player.getClient(), this, true);
            }
        }
    }

    /**
     * Applied damage input for this mob, enough damage taken implies an aggro
     * target update for the attacker shortly.
     */
    public async Task aggroMonsterDamage(Player attacker, int damage)
    {
        MonsterAggroCoordinator mmac = this.getMapAggroCoordinator();
        mmac.addAggroDamage(this, attacker.getId(), damage);

        var chrController = this.getController();    // aggro based on DPS rather than first-come-first-served, now live after suggestions thanks to MedicOP, Thora, Vcoc
        if (chrController != attacker)
        {
            if (this.getMapAggroCoordinator().isLeadingCharacterAggro(this, attacker))
            {
                await this.aggroSwitchController(attacker, true);
            }
            else
            {
                this.setControllerHasAggro(true);
                this.aggroUpdatePuppetVisibility();
            }

            /*
            For some reason, some mobs loses aggro on controllers if other players also attacks them.
            Maybe Nexon intended to interchange controllers at every attack...
            
            else if (chrController != null) {
                chrController.sendPacket(PacketCreator.stopControllingMonster(this.getObjectId()));
                aggroMonsterControl(chrController.getClient(), this, true);
            }
            */
        }
        else
        {
            this.setControllerHasAggro(true);
            this.aggroUpdatePuppetVisibility();
        }
    }

    private static async Task aggroMonsterControl(IChannelClient c, Monster mob, bool immediateAggro)
    {
        await c.SendPacket(PacketCreator.controlMonster(mob, false, immediateAggro));
    }

    private async Task aggroRefreshPuppetVisibility(Player chrController, Summon puppet)
    {
        // lame patch for client to redirect all aggro to the puppet

        List<Monster> puppetControlled = new();
        foreach (var mob in chrController.getControlledMonsters())
        {
            if (mob.isPuppetInVicinity(puppet))
            {
                puppetControlled.Add(mob);
            }
        }

        foreach (Monster mob in puppetControlled)
        {
            await chrController.SendPacket(PacketCreator.stopControllingMonster(mob.getObjectId()));
        }
        await chrController.SendPacket(SummonPackets.RemoveSummon(puppet, SummonRemoveType.Normal));

        var c = chrController.getClient();
        foreach (Monster mob in puppetControlled)
        {
            // thanks BHB for noticing puppets disrupting mobstatuses for bowmans
            await aggroMonsterControl(c, mob, mob.isControllerKnowsAboutAggro());
        }
        await chrController.SendPacket(SummonPackets.SpawnSummon(puppet, false));
    }

    public void aggroUpdatePuppetVisibility()
    {
        if (!availablePuppetUpdate)
        {
            return;
        }

        availablePuppetUpdate = false;
        // had to schedule this since mob wouldn't stick to puppet aggro who knows why
        OverallService service = this.getMap().getChannelServer().OverallService;
        service.registerOverallAction(this.getMap().getId(), new MonsterPuppetAggroCommand(this), YamlConfig.config.server.UPDATE_INTERVAL);
    }

    public async Task ApplyPuppetAggro()
    {
        try
        {
            var chrController = this.getActiveController();
            if (chrController == null)
            {
                return;
            }

            var puppetEffect = chrController.GetBuffStatValue(BuffStat.PUPPET);
            if (puppetEffect != null)
            {
                var puppet = chrController.getSummonByKey(puppetEffect.Effect.GetEncodeId());

                if (puppet != null && isPuppetInVicinity(puppet))
                {
                    controllerHasPuppet = true;
                    await aggroRefreshPuppetVisibility(chrController, puppet);
                    return;
                }
            }

            if (controllerHasPuppet)
            {
                controllerHasPuppet = false;

                await chrController.SendPacket(PacketCreator.stopControllingMonster(this.getObjectId()));
                await aggroMonsterControl(chrController.getClient(), this, this.isControllerHasAggro());
            }
        }
        finally
        {
            availablePuppetUpdate = true;
        }
    }

    /**
     * Clears all applied damage input for this mob, doesn't refresh target
     * aggro.
     */
    public void aggroClearDamages()
    {
        this.getMapAggroCoordinator().removeAggroEntries(this);
    }

    /**
     * Clears this mob aggro on the current controller.
     */
    public void aggroResetAggro()
    {
        this.setControllerHasAggro(false);
        this.setControllerKnowsAboutAggro(false);
    }

    public void SetCustomeDrop(List<DropItemEntry> data)
    {
        CustomeDrops = data.Select(x => DropEntry.MobDrop(this.getId(), x.ItemId, x.Chance, x.MinCount, x.MaxCount, 0)).ToList();
    }
    public List<DropEntry> GetDropEntryList()
    {
        if (CustomeDrops == null)
            return YamlConfig.config.server.USE_SPAWN_RELEVANT_LOOT ? retrieveRelevantDrops() : MonsterInformationProvider.getInstance().retrieveEffectiveDrop(this.getId());
        return CustomeDrops;
    }

    public override string GetName()
    {
        return getName();
    }

    public override string GetReadableName(IChannelClient c)
    {
        return c.CurrentCulture.GetMobName(getId());
    }

    public override int GetSourceId()
    {
        return getId();
    }

    void DispatchMonsterSpawned()
    {
        OnSpawned?.Invoke(this, EventArgs.Empty);

        var now = MapModel.ChannelServer.Node.getCurrentTime();
        var dropPeriodTime = getDropPeriodTime();
        if (dropPeriodTime > 0)
        {
            if (getId() == MobId.MOON_BUNNY)
            {
                dropPeriodTime = dropPeriodTime / 3;
            }

            _friendlyDropPeriod = dropPeriodTime;
            _friendlyDropNext = now + _friendlyDropPeriod;
        }

        if (getStats().removeAfter() > 0)
        {
            _autoRemoveAction = 1;
            Period = getStats().removeAfter() * 1000;
        }

        var selfDestruction = getStats().selfDestruction();
        if (selfDestruction != null && selfDestruction.Hp < 0)
        {
            _autoRemoveAction = selfDestruction.Action;
            Period = selfDestruction.RemoveAfter * 1000;
        }

        if (_autoRemoveAction > 0)
        {
            Next = now + Period;
        }

        if (getId() == MobId.SUMMON_HORNTAIL)
        {
            var soul = RevivingMonsters.FirstOrDefault(x => x.getId() == MobId.HORNTAIL)!;
            soul.OnDamaged += (sender, args) =>
            {
                soul.addHp(args.Damage);
            };
            soul.OnHealed += (sender, args) =>
            {
                soul.addHp(-args);
            };

            List<Monster> deathBody = [];
            var others = RevivingMonsters.Where(x => x.getId() != MobId.HORNTAIL).ToList();
            foreach (var m in others)
            {
                m.OnDamaged += async (sender, args) =>
                {
                    await soul.applyFakeDamage(args.Attacker, args.Damage, true);
                };

                m.OnHealed += (sender, args) =>
                {
                    soul.addHp(args);
                };

                m.OnRevive += (sender, args) =>
                {
                    deathBody.Add(args.NextMob);

                    if (deathBody.Count == others.Count)
                    {
                        soul.setHpZero();
                        MapModel.RemoveMob(soul, args.Killer, true);

                        foreach (var item in deathBody)
                        {
                            MapModel.RemoveMob(item, null, false);
                        }
                    }
                };
            }
        }
    }

    void DispatchMonsterAllKilled()
    {
        OnLifeCleared?.Invoke(this, EventArgs.Empty);
    }

    public async Task Revive(ICombatantObject? killer, MonsterControllerPair lastController)
    {
        var curMob = this;

        var reviveMap = MapModel;
        var eim = reviveMap.getEventInstance();

        var controller = lastController.Controller;
        bool aggro = lastController.HasAggro;

        foreach (var mobId in stats.getRevives())
        {
            var mobData = LifeFactory.Instance.GetMonsterTrust(mobId);
            // 生成的离玩家很远，让玩家看不见
            var mob = reviveMap.CreateMonster(mobData, new Point(short.MaxValue, short.MaxValue));
            mob.setFh(curMob.getFh());
            mob.setParentMobOid(curMob.getObjectId());
            mob.ChaindMobOId = ChaindMobOId;

            if (dropsDisabled())
            {
                mob.disableDrops();
            }
            await reviveMap.spawnMonster(mob);
            OnRevive?.Invoke(curMob, new MonsterReviveEventArgs(mob, killer));
            mob.RevivedFrom = curMob;
            RevivingMonsters.Add(mob);

            if (eim != null)
            {
                await eim.reviveMonster(mob);
            }
        }
    }

    long _friendlyDropNext;
    long _friendlyDropPeriod;

    long _recoverMPNext;
    long _recoverMPPeriod = YamlConfig.config.server.RESPAWN_INTERVAL;
    public async Task OnTick(long now)
    {
        if (!this.IsAvailable())
        {
            return;
        }

        if (!isAlive())
        {
            Status = TickableStatus.Remove;
            return;
        }

        ProcessTempEffectiveness(now);

        if (_friendlyDropPeriod > 0 && _friendlyDropNext <= now)
        {
            await FriendlyDrop();

            _friendlyDropNext = now + _friendlyDropPeriod;
        }

        if (_autoRemoveAction > 0 && Next <= now)
        {
            await MapModel.RemoveMob(this, null, true, _autoRemoveAction);
        }

        if (_recoverMPNext <= now)
        {
            await heal(0, getLevel());
            _recoverMPNext = now + _recoverMPPeriod;

            var allBuffs = AllBuffs.Values.ToList();
            foreach (var buff in allBuffs)
            {
                await buff.OnTick(now);
            }
        }

        var toRemove = AllBuffs.Values.Where(x => x.Status == TickableStatus.Remove).ToList();
        if (toRemove.Count > 0)
        {
            if (isAlive())
            {
                Packet packet = MobBuffPackets.CancelMonsterStatus(getObjectId(), toRemove.Select(x => x.BuffStat));
                await BroadcastMap(packet);
            }

            foreach (var item in toRemove)
            {
                if (item.BuffStat == MonsterStatus.VENOMOUS_WEAPON)
                {
                    setVenomMulti(0);
                }
                AllBuffs.Remove(item.BuffStat);
            }
        }
    }

    public override VisionType GetVisionTypeForPlayer(Player chr)
    {
        if (!isAlive())
        {
            return VisionType.Invisible;
        }

        if (AllowedAttacker != null && !AllowedAttacker.Contains(chr.getObjectId()))
        {
            return VisionType.Invisible;
        }

        return base.GetVisionTypeForPlayer(chr);
    }

    public override async Task OnUnmounted()
    {
        disposeMapObject();
        await base.OnUnmounted();
    }
}
