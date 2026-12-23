using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Maps;
using Application.Core.Game.Relation;

namespace Application.Core.Game.Players
{
    public partial class Player
    {
        public bool isLeader()
        {
            return isPartyLeader();
        }
        public bool isPartyLeader()
        {
            return getParty()?.getLeaderId() == getId();
        }


        public Team? getParty()
        {
            return Client.CurrentServer.NodeService.TeamManager.ForcedGetTeam(Party);
        }

        public int getPartyId()
        {
            return Party;
        }

        public List<Player> getPartyMembersOnSameMap() => Party <= 0 ? [] : MapModel.getAllPlayers().Where(x => x.Party == Party).ToList();

        public bool IsSameParty(Player chr) => Party > 0 && chr.Party == Party;

        /// <summary>
        /// 城镇侧时空门落点槽位：有队伍取队伍槽位，无队伍固定 0。
        /// 客户端 CField::OnTownPortalChanged / GetTownPortalPos 按 PARTYDATA 槽位（无队伍时按 TOWNPORTAL 取 0）绘制。
        /// </summary>
        public int getDoorSlot()
        {
            int slot = getParty()?.GetMemberSlot(Id) ?? 0;
            return slot < 0 ? 0 : slot;
        }
        public async Task updatePartyMemberHP()
        {
            foreach (var player in this.getPartyMembersOnSameMap())
            {
                await player.SendPacket(TeamPacketCreator.updatePartyMemberHP(getId(), HP, ActualMaxHP));
            }
        }

        /// <summary>
        /// 当前玩家加入/离开队伍：更新掉落物归属，更新传送门使用权
        /// </summary>
        public async Task HandleTeamMemberCountChanged(List<Player> exPartyMembers, bool isNewComer = false)
        {
            List<WeakReference<IMap>> mapids;

            mapids = new(lastVisitedMaps);

            List<Player> partyMembers = new();
            foreach (var mc in exPartyMembers)
            {
                if (mc.isLoggedinWorld())
                {
                    partyMembers.Add(mc);
                }
            }

            IMap map = MapModel;
            List<MapItem>? partyItems = null;

            Player? partyLeaver = Party <= 0 ? this : null;

            foreach (var mapRef in mapids)
            {
                if (mapRef.TryGetTarget(out var mapObj))
                {
                    List<MapItem> partyMapItems = await mapObj.updatePlayerItemDropsToParty(Party, Id, partyMembers, partyLeaver);
                    if (MapModel == mapObj)
                    {
                        partyItems = partyMapItems;
                    }
                }
            }

            if (partyItems != null && isNewComer)
            {
                await MapModel.updatePartyItemDropsToNewcomer(this, partyItems);
            }
        }
    }
}
