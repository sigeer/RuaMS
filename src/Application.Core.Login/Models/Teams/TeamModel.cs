using Application.Shared.Constants;
using Application.Shared.Team;

namespace Application.Core.Login.Models
{
    public class TeamModel
    {
        OrderedDictionary<int, CharacterLiveObject> _members;
        public TeamModel(int id, CharacterLiveObject leader)
        {
            Id = id;
            LeaderId = leader.Character.Id;
            _members = new();
            _members[leader.Character.Id] = leader;
        }

        public int Id { get; }

        public int LeaderId { get; set; }

        public bool TryAddMember(CharacterLiveObject player, out UpdateTeamCheckResult code)
        {
            code = UpdateTeamCheckResult.Success;
            if (player.Character.Party > 0)
            {
                code = UpdateTeamCheckResult.Join_HasTeam;
                return false;
            }

            if (_members.Count >= Limits.MaxTeamMember)
            {
                code = UpdateTeamCheckResult.Join_TeamMemberFull;
                return false;
            }

            if (_members.TryAdd(player.Character.Id, player))
            {
                player.Character.Party = Id;
                return true;
            }

            code = UpdateTeamCheckResult.Join_InnerError;
            return false;
        }

        public bool TryExpel(int leaderId, int memberId, out UpdateTeamCheckResult code)
        {
            code = UpdateTeamCheckResult.Success;
            if (leaderId != LeaderId)
            {
                code = UpdateTeamCheckResult.Expel_NotLeader;
                return false;
            }

            if (_members.Remove(memberId, out var member))
            {
                member.Character.Party = 0;
                return true;
            }

            code = UpdateTeamCheckResult.Expel_InnerError;
            return false;
        }

        public bool TryChangeLeader(int leaderId, int memberId, out UpdateTeamCheckResult code)
        {
            code = UpdateTeamCheckResult.Success;
            if (leaderId != LeaderId)
            {
                code = UpdateTeamCheckResult.ChangeLeader_NotLeader;
                return false;
            }

            if (_members.ContainsKey(memberId))
            {
                LeaderId = memberId;
                return true;
            }

            code = UpdateTeamCheckResult.ChangeLeader_MemberNotExsited;
            return false;
        }

        public int[] GetMembers()
        {
            return _members.Keys.ToArray();
        }

        public IEnumerable<CharacterLiveObject> GetMemberObjectss()
        {
            return _members.Values;
        }

        public bool TryRemoveMember(int memberId, out UpdateTeamCheckResult code)
        {
            code = UpdateTeamCheckResult.Success;
            if (_members.Remove(memberId, out var member))
            {
                member.Character.Party = 0;
                return true;
            }

            code = UpdateTeamCheckResult.Leave_InnerError;
            return false;
        }

        public void Disband()
        {
            foreach (var item in GetMemberObjectss())
            {
                item.Character.Party = 0;
            }
        }
    }
}
