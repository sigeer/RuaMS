using Application.Core.Game.Skills;
using Application.Templates.Skill;

namespace Application.Core.Game.Gameplay;

/// <summary>
/// 复刻客户端 sub_764795 (0x764795)：根据武器类型、职业与对应武器精通被动技能等级，
/// 计算攻击广播包 v61（CUser+0x508 残影路径 <c>Character/Afterimage/&lt;残影名&gt;/&lt;v61&gt;</c> 的档位）。
/// <para>
/// v61 的值来自客户端 WZ SkillLevelData.mastery 字段（经 sub_764AFE 按技能等级读取），
/// 基础精通为 1..10，进阶/高级精通为 11..16。
/// </para>
/// </summary>
public static class AttackMasteryResolver
{
    /// <summary>
    /// 按客户端 sub_764795 计算 v61。
    /// </summary>
    /// <param name="player">攻击者</param>
    /// <param name="skillId">当前攻击技能 ID（普通攻击为 0）</param>
    /// <param name="isShoot">对应客户端参数 a3：远程射击攻击为 true，近战/魔法/身体攻击为 false</param>
    public static int Resolve(Player player, int skillId, bool isShoot)
    {
        int weaponItemId = player.getInventory(InventoryType.EQUIPPED).getItem(EquipSlot.Weapon)?.getItemId() ?? 0;
        int weaponType = ItemId.GetWeaponType(weaponItemId);
        int jobId = player.getJob().Id;

        if (weaponType > 43)
        {
            switch (weaponType)
            {
                case 44: // 长枪/矛类（Aran 使用）
                    if (isShoot
                        && skillId != Aran.COMBO_SMASH
                        && skillId != Aran.COMBO_FENRIR
                        && skillId != Aran.COMBO_TEMPEST)
                    {
                        return 0;
                    }
                    if (jobId / 100 == 21 || jobId == 2000)
                    {
                        return ResolveExpertOrBasic(player, Aran.POLEARM_MASTERY, Aran.HIGH_MASTERY);
                    }
                    return GetMastery(player, Spearman.POLEARM_MASTERY) + GetMastery(player, DarkKnight.BEHOLDER);

                case 45: // 弓
                    if (!isShoot)
                    {
                        return 0;
                    }
                    if (jobId / 1000 == 1)
                    {
                        return ResolveExpertOrBasic(player, WindArcher.BOW_MASTERY, WindArcher.BOW_EXPERT);
                    }
                    return ResolveExpertOrBasic(player, Hunter.BOW_MASTERY, Bowmaster.BOW_EXPERT);

                case 46: // 弩
                    if (!isShoot)
                    {
                        return 0;
                    }
                    return ResolveExpertOrBasic(player, Crossbowman.CROSSBOW_MASTERY, Marksman.MARKSMAN_BOOST);

                case 47: // 拳套
                    if (!isShoot && skillId != NightWalker.POISON_BOMB)
                    {
                        return 0;
                    }
                    return jobId / 1000 == 1
                        ? GetMastery(player, NightWalker.CLAW_MASTERY)
                        : GetMastery(player, Assassin.CLAW_MASTERY);

                case 48: // 指虎
                    if (isShoot && skillId != Buccaneer.ENERGY_ORB && skillId != ThunderBreaker.SHARK_WAVE)
                    {
                        return 0;
                    }
                    return jobId / 1000 == 1
                        ? GetMastery(player, ThunderBreaker.KNUCKLER_MASTERY)
                        : GetMastery(player, Brawler.KNUCKLER_MASTERY);

                case 49: // 枪
                    if (!isShoot && skillId != Corsair.AERIAL_STRIKE)
                    {
                        return 0;
                    }
                    return GetMastery(player, Gunslinger.GUN_MASTERY);

                default:
                    return 0;
            }
        }

        switch (weaponType)
        {
            case 43: // 矛
                if (isShoot)
                {
                    return 0;
                }
                return GetMastery(player, Spearman.SPEAR_MASTERY) + GetMastery(player, DarkKnight.BEHOLDER);

            case 30:
            case 40: // 单手剑/双手剑
                if (isShoot && skillId != DawnWarrior.SOUL_BLADE)
                {
                    return 0;
                }
                int swordMastery = GetMastery(player, Fighter.SWORD_MASTERY);
                if (swordMastery == 0)
                {
                    swordMastery = GetMastery(player, Page.SWORD_MASTERY);
                }
                if (swordMastery == 0)
                {
                    swordMastery = GetMastery(player, DawnWarrior.SWORD_MASTERY);
                }
                return swordMastery;

            case 31:
            case 41: // 单手斧/双手斧
                if (isShoot)
                {
                    return 0;
                }
                return GetMastery(player, Fighter.AXE_MASTERY);

            case 32:
            case 42: // 单手钝器/双手钝器
                if (isShoot)
                {
                    return 0;
                }
                return GetMastery(player, Page.BW_MASTERY);

            case 33: // 短刀
                if (isShoot)
                {
                    return 0;
                }
                return GetMastery(player, Bandit.DAGGER_MASTERY);

            default:
                return 0;
        }
    }

    private static int ResolveExpertOrBasic(Player player, int basicSkillId, int expertSkillId)
    {
        int expertMastery = GetMastery(player, expertSkillId);
        return expertMastery != 0 ? expertMastery : GetMastery(player, basicSkillId);
    }

    /// <summary>
    /// 复刻客户端 sub_764AFE (0x764AFE)：读取玩家对应技能当前等级的 WZ mastery 字段。
    /// </summary>
    private static int GetMastery(Player player, int skillId)
    {
        Skill? skill = SkillFactory.getSkill(skillId);
        if (skill == null)
        {
            return 0;
        }
        int skillLevel = player.getSkillLevel(skill);
        if (skillLevel <= 0)
        {
            return 0;
        }

        SkillLevelData[] levelData = skill.SkillTemplate.LevelData;
        if (skillLevel > levelData.Length)
        {
            skillLevel = levelData.Length;
        }
        return skillLevel > 0 ? levelData[skillLevel - 1]?.Mastery ?? 0 : 0;
    }
}
