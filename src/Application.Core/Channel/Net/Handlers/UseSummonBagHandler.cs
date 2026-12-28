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


using Application.Core.Server.life;
using Application.Templates.Item.Consume;
using client.inventory;

namespace Application.Core.Channel.Net.Handlers;

/**
 * @author AngelSL
 */
public class UseSummonBagHandler : UseItemHandlerBase
{

    protected override async Task<bool> ApplyItemEffect(Player chr, Item invItem, InPacket p)
    {
        if (invItem.SourceTemplate is not SummonMobItemTemplate itemTemplate)
            return false;

        foreach (var item in itemTemplate.SummonData)
        {
            if (Randomizer.nextInt(100) < item.Prob)
            {
                await chr.getMap().spawnMonsterOnGroundBelow(LifeFactory.Instance.GetMonsterTrust(item.Mob), chr.getPosition());
            }
        }

        return true;
    }
}
