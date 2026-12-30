using Application.Templates.Map;

namespace Application.Core.Server.maps
{
    /// <summary>
    /// 地图 user 节点定义的强制属性：按顺序匹配第一条条件，符合条件的玩家进入地图时收到 FORCED_STAT_SET。
    /// </summary>
    public static class MapUserNodeExtensions
    {
        public static bool Check(this MapForcedStatConditionTemplate cond, Player chr)
        {
            if (cond.BattleFieldTeam)
            {
                return false;
            }

            return (cond.Job == 0 || cond.Job == chr.JobModel.Id)
                && (cond.JobCategory == 0 || cond.JobCategory == (int)chr.JobModel.Category)
                && (cond.Gender == -1 || cond.Gender == chr.getGender())
                && FitsLevel(cond.Level, cond.Compare, chr.getLevel());
        }

        public static MapForcedStatsTemplate? Match(this MapTemplate map, Player chr)
        {
            return map.User.FirstOrDefault(x => x.Condition.Check(chr));
        }

        /// <summary>compare：1 从该等级起（含），-1 至该等级止（含），0 仅该等级。</summary>
        private static bool FitsLevel(int wanted, int compare, int level)
        {
            return wanted == 0
                || (compare == 0 ? level == wanted : compare > 0 ? level >= wanted : level <= wanted);
        }
    }
}
