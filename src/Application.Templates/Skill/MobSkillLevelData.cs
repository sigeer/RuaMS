using System.Drawing;

namespace Application.Templates.Skill
{
    public sealed class MobSkillLevelData
    {
        public MobSkillLevelData()
        {
            SummonIDs = Array.Empty<int>();
        }
        [WZPath("~/$name")]
        public int nSLV { get; set; }
        /// <summary>
        /// Skill cooldown (interval between casts) in seconds.
        /// </summary>
        [WZPath("~/interval")]
        public int Interval { get; set; }
        public int MpCon { get; set; }
        /// <summary>
        /// Duration of the (de)buff in seconds.
        /// </summary>
        public int Time { get; set; }
        public int X { get; set; } = 1;
        public int Y { get; set; } = 1;
        [WZPath("~/hp")]
        public int HP { get; set; } = 100;
        public int Prop { get; set; }
        [WZPath("~/-")]
        public int[] SummonIDs { get; set; }
        public int SummonEffect { get; set; }
        public int Limit { get; set; }
        public int Count { get; set; } = int.MaxValue;
        public Point Lt { get; set; }
        public Point Rb { get; set; }
    }
}