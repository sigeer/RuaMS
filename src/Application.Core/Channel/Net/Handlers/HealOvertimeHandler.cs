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


using client.autoban;
using tools;

namespace Application.Core.Channel.Net.Handlers;

public class HealOvertimeHandler : ChannelHandlerBase
{
    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        var chr = c.OnlinedCharacter;
        if (!chr.isLoggedinWorld())
        {
            return;
        }

        AutobanManager abm = chr.getAutobanManager();
        p.skip(8);

        short healHP = p.readShort();
        if (healHP != 0)
        {
            abm.CheckFlood(AutobanFloodType.HealOverTimeHP, 28);  // thanks Vcoc & Thora for pointing out d/c happening here
            if (chr.ActionCooldowns.IsCoolingDown(ActionCooldownType.HealOverTimeHP, 1500))
            {
                await abm.AddPoint(AutobanFactory.FAST_HP_HEALING, "Fast hp healing");
            }

            var map = chr.getMap();
            int abHeal = (int)(77 * map.getRecovery() * 1.5); // thanks Ari for noticing players not getting healed in sauna in certain cases
            if (healHP > abHeal)
            {
                await abm.Autoban(AutobanFactory.HIGH_HP_HEALING, "Healing: " + healHP + "; Max is " + abHeal + ".");
                return;
            }

            await chr.UpdateStatsChunk(async () =>
            {
                await chr.ChangeHP(healHP);
            });
            await chr.BroadcastMap(PacketCreator.showHpHealed(chr.getId(), healHP), chr.Id);
            chr.ActionCooldowns.Record(ActionCooldownType.HealOverTimeHP);
        }
        short healMP = p.readShort();
        if (healMP != 0 && healMP < 1000)
        {
            abm.CheckFlood(AutobanFloodType.HealOverTimeMP, 28);
            if (chr.ActionCooldowns.IsCoolingDown(ActionCooldownType.HealOverTimeMP, 1500))
            {
                await abm.AddPoint(AutobanFactory.FAST_MP_HEALING, "Fast mp healing");
                return;
            }
            await chr.UpdateStatsChunk(() =>
            {
                chr.ChangeMP(healMP);
            });
            chr.ActionCooldowns.Record(ActionCooldownType.HealOverTimeMP);
        }
    }
}
