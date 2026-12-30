namespace Application.Templates.Map
{
    /// <summary>
    /// 地图 user 节点中某一条强制属性（强制属性条件 + 13 项属性值）。
    /// </summary>
    public sealed class MapForcedStatsTemplate
    {
        public MapForcedStatConditionTemplate Condition { get; set; } = new();
        /// <summary>
        /// 顺序：str, dex, int, luk, pad, pdd, mad, mdd, acc, eva, speed, jump, speedmax
        /// </summary>
        public int[] Stats { get; set; } = new int[13];
    }

    public sealed class MapForcedStatConditionTemplate
    {
        public int Job { get; set; }
        public int JobCategory { get; set; }
        public int Gender { get; set; } = -1;
        public int Level { get; set; }
        /// <summary>
        /// 1：该等级及以上；-1：该等级及以下；0：仅该等级
        /// </summary>
        public int Compare { get; set; }
        public bool BattleFieldTeam { get; set; }
    }
}
