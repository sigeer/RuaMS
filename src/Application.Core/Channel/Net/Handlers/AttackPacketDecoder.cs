using Application.Core.Game.Gameplay;
using Application.Core.Game.Players;
using Application.Shared.Net;

namespace Application.Core.Channel.Net.Handlers;

/// <summary>
/// 客户端 → 服务端攻击包解码（v83，CUserLocal 发包侧）。
/// <para>
/// 负责按攻击类型读取包头、目标段和包尾，只做包结构解码，不做伤害数值校验；
/// 伤害计算、暴击推断和 Autoban 校验见 <see cref="AttackDamageValidator"/>。
/// </para>
/// </summary>
public static class AttackPacketDecoder
{
    /// <summary>
    /// 按攻击类型解码完整客户端攻击包。
    /// </summary>
    public static async Task<AttackInfo> Decode(InPacket p, Player chr, AttackPacketType attackType)
    {
        // 公共包头：
        // A: Encode1(get_field()+0x134) 平台标志
        // B: Encode1((numAttacked << 4) | numDamage)
        // C: Encode4(skillId)
        _ = p.readByte();
        var numAttackedAndDamage = p.ReadSByte();
        var skillId = p.readInt();
        AttackInfo ret = new AttackInfo(chr, attackType, numAttackedAndDamage , skillId);

        // D = sub_75C017(skill), E = sub_7608E6(levelData)：客户端固定写 8 字节
        p.skip(8);

        // F: keydown 持续/蓄力值
        //  - Melee/Shoot 使用 is_keydown_skill 全表（16 个技能）
        //  - Magic 仅对 5 个 BIG_BANG / 吐息技能写
        //  - TouchMonster (sub_95F135, opcode 0x2F) 没有 F 字段
        bool hasKeydownValue = attackType switch
        {
            AttackPacketType.Magic => SkillIds.IsMagicKeydownSkill(skillId),
            AttackPacketType.TouchMonster => false,
            _ => SkillIds.IsKeydownSkill(skillId)
        };
        ret.charge = hasKeydownValue ? p.readInt() : 0;

        // G: display / flags
        // H: Encode2((facing << 15) | (action & 0x7FFF))：低字节 direction，高字节 stance
        ret.display = p.ReadSByte();
        ret.direction = p.ReadSByte();
        ret.stance = p.ReadSByte();

        // H 之后的 I/J/K 字段：
        //  - Ranged：I=速度档位, J=get_attack_speed_degree, K=update_time，另有 L/M/N/O
        //  - Melee/Magic/TouchMonster：I=速度档位 [CUserLocal+0x4F8], J=速度值, K=update_time
        //    其中 TouchMonster 的 J 固定写 0（sub_95F135 0x95F6B5 附近）
        if (attackType == AttackPacketType.Ranged)
        {
            ret.RangedInfo = new AttackRangedInfo(ret, p);
            ret.speed = ret.RangedInfo.AttackSpeedDegree;
        }
        else
        {
            p.readByte();
            ret.speed = p.ReadSByte();
            p.skip(4);
        }

        if (attackType == AttackPacketType.CloseRange && ret.skill == ChiefBandit.MESO_EXPLOSION)
        {
            DecodeMesoExplosionTargets(p, ret);
            return ret;
        }

        DecodeTargets(p, ret);
        DecodeTail(p, ret);
        return ret;
    }

    /// <summary>
    /// 标准目标段（Melee / Shoot / Magic / TouchMonster 共用）：
    /// oid int、4 字节受击动作、4 个 short 坐标、short delay、numDamage 行伤害、4 字节 CRC。
    /// </summary>
    private static void DecodeTargets(InPacket p, AttackInfo ret)
    {
        for (int i = 0; i < ret.numAttacked; i++)
        {
            int oid = p.readInt();
            p.skip(4);
            p.readPos(); // curPos
            p.readPos(); // prevPos
            short delay = p.readShort();

            List<AttackDamage> damageLines = new(ret.numDamage);
            for (int j = 0; j < ret.numDamage; j++)
            {
                var line = DamageLine.Decode(p.readInt());
                // 解码阶段只保留原始伤害与补丁客户端写入的 bit31 暴击标记；
                // 原版客户端的暴击推断、SNIPE 覆盖、免疫重写由 AttackDamageValidator 处理。
                damageLines.Add(new AttackDamage(line.Damage, line.IsCrit, line.HasCritFlag));
            }

            // 每个目标段末尾的 4 字节 CRC
            p.skip(4);
            ret.targets[oid] = new AttackTarget(delay, damageLines);
        }
    }

    /// <summary>
    /// Meso Explosion (4211006) 的 Melee 目标段（sub_96B3FB）：
    /// 与标准段相比，坐标之后是 1 字节行数而非 short delay；
    /// 目标段之后依次为 char.x/y、爆炸数量、逐枚 (oid int + 1 字节)、short attackDelay。
    /// </summary>
    private static void DecodeMesoExplosionTargets(InPacket p, AttackInfo attackInfo)
    {
        Dictionary<int, List<AttackDamage>> targetDamage = new();
        for (int i = 0; i < attackInfo.numAttacked; i++)
        {
            int mobOid = p.readInt();
            p.skip(4);
            p.readPos(); // curPos
            p.readPos(); // prevPos
            int damageLines = p.ReadSByte();

            List<AttackDamage> allDamageNumbers = new();
            for (int j = 0; j < damageLines; j++)
            {
                var line = DamageLine.Decode(p.readInt());
                allDamageNumbers.Add(new AttackDamage(line.Damage, line.IsCrit, line.HasCritFlag));
            }
            p.skip(4);
            targetDamage.AddOrUpdate(mobOid, allDamageNumbers);
        }

        attackInfo.AttackerPosition = p.readPos();

        List<int> explodedMesos = [];
        int explodedMesoCount = p.ReadSByte();
        for (int j = 0; j < explodedMesoCount; j++)
        {
            int mesoOid = p.readInt();
            p.skip(1);
            explodedMesos.Add(mesoOid);
        }
        attackInfo.explodedMesos = explodedMesos;

        short attackDelay = p.readShort();
        attackInfo.attackDelay = attackDelay;

        Dictionary<int, AttackTarget?> targets = [];
        foreach (var item in targetDamage)
        {
            targets.AddOrUpdate(item.Key, new AttackTarget(attackDelay, item.Value));
        }
        attackInfo.targets = targets;
    }

    /// <summary>
    /// 各攻击类型的包尾读取。
    /// </summary>
    private static void DecodeTail(InPacket p, AttackInfo ret)
    {
        switch (ret.AttackType)
        {
            case AttackPacketType.Ranged:
                // char.x/y + v222/v223（SPARK 额外时间戳）
                ret.RangedInfo?.ReadTail(p, ret);
                break;
            case AttackPacketType.CloseRange:
                // Melee/普通攻击：Encode2(char.x), Encode2(char.y)
                ret.AttackerPosition = p.readPos();
                // NightWalker.POISON_BOMB (14111006) 且客户端 StringW 非空时额外写目标坐标两个 short；
                // 服务端看不到 StringW，按剩余字节数判断是否携带。
                // PacketDecoder 为每个封包单独分配精确长度的 byte[]，此处 available() 即尾部剩余字节。
                if (ret.skill == NightWalker.POISON_BOMB && p.available() >= 4)
                {
                    ret.position = p.readPos();
                }
                break;
            case AttackPacketType.Magic:
                // Magic：Encode2(char.x), Encode2(char.y)
                ret.AttackerPosition = p.readPos();
                // TryDoingMagicAttack (0x9570bf-0x9570f8) 在 CUserLocal+0x1F30 非空时才 Encode2(x)/Encode2(y)
                // （IDA 复核：Encode2 紧接在 char.x/char.y 之后，仅该分支写入；封装后长度精确）。
                // 服务端按剩余字节数判断。
                if (p.available() >= 4)
                {
                    ret.position = p.readPos();
                }
                break;
            case AttackPacketType.TouchMonster:
                // sub_95F135：只有 Encode2(char.x), Encode2(char.y)，无其它尾字段
                ret.AttackerPosition = p.readPos();
                break;
        }
    }
}
