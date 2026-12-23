using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Maps;
using Application.Core.Server.maps;
using Application.Resources.Messages;
using Application.Shared.Team;
using tools;

namespace Application.Core.Channel.Commands
{
    internal class InvokeTeamUpdateCommand : IWorldChannelAsyncCommand
    {
        public string Name => nameof(InvokeTeamUpdateCommand);
        ProtoService.UpdateTeamResponse res;

        public InvokeTeamUpdateCommand(ProtoService.UpdateTeamResponse res)
        {
            this.res = res;
        }

        public async Task Execute(WorldChannel ctx)
        {
            var operation = (PartyOperation)res.Request.Operation;
            var errorCode = (UpdateTeamCheckResult)res.Code;
            if (errorCode != UpdateTeamCheckResult.Success)
            {
                var operatorPlayer = ctx.getPlayerStorage().GetCharacterClientById(res.Request.FromId);
                if (operatorPlayer != null && operation != PartyOperation.SILENT_UPDATE && operation != PartyOperation.LOG_ONOFF)
                {
                    // 人数已满
                    if (errorCode == UpdateTeamCheckResult.Join_TeamMemberFull)
                        await operatorPlayer.SendPacket(TeamPacketCreator.TeamFullCapacity());
                    // 队伍已解散
                    if (errorCode == UpdateTeamCheckResult.TeamNotExsited)
                        await operatorPlayer.Pink(ClientMessage.Team_TeamNotFound);
                    // 已有队伍
                    if (errorCode == UpdateTeamCheckResult.Join_HasTeam)
                        await operatorPlayer.SendPacket(TeamPacketCreator.AlreadInTeam());
                }
                return;
            }

            // ctx.WorldChannel.NodeService.TeamManager.SetTeam(res.Team);

            var partyMembers = res.Team.Members.Select(x => ctx.getPlayerStorage().getCharacterById(x.Id))
                .OfType<Player>()
                .Where(x => x.isLoggedinWorld()).ToList()!;

            var targetPlayer = ctx.getPlayerStorage().getCharacterById(res.Request.TargetId);

            // 客户端城镇侧时空门按队伍槽位绘制（PARTYDATA 下标 / pt=6 落点），队伍变化会改变槽位：
            // 必须在发送 UpdateParty 之前把 Door 迁移到新槽位，AddPartyStatus 下发的坐标才会正确。
            await MigratePartyDoors(operation, partyMembers, targetPlayer);

            // 先清空客户端缓存：个人门（TOWNPORTAL，0x43）与队伍门（PARTYDATA 的 6 个槽位）。
            // UpdateParty 携带的 PARTYDATA 刷新 forceRemove=0，不会移除已存在的旧槽位画布，
            // 所以先清掉旧门数据与图层，由后面的 UpdateParty（PARTYDATA）/ RestoreTownPortal（TOWNPORTAL）重新赋值并绘制。
            await ClearOldTownDoors(operation, partyMembers, targetPlayer);

            foreach (var partychar in partyMembers)
            {
                partychar!.Party = operation == PartyOperation.DISBAND ? -1 : res.Team.Id;
                await partychar.SendPacket(TeamPacketCreator.UpdateParty(partychar.getChannelServer(), res.Team, operation, res.Request.TargetId, res.TargetName));
            }

            if (operation == PartyOperation.JOIN)
            {
                if (targetPlayer != null)
                {
                    foreach (var partychar in partyMembers)
                    {
                        if (partychar!.MapModel == targetPlayer.MapModel)
                        {
                            await partychar.SendPacket(TeamPacketCreator.updatePartyMemberHP(targetPlayer.Id, targetPlayer.HP, targetPlayer.ActualMaxHP));
                            await targetPlayer.SendPacket(TeamPacketCreator.updatePartyMemberHP(partychar.Id, partychar.HP, partychar.ActualMaxHP));
                        }
                    }
                    await targetPlayer.HandleTeamMemberCountChanged(partyMembers, true);
                }
            }
            else if (operation == PartyOperation.LEAVE)
            {
                if (targetPlayer != null)
                {
                    var eim = targetPlayer.getEventInstance();
                    if (eim != null)
                    {
                        await eim.leftParty(targetPlayer);
                    }

                    targetPlayer.Party = -1;
                    await targetPlayer.SendPacket(TeamPacketCreator.UpdateParty(targetPlayer.getChannelServer(), res.Team, operation, res.Request.TargetId, res.TargetName));
                    await RestoreTownPortal(targetPlayer);
                    await targetPlayer.HandleTeamMemberCountChanged(partyMembers);

                    if (res.Request.Reason == 1)
                    {
                        await targetPlayer.showHint("You have reached #blevel 10#k, therefore you must leave your #rstarter party#k.");
                    }
                }
            }
            else if (operation == PartyOperation.DISBAND)
            {
                foreach (var partychar in partyMembers)
                {
                    await RestoreTownPortal(partychar);
                }

                if (targetPlayer != null)
                {
                    var eim = targetPlayer.getEventInstance();
                    if (eim != null)
                    {
                        await eim.disbandParty();
                    }
                }

                // ctx.WorldChannel.NodeService.TeamManager.ClearTeamCache(res.Team.Id);
            }
            else if (operation == PartyOperation.EXPEL)
            {
                if (targetPlayer != null)
                {
                    var eim = targetPlayer.getEventInstance();
                    if (eim != null)
                    {
                        await eim.leftParty(targetPlayer);
                    }

                    targetPlayer.Party = -1;
                    await targetPlayer.SendPacket(TeamPacketCreator.UpdateParty(targetPlayer.getChannelServer(), res.Team, operation, res.Request.TargetId, res.TargetName));
                    await RestoreTownPortal(targetPlayer);
                    await targetPlayer.HandleTeamMemberCountChanged(partyMembers);
                }
            }
            else if (operation == PartyOperation.CHANGE_LEADER)
            {
                var mc = ctx.getPlayerStorage().getCharacterById(res.Request.FromId);
                if (mc != null && targetPlayer != null && mc.Channel == targetPlayer.Channel)
                {
                    var eim = mc.getEventInstance();

                    if (eim != null && eim.isEventLeader(mc))
                    {
                        await eim.changedLeader(targetPlayer);
                    }
                    else
                    {
                        int oldLeaderMapid = mc.getMapId();

                        if (MiniDungeonInfo.isDungeonMap(oldLeaderMapid))
                        {
                            if (oldLeaderMapid != targetPlayer.getMapId() && ctx.Id == mc.Channel)
                            {
                                var mmd = ctx.getMiniDungeon(oldLeaderMapid);
                                if (mmd != null)
                                {
                                    await mmd.close();
                                }
                            }
                        }
                    }
                }
            }
            return;
        }

        /// <summary>
        /// 队伍变化后按新槽位迁移本频道队员的时空门（城镇侧落点）
        /// </summary>
        private async Task MigratePartyDoors(PartyOperation operation, List<Player> partyMembers, Player? targetPlayer)
        {
            if (operation != PartyOperation.JOIN && operation != PartyOperation.LEAVE
                && operation != PartyOperation.EXPEL && operation != PartyOperation.DISBAND)
            {
                return;
            }

            if (operation == PartyOperation.DISBAND)
            {
                foreach (var chr in partyMembers)
                {
                    await MigrateDoor(chr, 0);
                }
                return;
            }

            var slotById = new Dictionary<int, int>();
            for (int i = 0; i < res.Team.Members.Count; i++)
            {
                slotById[res.Team.Members[i].Id] = i;
            }

            foreach (var chr in partyMembers)
            {
                if (slotById.TryGetValue(chr.Id, out int slot))
                {
                    await MigrateDoor(chr, slot);
                }
            }

            if ((operation == PartyOperation.LEAVE || operation == PartyOperation.EXPEL) && targetPlayer != null)
            {
                await MigrateDoor(targetPlayer, 0);
            }
        }

        /// <summary>
        /// 门对象属于城镇地图，迁移在城镇地图的 CommandLoop 上执行（频道 loop 为 L1，可等待 L2 地图 loop）
        /// </summary>
        private static Task MigrateDoor(Player chr, int slot)
        {
            var door = chr.Door;
            if (door == null || door.Slot == slot)
            {
                return Task.CompletedTask;
            }

            var townMap = door.getTownDoor().MapModel;
            if (townMap.IsOnCommandLoop)
            {
                door.Migrate(slot);
                return Task.CompletedTask;
            }

            return townMap.Send(_ => door.Migrate(slot));
        }

        /// <summary>
        /// 清空客户端缓存的个人旧门（TOWNPORTAL）与队伍旧门（PARTYDATA 6 个槽位）。必须在 UpdateParty 之前发送，
        /// 后续由 UpdateParty 下发的完整 PARTYDATA 重新赋值并绘制，离队/解散后由 RestoreTownPortal 重新下发 TOWNPORTAL。
        /// </summary>
        private async Task ClearOldTownDoors(PartyOperation operation, List<Player> partyMembers, Player? targetPlayer)
        {
            if (operation != PartyOperation.JOIN && operation != PartyOperation.LEAVE
                && operation != PartyOperation.EXPEL && operation != PartyOperation.DISBAND)
            {
                return;
            }

            var recipients = new HashSet<Player>(partyMembers);
            if (targetPlayer != null)
            {
                recipients.Add(targetPlayer);
            }

            // 只有当前位于某个门所在城镇地图的玩家，客户端才有需要移除的旧槽位画布；
            // 其他地图的玩家没有该城镇的门图层，随后 UpdateParty 会刷新 PARTYDATA，
            // 进入城镇时现存 DoorObject 的 sendSpawnData 还会补发 partyPortal/spawnPortal。
            var doorMaps = new HashSet<IMap>();
            foreach (var chr in recipients)
            {
                var door = chr.Door;
                if (door != null)
                {
                    doorMaps.Add(door.getTownDoor().MapModel);
                }
            }

            foreach (var chr in recipients)
            {
                if (!doorMaps.Contains(chr.MapModel))
                {
                    continue;
                }

                // 无队伍分支：清空 TOWNPORTAL 并移除个人门
                await chr.SendPacket(PacketCreator.removeDoor(0, true));
                // 有队伍分支：清空 PARTYDATA 6 个槽位并移除对应门图层（forceRemove=1）
                for (int slot = 0; slot < Limits.MaxTeamMember; slot++)
                {
                    await chr.SendPacket(TeamPacketCreator.partyPortal(slot, MapId.NONE, MapId.NONE, Point.Empty));
                }
            }
        }

        /// <summary>
        /// 离队/解散后客户端回到无队伍分支，用 TOWNPORTAL 在 slot 0 绘制自己的门
        /// </summary>
        private static async Task RestoreTownPortal(Player chr)
        {
            var door = chr.Door;
            if (door == null)
            {
                return;
            }

            var townDoor = door.getTownDoor();
            await chr.SendPacket(PacketCreator.spawnPortal(door.TownDoor.MapModel.Id, door.AreaDoor.MapModel.Id, door.AreaDoor.getPosition()));
        }
    }
}
