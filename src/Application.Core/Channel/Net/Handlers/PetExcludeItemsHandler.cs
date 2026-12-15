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

namespace Application.Core.Channel.Net.Handlers;

/**
 * @author BubblesDev
 * @author Ronan
 */
public class PetExcludeItemsHandler : ChannelHandlerBase
{
    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        var petId = p.readLong();

        var chr = c.OnlinedCharacter;
        var (petSlot, pet) = chr.GetPetById(petId);
        if (pet == null)
        {
            return;
        }

        pet.ExcludeItems.Clear();
        byte amount = p.readByte();
        for (int i = 0; i < amount; i++)
        {
            int itemId = p.readInt();
            if (itemId >= 0)
            {
                pet.ExcludeItems.Add(itemId);
            }
            else
            {
                chr.getAutobanManager().Alert(AutobanFactory.PACKET_EDIT, "negative item id value in PetExcludeItemsHandler (" + itemId + ")");
                return;
            }
        }
        await chr.CommitExcludedItems(petSlot);
    }
}
