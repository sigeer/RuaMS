/*
	This file is part of the OdinMS Maple Story NewServer
    Copyright (C) 2008 Patrick Huy <patrick.huy@frz.cc>
		       Matthias Butz <matze@odinms.de>
		       Jan Christian Meyer <vimes@odinms.de>

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU Affero General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU Affero General Public License for more details.

    You should have received a copy of the GNU Affero General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/


using Application.Core.Channel.DataProviders;
using Application.Core.Game.Skills;
using Application.Templates.Item.Consume;
using client.inventory;
using tools;

namespace Application.Core.Channel.Net.Handlers;

public class SkillBookHandler : UseItemHandlerBase
{
    protected override async Task<bool> ApplyItemEffect(Player player, Item invItem, InPacket p)
    {
        if (invItem.SourceTemplate is not MasteryItemTemplate template)
        {
            return false;
        }

        bool canuse;
        bool success = false;
        int skill = 0;
        int maxlevel = 0;

        // 4转才有技能书，所以不需要校验1-3转
        var targetSkillId = template.Skills.FirstOrDefault(x => x / 10000 == player.getJob().getId());
        if (targetSkillId == 0)
        {
            canuse = false;
        }
        else
        {
            var skill2 = SkillFactory.getSkill(targetSkillId)!;
            var playerSkillLevel = player.GetPlayerSkillLevel(skill2.getId());
            if (playerSkillLevel >= template.ReqSkillLevel
                && player.getMasterLevel(skill2) < template.MasterLevel)
            {
                canuse = true;
                if (ItemInformationProvider.rollSuccessChance(template.Success))
                {
                    success = true;
                    await player.changeSkillLevel(skill2, (sbyte)playerSkillLevel, template.MasterLevel, -1);
                }
            }
            else
            {
                canuse = false;
            }
        }

        // thanks Vcoc for noting skill book result not showing for all in area
        await player.BroadcastMap(PacketCreator.skillBookResult(player, skill, maxlevel, canuse, success));
        return canuse;
    }
}
