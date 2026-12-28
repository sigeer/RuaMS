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

namespace Application.Core.Channel.Net.Handlers;

public class NPCAnimationHandler : ChannelHandlerBase
{
    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        if (c.OnlinedCharacter.isChangingMaps())
        {   // possible cause of error 38 in some map transition scenarios, thanks Arnah
            return;
        }

        int length = p.available();
        if (length < 6)
        {
            return;
        }

        int npcOid = p.readInt();

        var npc = c.OnlinedCharacter.MapModel.getMapObject(npcOid) as NPC;
        if (npc == null)
        {
            return;
        }

        OutPacket op = OutPacket.create(SendOpcode.NPC_ACTION);

        op.writeInt(npcOid);
        if (length == 6)
        { // NPC Talk
            op.writeByte(p.readByte());   // 2 bytes, thanks resinate
            op.writeByte(p.readByte());
        }
        else
        { // NPC Move
            // 尾部 9 字节是 CMovePath::Encode 写出的附加数据，接收端 CNpc::OnMove 的 Decode 不会读取
            int moveLength = length - 9 - 4;
            if (moveLength < 0)
            {
                return;
            }
            op.WriteBytes(p, moveLength);
        }

        // 客户端生成 NPC 动作/移动路径后不会在本地直接应用动画，
        // 而是等待服务端回发 0x104（CNpc::OnMove）才设置动作、重新灌入移动路径并清除 pending 标志，
        // 所以发送者自己也需要收到这个包，不能像 MovePlayerHandler 那样排除自己。
        await npc.BroadcastMap(op);
    }
}
