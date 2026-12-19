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


public class RangedAttackHandler : AbstractDealDamageHandler
{
    public RangedAttackHandler(ILogger<AbstractDealDamageHandler> logger) : base(logger)
    {
    }

    protected override AttackPacketType AttackType => AttackPacketType.Ranged;

    protected override async Task HandleAttack(Player chr, AttackInfo attack)
    {
        await chr.BroadcastMap(PacketCreator.rangedAttack(attack), chr.Id);

        await applyAttack(attack, chr);

        if (attack.skill == ThunderBreaker.SHARK_WAVE && chr.getSkillLevel(ThunderBreaker.SHARK_WAVE) > 0)
        {
            for (int i = 0; i < attack.numAttacked; i++)
            {
                await chr.handleEnergyChargeGain();
            }
        }
    }
}
