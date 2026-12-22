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


using Application.Core.Game.Maps;
using tools;

namespace Application.Core.Channel.Net.Handlers;

/**
 * @author Matze
 */
public class DoorHandler : ChannelHandlerBase
{
    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        int doorId = p.readInt();
        byte backwarp = p.readByte(); // 1: 城镇侧门（城镇→区域地图），0: 区域地图侧门（区域地图→城镇）

        var chr = c.OnlinedCharacter;
        if (chr.isChangingMaps() || chr.isBanned())
        {
            await c.SendPacket(PacketCreator.enableActions());
            return;
        }

        // 客户端 USE_DOOR (0x85) 的 int 字段在两种门上的含义不同：
        // - 区域地图侧（backwarp=0）：回传 SPAWN_DOOR 下发的 id，即服务端 DoorObject.getObjectId()；
        // - 城镇侧（backwarp=1）：城镇门没有 SPAWN_DOOR，客户端发送 PARTYDATA.memberId[slot]（门主人角色 id）。
        DoorObject? door = backwarp == 1
            ? chr.getMap().GetMapObjects(x => x is DoorObject d && d.OwnerId == doorId).OfType<DoorObject>().FirstOrDefault()
            : chr.getMap().getMapObject(doorId) as DoorObject;

        if (door != null)
        {
            await door.warp(chr);
            return;
        }

        await c.SendPacket(PacketCreator.BlockMapMessage(6));
        await c.SendPacket(PacketCreator.enableActions());
    }
}
