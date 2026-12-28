# CWvsContext::TryRecovery 与 HEAL_OVER_TIME (0x59) 触发条件分析

> IDA 数据库：`D:\walker\code\Angel\Angel.idb`（v83，module `Angel.exe`，imagebase `0x400000`，输入 `C:\Users\Admin\Desktop\v83 Server\`Angel.exe`）
> 服务端对应：`src/Application.Core/Channel/Net/Handlers/HealOvertimeHandler.cs`、
> `src/Application.Shared/Net/RecvOpcode.cs`（`HEAL_OVER_TIME = 0x59`，即 89）、
> `src/Application.Core/Channel/Net/ChannelPacketProcessor.cs`（第 41 行注册）
> 关联文档：`docs/ida/RecvOpcode未定义数据包_客户端发包定位.md`（同一函数尾部还会发裸包 `0x4A`）
> 状态：纯客户端分析；本次未改动服务端代码

---

## 1. 结论速览

客户端向服务端发送 `HEAL_OVER_TIME`（`0x59`）的唯一写入点是 `sub_A1E997`（**0xA1E997**）。它只被 `CWvsContext::TryRecovery`（**0xA02E34**）调用，而 `TryRecovery` 又由 `CWvsContext::Update`（**0xA03350**）在每次场景更新时调用：

```
CField::Update (0x531B8D)  --0x531BAA-->  CWvsContext::Update (0xA03350)
    --0xA03390 (this+0xD5A 非空)-->  CWvsContext::TryRecovery (0xA02E34)
        --0xA0310E / 0xA03248--> sub_A1E997 (0xA1E997) -> COutPacket(89) -> SendPacket
```

触发不是靠真实时间差，而是靠 `TryRecovery` 每次被调用时给计时器固定 `+30`：

- 普通地图恢复：阈值 `10000`（约 334 次 Update）
- 战士系（job%1000/100==1）拥有技能 `1000000 Improved HP Recovery`：HP 阈值改为 `5000`（约 167 次 Update，约 5 秒；WZ 描述写的是每 10 秒，但代码确实是 5000）
- 特定坐下/椅子动作且拥有 `Endure` 系技能：HP 阈值改为 `1000 × time`（技能等级数据 `time` 字段，如 31 秒）
- MP 恢复阈值固定 `10000`（椅子 MP 也是 `10000`），**不受技能/动作影响**

因此一次 `0x59` 是否发出，取决于：**当前 HP/MP 未满、未处于 DarkSight/Sneak、HP 还需要通过动作门控、对应计时器累计到阈值、并且算出的恢复量 > 0**。

---

## 2. 包体布局

### 2.1 客户端写入 `sub_A1E997`（0xA1E997）

反编译原文等价于：

```c
COutPacket::COutPacket(89);                         // opcode 0x59
COutPacket::Encode4(get_update_time());             // 4 字节
COutPacket::Encode4(5120);                          // 4 字节，常量 0x1400
COutPacket::Encode2(healHP);                        // 2 字节
COutPacket::Encode2(healMP);                        // 2 字节
COutPacket::Encode1(flag);                          // 1 字节
CClientSocket::SendPacket(...);
```

即：

```
int32  update_time      // get_update_time()
int32  5120             // 固定值 0x1400
int16  healHP           // 0 表示本次不回 HP
int16  healMP           // 0 表示本次不回 MP
int8   flag             // 2=普通恢复流程；3=命中 Endure/椅子动作分支（var_14 |= 1）
```

HP 与 MP 是**两个独立调用**：同一 tick 同时满足时，客户端先发一包 `(healHP, 0, flag)`，再发一包 `(0, healMP, flag)`，不会合并到同一个 0x59 包里。

### 2.2 服务端解析

`HealOvertimeHandler.HandlePacket`：

```csharp
p.skip(8);                // 跳过 update_time(4) + 5120(4)
short healHP = p.readShort();
short healMP = p.readShort();
// 末尾 flag 字节没有读取
```

与客户端写入顺序完全对应；多出的 1 字节 `flag` 服务端未使用，不影响解析。

---

## 3. 计时器与 Update 频率

`TryRecovery` 使用 `CWvsContext` 上 4 个 `TSecType<long>` 计时器：

| 字段偏移 | 用途 |
|---------|------|
| `CWvsContext+0x34F0` | 普通 HP 恢复计时 |
| `CWvsContext+0x3514` | 便携椅（PortableChair）HP 恢复计时 |
| `CWvsContext+0x34FC` | 普通 MP 恢复计时 |
| `CWvsContext+0x3508` | 便携椅（PortableChair）MP 恢复计时 |

每次进入分支都是 `timer = GetData(); timer += 0x1E (30); SetData(timer); if (timer < 阈值) skip`。

阈值单位可以直接对上毫秒：`sub_764F44` 返回 `1000 × time`（`time` 是 Endure 等级数据里的秒数），所以 `30/次` 对应约 `30ms/次`，即客户端主循环约 33 次/秒调用 `CField::Update`。主循环本身的固定 33Hz 未单独下断验证，但秒级换算与 WZ 的 `time` 字段吻合。

计时器重置逻辑（反编译 `0xA03122` / `0xA03253` 附近）：

- 普通计时器在“未满足条件跳过”或“成功恢复”后都会归零；
- 椅子计时器只在未处于累加状态（`var_18 != 0`）时归零，累加中不归零；
- 普通分支在未到阈值时会把椅子计时器清零，反之亦然，避免两套计时器同时走。

---

## 4. HP 恢复触发条件（按代码执行顺序）

入口：`TryRecovery` 每次 `CWvsContext::Update` 都会执行。先读取 `CharacterData`，并计算地图恢复倍率 `v47`：

```c
mapRecovery = *(CField + 0x148)          // CField::m_fRecovery，对应服务端 MapTemplate.RecoveryRate
v47 = mapRecovery;
if (mapRecovery > 1.0) {
    // CharacterData+0x113 是整体/上衣槽（slot -5）的装备槽位指针：
    // CharacterData 装备数组起始于 +243，每槽 8 字节，-5 槽 = 243 + 8*(5-1) = 275 = 0x113
    // 取该槽装备的 itemId（+0x0C 的 TSecType<J>）-> CItemInfo::GetEquipItem(itemId)
    // -> EQUIPITEM+0x140（TSecType<double>），对应 WZ Character.wz 装备的 info/recovery
    //   例如 6 件 Longcoat（01050018/01050100/01050127/01051017/01051098/01051140）均为 1.5
    // 缺省值为 1.0
    v47 = equipRecoveryMultiplier * v47;
}
v47 *= 1.5;                              // dbl_AFE808 = 1.5
flag = 2;                                // timeGetTime() 恒为非 0
```

### 4.1 前置过滤

按顺序，任一不满足则跳过 HP 并重置 HP 计时器：

1. 当前 HP != 0（`CharacterData+0x61`，`TSecType<short>`）
2. 当前 HP < 最大 HP（`CWvsContext+0x211C`，`TSecType<long>`；满血不回）
3. `CUser::IsDarkSight`（**0x4F0D45**）为 0
4. `CUser::IsSneak`（**0x4F0D64**）为 0

### 4.2 动作门控（`sub_451E4C`，0x451E4C）

`action = GetOneTimeAction(); if (action <= -1) action = MoveAction2RawAction(MoveAction)`。

随后根据 `CUserLocal+0x528` / `CUserLocal+0x53C` 是否非零分两种动作集合：

| 条件 | 特殊坐下/Endure 动作 | 普通站立动作 |
|------|---------------------|-------------|
| `[user+0x528] != 0 \|\| [user+0x53C] != 0` | `9, 10` | `2, 3, 39, 102` |
| 两者都为 0 | `36, 37, 106, 107` | `2, 3, 39, 102` |

- 命中“特殊坐下/Endure 动作”分支：
  - `阈值 = sub_764F44(CharacterData)`（见 §5.2），若 `<= 0` 直接跳过 HP；
  - `flag |= 1` → 发出去的 flag 变为 `3`；
  - 跳过普通动作检查，直接进入椅子/普通恢复计算。
- 未命中特殊分支时，动作必须在 `{2, 3, 39, 102}` 中，否则跳过 HP。

### 4.3 恢复量计算

`GetPortableChairRecoveryRate(chairItemId, 1)`（**0x5D5A76**，参数 `1`=HP，`chairItemId` 取自 `CUserLocal+0x30E4`）：

- **返回非 0（便携椅）**：走椅子计时器 `0x3514`；到阈值后恢复量 = 椅子速率本身，**不乘地图倍率、不乘 1.5、不加技能加成**。
- **返回 0（普通地图恢复）**：走普通计时器 `0x34F0`；到阈值后：
  - `base = 10 + sub_764C72(CharacterData)`（**0x764C72**）
  - `healHP = (int)(base * v47)`
  - `sub_764C72` 取值规则：
    - `job%1000/100 == 1`（剑士系 100-199 以及 1100-1199）：技能 `1000000 Improved HP Recovery` 等级数据的 `hp` 字段（Lv16=50），否则 0
    - 根职业 410：技能 `4100002 Endure` 的 `hp` 字段（Lv20=60），否则 0
    - 根职业 420：技能 `4200001 Endure` 的 `hp` 字段（Lv20=60），否则 0
    - 根职业判断使用 `is_correct_job_for_skill_root`（**0x7669DD**）

最终 `healHP > 0` 才调用 `sub_A1E997(healHP, 0, flag)`，随后 `CUser::MakeIncDecHPEffect`（0x92EC50）。

### 4.4 HP 阈值

| 情形 | 阈值（`+30/次` 单位） | 约合 |
|------|----------------------|------|
| 默认 | `10000` | ~333 次调用 |
| `job%1000/100 == 1` 且有技能 `1000000` | `5000` | ~167 次调用 |
| 命中 §4.2 特殊坐下/Endure 动作 | `1000 × time`（`sub_764F44`） | 技能 `time` 秒 |

`sub_764F44`（**0x764F44**）技能取值：
- `job%1000/100 == 1` → `1000002 Endure` 的 `time`（31→10 秒）
- 根职业 410 → `4100002 Endure` 的 `time`（29→10 秒）
- 根职业 420 → `4200001 Endure` 的 `time`（29→10 秒）
- 其它职业返回 0 → 该分支直接跳过 HP

---

## 5. MP 恢复触发条件

MP 恢复在 HP 处理之后**独立执行**，即使 HP 因动作/满血被跳过，MP 部分仍然会走。

### 5.1 前置过滤

1. 当前 MP != 0（`CharacterData+0x71`）
2. 当前 MP < 最大 MP（`CWvsContext+0x2128`，`TSecType<long>`）
3. `IsDarkSight` / `IsSneak` 为 0

**没有动作门控**：客户端代码里 MP 恢复不检查 `action`、不要求站立不动。

### 5.2 恢复量与阈值

`GetPortableChairRecoveryRate(chairItemId, 0)`（参数 `0`=MP，`chairItemId` 同上）：

- **非 0（便携椅 MP）**：椅子 MP 计时器 `0x3508`，阈值固定 `10000`，恢复量 = 椅子 MP 速率。
- **为 0（普通 MP）**：普通 MP 计时器 `0x34FC`，阈值固定 `10000`：
  - `sub_764D62(CharacterData)`（**0x764D62**）：
    - `job%1000/100 == 2`（法师系 200-299）：`2000000 Improved MP Recovery` 技能等级 × 角色等级（`CharacterData+0x33` 的 unsigned char） × `0.1`（`dbl_AFE380 = 0.1`）；等级数据没有 `mp` 字段，纯公式
    - 根职业 410：`4100002 Endure` 的 `mp`（Lv20=20）
    - 根职业 420：`4200001 Endure` 的 `mp`（Lv20=20）
    - 根职业 111：`1110000 Improving MP Recovery` 的 `mp`
    - 根职业 1111：`11110000 MP Recovery Rate Enhancement` 的 `mp`（地址常量 `0xA98670`）
    - 根职业 121：`1210000 Improving MP Recovery` 的 `mp`
  - `healMP = (int)((sub_764D62 + 3) * v47)`
- `healMP > 0` 才发 `sub_A1E997(0, healMP, flag)`。

---

## 6. 与服务端实现映射

| 客户端行为 | 服务端对应 |
|-----------|-----------|
| `COutPacket(89)`，`0x59` | `RecvOpcode.HEAL_OVER_TIME = 0x59` |
| `Encode4(update_time) + Encode4(5120)` | `p.skip(8)` |
| `Encode2(healHP)` | `p.readShort()` → `healHP` |
| `Encode2(healMP)` | `p.readShort()` → `healMP` |
| 末尾 `Encode1(flag)` | 未读取（无影响） |
| HP 普通恢复 `(10 + 技能hp) × mapRecovery × 1.5 × 整体槽 recovery` | 已按同样公式计算上限：`(10 + GetHpRecoveryBonus) × GetRecoveryRate` |
| HP 便携椅恢复 = 当前椅子 `recoveryHP`（不乘地图倍率） | 已按 `InstallItemTemplate.RecoveryHP` 纳入上限 |
| MP 普通恢复 `(技能mp + 3) × mapRecovery × 1.5 × 整体槽 recovery` | 已按同样公式计算上限 |
| MP 便携椅恢复 = 当前椅子 `recoveryMP` | 已按 `InstallItemTemplate.RecoveryMP` 纳入上限 |
| 同一 tick 可能连发两个 0x59 | Handler 逐包独立处理，HP/MP 各自有 1500ms 冷却与 `AutobanFloodType` 检查 |
| 负数恢复量不合法 | 新增 `healHP < 0` / `healMP < 0` 判定，直接 `Autoban` |
| 不再固定拒绝 `healMP >= 1000` | 改为按客户端 MP 上限校验，超限 `HIGH_MP_HEALING` 封号 |

### 6.1 修复前的偏差

旧实现 `int abHeal = (int)(77 * map.getRecovery() * 1.5)` 存在以下问题：

1. 未乘整体/上衣槽装备的 `info/recovery`（桑拿服等 1.5 倍）。在 `recovery=10` 的桑拿地图上，合法客户端最大 HP 恢复量为
   - 有 `Endure` Lv20：`(10+60) × 10 × 1.5 × 1.5 = 1575`
   - 有 `Improved HP Recovery` Lv16：`(10+50) × 10 × 1.5 × 1.5 = 1350`
   
   而旧上限只有 `77 × 10 × 1.5 = 1155`，穿桑拿服且带技能的正常玩家会被 `HIGH_HP_HEALING` 误封。
2. 未处理便携椅恢复值（不乘地图倍率）；当地图 `recovery` 较低或为 0 时，椅子恢复量可能超过旧上限。
3. 未处理技能公式，按固定 77 常量猜测；且未支持 `healMP >= 1000` 的合法大额 MP 恢复（法师 `2000000` + 高等级在桑拿地图可超过 1000）。
4. 未校验负数与 MP 上限。

修复后 `HealOvertimeHandler` 计算与客户端一致；`EquipTemplate` 新增 `info/recovery`（默认 1.0）。

---

## 7. 客户端已证实 vs 未确认

**已证实（客户端代码/调用链）：**
- 唯一发包点 `sub_A1E997`，opcode `0x59`，9 字节 payload 顺序与常量 `5120`；
- `TryRecovery` 调用链、4 个计时器字段偏移、每次 `+30` 的累加方式与各阈值；
- HP 前置过滤、动作集合、Endure 阈值、技能取值表；
- 装备恢复倍率取自整体/上衣槽（`CharacterData+0x113` = slot -5），即 WZ 的 `info/recovery`（桑拿服类 Longcoat 为 1.5）；
- MP 无动作门控、固定 10000 阈值、各类职业 MP 技能取值；
- HP/MP 分开发包、flag=2/3 的赋值条件。

**未确认（仅推断/未下断）：**
- `CUserLocal+0x528`/`0x53C` 的实际字段名，以及动作码 `{2,3,39,102}`、`{9,10}`、`{36,37,106,107}` 对应的具体动作枚举名；
- 主循环是否严格 33Hz（通过 `time` 秒数 ×1000 与 `+30` 单位间接推算）；
- 便携椅路径在 `recovery=0` 地图上是否真的会被客户端触发（取决于 Item.wz 中椅子 `recovery` 数据）。

---

## 8. 本次改动

- 新增本分析文档。
- `src/Application.Core/Channel/Net/Handlers/HealOvertimeHandler.cs`：服务端校验改为按客户端公式计算 HP/MP 上限（地图恢复率 × 1.5 × 整体槽装备 recovery、职业技能、便携椅），并补充负数/MP 上限校验。
- `src/Application.Templates/Character/EquipTemplate.cs`：新增 `[WZPath("info/recovery")] double Recovery = 1`。
- `src/Application.Core/Client/autoban/AutobanFactory.cs`：新增 `HIGH_MP_HEALING`。
- `test/ServiceTest/Infrastructure/WZ/EquipTemplateDataCheck.cs`：补充普通装备默认 1.0、Longcoat 1050018 解析为 1.5 的用例。
- 同步在 `docs/ida/RecvOpcode未定义数据包_客户端发包定位.md` 的 `0x4A` 行补充与本函数的关联说明。
