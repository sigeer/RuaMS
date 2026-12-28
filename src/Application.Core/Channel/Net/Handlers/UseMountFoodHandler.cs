/*
	This file is part of the OdinMS Maple Story NewServer
    Copyright (C) 2008 Patrick Huy <patrick.huy@frz.cc>
		       Matthias Butz <matze@odinms.de>
		       Jan Christian Meyer <vimes@odinms.de>

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU Affero General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU Affero General Public License for more details.

    You should have received a copy of the GNU Affero General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/


using Application.Templates.Item.Consume;
using client.inventory;

namespace Application.Core.Channel.Net.Handlers;

/**
 * @author PurpleMadness
 * @author Ronan
 */
public class UseMountFoodHandler : UseItemHandlerBase
{
    protected override bool UpdateTickOnUse => true;

    protected override async Task<bool> ApplyItemEffect(Player chr, Item invItem, InPacket p)
    {
        var mount = chr.getMount();
        if (mount == null || invItem.SourceTemplate is not OtherConsumeItemTemplate template || template.IncFatigue >= 0)
        {
            return false;
        }

        int recover = -template.IncFatigue;
        int curTiredness = mount.getTiredness();
        int healedTiredness = Math.Min(curTiredness, recover);

        float healedFactor = (float)healedTiredness / recover;
        mount.setTiredness(curTiredness - healedTiredness);

        await mount.AddExp(healedFactor);
        return true;
    }
}
