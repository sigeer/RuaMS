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


using Application.Core.Game.Gameplay;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.Net.Handlers;

/// <summary>
/// 特殊模式下触碰mob造成伤害
/// </summary>
public class TouchMonsterDamageHandler : AbstractDealDamageHandler
{
    public TouchMonsterDamageHandler(ILogger<AbstractDealDamageHandler> logger) : base(logger)
    {
    }

    // 触碰伤害由怪物触发，可能同时受到多只怪物伤害，不受玩家攻速/内置CD限制
    protected override bool CheckSkillInnerCooldown => false;

    // 触碰伤害不是玩家主动攻击，不应取消隐身类buff或增加道场能量
    protected override bool ApplyAttackSideEffects => false;

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        var chr = c.OnlinedCharacter;
        if (chr.getEnergyBar() == 15000 || chr.getBuffedValue(BuffStat.BODY_PRESSURE) != null)
        {
            await base.HandlePacket(p, c);
        }
    }

    protected override async Task HandleAttack(Player chr, AttackInfo attackInfo)
    {
        await chr.BroadcastMap(
            PacketCreator.BodyAttack(chr, attackInfo.skill, attackInfo.skilllevel, attackInfo.stance, attackInfo.numAttackedAndDamage, attackInfo.targets, attackInfo.speed, attackInfo.direction, attackInfo.display), chr.Id);
        await applyAttack(attackInfo, chr);
    }
}
