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
using client.inventory;

namespace Application.Core.Channel.Net.Handlers;

/**
 * @author Matze
 */
public class UseItemHandler : UseItemHandlerBase
{
    protected override async Task<bool> ApplyItemEffect(Player chr, Item toUse, InPacket p)
    {
        var itemEffect = ItemInformationProvider.getInstance().getItemEffect(toUse.getItemId());
        if (itemEffect == null)
        {
            return false;
        }

        if (toUse.getItemId() != ItemId.HAPPY_BIRTHDAY)
        {
            if (!await itemEffect.applyTo(chr))
            {
                return false;
            }
        }
        else
        {
            foreach (var player in chr.getMap().getAllPlayers())
            {
                await itemEffect.applyTo(player);
            }
        }
        return true;
    }
}
