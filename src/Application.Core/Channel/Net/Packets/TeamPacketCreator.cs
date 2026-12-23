using Application.Core.Game.Maps;
using Application.Shared.Team;

namespace Application.Core.Channel.Net.Packets
{
    internal class TeamPacketCreator
    {
        public static Packet PartyCreated(int teamId, Player creator)
        {
            OutPacket p = OutPacket.create(SendOpcode.PARTY_OPERATION);
            p.writeByte(8);
            p.writeInt(teamId);

            var door = creator.Door;
            if (door != null)
            {
                p.writeInt(door.TownDoor.MapModel.Id);
                p.writeInt(door.AreaDoor.MapModel.Id);
                p.writePos(door.AreaDoor.getPosition());
            }
            else
            {
                p.writeInt(MapId.NONE);
                p.writeInt(MapId.NONE);
                p.writeShort(0);
                p.writeShort(0);
            }
            return p;
        }

        public static Packet partyInvite(int fromTeamId, string fromPlayerName)
        {
            OutPacket p = OutPacket.create(SendOpcode.PARTY_OPERATION);
            p.writeByte(4);
            p.writeInt(fromTeamId);
            p.writeString(fromPlayerName);
            p.writeByte(0);
            return p;
        }

        public static Packet partySearchInvite(Player from)
        {
            OutPacket p = OutPacket.create(SendOpcode.PARTY_OPERATION);
            p.writeByte(4);
            p.writeInt(from.getPartyId());
            p.writeString("PS: " + from.getName());
            p.writeByte(0);
            return p;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="message">
        /// <para>10: A beginner can't create a party.</para>
        /// <para>1/5/6/11/14/19: Your request for a party didn't work due to an unexpected error.</para>
        /// <para>12: Quit as leader of the party. </para>
        /// <para>13: You have yet to join a party.</para>
        /// <para>16: Already have joined a party.</para>
        /// <para>17: The party you're trying to join is already in full capacity. </para>
        /// <para>19: Unable to find the requested character in this channel.</para>
        /// <para>25: Cannot kick another user in this map.</para>
        /// <para>28/29: Leadership can only be given to a party member in the vicinity.</para>
        /// <para>30: Change leadership only on same channel.</para>
        /// </param>
        /// <returns></returns>
        public static Packet partyStatusMessage(int message)
        {
            OutPacket p = OutPacket.create(SendOpcode.PARTY_OPERATION);
            p.writeByte(message);
            return p;
        }

        public static Packet BeginnerCannotCreateTeam() => partyStatusMessage(10);
        public static Packet AlreadInTeam() => partyStatusMessage(16);
        public static Packet TeamFullCapacity() => partyStatusMessage(17);

        /// <summary>
        /// 
        /// </summary>
        /// <param name="message">
        /// <para>21: Player is blocking any party invitations</para>
        /// <para>22: Player is taking care of another invitation</para>
        /// <para>23: Player have denied request to the party.</para>
        /// </param>
        /// <param name="charname"></param>
        /// <returns></returns>
        public static Packet partyStatusMessage(int message, string charname)
        {
            OutPacket p = OutPacket.create(SendOpcode.PARTY_OPERATION);
            p.writeByte(message);
            p.writeString(charname);
            return p;
        }

        private static void AddPartyStatus(WorldChannel forchannel, ProtoModel.TeamProto party, OutPacket p)
        {
            List<(ProtoModel.TeamMemberProto? RemotePlayer, Player? ChannelPlayer)> members = [];
            for (int i = 0; i < Limits.MaxTeamMember; i++)
            {
                if (i < party.Members.Count)
                    members.Add((party.Members[i], forchannel.getPlayerStorage().getCharacterById(party.Members[i].Id)));
                else
                    members.Add((null, null));
            }

            foreach (var partychar in members)
            {
                p.writeInt(partychar.RemotePlayer?.Id ?? 0);
            }
            foreach (var partychar in members)
            {
                p.writeFixedString(partychar.RemotePlayer?.Name ?? "");
            }
            foreach (var partychar in members)
            {
                p.writeInt(partychar.RemotePlayer?.Job ?? 0);
            }
            foreach (var partychar in members)
            {
                p.writeInt(partychar.RemotePlayer?.Level ?? 0);
            }
            foreach (var partychar in members)
            {
                if (partychar.ChannelPlayer?.Channel > 0)
                    p.writeInt(partychar.ChannelPlayer.Channel - 1);
                else
                    p.writeInt(-2);
            }
            p.writeInt(party.LeaderId);
            foreach (var partychar in members)
            {
                p.writeInt(partychar.ChannelPlayer?.getMapId() ?? 0);
            }

            // 客户端 PARTYDATA 为每个队伍槽位固定保留 16 字节的门信息：
            // { int 城镇地图id, int 区域地图id, int X, int Y }（无门时写 NONE/NONE/0/0）。
            // 客户端用它在当前地图绘制/移除该成员的时空门入口，因此队员的门状态变化都要刷新这部分。
            foreach (var partychar in members)
            {
                var memberChr = partychar.Item2;
                if (memberChr != null)
                {
                    var door = memberChr.Door;
                    if (door != null)
                    {
                        // 客户端 PARTYDATA 门记录为 { townMapId, areaMapId, X, Y }，
                        // 其中 X/Y 在 CUserLocal::Init 的 CField+0x154 == 0（区域地图侧）分支里作为出生坐标使用，
                        // 因此与 PartyCreated 一样取区域地图侧门（AreaDoor）的坐标。
                        p.writeInt(door.TownDoor.MapModel.Id);
                        p.writeInt(door.AreaDoor.MapModel.Id);
                        p.writeInt(door.AreaDoor.getPosition().X);
                        p.writeInt(door.AreaDoor.getPosition().Y);
                    }
                    else
                    {
                        p.writeInt(MapId.NONE);
                        p.writeInt(MapId.NONE);
                        p.writeInt(0);
                        p.writeInt(0);
                    }
                }
                else
                {
                    p.writeInt(MapId.NONE);
                    p.writeInt(MapId.NONE);
                    p.writeInt(0);
                    p.writeInt(0);
                }
            }
        }


        public static Packet UpdateParty(WorldChannel forChannel, ProtoModel.TeamProto party, PartyOperation op, int targetId, string targetName)
        {
            OutPacket p = OutPacket.create(SendOpcode.PARTY_OPERATION);
            switch (op)
            {
                case PartyOperation.DISBAND:
                case PartyOperation.EXPEL:
                case PartyOperation.LEAVE:
                    p.writeByte(0x0C);
                    p.writeInt(party.Id);
                    p.writeInt(targetId);
                    if (op == PartyOperation.DISBAND)
                    {
                        p.writeByte(0);
                        p.writeInt(party.Id);
                    }
                    else
                    {
                        p.writeByte(1);
                        if (op == PartyOperation.EXPEL)
                        {
                            p.writeByte(1);
                        }
                        else
                        {
                            p.writeByte(0);
                        }
                        p.writeString(targetName);
                        AddPartyStatus(forChannel, party, p);
                    }
                    break;
                case PartyOperation.JOIN:
                    p.writeByte(0xF);
                    p.writeInt(party.Id);
                    p.writeString(targetName);
                    AddPartyStatus(forChannel, party, p);
                    break;
                case PartyOperation.SILENT_UPDATE:
                case PartyOperation.LOG_ONOFF:
                    p.writeByte(0x7);
                    p.writeInt(party.Id);
                    AddPartyStatus(forChannel, party, p);
                    break;
                case PartyOperation.CHANGE_LEADER:
                    p.writeByte(0x1B);
                    p.writeInt(targetId);
                    p.writeByte(0);
                    break;
            }
            return p;
        }

        public static Packet partyPortal(int slot, int townId, int areaId, Point position)
        {
            OutPacket p = OutPacket.create(SendOpcode.PARTY_OPERATION);
            p.writeByte(0x25);
            p.writeByte(slot);
            p.writeInt(townId);
            p.writeInt(areaId);
            p.writePos(position);
            return p;
        }

        public static Packet updatePartyMemberHP(int cid, int curhp, int maxhp)
        {
            OutPacket p = OutPacket.create(SendOpcode.UPDATE_PARTYMEMBER_HP);
            p.writeInt(cid);
            p.writeInt(curhp);
            p.writeInt(maxhp);
            return p;
        }
    }
}
