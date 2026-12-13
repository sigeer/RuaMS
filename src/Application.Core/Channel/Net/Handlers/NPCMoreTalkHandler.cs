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

using Application.Utility.Pipeline;

namespace Application.Core.Channel.Net.Handlers;

/**
 * @author Matze
 */
public class NPCMoreTalkHandler : ChannelHandlerBase
{
    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        sbyte lastMsg = p.ReadSByte(); // 00 (last msg type I think)
        sbyte action = p.ReadSByte(); // 00 = end chat, 01 == follow
        if (lastMsg == 2)
        {
            if (action != 0)
            {
                string returnText = p.readString();
                if (c.NPCConversationManager != null)
                {
                    // Response 写入的是容量为 1 的通道；若脚本尚未读走上一条，
                    // 在这里 await 会把整条地图命令循环堵死。投递后立即返回。
                    ActorDetach.Forget(
                        () => c.CurrentServer.NodeService.PluginManager.MoreNpcConversation(c, action, lastMsg, -1, returnText),
                        "MoreNpcConversation");
                }
            }
            else
            {
                // 关闭对话只发包/刷任务更新，不等待玩家输入，直接在当前循环内完成即可。
                if (c.NPCConversationManager != null)
                {
                    await c.NPCConversationManager.DisposeAsync();
                }
            }
        }
        else
        {
            long selection = -1;
            if (p.available() >= sizeof(long))
            {
                selection = p.readLong();
            }
            else if (p.available() >= sizeof(int))
            {
                selection = p.readInt();
            }
            else if (p.available() >= sizeof(byte))
            {
                selection = p.readByte();
            }

            if (c.NPCConversationManager != null)
            {
                // c.CurrentServer.NPCScriptManager.action(c, action, lastMsg, selection);
                ActorDetach.Forget(
                    () => c.CurrentServer.NodeService.PluginManager.MoreNpcConversation(c, action, lastMsg, selection),
                    "MoreNpcConversation");
            }
        }
    }
}