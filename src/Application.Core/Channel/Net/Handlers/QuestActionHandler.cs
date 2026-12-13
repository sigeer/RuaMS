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


using Application.Core.Server.quest;
using Application.Utility.Pipeline;
using tools;

namespace Application.Core.Channel.Net.Handlers;

/**
 * @author Matze
 */
public class QuestActionHandler : ChannelHandlerBase
{
    // isNpcNearby thanks to GabrielSin
    private static async Task<bool> isNpcNearby(InPacket p, Player player, Quest quest, int npcId)
    {
        Point playerP;
        Point pos = player.getPosition();

        if (p.available() >= 4)
        {
            playerP = new Point(p.readShort(), p.readShort());
            if (playerP.distance(pos) > 1000)
            {     // thanks Darter (YungMoozi) for reporting unchecked player position
                playerP = pos;
            }
        }
        else
        {
            playerP = pos;
        }

        if (!quest.isAutoStart() && !quest.isAutoComplete())
        {
            var npc = player.getMap().getNPCById(npcId);
            if (npc == null)
            {
                return false;
            }

            Point npcP = npc.getPosition();
            if (Math.Abs(npcP.X - playerP.X) > 1200 || Math.Abs(npcP.Y - playerP.Y) > 800)
            {
                await player.dropMessage(5, "Approach the NPC to fulfill this quest operation.");
                return false;
            }
        }

        return true;
    }

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        byte action = p.readByte();
        short questid = p.readShort();
        var player = c.OnlinedCharacter;
        Quest quest = Quest.getInstance(questid);

        switch (action)
        {
            case 0: // Restore lost item, Credits Darter ( Rajan )
                p.readInt();
                int itemid = p.readInt();
                await quest.restoreLostItem(player, itemid);
                break;
            case 1:
                { // Start Quest
                    int npc = p.readInt();
                    if (!await isNpcNearby(p, player, quest, npc))
                    {
                        return;
                    }
                    if (await quest.canStart(player, npc))
                    {
                        await quest.start(player, npc);
                    }
                    break;
                }
            case 2:
                { // Complete Quest
                    int npc = p.readInt();
                    if (!await isNpcNearby(p, player, quest, npc))
                    {
                        return;
                    }
                    if (await quest.canComplete(player, npc))
                    {
                        if (p.available() >= 2)
                        {
                            int selection = p.readShort();
                            await quest.complete(player, npc, selection);
                        }
                        else
                        {
                            await quest.complete(player, npc);
                        }
                    }
                    break;
                }
            case 3: // forfeit quest
                await quest.forfeit(player);
                break;
            case 4:
                {
                    // scripted start quest
                    int npc = p.readInt();
                    if (!await isNpcNearby(p, player, quest, npc))
                    {
                        return;
                    }
                    if (await quest.canStart(player, npc))
                    {
                        // 任务对话要等玩家回包（NPC_TALK_MORE 也走本地图命令循环），
                        // 在循环里 await 会自锁；对话内部再通过 Post 回到地图循环。
                        ActorDetach.Forget(
                            () => c.CurrentServer.NodeService.PluginManager.ProcessQuestConversation(c, quest, npc, true),
                            "ProcessQuestConversation");
                        // c.CurrentServer.QuestScriptManager.start(c, questid, npc);
                    }
                    break;
                }
            case 5:
                { // scripted end quests
                    int npc = p.readInt();
                    if (!await isNpcNearby(p, player, quest, npc))
                    {
                        return;
                    }
                    if (await quest.canComplete(player, npc))
                    {
                        // 同 case 4：脚本对话会阻塞等待玩家回包，必须脱离地图命令循环。
                        ActorDetach.Forget(
                            () => c.CurrentServer.NodeService.PluginManager.ProcessQuestConversation(c, quest, npc, false),
                            "ProcessQuestConversation");
                        // c.CurrentServer.QuestScriptManager.end(c, questid, npc);
                    }
                    break;
                }
        }
        await player.SendPacket(PacketCreator.enableActions());
    }
}
