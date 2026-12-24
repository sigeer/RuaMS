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


using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Skills;
using Application.Core.Server;
using client.autoban;
using tools;

namespace Application.Core.Channel.Net.Handlers;

public class SpecialMoveHandler : ChannelHandlerBase
{

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        var chr = c.OnlinedCharacter;
        p.readInt();
        chr.getAutobanManager().setTimestamp(4, c.CurrentServer.Node.getCurrentTimestamp(), 28);
        int skillid = p.readInt();
        int clientSkillLevel = p.ReadSByte();

        var effect = chr.GetPlayerSkillEffect(skillid, clientSkillLevel, !chr.isGM());
        if (effect == null)
        {
            await chr.getAutobanManager().AddPoint(AutobanFactory.PACKET_EDIT, $"技能不可用 SkillId={skillid}, SkillLevel={clientSkillLevel}");
            return;
        }

        if (!chr.CanUseSkill())
        {
            return;
        }


        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!chr.CheckInnerCooldown(now, effect))
        {
            await chr.getAutobanManager().AddPoint(AutobanFactory.FAST_ATTACK, $"无视了内置CD");
            return;
        }

        // 先完整解析包体，再执行技能效果，避免效果失败时已发包/已修改状态
        List<(int mobOid, byte success)>? magnetTargets = null;
        byte magnetDirection = 0;
        if (skillid == Hero.MONSTER_MAGNET || skillid == Paladin.MONSTER_MAGNET || skillid == DarkKnight.MONSTER_MAGNET)
        {
            // Monster Magnet
            int num = p.readInt();
            // 每个目标占 5 字节（mobOid + success），末尾还有 1 字节方向；同时不能超过技能目标数上限
            if (num < 0 || num > effect.getMobCount() || (long)num * 5 + 1 > p.available())
            {
                await chr.getAutobanManager().AddPoint(AutobanFactory.PACKET_EDIT, $"Monster Magnet 目标数量异常 SkillId={skillid}, Count={num}");
                return;
            }
            magnetTargets = new(num);
            for (int i = 0; i < num; i++)
            {
                int mobOid = p.readInt();
                byte success = p.readByte();
                magnetTargets.Add((mobOid, success));
            }
            magnetDirection = p.readByte();   // thanks MedicOP for pointing some 3rd-party related issues with Magnet
        }
        else if (skillid == SuperGM.HEAL_PLUS_DISPEL)
        {
            p.skip(11);
        }
        else if (skillid % 10000000 == 1004)
        {
            p.readShort();
        }

        Point? pos = null;
        if (p.available() == 5)
        {
            pos = new Point(p.readShort(), p.readShort());
        }

        if (!await effect.applyTo(chr, pos))
        {
            await c.SendPacket(PacketCreator.enableActions());
            return;
        }

        if (skillid == Cleric.HEAL)
        {
            // 2301002 会在本包之后紧跟一个 MAGIC_ATTACK(0x2E)，由该攻击包负责不死系伤害/广播；
            // 这里发放一次性的跟随攻击令牌，避免被本包刚提交的内置 CD 误拦，也防止无 0x5B 的伪造伤害包
            chr.MarkHealFollowUpAttack(now);
        }
        chr.CommitInnerCooldown(now, effect);

        if (magnetTargets != null)
        {
            // Monster Magnet
            foreach (var (mobOid, success) in magnetTargets)
            {
                await chr.BroadcastMap(PacketCreator.catchMonster(mobOid, success), chr.Id);
                var monster = chr.getMap().getMonsterByOid(mobOid);
                if (monster != null)
                {
                    if (!monster.isBoss())
                    {
                        monster.aggroClearDamages();
                        await monster.aggroMonsterDamage(chr, 1);

                        // thanks onechord for pointing out Magnet crashing the caster (issue would actually happen upon failing to catch mob)
                        // thanks Conrad for noticing Magnet crashing when trying to pull bosses and fixed mobs
                        await monster.aggroSwitchController(chr, true);
                    }
                }
            }
            await chr.BroadcastMap(EffectPacket.ForeignSkillEffect(chr.Id, skillid, clientSkillLevel, chr.Level, magnetDirection), chr.Id);
            await c.SendPacket(PacketCreator.enableActions());
        }
        else if (skillid == Brawler.MP_RECOVERY)
        {
            // MP Recovery
            int lose = await chr.safeAddHP(-1 * (chr.ActualMaxHP / effect.getX()));
            int gain = (int)(-lose * (effect.getY() / 100.0));
            await chr.UpdateStatsChunk(() =>
            {
                chr.ChangeMP(gain);
            });
        }
        else if (skillid == SuperGM.HEAL_PLUS_DISPEL)
        {
            await chr.BroadcastMap(EffectPacket.ForeignSkillEffect(chr.getId(), skillid, clientSkillLevel, chr.Level), chr.Id);
        }
        else if (skillid == Priest.MYSTIC_DOOR)
        {
            await c.SendPacket(PacketCreator.enableActions());
        }
    }
}
