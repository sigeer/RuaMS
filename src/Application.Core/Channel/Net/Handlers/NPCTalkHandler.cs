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


using Application.Core.Game.Life;
using Application.Utility.Pipeline;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.Net.Handlers;

/// <summary>
/// CNpc::ShowQuestList
/// CUserLocal::TalkToNpc
/// 
/// </summary>
public class NPCTalkHandler : ChannelHandlerBase
{
    readonly ILogger<NPCTalkHandler> _logger;

    public NPCTalkHandler(ILogger<NPCTalkHandler> logger)
    {
        _logger = logger;
    }

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        if (!c.OnlinedCharacter.isAlive())
        {
            await c.SendPacket(PacketCreator.enableActions());
            return;
        }

        if (!c.OnlinedCharacter.canClickNPC())
        {
            await c.SendPacket(PacketCreator.enableActions());
            return;
        }

        int oid = p.readInt();
        var obj = c.OnlinedCharacter.getMap().getMapObject(oid);
        if (obj == null)
        {
            await c.SendPacket(PacketCreator.enableActions());
            return;
        }

        if (obj is NPC npc)
        {
            if (npc.SourceTemplate.Parcel)
            {
                await c.CurrentServer.NodeService.DueyManager.SendTalk(c);
                return;
            }

            if (npc.SourceTemplate.TrunkGet != null || npc.SourceTemplate.TrunkPut != null)
            {
                await c.OnlinedCharacter.Storage.OpenStorage(npc.getId());
                return;
            }

            if (npc.SourceTemplate.StoreBank)
            {
                await c.CurrentServer.NodeService.PlayerShopService.SendFriankPacket(c.OnlinedCharacter);
                return;
            }

            if (npc.hasShop(c))
            {
                if (c.OnlinedCharacter.getShop() != null)
                {
                    await c.SendPacket(PacketCreator.enableActions());
                    return;
                }

                await npc.sendShop(c);
                return;
            }

            var npcScript = c.CurrentServer.GetNpcScript(npc.getId());
            if (YamlConfig.config.server.USE_DEBUG)
            {
                await c.OnlinedCharacter.Pink($"Talking to NPC {npc.getId()}, 可触发脚本: {npcScript}");
            }

            // 对话脚本会 await 玩家回包（NPC_TALK_MORE 同样经由本地图命令循环），
            // 必须脱离循环执行，否则循环被占住、回包永远轮不到。
            ActorDetach.Forget(
                () => c.CurrentServer.NodeService.PluginManager.StartNpcConversation(c, npc.getId(), npc, npcScript),
                "StartNpcConversation");
        }
        else if (obj is PlayerNpc playerNpc)
        {
            ActorDetach.Forget(
                () => c.CurrentServer.NodeService.PluginManager.StartNpcConversation(c, playerNpc.GetSourceId(), null, "rank_user"),
                "StartNpcConversation");
        }
    }
}
