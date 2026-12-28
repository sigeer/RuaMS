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


using Application.Templates.Item.Consume;
using client.autoban;
using client.inventory;
using tools;

namespace Application.Core.Channel.Net.Handlers;
/**
 * @author kevintjuh93
 */
public class UseCatchItemHandler : UseItemHandlerBase
{
    protected override bool UpdateTickOnUse => true;

    protected override async Task<bool> ApplyItemEffect(Player chr, Item invItem, InPacket p)
    {
        AutobanManager abm = chr.getAutobanManager();
        abm.setTimestamp(5, chr.Client.CurrentServer.Node.getCurrentTimestamp(), 4);

        int objectId = p.readInt();

        var mob = chr.getMap().getMonsterByOid(objectId);
        if (mob == null)
        {
            return false;
        }

        if (invItem.SourceTemplate is not CatchMobItemTemplate itemTemplate)
        {
            return false;
        }

        if (itemTemplate.UseDelay > 0 && abm.getLastSpam(10) > 0
            && abm.getLastSpam(10) + itemTemplate.UseDelay >= chr.Client.CurrentServer.Node.getCurrentTime())
        {
            if (!string.IsNullOrEmpty(itemTemplate.DelayMsg))
            {
                await chr.Pink(itemTemplate.DelayMsg);
            }
            if (invItem.getItemId() == ItemId.ARPQ_ELEMENT_ROCK)
            {
                await chr.SendPacket(PacketCreator.CatchFailMessage(invItem.getItemId(), 1));
            }
            return false;
        }

        abm.spam(10);

        if (itemTemplate.MobHP > 0 && mob.getHp() < ((mob.getMaxHp() / 100.0) * itemTemplate.MobHP))
        {
            await chr.SendPacket(PacketCreator.CatchFailMessage(invItem.getItemId(), 0));
            return false;
        }

        if (itemTemplate.Create > 0 && !chr.canHold(itemTemplate.Create, 1))
        {
            await chr.Pink("Make a ETC slot available before using this item.");
            return false;
        }

        if (itemTemplate.BridleProp == 0 || Random.Shared.Next(100) < itemTemplate.BridleProp)
        {
            await mob.BroadcastMap(PacketCreator.catchMonster(objectId, invItem.getItemId(), true));
            await mob.getMap().RemoveMob(mob, null, false);

            if (itemTemplate.Create > 0)
            {
                await chr.GainItem(itemTemplate.Create, 1);

                if (itemTemplate.Create == ItemId.ARPQ_SPIRIT_JEWEL)
                {
                    chr.updateAriantScore();
                }
            }

            return true;
        }

        await mob.BroadcastMap(PacketCreator.catchMonster(objectId, invItem.getItemId(), false));
        return false;
    }
}
