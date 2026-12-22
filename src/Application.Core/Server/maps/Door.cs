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
    public async Task Destroy()
    {
        dispose();

        var owner = Owner;
        var areaDoor = getAreaDoor();
        var townDoor = getTownDoor();

        // 玩家状态（Door 引用、MysticDoor buff、队伍 PARTYDATA）在玩家当前所在地图的 loop 上处理；
        // 若调用方已在该地图 loop 内则直接执行，避免多余的队列跳转
        await RunOnMap(owner.MapModel, async () =>
        {
            var isCurrentDoor = ReferenceEquals(owner.Door, this);
            if (isCurrentDoor)
            {
                owner.Door = null;
                await owner.CancelBuff(BuffStat.MysticDoor);
            }

            // 客户端 PARTYDATA 按队伍槽位缓存了成员的门坐标（AddPartyStatus 下发），
            // 关闭门后必须刷新队伍数据，否则不在当前地图/城镇的队友客户端会残留旧门信息。
            // 玩家离开频道时已从 PlayerStorage 摘除，按 id 回查会落空，所以通过 Door 持有的 Owner 直接通知队伍
            owner.silentPartyUpdate();
        });

        // 两个门对象分别属于区域地图和城镇地图，各自在所在地图的 loop 上移除；
        // 同地图直接执行，不同地图才投递（不同地图的客户端门池彼此独立）
        await RemoveDoorObject(areaDoor);
        await RemoveDoorObject(townDoor);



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

    private static Task RemoveDoorObject(DoorObject door)
    {
        var map = door.getFrom();
        return RunOnMap(map, async () =>
        {
            await map.RemoveMapObject(door, chr => door.sendDestroyData(chr.Client));
        });
    }

    private static Task RunOnMap(IMap map, Func<Task> action)
    {
        if (map.IsOnCommandLoop)
        {
            return action();
        }

        map.Post(async _ => await action());
        return Task.CompletedTask;
    }

    public static async Task attemptRemoveDoor(Player owner)
    {
        var destroyDoor = owner.Door;
        if (destroyDoor == null || !destroyDoor.dispose())
        {
            return;
        }

        long effectTimeLeft = 3000 - destroyDoor.getElapsedDeployTime();   // portal deployment effect duration
        if (effectTimeLeft > 0)
        {
            OverallService service = owner.Client.getChannelServer().OverallService;
            service.registerOverallAction(destroyDoor.getTarget().getId(), new InvokeRemoveDoorCommand(destroyDoor), effectTimeLeft);
        }
        else
        {
            // 调用方通常已在玩家所在地图的 loop 内：直接按目标地图分发，同地图内联执行
            await destroyDoor.Destroy();
        }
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
