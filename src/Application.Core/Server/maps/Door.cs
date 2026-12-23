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

    private long deployTime;
    private bool active;

    public DoorObject TownDoor { get; set; }= null!;
    public DoorObject AreaDoor { get; set; } = null!;
    /// <summary>
    /// 城镇侧门当前使用的队伍槽位（与客户端 PARTYDATA / pt=6 落点下标一致）
    /// </summary>
    public int Slot { get; private set; }
    Door(Player owner)
    {
        _channelServer = owner.Client.CurrentServer;
        Owner = owner;

        this.deployTime = _channelServer.Node.getCurrentTime();
        this.active = true;
    }

    public static Door? TryCreateDoor(Player chr, Point areaPos)
    {
        var townMap = chr.MapModel.getReturnMap();
        // 城镇侧落点必须与客户端绘制位置一致：客户端按队伍槽位取 pt=6[slot]（无队伍取 0），
        // 不能用“第一个空闲 portal”，否则重放时槽位与落点会错位。
        var slot = chr.getDoorSlot();
        var townPortal = townMap.GetDoorPortalBySlot(slot);
        if (townPortal == null)
        {
            return null;
        }

        var door = new Door(chr);
        door.Slot = slot;
        door.CreateDoorObject(chr.MapModel, areaPos, townMap, townPortal);
        return door;
    }

    /// <summary>
    /// 队伍槽位变化时迁移城镇侧门：客户端按槽位绘制，服务端记录的落点（AddPartyStatus 与传送坐标）必须跟随新槽位。
    /// 区域地图侧的门位置与 OID 保持不变。
    /// </summary>
    /// <returns>迁移成功时返回旧槽位，未变化或目标槽位无落点时返回 -1</returns>
    public int Migrate(int slot)
    {
        if (slot == Slot)
        {
            return -1;
        }

        var townPortal = TownDoor.MapModel.GetDoorPortalBySlot(slot);
        if (townPortal == null)
        {
            return -1;
        }

        var oldSlot = Slot;
        Slot = slot;
        TownDoor.Relocate(townPortal);
        return oldSlot;
    }

    public void CreateDoorObject(IMap areaMap, Point areaPos, IMap townMap, MysticDoorPortal townDoorPortal)
    {
        this.AreaDoor = new DoorObject(this, areaMap, areaPos);
        this.TownDoor = new DoorObject(this, townMap, townDoorPortal);
    }

    /// <summary>
    /// 销毁地图上的门实体
    /// </summary>
    public async Task Destroy()
    {
        dispose();

        var owner = Owner;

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
        await RemoveDoorObject(AreaDoor);
        await RemoveDoorObject(TownDoor);
    }

    public async Task Spawn()
    {
        await RunOnMap(TownDoor.MapModel, async () =>
        {
            await TownDoor.MapModel.AddMapObject(TownDoor, c => TownDoor.sendSpawnData(c, false));
        });

        await RunOnMap(AreaDoor.MapModel, async () =>
        {
            await AreaDoor.MapModel.AddMapObject(AreaDoor, c => AreaDoor.sendSpawnData(c, false));
        });
    }

    private static Task RemoveDoorObject(DoorObject door)
    {
        var map = door.MapModel;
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

    public DoorObject getTownDoor()
    {
        return TownDoor;
    }


    public IMap getTarget()
    {
        return AreaDoor.MapModel;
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
