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
namespace Application.Core.Game.Maps;

public abstract class AbstractMapObject : IMapObject
{
    /// <summary>
    /// 相同MapId，不同频道的Map也不一样
    /// </summary>
    public IMap MapModel { get; private set; }
    private Point position;
    private int objectId;

    protected AbstractMapObject(IMap mapModel, Point position)
    {
        MapModel = mapModel;
        this.position = position;
    }

    public abstract MapObjectType getType();

    public virtual Point getPosition()
    {
        return position;
    }

    public void setPosition(Point position)
    {
        this.position = position;
    }

    public virtual int getObjectId()
    {
        return objectId;
    }

    public virtual void setObjectId(int id)
    {
        this.objectId = id;
    }

    public virtual Task sendSpawnData(IChannelClient client) { return Task.CompletedTask; }
    public virtual Task sendDestroyData(IChannelClient client) { return Task.CompletedTask; }


    public virtual IMap getMap()
    {
        return MapModel;
    }

    public virtual string GetName()
    {
        return getType().ToString();
    }

    public virtual string GetReadableName(IChannelClient c)
    {
        return GetName();
    }
    public virtual int GetSourceId()
    {
        return getObjectId();
    }


    /// <summary>
    /// 进入地图时触发
    /// </summary>
    public virtual void Mount(IMap map)
    {
        MapModel = map;
    }

    public virtual async Task OnMapObjectEnterFieldBroadcast(Func<IChannelClient, Task>? packetbakery)
    {
        foreach (Player chr in MapModel.getAllPlayers())
        {
            if (chr == this)
            {
                continue;
            }

            var (_, newVision) = MapModel.SetPlayerVisibleObject(chr, this);
            if (newVision >= LifeScopeLevel)
            {
                if (packetbakery != null)
                {
                    await packetbakery.Invoke(chr.Client);
                }
            }
        }
    }

    public virtual async Task OnUnmounted()
    {
        await MapModel.ChannelServer.NodeService.PluginManager.OnMapObjectLeaveField(MapModel, this);
    }

    public virtual VisionType LifeScopeLevel => VisionType.InVision;
    public virtual VisionType MessageScopeLevel => VisionType.InVision;

    public bool IsVisibleForPlayer(Player chr)
    {
        return MapModel.GetVisionTypeForPlayerCached(chr, this) >= LifeScopeLevel;
    }

    public bool IsMessageVisibleForPlayer(Player chr)
    {
        return MapModel.GetVisionTypeForPlayerCached(chr, this) >= MessageScopeLevel;
    }

    public virtual VisionType GetVisionTypeForPlayer(Player chr)
    {
        if (MapModel == chr.MapModel)
        {
            if (!MapModel.UseRangedView || MapGlobalData.IsObjectInRange(this, chr.getPosition(), MapModel.ChannelServer.NodeService.NodeConfig.SystemConfig.GetRangedDistance()))
            {
                return VisionType.InVision;
            }

            return VisionType.OutofVision;
        }

        return VisionType.Invisible;
    }

    public async Task BroadcastMap(Packet packet, int exceptCId = -1, VisionType? visionTypeLevel = null)
    {
        var level = visionTypeLevel ?? MessageScopeLevel;

        // 收件人必须在同步循环里算完：可见性缓存在普通 Dictionary 上，不能放进并发任务里读
        List<Task> sends = new();
        foreach (var mapChr in MapModel.getAllPlayers())
        {
            if (mapChr.Id == exceptCId)
            {
                continue;
            }

            if (MapModel.GetVisionTypeForPlayerCached(mapChr, this) >= level)
            {
                sends.Add(mapChr.SendPacket(packet));
            }
        }

        await Task.WhenAll(sends);
    }
}
