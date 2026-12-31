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


using Application.Core.Channel.Services;
using Application.Core.Game.Skills;
using Application.Shared.KeyMaps;
using Microsoft.Extensions.Logging;
using tools;

namespace Application.Core.Channel.Net.Handlers;


public class PlayerLoggedinHandler : ChannelHandlerBase
{
    readonly ILogger<ChannelHandlerBase> _logger;
    readonly DataService _dataService;
    public PlayerLoggedinHandler(ILogger<ChannelHandlerBase> logger, DataService dataService)
    {
        _logger = logger;
        _dataService = dataService;
    }
    public override bool ValidateState(IChannelClient c)
    {
        return !c.IsOnlined;
    }

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        int cid = p.readInt(); // TODO: investigate if this is the "client id" supplied in PacketCreator#getServerIP()

        await c.tryacquireClient();
        try
        {
            var cserv = c.CurrentServer;
            if (cserv == null || !cserv.IsRunning)
            {
                await c.Disconnect(true, false);
                return;
            }

            var playerObject = _dataService.GetPlayerData(cserv.getId(), c.GetSessionRemoteHost(), cid);
            if (playerObject == null)
            {
                await c.Disconnect(true, false);
                return;
            }

            // c.Hwid = new Hwid(playerObject.Account.CurrentHwid);

            var player = await _dataService.Serialize(c, playerObject);
            if (player == null)
            {
                // 1. 玩家不存在 2. 玩家并不处于切换服务器状态
                await c.Disconnect(true, false);
                return;
            }
            c.Language = playerObject.LoginInfo.Language;
            c.CurrentCulture = new ClientCulture(c.Language);
            await cserv.addPlayer(player);
            await _dataService.CompleteLogin(cserv, player, playerObject);
        }
        catch (Exception e)
        {
            _logger.LogError(e.ToString());
        }
        finally
        {
            c.releaseClient();
        }
    }
}
