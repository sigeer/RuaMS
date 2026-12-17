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
using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Life.Monsters;
using Application.Core.Game.Skills;
using Application.Core.Server;
using Application.Core.Server.life;
using Application.Shared.Battle;
using client.autoban;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.Net.Handlers;

/// <summary>
/// 召唤物攻击
/// </summary>
public class SummonDamageHandler : ChannelHandlerBase
{
    readonly ILogger<SummonDamageHandler> _logger;

    public SummonDamageHandler(ILogger<SummonDamageHandler> logger)
    {
        _logger = logger;
    }

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        int oid = p.readInt();
        var player = c.OnlinedCharacter;
        if (await player.MapModel.isOwnershipRestricted(player))
        {
            return;
        }

        var summon = player.getSummonsValues().FirstOrDefault(x => x.getObjectId() == oid);
        if (summon == null)
        {
            return;
        }

        if (!summon.CanUseSkill())
        {
            return;
        }

        var summonSkill = SkillFactory.GetSkillTrust(summon.getSkill());
        StatEffect summonEffect = summonSkill.getEffect(summon.getSkillLevel());
        p.skip(4);
        List<SummonAttackEntry> allDamage = new();
        byte direction = p.readByte();
        int numAttacked = p.ReadSByte();
        p.skip(8); // I failed lol (mob x,y and summon x,y), Thanks Gerald
        for (int x = 0; x < numAttacked; x++)
        {
            int monsterOid = p.readInt(); // attacked oid
            p.skip(8);
            Point curPos = p.readPos();
            Point nextPos = p.readPos();
            short delay = p.readShort();
            int damage = p.readInt();
            allDamage.Add(new SummonAttackEntry(monsterOid, damage, delay));
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!summon.CheckInnerCooldown(now, SummonAttackEffect.Default))
        {
            await player.getAutobanManager().AddPoint(AutobanFactory.FAST_ATTACK, $"Summon 无视内置CD");
            return;
        }

        summon.CommitInnerCooldown(now, SummonAttackEffect.Default);

        await summon.BroadcastMap(SummonPackets.SummonAttack(player.getId(), summon.getObjectId(), direction, allDamage), player.Id);

        bool magic = summonEffect.getWatk() == 0;
        int maxDmg = calcMaxDamage(summonEffect, player, magic);    // thanks Darter (YungMoozi) for reporting unchecked max dmg
        foreach (SummonAttackEntry attackEntry in allDamage)
        {
            int damage = attackEntry.damage;
            var target = player.getMap().getMonsterByOid(attackEntry.monsterOid);
            if (target != null)
            {
                if (damage > maxDmg)
                {
                    c.OnlinedCharacter.getAutobanManager().Alert(AutobanFactory.DAMAGE_HACK, "Possible packet editing summon damage exploit.");
                    string mobName = c.CurrentCulture.GetMobName(target.getId());
                    _logger.LogInformation("Possible exploit - chr {CharacterName} used a summon of skillId {SkillId} to attack {MobName} with damage {Damage} (max: {MaxDamage})",
                            c.OnlinedCharacter.getName(), summon.getSkill(), mobName, damage, maxDmg);
                    damage = maxDmg;
                }

                if (damage > 0 && summonEffect.MonsterStatuses.Count > 0)
                {
                    if (summonEffect.makeChanceResult())
                    {
                        await target.RegisterDebuff(player, summonEffect, summonEffect.ToMonsterDebuff(target, player, c.CurrentServer.Node.getCurrentTime(), 4000));
                    }
                }
                await target.DamageBy(player, damage, attackEntry.delay);
            }
        }

        if (summon.getSkill() == Outlaw.GAVIOTA)
        { 
            // thanks Periwinks for noticing Gaviota not cancelling after grenade toss
            await player.CancelBuffFromSource(summonEffect);
        }
    }

    private static int calcMaxDamage(StatEffect summonEffect, Player player, bool magic)
    {
        double maxDamage;

        if (magic)
        {
            int matk = Math.Max(player.getTotalMagic(), 14);
            maxDamage = player.calculateMaxBaseMagicDamage(matk) * (0.05 * summonEffect.getMatk());
        }
        else
        {
            int watk = Math.Max(player.getTotalWatk(), 14);
            var weapon_item = player.getInventory(InventoryType.EQUIPPED).getItem(-11);

            int maxBaseDmg;  // thanks Conrad, Atoot for detecting some summons legitimately hitting over the calculated limit
            if (weapon_item != null)
            {
                maxBaseDmg = player.calculateMaxBaseDamage(watk, ItemInformationProvider.getInstance().getWeaponType(weapon_item.getItemId()));
            }
            else
            {
                maxBaseDmg = player.calculateMaxBaseDamage(watk, WeaponType.SWORD1H);
            }

            float summonDmgMod = (maxBaseDmg >= 438) ? 0.054f : 0.077f;
            maxDamage = maxBaseDmg * (summonDmgMod * summonEffect.getWatk());
        }

        return (int)maxDamage;
    }
}
