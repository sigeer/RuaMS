/*
    This file is part of the HeavenMS MapleStory Server
    Copyleft (L) 2016 - 2019 RonanLana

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
using Application.Core.server.maps;
using Application.Core.Server.maps;
using tools;

namespace Application.Core.Game.Maps;


/**
 * @author Ronan
 */
public class DoorObject : AbstractMapObject
{
    public Door Door { get; }
    public int OwnerId => Door.Owner.Id;
    public bool InTown => TownPortal != null;
    public MysticDoorPortal? TownPortal { get; private set; }
    /// <summary>
    /// 门的另一边
    /// </summary>
    public DoorObject LinkDoor => InTown ? Door.AreaDoor : Door.TownDoor;

    /// <summary>
    /// Town
    /// </summary>
    /// <param name="door"></param>
    /// <param name="townMap"></param>
    /// <param name="townPortal"></param>
    /// <param name="areaMap"></param>
    public DoorObject(Door door, IMap townMap, MysticDoorPortal townPortal) : base(townMap, townPortal.getPosition())
    {
        Door = door;

        TownPortal = townPortal;
    }

    /// <summary>
    /// Area
    /// </summary>
    /// <param name="door"></param>
    /// <param name="areaMap"></param>
    /// <param name="pos"></param>
    /// <param name="townMap"></param>
    public DoorObject(Door door, IMap areaMap, Point pos) : base(areaMap, pos)
    {
        Door = door;
    }

    /// <summary>
    /// 队伍槽位变化时把城镇侧门切到新槽位对应的落点
    /// </summary>
    public void Relocate(MysticDoorPortal townPortal)
    {
        TownPortal = townPortal;
        setPosition(townPortal.getPosition());
    }

    public async Task warp(Player chr)
    {
        var party = chr.getParty();
        if (chr.getId() == OwnerId || Door.Owner.IsSameParty(chr))
        {
            await chr.SendPacket(PacketCreator.playPortalSound());
            await chr.changeMap(LinkDoor.MapModel, LinkDoor.getPosition());
            //if (LinkDoor.TownPortal != null)
            //{
            //    await chr.changeMap(LinkDoor.MapModel, LinkDoor.TownPortal.getId());
            //}
            //else
            //{
            //    await chr.changeMap(LinkDoor.MapModel, LinkDoor.getPosition());
            //}
        }
        else
        {
            await chr.SendPacket(PacketCreator.BlockMapMessage(6));
            await chr.SendPacket(PacketCreator.enableActions());
        }
    }

    public override async Task sendSpawnData(IChannelClient client)
    {
        await sendSpawnData(client, true);
    }

    public async Task sendSpawnData(IChannelClient client, bool launched)
    {
        var chr = client.OnlinedCharacter;
        if (MapModel == chr.MapModel)
        {
            if (!InTown)
            {
                await chr.SendPacket(PacketCreator.spawnDoor(getObjectId(), getPosition(), launched));
            }
            else
            {
                if (Door.Owner.IsSameParty(chr))
                {
                    await chr.SendPacket(TeamPacketCreator.partyPortal(Door.Slot, MapModel.Id, LinkDoor.MapModel.Id, LinkDoor.getPosition()));
                }

                await chr.SendPacket(PacketCreator.spawnPortal(MapModel.Id, LinkDoor.MapModel.Id, LinkDoor.getPosition()));
            }
        }
    }

    public override async Task sendDestroyData(IChannelClient client)
    {
        var chr = client.OnlinedCharacter;
        if (MapModel == chr.MapModel)
        {
            if (InTown && Door.Owner.IsSameParty(chr))
            {
                await client.SendPacket(TeamPacketCreator.partyPortal(Door.Slot, MapId.NONE, MapId.NONE, Point.Empty));
            }
            await client.SendPacket(PacketCreator.removeDoor(getObjectId(), InTown));
        }
    }

    public IMap getTo()
    {
        return LinkDoor.MapModel;
    }

    public Point toPosition()
    {
        return LinkDoor.getPosition();
    }

    public override MapObjectType getType()
    {
        return MapObjectType.DOOR;
    }
}
