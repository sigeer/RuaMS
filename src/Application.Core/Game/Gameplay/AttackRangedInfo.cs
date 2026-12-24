using client.inventory;
using Microsoft.Extensions.Options;

namespace Application.Core.Game.Gameplay;

/// <summary>
/// 客户端 CUserLocal::TryDoingShootAttack (0x9537D5) 在公共包头之后写入的远程攻击附加字段。
/// </summary>
public class AttackRangedInfo
{
    /// <summary>
    /// 攻击动作速度档位，对应客户端 [CUserLocal + 0x4F8]（1..9）。
    /// </summary>
    public byte AttackSpeedTier { get; }
    /// <summary>
    /// 攻击动作速度，对应客户端 get_attack_speed_degree (0x765066) 的返回值（2..10）。
    /// 服务端广播时作为 CUserRemote::OnAttack 的 v50 速度字节。
    /// </summary>
    public sbyte AttackSpeedDegree { get; }
    /// <summary>
    /// 客户端 get_update_time() 的结果，用于同一次远程攻击的时间戳。
    /// </summary>
    public int UpdateTime { get; }
    /// <summary>
    /// USE 栏子弹槽位，对应客户端 CUserLocal::GetProperBulletPosition (0x949B5D) 的返回值。
    /// </summary>
    public short BulletPosition { get; }
    /// <summary>
    /// CASH 栏子弹槽位，对应客户端 CUserLocal::GetProperBulletPosition 的 *a5 输出。
    /// </summary>
    public short CashBulletPosition { get; }
    public int DisplayBulletItemId { get; private set; }
    /// <summary>
    /// 射击起点横向偏移 a3；实际起点为 chr.x ± a3（取决于朝向）。
    /// </summary>
    public byte StartXOffset { get; }
    /// <summary>
    /// 远程包尾段中的射击起点坐标（客户端 v222/v223，位于当前角色坐标之后）。
    /// 客户端 CUserRemote::OnShootAttack 只对 SPARK (15111006) 使用该坐标（来自广播包的 v54/v56）。
    /// </summary>
    public Point ShotOrigin { get; private set; } = new Point();
    /// <summary>
    /// SPARK (15111006) 包尾额外的 4 字节：客户端 CUserLocal+0x2BB0（dword 下标 2796）。
    /// 由 sub_9579C3 记录的上一次满足条件的远程射击 get_update_time()。
    /// 旁观者收包侧没有对应字段，服务端只解析保留，不参与广播。
    /// </summary>
    public int? SparkUpdateTime { get; private set; }
    AttackInfo _attackInfo;

    public AttackRangedInfo(AttackInfo attackInfo, InPacket p)
    {
        _attackInfo = attackInfo;
        // COutPacket::Encode1(v225, v199);
        AttackSpeedTier = p.readByte();
        // COutPacket::Encode1(v225, attack_speed_degree);
        AttackSpeedDegree = p.ReadSByte();
        // COutPacket::Encode4(v225, v236);
        UpdateTime = p.readInt();
        // COutPacket::Encode2(ProperBulletPosition);
        BulletPosition = p.readShort();
        // COutPacket::Encode2(v197);
        CashBulletPosition = p.readShort();
        // COutPacket::Encode1(v225, a3);
        StartXOffset = p.readByte();
        // if (v201 && !sub_7667EE(skill)) COutPacket::Encode4(v225, v209);
        if (HasBulletItemId(_attackInfo.display, _attackInfo.skill))
        {
            // bulletImteId = 无意义？
            _ = p.readInt();
        }
    }

    /// <summary>
    /// 读取目标段之后的包尾：
    /// Encode2(char.x), Encode2(char.y) 写入 <see cref="AttackInfo.AttackerPosition"/>，
    /// Encode2(v222), Encode2(v223) 写入 <see cref="ShotOrigin"/>，
    /// 以及 skill == SPARK 时的 Encode4(*(CUserLocal + 0x2BB0))。
    /// </summary>
    public void ReadTail(InPacket p, AttackInfo attack)
    {
        attack.AttackerPosition = p.readPos();
        ShotOrigin = p.readPos();
        if (attack.skill == ThunderBreaker.SPARK)
        {
            SparkUpdateTime = p.readInt();
        }
    }

    public static bool HasBulletItemId(int display, int skillId)
    {
        return (display & 0x40) != 0 && !SkillIds.IsProjectileSkillIgnoringBulletItem(skillId);
    }

    public int GetBulletItem(int bulletCount)
    {
        int itemId = 0;
        if (BulletPosition > 0)
        {
            var item = _attackInfo.Attacker.Bag[InventoryType.USE].getItem(BulletPosition);
            if (item == null || item.getQuantity() < bulletCount)
            {
                return 0;
            }

            // 客户端 GetProperBulletPosition 只会给出与当前武器匹配的子弹，这里按 WZ(weapon) 再校验一次
            var weapon = _attackInfo.Attacker.getInventory(InventoryType.EQUIPPED).getItem(EquipSlot.Weapon);
            if (weapon == null || !ItemId.IsCorrectBulletItem(weapon.getItemId(), item.getItemId()))
            {
                return 0;
            }

            itemId = item.getItemId();
        }
        else
        {
            // 子弹槽位为 0 / 未传：服务端按 WZ 技能 weapon 字段找可用子弹
            itemId = _attackInfo.Attacker.GetProperBulletItem(bulletCount);
            if (itemId == 0)
            {
                return 0;
            }
        }

        Item? cashItem = null;
        if (CashBulletPosition > 0)
        {
            cashItem = _attackInfo.Attacker.Bag[InventoryType.CASH].getItem(CashBulletPosition);
            if (cashItem == null)
            {
                return 0;
            }

            if (cashItem.getItemId() / 1000 != 5021)
            {
                return 0;
            }
        }
        else
        {
            cashItem = _attackInfo.Attacker.Bag[InventoryType.CASH].FirstOrDefault(x => x.getItemId() / 1000 == 5021);
        }

        DisplayBulletItemId = cashItem?.getItemId() ?? itemId;
        return itemId;
    }
}
