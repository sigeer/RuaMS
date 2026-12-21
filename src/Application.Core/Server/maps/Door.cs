/*
	This file is part of the OdinMS Maple Story Server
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


using Application.Core.Channel;
using Application.Core.Channel.Commands;
using Application.Core.Game.Maps;
using Application.Core.server.maps;
using net.server.services.task.channel;

namespace Application.Core.Server.maps;


/**
 * @author Matze
 * @author Ronan
 */
public class Door
{
    WorldChannel _channelServer;
    public Player Owner { get; }
    public int ownerId => Owner.Id;

    private long deployTime;
    private bool active;

    private DoorObject townDoor = null!;
    private DoorObject areaDoor = null!;

    Door(Player owner)
    {
        _channelServer = owner.Client.CurrentServer;
        Owner = owner;

        this.deployTime = _channelServer.Node.getCurrentTime();
        this.active = true;
    }

    public static (int State, Door? Door) TryCreateDoor(Player chr, Point areaPos)
    {
        var townMap = chr.MapModel.getReturnMap();
        if (!CanDeployDoor(chr.MapModel, areaPos))
        {
            return (-2, null);
        }

        if (!townMap.TryGetEffectiveDoorPortal(out var townPortal))
        {
            return (-1, null);
        }

        var door = new Door(chr);
        door.CreateDoorObject(chr.MapModel, areaPos, townMap, townPortal);
        return (0, door);
    }

    static bool CanDeployDoor(IMap map, Point pos)
    {
        Point? toStep = map.getPointBelow(pos);
        return toStep != null && toStep.Value.distance(pos) <= 42;
    }

    public void CreateDoorObject(IMap areaMap, Point areaPos, IMap townMap, MysticDoorPortal townDoorPortal)
    {
        this.areaDoor = new DoorObject(this, areaMap, areaPos, townMap);
        this.townDoor = new DoorObject(this, townMap, townDoorPortal, areaMap);
    }

    /// <summary>
    /// 销毁地图上的门实体
    /// </summary>
    /// <param name="cancelBuff">门仍是该玩家的当前门时，是否同步取消施法者的时空门buff</param>
    public async Task Destroy(bool cancelBuff = false)
    {
        dispose();

        if (cancelBuff)
        {
            await Owner.CancelBuff(BuffStat.MysticDoor);
        }

        DoorObject areaDoor = this.getAreaDoor();
        DoorObject townDoor = this.getTownDoor();

        IMap target = this.getTarget();
        IMap town = this.getTown();

        await target.RemoveMapObject(areaDoor, chr => areaDoor.sendDestroyData(chr.Client));
        await town.RemoveMapObject(townDoor, chr => townDoor.sendDestroyData(chr.Client));

        // 客户端 PARTYDATA 按队伍槽位缓存了成员的门坐标（AddPartyStatus 下发），
        // 关闭门后必须刷新队伍数据，否则不在当前地图/城镇的队友客户端会残留旧门信息。
        // 玩家离开频道时已从 PlayerStorage 摘除，按 id 回查会落空，所以通过 Door 持有的 Owner 直接通知队伍
        Owner.silentPartyUpdate();



        //// 坐标传送都是0x80，时空门的第1个portal也是0x80，前面移除了这个portal，这里重新生成？--portalFactory让时空门的portalid从0x80+1开始
        //if (this.getTownPortal().getId() == 0x80)
        //{
        //    foreach (Player chr in townChars)
        //    {
        //        var door = chr.getMainTownDoor();
        //        if (door != null)
        //        {
        //            townDoor.sendSpawnData(chr.getClient());
        //            chr.addVisibleMapObject(townDoor);
        //        }
        //    }
        //}
    }

    public static void attemptRemoveDoor(Player owner)
    {
        var destroyDoor = owner.Door;
        if (destroyDoor == null || !destroyDoor.dispose())
        {
            return;
        }

        var currentServer = owner.Client.CurrentServer;
        long effectTimeLeft = 3000 - destroyDoor.getElapsedDeployTime();   // portal deployment effect duration
        if (effectTimeLeft > 0)
        {
            OverallService service = owner.Client.getChannelServer().OverallService;
            service.registerOverallAction(destroyDoor.getTarget().getId(), new InvokeRemoveDoorCommand(destroyDoor), effectTimeLeft);
        }
        else
        {
            // 地图 → 频道是向上调用：只投递，不能等待
            currentServer.Post(new InvokeRemoveDoorCommand(destroyDoor));
        }

        return;
    }

    private IPortal? getTownDoorPortal(int doorid)
    {
        return townDoor.getTown().getDoorPortal(doorid);
    }

    public int getOwnerId()
    {
        return Owner.Id;
    }

    public DoorObject getTownDoor()
    {
        return townDoor;
    }

    public DoorObject getAreaDoor()
    {
        return areaDoor;
    }

    public IMap getTown()
    {
        return townDoor.getTown();
    }

    public IMap getTarget()
    {
        return townDoor.getTo();
    }


    public long getElapsedDeployTime()
    {
        return _channelServer.Node.getCurrentTime() - deployTime;
    }

    private bool dispose()
    {
        if (active)
        {
            active = false;
            return true;
        }
        else
        {
            return false;
        }
    }

    public bool isActive()
    {
        return active;
    }
}
