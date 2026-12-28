/*
This file is part of the OdinMS Maple Story NewServer
Copyright (C) 2008 Patrick Huy <patrick.huy@frz.cc>
Matthias Butz <matze@odinms.de>
Jan Christian Meyer <vimes@odinms.de>

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU Affero General Public License as
published by the Free Software Foundation version 3 as published by
the Free Software Foundation. You may not use, modify or distribute
this program under any other version of the GNU Affero General Public
License.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU Affero General Public License for more details.

You should have received a copy of the GNU Affero General Public License
along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */


using Application.Core.Channel.DataProviders;
using Application.Templates.Item.Install;
using client.autoban;
using client.inventory;
using tools;

namespace Application.Core.Channel.Net.Handlers;

/// <summary>
/// 客户端 <c>CWvsContext::TryRecovery</c> 定时恢复包（0x59 / HEAL_OVER_TIME）。
/// <para>
/// 恢复量公式与服务端校验均按客户端逻辑实现，详见
/// <c>docs/ida/CWvsContext_TryRecovery_HealOvertime_触发分析.md</c>。
/// </para>
/// </summary>
public class HealOvertimeHandler : ChannelHandlerBase
{
    private const int ImprovedHpRecoverySkillId = 1000000;
    private const int ImprovedMpRecoverySkillId = 2000000;
    private const int EndureAssassinSkillId = 4100002;
    private const int EndureBanditSkillId = 4200001;
    private const int ImprovingMpRecoverySkillId = 1110000;
    private const int MpRecoveryRateEnhancementSkillId = 11110000;
    private const int ImprovingMpRecoveryPaladinSkillId = 1210000;

    public override async Task HandlePacket(InPacket p, IChannelClient c)
    {
        var chr = c.OnlinedCharacter;
        if (!chr.isLoggedinWorld())
        {
            return;
        }

        AutobanManager abm = chr.getAutobanManager();
        p.skip(8);

        short healHP = p.readShort();
        if (healHP != 0)
        {
            abm.CheckFlood(AutobanFloodType.HealOverTimeHP, 28);  // thanks Vcoc & Thora for pointing out d/c happening here
            if (chr.ActionCooldowns.IsCoolingDown(ActionCooldownType.HealOverTimeHP, 1500))
            {
                await abm.AddPoint(AutobanFactory.FAST_HP_HEALING, "Fast hp healing");
            }

            int maxHealHP = GetMaxHealHP(chr);
            if (healHP < 0 || healHP > maxHealHP)
            {
                await abm.Autoban(AutobanFactory.HIGH_HP_HEALING, "Healing: " + healHP + "; Max is " + maxHealHP + ".");
                return;
            }

            await chr.UpdateStatsChunk(async () =>
            {
                await chr.ChangeHP(healHP);
            });
            await chr.BroadcastMap(PacketCreator.showHpHealed(chr.getId(), healHP), chr.Id);
            chr.ActionCooldowns.Record(ActionCooldownType.HealOverTimeHP);
        }
        short healMP = p.readShort();
        if (healMP != 0)
        {
            abm.CheckFlood(AutobanFloodType.HealOverTimeMP, 28);
            if (chr.ActionCooldowns.IsCoolingDown(ActionCooldownType.HealOverTimeMP, 1500))
            {
                await abm.AddPoint(AutobanFactory.FAST_MP_HEALING, "Fast mp healing");
                return;
            }

            int maxHealMP = GetMaxHealMP(chr);
            if (healMP < 0 || healMP > maxHealMP)
            {
                await abm.Autoban(AutobanFactory.HIGH_MP_HEALING, "Healing: " + healMP + "; Max is " + maxHealMP + ".");
                return;
            }

            await chr.UpdateStatsChunk(() =>
            {
                chr.ChangeMP(healMP);
            });
            chr.ActionCooldowns.Record(ActionCooldownType.HealOverTimeMP);
        }
    }

    /// <summary>
    /// 客户端本次可能发出的最大 HP 恢复量：
    /// 普通地图恢复 <c>(10 + 技能hp) × mapRecovery × 1.5 × 整体/上衣装备 recovery</c>，
    /// 或便携椅的固定 <c>recoveryHP</c>（不乘地图倍率）。
    /// </summary>
    private static int GetMaxHealHP(Player chr)
    {
        double rate = GetRecoveryRate(chr);
        int skillBonus = GetHpRecoveryBonus(chr);
        int normalHeal = (int)((10 + skillBonus) * rate);
        int chairHeal = GetPortableChairRecovery(chr, true);
        return Math.Max(normalHeal, chairHeal);
    }

    /// <summary>
    /// 客户端本次可能发出的最大 MP 恢复量：
    /// 普通地图恢复 <c>(技能mp + 3) × mapRecovery × 1.5 × 整体/上衣装备 recovery</c>，
    /// 或便携椅的固定 <c>recoveryMP</c>（不乘地图倍率）。
    /// </summary>
    private static int GetMaxHealMP(Player chr)
    {
        double rate = GetRecoveryRate(chr);
        int skillBonus = GetMpRecoveryBonus(chr);
        int normalHeal = (int)((skillBonus + 3) * rate);
        int chairHeal = GetPortableChairRecovery(chr, false);
        return Math.Max(normalHeal, chairHeal);
    }

    /// <summary>
    /// 客户端 <c>TryRecovery</c> 中的 v47：
    /// <c>mapRecovery × 1.5</c>，当 <c>mapRecovery &gt; 1.0</c> 时再乘整体/上衣槽装备的 recovery。
    /// </summary>
    private static double GetRecoveryRate(Player chr)
    {
        double rate = chr.getMap().getRecovery();
        if (rate > 1.0)
        {
            var overall = chr.getInventory(InventoryType.EQUIPPED).getItem(EquipSlot.OverAll) as Equip;
            if (overall != null)
            {
                double equipRecovery = overall.SourceTemplate.Recovery;
                if (equipRecovery > 0)
                {
                    rate *= equipRecovery;
                }
            }
        }
        return rate * 1.5;
    }

    /// <summary>
    /// 客户端 <c>sub_764C72</c>：HP 恢复的技能加成。
    /// </summary>
    private static int GetHpRecoveryBonus(Player chr)
    {
        int jobId = chr.JobId;
        if (jobId % 1000 / 100 == 1)
        {
            return GetSkillHp(chr, ImprovedHpRecoverySkillId);
        }
        if (IsCorrectJobForSkillRoot(jobId, 410))
        {
            return GetSkillHp(chr, EndureAssassinSkillId);
        }
        if (IsCorrectJobForSkillRoot(jobId, 420))
        {
            return GetSkillHp(chr, EndureBanditSkillId);
        }
        return 0;
    }

    /// <summary>
    /// 客户端 <c>sub_764D62</c>：MP 恢复的技能加成。
    /// </summary>
    private static int GetMpRecoveryBonus(Player chr)
    {
        int jobId = chr.JobId;
        if (jobId % 1000 / 100 == 2)
        {
            int skillLevel = chr.getSkillLevel(ImprovedMpRecoverySkillId);
            return (int)(skillLevel * chr.getLevel() * 0.1);
        }
        if (IsCorrectJobForSkillRoot(jobId, 410))
        {
            return GetSkillMp(chr, EndureAssassinSkillId);
        }
        if (IsCorrectJobForSkillRoot(jobId, 420))
        {
            return GetSkillMp(chr, EndureBanditSkillId);
        }
        if (IsCorrectJobForSkillRoot(jobId, 111))
        {
            return GetSkillMp(chr, ImprovingMpRecoverySkillId);
        }
        if (IsCorrectJobForSkillRoot(jobId, 1111))
        {
            return GetSkillMp(chr, MpRecoveryRateEnhancementSkillId);
        }
        if (IsCorrectJobForSkillRoot(jobId, 121))
        {
            return GetSkillMp(chr, ImprovingMpRecoveryPaladinSkillId);
        }
        return 0;
    }

    private static int GetSkillHp(Player chr, int skillId)
    {
        return chr.GetPlayerSkillEffect(skillId, -1, false)?.getHp() ?? 0;
    }

    private static int GetSkillMp(Player chr, int skillId)
    {
        return chr.GetPlayerSkillEffect(skillId, -1, false)?.getMp() ?? 0;
    }

    /// <summary>
    /// 客户端 <c>is_correct_job_for_skill_root</c>（0x7669DD）。
    /// </summary>
    private static bool IsCorrectJobForSkillRoot(int jobId, int skillRoot)
    {
        if (skillRoot % 100 == 0)
        {
            return jobId / 100 == skillRoot / 100;
        }
        return skillRoot / 10 == jobId / 10 && jobId % 10 >= skillRoot % 10;
    }

    /// <summary>
    /// 客户端 <c>CItemInfo::GetPortableChairRecoveryRate</c>：当前椅子装备的恢复值。
    /// </summary>
    private static int GetPortableChairRecovery(Player chr, bool isHp)
    {
        int chairId = chr.getChair();
        if (chairId < 1000000)
        {
            return 0;
        }
        if (ItemInformationProvider.getInstance().GetItemTemplate(chairId) is InstallItemTemplate chairTemplate)
        {
            return isHp ? chairTemplate.RecoveryHP : chairTemplate.RecoveryMP;
        }
        return 0;
    }
}
