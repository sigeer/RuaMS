using Application.Core.Channel;

namespace Application.Core.Game.Relation
{
    public class Team
    {
        private int id;
        private int leaderId;
        private OrderedDictionary<int, TeamMember> members = new();

        public Team(int id, int leaderId)
        {
            this.leaderId = leaderId;
            this.id = id;
        }

        public bool containsMembers(int memberId)
        {
            return members.ContainsKey(memberId);
        }

        public void addMember(TeamMember member)
        {
            members.TryAdd(member.Id, member);
        }

        public int GetMemberCount() => members.Count;
        public List<TeamMember> GetTeamMembers() => members.Values.ToList();

        /// <summary>
        /// 成员在队伍中的槽位（0..5），与客户端 PARTYDATA / pt=6 落点数组下标一致
        /// </summary>
        public int GetMemberSlot(int memberId)
        {
            var index = 0;
            foreach (var member in members.Values)
            {
                if (member.Id == memberId)
                {
                    return index;
                }
                index++;
            }
            return -1;
        }

        /// <summary>
        /// 当需要获取完整Player时的获取队员，都会要求在同一频道
        /// </summary>
        /// <param name="currentServer"></param>
        /// <returns></returns>
        public List<Player> GetChannelMembers(WorldChannel currentServer)
        {
            return members.Keys.Select(x => currentServer.Players.getCharacterById(x)).Where(x => x != null).ToList()!;
        }

        public int getId()
        {
            return id;
        }

        public int getLeaderId()
        {
            return leaderId;
        }

        public Player? GetChannelLeader(WorldChannel server)
        {
            return server.Players.getCharacterById(leaderId);
        }

        public override int GetHashCode()
        {
            int prime = 31;
            int result = 1;
            result = prime * result + id;
            return result;
        }

        public override bool Equals(object? obj)
        {
            return obj is Team other && other.getId() == id;
        }
    }
}
