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
using Application.Core.Game.Skills;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.Net.Handlers;

public class MagicDamageHandler : AbstractDealDamageHandler
{
    public MagicDamageHandler(ILogger<AbstractDealDamageHandler> logger) : base(logger)
    {
    }

    protected override bool IsMagicAttack => true;

    protected override async Task HandleAttack(Player chr, AttackInfo attack)
    {

        // if ( v70 == 2121001 || v70 == 2221001 || v70 == 2321001 || v70 == 22121000 || v70 == 22151001 )
        // v53 = CInPacket::Decode4(v3);
        int charge = (attack.skill == Evan.FIRE_BREATH
            || attack.skill == Evan.ICE_BREATH
            || attack.skill == FPArchMage.BIG_BANG
            || attack.skill == ILArchMage.BIG_BANG
            || attack.skill == Bishop.BIG_BANG) ? attack.charge : -1;

        var packet = PacketCreator.magicAttack(chr, attack.skill, attack.skilllevel, attack.stance, attack.numAttackedAndDamage, attack.targets, charge, attack.speed, attack.direction, attack.display);

        await chr.BroadcastMap(packet, chr.Id);

        await applyAttack(attack, chr);
    }
}
