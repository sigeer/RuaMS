namespace Application.Templates.Character
{
    [GenerateTag]
    public sealed class EquipTemplate : AbstractItemTemplate
    {
        [WZPath("info/slotMax")]
        public override int SlotMax { get; set; } = 1;
        /// <summary>
        /// 装备位置
        /// </summary>
        [WZPath("info/islot")]
        public string? Islot { get; set; }
        /// <summary>
        /// 可升级次数
        /// </summary>
        [WZPath("info/tuc")]
        public int TUC { get; set; }

        [WZPath("info/reqLevel")]
        public int ReqLevel { get; set; }

        [WZPath("info/incSTR")]
        public int IncSTR { get; set; }

        [WZPath("info/incDEX")]
        public int IncDEX { get; set; }

        [WZPath("info/incINT")]
        public int IncINT { get; set; }

        [WZPath("info/incLUK")]
        public int IncLUK { get; set; }

        [WZPath("info/incPAD")]
        public int IncPAD { get; set; }

        /// <summary>
        /// 提升MaxHP
        /// </summary>
        [WZPath("info/incMHP")]
        public int IncMHP { get; set; }
        /// <summary>
        /// 提升MaxMP
        /// </summary>

        [WZPath("info/incMMP")]
        public int IncMMP { get; set; }

        [WZPath("info/incMAD")]
        public int IncMAD { get; set; }

        [WZPath("info/incPDD")]
        public int IncPDD { get; set; }

        [WZPath("info/incMDD")]
        public int IncMDD { get; set; }

        [WZPath("info/incACC")]
        public int IncACC { get; set; }

        [WZPath("info/incEVA")]
        public int IncEVA { get; set; }

        [WZPath("info/incCraft")]
        public int incCraft { get; set; }

        [WZPath("info/incSpeed")]
        public int IncSpeed { get; set; }

        [WZPath("info/incJump")]
        public int IncJump { get; set; }
        /// <summary>
        /// 装备后不可交易
        /// </summary>

        [WZPath("info/equipTradeBlock")]
        public bool EquipTradeBlock { get; set; }

        [WZPath("info/reqJob")]
        public int ReqJob { get; set; }
        [WZPath("info/reqSTR")]
        public int ReqSTR { get; set; }
        [WZPath("info/reqDEX")]
        public int ReqDEX { get; set; }
        [WZPath("info/reqINT")]
        public int ReqINT { get; set; }
        [WZPath("info/reqLUK")]
        public int ReqLUK { get; set; }
        [WZPath("info/reqPOP")]
        public int ReqPOP { get; set; }
        /// <summary>
        /// 回血/回蓝倍率。客户端 <c>CWvsContext::TryRecovery</c> 会读取整体/上衣槽装备的该值，
        /// 在 <c>map recovery &gt; 1.0</c> 时乘到恢复量上（如桑拿服 = 1.5）
        /// </summary>
        [WZPath("info/recovery")]
        public double Recovery { get; set; } = 1;
        /// <summary>
        /// 不明
        /// </summary>
        [WZPath("info/fs")]
        public int Fs { get; set; }
        [WZPath("info/level/info/-")]
        public EquipLevelData[] LevelData { get; set; }
        [WZPath("info/level/case/-")]
        public EquipLevelCase[] LevelCase { get; set; }

        public int MaxLevel => Math.Min(30, (LevelData.Where(x => x.FieldCount > 1).Max(x => (int?)x.Level) ?? 0) + 1);
        // public bool IsUpgradeable => MaxLevel > 0;
        public EquipTemplate(int templateId)
            : base(templateId)
        {
            LevelData = Array.Empty<EquipLevelData>();
            LevelCase = [];
        }

        public bool IsUpgradeable()
        {
            return MaxLevel > 1;
        }

        public EquipLevelCase? GetActiveCase()
        {
            if (LevelCase.Length == 0)
                return null;

            var sum = LevelCase.Sum(x => x.Prob);
            var value = Random.Shared.Next(sum);
            foreach (var item in LevelCase)
            {
                if (value < item.Prob)
                    return item;
                value -= item.Prob;
            }
            return LevelCase[^1];
        }
        Dictionary<int, int>? _extraSkills;
        [GenerateIgnoreProperty]
        public Dictionary<int, int> ExtraSkills 
        {
            get
            {
                return _extraSkills ??= LevelCase.SelectMany(x => x.SkillData).SelectMany(x => x.Skills).ToDictionary(x => x.SkillId, x => x.Level);
            }
        }
    }
}
