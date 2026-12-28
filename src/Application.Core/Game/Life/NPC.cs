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
using Application.Core.Game.Maps;
using Application.Templates.Npc;
using tools;

namespace Application.Core.Game.Life;

public class NPC : AbstractLifeObject
{
    private WeakReference<Player>? controller;

    public NpcTemplate SourceTemplate { get; }

    public override Player? Controller => getActiveController();

    public NPC(NpcTemplate npcTempate, IMap map, Point pos) : base(npcTempate.TemplateId, map, pos, 0)
    {
        SourceTemplate = npcTempate;
    }

    private bool IsActiveController(Player chr)
    {
        return chr.isLoggedinWorld() && chr.getMap() == getMap();
    }

    private Player? getStoredController()
    {
        return controller != null && controller.TryGetTarget(out var chr) ? chr : null;
    }

    private Player? getActiveController()
    {
        var chr = getStoredController();
        return chr != null && IsActiveController(chr) ? chr : null;
    }

    private void setController(Player? controller)
    {
        this.controller = controller == null ? null : new(controller);
    }

    public bool IsController(Player chr)
    {
        return getStoredController() == chr;
    }

    private bool IsEligibleController(Player chr)
    {
        return !chr.isHidden() && IsActiveController(chr) && IsVisibleForPlayer(chr);
    }

    private Player? getNextControllerCandidate(Player? exclude)
    {
        foreach (Player chr in getMap().getAllPlayers())
        {
            if (chr == exclude)
            {
                continue;
            }

            if (IsEligibleController(chr))
            {
                return chr;
            }
        }

        return null;
    }

    private bool IsOnMap()
    {
        return getMap().getMapObject(getObjectId()) == this;
    }

    /// <summary>
    /// 将 NPC 交给指定玩家控制；<paramref name="newController"/> 为 null 时在地图内挑选一个可见玩家接管。
    /// 原 controller 会收到 SPAWN_NPC_REQUEST_CONTROLLER(flag=0) 以停止本地模拟。
    /// </summary>
    public async Task SwitchController(Player? newController)
    {
        var storedController = getStoredController();
        if (newController == null)
        {
            newController = getNextControllerCandidate(storedController);
        }

        if (storedController == newController && (newController == null || IsActiveController(newController)))
        {
            return;
        }

        setController(null);
        if (storedController != null && IsActiveController(storedController))
        {
            await storedController.SendPacket(PacketCreator.removeNPCController(getObjectId()));
        }

        if (newController == null || !IsEligibleController(newController))
        {
            return;
        }

        setController(newController);
        await newController.SendPacket(PacketCreator.spawnNPCRequestController(this, true));
    }

    /// <summary>
    /// 当前没有 controller 时，为该 NPC 分配一个可见玩家。
    /// </summary>
    public async Task TryAssignController()
    {
        if (getActiveController() != null || !IsOnMap())
        {
            return;
        }

        var storedController = getStoredController();
        if (storedController != null)
        {
            setController(null);
        }

        var candidate = getNextControllerCandidate(storedController);
        if (candidate != null)
        {
            setController(candidate);
            await candidate.SendPacket(PacketCreator.spawnNPCRequestController(this, true));
        }
    }

    public bool hasShop(IChannelClient c)
    {
        return c.CurrentServer.NodeService.ShopManager.getShopForNPC(getId()) != null;
    }

    public async Task sendShop(IChannelClient c)
    {
        var shop = c.CurrentServer.NodeService.ShopManager.getShopForNPC(getId());
        if (shop != null)
            await shop.sendShop(c);
    }

    public override async Task sendSpawnData(IChannelClient client)
    {
        var chr = client.OnlinedCharacter;
        if (getActiveController() == null && IsEligibleController(chr))
        {
            setController(chr);
        }

        await client.SendPacket(PacketCreator.spawnNPC(this));
        if (IsController(chr))
        {
            await client.SendPacket(PacketCreator.spawnNPCRequestController(this, true));
        }
    }

    public override async Task sendDestroyData(IChannelClient client)
    {
        var chr = client.OnlinedCharacter;
        var wasController = IsController(chr);
        if (wasController)
        {
            setController(null);
        }

        await client.SendPacket(PacketCreator.removeNPCController(getObjectId()));
        await client.SendPacket(PacketCreator.removeNPC(getObjectId()));

        if (wasController && IsOnMap())
        {
            var candidate = getNextControllerCandidate(chr);
            if (candidate != null)
            {
                setController(candidate);
                await candidate.SendPacket(PacketCreator.spawnNPCRequestController(this, true));
            }
        }
    }

    public override MapObjectType getType()
    {
        return MapObjectType.NPC;
    }

    public string getName()
    {
        return ClientCulture.SystemCulture.GetNpcName(getId());
    }

    public override string GetName()
    {
        return getName();
    }

    public override string GetReadableName(IChannelClient c)
    {
        return c.CurrentCulture.GetNpcName(getId());
    }

    public override int GetSourceId()
    {
        return getId();
    }
}
