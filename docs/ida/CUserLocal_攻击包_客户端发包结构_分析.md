# 客户端 → 服务端攻击包结构（v83，CUserLocal 发包侧）

> IDA 数据库：`` `Angel.i64 ``（v83，基址 `0x400000`）
> 服务端：`src/Application.Core/Channel/Net/Handlers/AttackPacketDecoder.cs`（按攻击类型解码）、
> `src/Application.Core/Channel/Net/Handlers/AttackDamageValidator.cs`（伤害公式/暴击推断/Autoban 校验）、
> `src/Application.Core/Game/Gameplay/AttackInfo.cs`、`AttackPacketType.cs`、`AttackRangedInfo.cs`、
> `src/Application.Core/Channel/Net/Handlers/{CloseRange,Magic,Ranged,TouchMonster}DamageHandler.cs`、
> `src/Application.Core/tools/PacketCreator.cs`
> 关联文档：`docs/ida/CUserRemote_OnAttack_暴击伤害编码_分析与实现.md`（同一组包在**旁观者客户端**的接收侧）、
> `docs/ida/CUserLocal_子弹消耗字段BulletCount与BulletConsume_分析.md`（同一组 `GetProperBulletPosition` 使用的 bulletCount / bulletConsume 字段）

---

## 1. 结论速览

| 项目 | 客户端发包函数 | 服务端入口 |
|------|---------------|-----------|
| 近战 `CLOSE_RANGE_ATTACK = 44 (0x2C)` | `TryDoingMeleeAttack` **0x950921**（另 `TryDoingNormalAttack` **0x95719B** 也发 44） | `CloseRangeDamageHandler` |
| 远程 `RANGED_ATTACK = 45 (0x2D)` | `TryDoingShootAttack` **0x9537D5** | `RangedAttackHandler` |
| 魔法 `MAGIC_ATTACK = 46 (0x2E)` | `TryDoingMagicAttack` **0x95571F** | `MagicDamageHandler` |
| 触碰怪物 `TOUCH_MONSTER_ATTACK = 47 (0x2F)` | `sub_95F135`（由 `CUserLocal::Update` **0x94A144** 在 `0x94B493` / `0x94B51A` 调用） | `TouchMonsterDamageHandler` |
| 召唤兽 | `CSummoned::TryDoingAttack` **0x7A5C99** | `SummonedAttackHandler` |

> 服务端广播侧 opcode 189（`BODY_ATTACK` / `SendOpcode.ENERGY_ATTACK`）对应旁观者
> `CUserRemote::OnBodyAttack`；触摸怪物的客户端发包 opcode 是 47（0x2F），不是 189。
> `TryDoingNormalAttack`（0x95719B）反汇编中 `COutPacket(44)` 在 `0x95773D`，它发送的是
> 44（0x2C）而不是 47，且 skill=0、B 字节=1、不写目标段，属于场景/普通动作攻击。

本次核对的客户端辅助函数：

| 地址 | 符号 / 作用 |
|------|-------------|
| `0x9537D5` | `CUserLocal::TryDoingShootAttack`，远程攻击发包（OutPacket 45） |
| `0x950921` | `CUserLocal::TryDoingMeleeAttack`，近战攻击发包（OutPacket 44） |
| `0x95571F` | `CUserLocal::TryDoingMagicAttack`，魔法攻击发包（OutPacket 46） |
| `0x95719B` | `CUserLocal::TryDoingNormalAttack`，OutPacket 44（skill=0，B=1，无目标段） |
| `sub_95F135` | 触摸怪物攻击发包（OutPacket 47 / 0x2F，位于 `0x95F620` 的 `push 2Fh`） |
| `0x94A144` | `CUserLocal::Update`，在 `0x94B493` / `0x94B51A` 调用 `sub_95F135`（BodyPressure 21101003 等） |
| `sub_96B3FB` | Meso Explosion (4211006) 发包（OutPacket 44） |
| `0x9696A2` | `CUserLocal::DoActiveSkill_ShootAttack`（调用 Shoot 发包） |
| `0x969A57` | `CUserLocal::DoActiveSkill_VehicleShootAttack` |
| `0x4FB08F` | `is_keydown_skill`，判断是否需要写 keydown/蓄力 int（16 个技能） |
| `0x75C017` | `sub_75C017(skill)`：返回 SKILLENTRY 的一个字段值（疑似 `+0x34`，语义未命名） |
| `0x7608E6` | `sub_7608E6(levelData)`：技能等级数据校验/哈希一类值（语义未命名） |
| `0x765066` | `get_attack_speed_degree`，返回值 clamp 到 2..10 |
| `0x766272` | `get_random_shoot_attack_action`，用速度档位 `[CUserLocal+0x4F8]` 选动作（要求 1..9） |
| `0x949B5D` | `CUserLocal::GetProperBulletPosition`，返回 USE 槽位并输出 USE/CASH 子弹信息 |
| `0x7667EE` / `0x76681D` | 判断技能是否跳过远程包里的 BulletItemId（详见 §3） |
| `0x949B52` | `CUserLocal::GetSecondaryStat`，返回 `CWvsContext + 0x2134` |
| `0x9579C3` | `sub_9579C3`，记录远程目标坐标/更新时间（写 `CUserLocal+0x2BB0` 等） |
| `0x9803AB` | `CUserRemote::OnAttack`，旁观者收包（目标段解码约在 `0x98051F` 起） |

> 客户端发包方向与服务端广播方向**不是同一个包的回环**：客户端→服务端带每目标 1 字节、
> 坐标、延迟、CRC 等完整数据；服务端→旁观者由 `PacketCreator.addAttackBody` 重新构造精简包。

---

## 2. 公共包头（四种攻击共用，F 字段按类型有无）

以 `TryDoingShootAttack`（0x95514B 起建包）、`TryDoingMeleeAttack`（0x952857 起）、
`TryDoingMagicAttack`（0x956D9A 起 `COutPacket(46)`）、`sub_95F135`（`push 2Fh` 于 `0x95F620`）反编译与反汇编对齐后的顺序为准：

```c
Encode1(*(get_field() + 0x134));                   // ① 平台标志（A）
Encode1((numAttacked << 4) | numDamage);           // ② numAttackedAndDamage（B）
Encode4(skillId);                                  // ③ 技能 id，无技能=0（C）
Encode4(skill ? sub_75C017(skill) : 0);            // ④ D：SKILLENTRY 派生值
Encode4(skill ? sub_7608E6(levelData) : 0);        // ⑤ E：技能等级数据派生值
if (keydown) Encode4(duration);                    // ⑥ F：仅 keydown/蓄力技能（4 字节）
Encode1(flags);                                    // ⑦ G：flags/display 字节（1 字节）
Encode2((facing << 15) | (action & 0x7FFF));       // ⑧ H：2 字节，facing + 动作
```

F 字段按攻击类型的差异：

| 攻击类型 | F 判定 | 说明 |
|----------|--------|------|
| CloseRange / Ranged | `is_keydown_skill`（0x4FB08F）16 个技能 | 含 BUFF/动作类 keydown 技能 |
| Magic | `TryDoingMagicAttack` 内硬编码 5 个技能 | BIG_BANG ×3 + Evan ICE/FIRE_BREATH |
| TouchMonster | **没有 F** | `sub_95F135` 在 G 之前不写 keydown int；B 固定 `(16 * 目标数) | 1`，每目标伤害段数=1 |

服务端 `AttackPacketDecoder.Decode` 对应读取（`attackType` 来自处理器覆写的 `AttackType`）：

```csharp
p.readByte();                                  // ① 平台标志
ret.numAttackedAndDamage = p.ReadSByte();      // ②
ret.numAttacked = (numAttackedAndDamage >> 4) & 0xF;
ret.numDamage  = numAttackedAndDamage & 0xF;
var skillId = p.readInt();                     // ③ 技能 id（旧文档误记为 nAction）
p.skip(8);                                     // ④ D + ⑤ E，共 8 字节
var hasKeydown = attackType switch
{
    AttackPacketType.Magic => SkillIds.IsMagicKeydownSkill(skillId),
    AttackPacketType.TouchMonster => false,
    _ => SkillIds.IsKeydownSkill(skillId)
};
ret.charge = hasKeydown ? p.readInt() : 0;     // ⑥ F
ret.display = p.ReadSByte();                   // ⑦ G
ret.direction = p.ReadSByte();                 // ⑧ H 低字节
ret.stance = p.ReadSByte();                    // ⑧ H 高字节
```

要点：

- **① A** 在各发包函数中均为 `Encode1(*(get_field() + 0x134))`（反编译有时显示十进制 `308`，
  即 `0x134`；已由 `0x950c53` / `0x952868` / `0x955159` / `0x956dab` / `0x95f629` 的 `get_field` 调用与
  `[eax+134h]` 证实在 Melee/Shoot/Magic/Touch/NormalAttack 中一致）。服务端只读取一个字节丢弃。
- **③ 是 skillId**，不是动作 id；④ D、⑤ E 是客户端写入的两个派生 int，服务端不使用，`skip(8)` 精确跳过。
- **⑥ F 的位置**在 D/E 之后、G 之前。旧实现先读 charge 再 `skip(8)`，实际读到的是 D 而不是 F；
  且不在旧列表中的 keydown 技能会少读 F 导致后续整体错位。
- **⑦ G** 在 Shoot 包中是位打包 flags `v201` 等；在服务端被原样保存到 `AttackInfo.display`。
- **⑧ H** 是客户端 `Encode2` 的 16 位值：高 1 位为 facing，低 15 位为 action。服务端拆成
  `direction=(byte)(H & 0xFF)`、`stance=(byte)(H >> 8)`；广播时按低字节→高字节写回，
  恢复原始 16 位，不能单独修改任意一个字节。

### 2.1 `is_keydown_skill`（0x4FB08F）——完整 16 个技能

`TryDoingMeleeAttack` 与 `TryDoingShootAttack` 判断 F 时使用完整的 16 个技能：

| 技能常量 | id | 客户端立即数 |
|----------|----|--------------|
| `Brawler.CORKSCREW_BLOW` | 5101004 | `0x4DD5CC` |
| `Gunslinger.GRENADE` | 5201002 | `0x4F5C6A` |
| `Corsair.RAPID_FIRE` | 5221004 | `0x4FAA8C` |
| `WindArcher.HURRICANE` | 13111002 | `0xC80EDA` |
| `NightWalker.POISON_BOMB` | 14111006 | `0xD7511E` |
| `ThunderBreaker.CORKSCREW_BLOW` | 15101003 | `0xE66C4B` |
| `Evan.ICE_BREATH` | 22121000 | 十进制字面量 |
| `Evan.FIRE_BREATH` | 22151001 | 十进制字面量 |
| `Hero.MONSTER_MAGNET` | 1121001 | 十进制字面量 |
| `Paladin.MONSTER_MAGNET` | 1221001 | 十进制字面量 |
| `DarkKnight.MONSTER_MAGNET` | 1321001 | 十进制字面量 |
| `FPArchMage.BIG_BANG` | 2121001 | 十进制字面量 |
| `ILArchMage.BIG_BANG` | 2221001 | 十进制字面量 |
| `Bishop.BIG_BANG` | 2321001 | 十进制字面量 |
| `Bowmaster.HURRICANE` | 3121004 | 十进制字面量 |
| `Marksman.PIERCING_ARROW` | 3221001 | 十进制字面量 |

> 旧文档 §2.1 把 `0x4DD5CC` 等即时值误读成 1009/1020 一类技能，现已按值反推修正；
> 旧服务端 charge 列表只包含其中 9 个，缺少 RAPID_FIRE、WindArcher.HURRICANE、
> 三个 MONSTER_MAGNET、Bowmaster.HURRICANE、Marksman.PIERCING_ARROW。

**不能用 `SkillTemplate.HasKeydown` 替代这两张硬编码表**：`SkillTemplate.HasKeydown` 来自 WZ 的
`keydown/$existed` 节点，只用于服务端技能冷却/间隔判断（`Skill.IgnoreGlobalCheck` /
`IgnoreIntervalCheck`），与发包时是否额外写 F 的客户端硬编码判断不是同一概念。仓库当前 WZ 资源里
带 `keydown` 节点的技能只有 11 个（缺少 `MONSTER_MAGNET` ×3 和 Evan `ICE_BREATH` / `FIRE_BREATH`，
且没有 2212/2215 的技能 XML）。若按 WZ 判断，这 5 个技能会被少读 4 字节导致后续字段全部错位，
因此 `SkillIds.IsKeydownSkill` / `SkillIds.IsMagicKeydownSkill` 必须保留显式列表
（`src/Application.Shared/Constants/Skill/SkillIds.cs`，原放在 `AbstractDealDamageHandler`，后集中到 `SkillIds`）。

### 2.2 `TryDoingMagicAttack`（0x95571F）的 F 字段特例

魔法发送函数只对以下 5 个技能写 F：

- `FPArchMage.BIG_BANG` (2121001)
- `ILArchMage.BIG_BANG` (2221001)
- `Bishop.BIG_BANG` (2321001)
- `Evan.ICE_BREATH` (22121000)
- `Evan.FIRE_BREATH` (22151001)

因此服务端用 `attackType switch { Magic => SkillIds.IsMagicKeydownSkill, TouchMonster => false, _ => SkillIds.IsKeydownSkill }`
判断是否读取 F。`MagicDamageHandler` / `PacketCreator.magicAttack` 末尾广播 `charge` 时也按
`SkillIds.IsMagicKeydownSkill(attack.skill)` 判断，该值现在也是客户端真实的 F，而不是 D。

### 2.2.1 2301002（Cleric Heal）同时发送 0x5B SPECIAL_MOVE 与 0x2E MAGIC_ATTACK

2301002 是特殊的双包技能：`DoActiveSkill`（0x966F7A）在 `0x967E33` 进入
`CUserLocal::DoActiveSkill_Heal`（0x96A69D）。该函数先构造并发送 `COutPacket(91)`（0x5B，内容为
`update_time(4)+skillId(4)+skillLevel(1)+partyBitmap(1)+padding(2)`），设置 pending
`CWvsContext+0x20A4/+0x20A8` 并 `SendPacket`；随后立即调用 `TryDoingMagicAttack`（0x95571F）发送
`COutPacket(46)`（0x2E，服务端 `RecvOpcode.MAGIC_ATTACK`）。`TryDoingMagicAttack` 内不检查
`CanSendExclRequest` 的 pending 标志，所以同一帧会连续发出两个包，顺序固定为 0x5B → 0x2E。

Heal 的 0x2E 与其他魔法技能的区别：

- `TryDoingMagicAttack` 对 2301002 的选择逻辑：坐姿 `(stance & 0xFFFFFFFE)==18`、`GetOneTimeAction() > -1`、
  游泳时在梯/绳上、随机动作不可用时返回 0；2301002 在 `!v20[68]` 的平台/离地检查中作为特例跳过。
- 目标查找使用 Heal 专用矩形：`sub_94BEBB(levelData)` 的范围矩形按 `dbl_AF82C8` 缩放后调用
  `sub_678760(&v224, v200, v212)`，不同于普通魔法技能的 `CMobPool::FindHitMobInRect`。
- `HitMobInRect == 0` 时仍会进入 `LABEL_200` 继续构造并发送 0x2E（无目标段，B 的目标数高半字节为 0）；
  服务端 `AttackPacketDecoder` 的 Magic 解码支持 `numAttacked == 0`，`AttackDamageValidator` 已内置
  2301002 最大伤害公式（`speed=7`）。
- `DoActiveSkill_Heal` 在 `TryDoingMagicAttack` 返回 0 时，按 `IsActionAppointed` 补随机 appointed action
  和 `PrepareActionLayer`，只影响本地动作动画。

服务端完整触发条件、双包映射与当前处理缺陷（内置 CD 冲突、`ApplyAttackSkill` 空分支 `return false`）
记录在 `docs/ida/CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md` §3.3、§3.4、§4.5。

### 2.3 Shoot 包 G 字节（display）位图

`TryDoingShootAttack` 中：

```c
flags = 2 * (v208 | (2 * (a4 | (2 * (v201 | (8 * (v198 | (2 * v210))))))));
```

即 `flags = (v208 << 1) | (a4 << 2) | (v201 << 3) | (v198 << 6) | (v210 << 7)`（变量名按 `TryDoingShootAttack` 反编译；展开见 §2.3.1）：

| 位 | 来源 | 语义 / 已确认程度 |
|----|------|------------------|
| bit0、bit4、bit5 | 固定 0 | 已确认 |
| bit1 | `v208`：`SecondaryStat` 的 `+0x2B8` 的 `_ZtlSecureFuse` 结果 `!= 0`（反编译记作 `v208`，`var_B0`；0x953af0 起） | **SOULARROW**（`sub_781D0E` 的 bit16 `dword_BEFE60` 写入 `+0x2B8/+0x2C0`，已确认）。置位时 0x953b7a `cmp [ebp+var_B0],0` 为真，跳过 `GetProperBulletPosition`（L/M/v206 保持 0；`sub_7667EE(skill)` 同样跳过），但 O 是否写仍只看 `v198` |
| bit2 | 参数 `a4`（`arg_C` 槽；反编译里的 `a4 = a6` 循环计数在其覆盖前使用） | 调用方传入的 int，正常为 0（0x953d6a 若 `arg_C != 0` 则把 `arg_8` 清 0，对应 `StartXOffset = a3` 为 0） |
| bit3 | `v201`：`SecondaryStat` `+0x42C` 的 `_ZtlSecureFuse` 结果 `!= 0`（0x953b2e–0x953b51 写入 `var_D8`） | **SHADOWPARTNER**（客户端掩码位 26：`sub_790AF4` 用 `sub_873B8C(0x1A)` 初始化 `dword_BEFDD0`，`sub_788156` 的 bit26 分支写入 `+0x42C/+0x434`；服务端 `BuffStat.SHADOWPARTNER = 26` 一致）。`skill==14101006`（NightWalker VAMPIRE，`0xD72A0E`）时强制 0；为真且 skill != 4121003（NightLord TAUNT）时射击起点 x 偏移 ±30（分身第二击偏移） |
| bit6 | `v198`：`SecondaryStat` `+0x654` 的 `_ZtlSecureFuse` 结果 `!= 0`（0x953b1c–0x953b35 写入 `var_E4`） | **SHADOW_CLAW**（客户端掩码位 40：`sub_790D94` 用 `sub_873B8C(0x28)` 初始化 `dword_BEFD40`，`sub_788156` 的 bit40 分支写入 `+0x654/+0x65C`；服务端 `BuffStat.SHADOW_CLAW = 40` 一致）。**控制是否写 O（BulletItemId，4 字节）**，也控制 `HandleCtrlKeyDown` / `DoActiveSkill_ShootAttack` 是否在无子弹时放行射击。置位时**不**跳过 `GetProperBulletPosition`（跳过它的条件是 `v208` = SOULARROW，见下），所以 O 写的是 `GetProperBulletPosition` 找到的 USE 槽子弹 itemId。不是“客户端按背包里有没有飞镖”自行计算的 |
| bit7 | `v210`：SecondaryStat `+0x9C4` 的 `TSecType<long> != 0`（0x953b5f 起写入 `var_A4`） | **SPARK**（客户端掩码位 61：`sub_791184` 用 `sub_873B8C(0x3D)` 初始化 `dword_BEFC10`，`sub_781D0E` 的 bit61 分支经 `sub_7879DC` 写入 `+0x9C4/+0x9CC`；服务端 `BuffStat.SPARK = 61` 一致）。发包后若为真、skill != SPARK 且命中目标，调用 `sub_9579C3` 记录目标与更新时间 |

服务端 `ret.display` 保存这个字节；判断条件用 `(display & 0x40) != 0`（bit6）。
旧服务端把“是否写 O”硬编码成 4 个技能名，与客户端条件不等价。

### 2.3.1 bit6 (`v198`) 的来源与“飞侠普攻不带 BulletItemId”问题（复核，v83）

> 复核请求（2026-12-19）：飞侠普攻走 RangedAttack 时应带 BulletItemId，但服务端 `(display & 0x40)` 未通过。
> IDA `` `Angel.i64 ``（v83，基址 `0x400000`）重新核对 `TryDoingShootAttack`（0x9537D5）的 G 字节位序、bit6 的
> 赋值点，以及 O 字段的写入条件。

`TryDoingShootAttack` 实际构造 G 字节的指令（0x955228–0x955254）与栈槽/反编译变量对应：

```
955228 xor  eax, eax
95522a mov  al, byte ptr [ebp+var_A4]   ; v210 = fuse(0x9C4) != 0
955230 shl  al, 1
955232 or   al, byte ptr [ebp+var_E4]   ; v198 = fuse(0x654) != 0  (SHADOW_CLAW)
95523b shl  al, 3
95523e or   al, byte ptr [ebp+var_D8]   ; v201 = fuse(0x42C) != 0  (VAMPIRE 强制 0)
955244 shl  al, 1
955246 or   al, byte ptr [ebp+arg_C]    ; 参数 a4 (调用方传 0)
955249 shl  al, 1
95524b or   al, byte ptr [ebp+var_B0]   ; v208 = fuse(0x2B8) != 0  (SOULARROW)
955251 shl  al, 1
955254 call Encode1
```

展开：`al = (((((v210<<1 | v198)<<3 | v201)<<1 | a4)<<1 | v208)<<1)`
= `(v208<<1) | (a4<<2) | (v201<<3) | (v198<<6) | (v210<<7)`，与反编译公式
`2 * (v208 | 2*(a4 | 2*(v201 | 8*(v198 | 2*v210))))` 一致。

| 位 | 反编译变量 | 栈槽 | 来源 |
|---|---|---|---|
| bit1 | `v208` | `var_B0` | `SecondaryStat+0x2B8` 的 `_ZtlSecureFuse != 0` → **SOULARROW** |
| bit2 | `a4` | `arg_C` | 函数第 3 个参数（调用方传 0） |
| bit3 | `v201` | `var_D8` | `SecondaryStat+0x42C` 的 `_ZtlSecureFuse != 0`，`skill==14101006`（VAMPIRE）时强制 0 |
| bit6 | `v198` | `var_E4` | `SecondaryStat+0x654` 的 `_ZtlSecureFuse != 0` → **SHADOW_CLAW**（掩码位 40） |
| bit7 | `v210` | `var_A4` | `SecondaryStat+0x9C4` 的 `_ZtlSecureFuse != 0` |

> 早期笔记把 `var_B0`（`v208`）与 `var_E4`（`v198`）弄反，并把 `arg_C` 误记为 bit4；以上表格以
> 指令展开为准。

`GetProperBulletPosition` 是否执行（0x953b7a–0x953bd7）：

```
953b7a cmp [ebp+var_B0], 0        ; v208 = SecondaryStat+0x2B8 != 0（SOULARROW）
953b9e jnz 0x953bdd               ; SOULARROW 生效 → 跳过
953ba3 call sub_7667EE(skill)     ; 跳过表技能 → 跳过
953bab jnz 0x953bdd
953bca call GetProperBulletPosition(..., &v206 /*USE itemId*/, &v194 /*CASH pos*/, &v203 /*CASH itemId*/)
```

O 字段写入条件（0x9552c0–0x9552df）：

```
9552c0 cmp [ebp+var_E4], 0        ; v198 = SecondaryStat+0x654 != 0  → 即 display bit6 (0x40) = SHADOW_CLAW
9552c4 jz  0x9552e4               ; 未置位 → 不写 O
9552c9 push skill; call sub_7667EE(skill)
9552d3 pop ecx
9552d4 jnz 0x9552e4               ; 跳过技 → 不写 O
9552d6 push [ebp+var_C4]          ; v206 = GetProperBulletPosition 的 *a4 输出（USE 槽子弹 itemId）
9552df call Encode4               ; O: BulletItemId
```

- **`0x654` = SHADOW_CLAW**：客户端掩码 `dword_BEFD40` 由 `sub_790D94` 用 `sub_873B8C(0x28)`（位 40）初始化；
  `sub_788156`（`Init@CUserRemote` 解码远程临时状态）在 `dword_BEFD40` 分支**只**把 `Decode4` 的结果（`encodeId`）写入 `+0x65C`，不读也不写 `+0x654`（0x78856b–0x78859b）；
  `sub_781D0E`（`CWvsContext::OnTemporaryStatSet` 0xA20313）的同一掩码分支用 `sub_78723E`（Decode2 值）写同一字段。
  服务端 `BuffStat.SHADOW_CLAW = 40`（`BuffPackets.ClientFieldOrder` 第 40 项）与此一致。
- **`v198` = SHADOW_CLAW 生效**（`+0x654` 的 fuse 值 `!= 0`，与掩码是否置位等价的前提是服务端下发了非 0 值，见下）。
  写入 O 的条件精确说是：`v198 && !sub_7667EE(skill)`——即 SHADOW_CLAW 生效且技能不在跳过表时，客户端写 O =
  `v206`，也就是 `GetProperBulletPosition` 找到的 **USE 槽子弹 itemId**（不是“新物品”，是当前装备/背包里会被消耗的那枚飞镖）。
- 但 `v206` 只有在 `GetProperBulletPosition` 执行后才是真实 itemId；后者是否执行取决于 **`v208` = SOULARROW**
  （以及 `!sub_7667EE(skill)`），与 `v198`/SHADOW_CLAW 无关：
  - SHADOW_CLAW 生效、SOULARROW 未生效、技能不在跳过表：函数执行 → L=USE 槽位、M=CASH 槽位、**O=真实 bullet itemId**。
    这正是“开启 SHADOW_CLAW 消耗（影子）飞镖的远程攻击”所带的 O。
  - SHADOW_CLAW 生效、SOULARROW 也生效（或技能在跳过表）：函数被跳过，L/M/v206 均为 0；若技能不在跳过表，
    O 仍按 `v198` 写出但值为 0；若在跳过表则连 O 都不写。
  - SHADOW_CLAW 未生效（含飞侠普攻）：`v198=0`，不写 O；L/M 由 `GetProperBulletPosition` 正常给出（除非 SOULARROW/跳过表）。
- 实践提醒：服务端 `StatEffect` 对 `NightLord.SHADOW_STARS` 设 `statups[BuffStat.SHADOW_CLAW] = 0`，而客户端本地
  解码（`sub_781D0E`）用 `Decode2` 读到的就是 `EffectBuff.Value`，即自身上报时 `0x654` 的 fuse 值为 0、`v198` 恒假。
  旁观者路径 `sub_788156` 的 `dword_BEFD40` 分支（0x78856b–0x78859b）只 `Decode4` 一个 `encodeId`（写入 `+0x65C`，
  0x788583 `test al, al; jz` 判断 key 是否已排序），不读值，`+0x654` 保持 0，因此旁观者也视为未开启。
  于是以当前服务端下发的值，玩家自己开 SHADOW_CLAW 打远程时 display bit6 仍为 0、不写 O（与飞侠普攻相同，走 `GetProperBulletItem` 推断）。
- 补充（`v206` 的源头与 `CalcDamage::PDamage`）：`v206` 即 USE 槽子弹 itemId，除作为 O 写出外，还作为
  `CalcDamage::PDamage` 的一个 `void*` 槽位参数（`TryDoingShootAttack` 内 0x954cf0 调用，位于 `v206`(var_C4)、
  `v240` 技能、`v201` 影子分身、随机 shoot action 之间），用于本次射击的伤害计算。
  SHADOW_STARS（4121006，客户端常量 `0x3EE1AE`）不在 `sub_7667EE` 跳过表中（`sub_76681D` 之后只额外比较
  `0x3EE1AE` → `sub_C7E7CD` 0xC7E7CD → `word_D72A0E` 0xD72A0E），所以 SHADOW_CLAW 生效时，只要 SOULARROW 没开，
  普攻或任何投掷技能的 O 里都会带上当前 USE 槽飞镖 itemId（“影子飞镖”仍按玩家当前持有的飞镖类型结算）。
  因此 O 更准确地说是“本次射击被 GetProperBulletPosition 选中的飞镖 itemId 上报”，而不是单独一份 SHADOW_CLAW 消耗品。
- 补充：`sub_76681D`(0x76681D) / `sub_7667EE`(0x7667EE) 的 12 个技能集合经复核与文档 ^§3.2^ 一致
  （`0x406849`/`0x4E23EA`/`0xA9634B`/`0xE6935E` 等立即数换算后与技能表一致）；`skill == 0` 不在跳过表中。
- **结论**：`(display & 0x40)` 对应 `v198`（SHADOW_CLAW）本身没问题，`display` 读取也没问题；飞侠普攻（无 SHADOW_CLAW）
  客户端不写 O，`BulletPosition <= 0` 时服务端 `GetProperBulletItem` 推断是对的。只有在 SHADOW_CLAW 生效且
  SOULARROW 未生效时，客户端才会在 O 里带上真实 bullet itemId；此时 `display & 0x40` 为真、服务端读 O，
  但服务端 `GetBulletItem` 的 `BulletPosition > 0` 分支会比 `item.getItemId() != BulletItemId`，客户端这两者是同一次
  `GetProperBulletPosition` 的产物，通常一致。当前服务端 SHADOW_CLAW 值为 0 的话，该路径不会在自身客户端出现。

---

## 3. 远程包（Shoot）的附加字段与 `AttackRangedInfo`

公共包头 ⑧ H 之后，`TryDoingShootAttack` 依次写：

```c
Encode1(v199);                             // I：攻击速度档位 [CUserLocal+0x4F8]，1..9
Encode1(attack_speed_degree);              // J：get_attack_speed_degree()，2..10
Encode4(v236);                             // K：get_update_time()
Encode2(ProperBulletPosition);             // L：USE 栏子弹槽位（GetProperBulletPosition 返回值）
Encode2(v194);                             // M：CASH 栏子弹槽位（GetProperBulletPosition 的 *a5）
Encode1(a3);                               // N：射击起点横向偏移
if (v198 && !sub_7667EE(skill))            // v198 = fuse(SecondaryStat+0x654) != 0 = display bit6 (SHADOW_CLAW)
    Encode4(v206);                         // O：USE 栏子弹 itemId（GetProperBulletPosition 的 *a4）；
                                           //    v206 仅当 !SOULARROW && !sub_7667EE(skill) 时由 GetProperBulletPosition 写入，
                                           //    否则保持 0（写出的 O 为 0）；SHADOW_CLAW 本身不会跳过该函数
```

随后进入目标段（§5）和包尾（§6）。

服务端 `AttackRangedInfo`（`src/Application.Core/Game/Gameplay/AttackRangedInfo.cs`）字段对应：

| 服务端属性 | 客户端序 | 宽度 | 说明 |
|------------|---------|------|------|
| `AttackSpeedTier` (byte) | I | 1 | `[CUserLocal+0x4F8]`，`get_random_shoot_attack_action` 使用（1..9） |
| `AttackSpeedDegree` (sbyte) | J | 1 | `get_attack_speed_degree()`，赋给 `AttackInfo.speed` |
| `UpdateTime` (int) | K | 4 | `get_update_time()` |
| `BulletPosition` (short) | L | 2 | USE 栏子弹槽位，无/特殊技能=0 |
| `CashBulletPosition` (short) | M | 2 | CASH 栏子弹槽位 |
| `StartXOffset` (byte) | N | 1 | 横向起点偏移 `a3` |
| `BulletItemId` (int?) | O | 4 可选 | 仅 `HasBulletItemId(display, skillId)` 为真时读取 |

### 3.1 修复前的问题

旧 `parseDamage` 的 ranged 分支：

```csharp
p.readByte();                                           // I -> 丢弃
ret.speed = p.ReadSByte();                              // J -> 正确
p.readByte();                                           // K 第 1 字节
ret.rangedirection = p.ReadSByte();                     // K 第 2 字节（误当 rangedirection）
p.skip(7);                                              // K 第 3、4 字节 + L + M + N
if (skill in 4 个技能) p.skip(4);                       // 旧 O 条件
```

错误点：

1. `ret.rangedirection` 实际是 `update_time` 的第 2 字节，不是方向字段；
2. `RangedAttackHandler` 又把这个垃圾值当 `stance` 传给 4 个技能（HURRICANE / PIERCING_ARROW /
   RAPID_FIRE / WindArcher.HURRICANE），导致旁观者这些技能收到的 16 位 action/facing 错误；
3. O 的条件应取决于 `display` bit6（SHADOW_CLAW）且 skill 不在 `sub_7667EE` 列表中，不是固定 4 个技能；
   旧逻辑对其它 display bit6 置位（且不跳过 O）的技能会少读/错位 4 字节。

### 3.2 O 字段跳过技能（`sub_7667EE` / `sub_76681D`，共 12 个）

以下技能即使在 `display bit6=1` 时也不会写 O：

- `Hermit.SHADOW_MESO` (4111004)
- `WindArcher.STORM_BREAK` (13101005)
- `NightWalker.VAMPIRE` (14101006)
- `DawnWarrior.SOUL_BLADE` (11101004)
- `ThunderBreaker.SPARK` (15111006)
- `ThunderBreaker.SHARK_WAVE` (15111007)
- `NightLord.TAUNT` (4121003)
- `Shadower.TAUNT` (4221003)
- `Buccaneer.ENERGY_ORB` (5121002)
- `Aran.COMBO_SMASH` (21100004)
- `Aran.COMBO_FENRIR` (21110004)
- `Aran.COMBO_TEMPEST` (21120006)

`SkillIds.IsProjectileSkillIgnoringBulletItem` 与 `AttackRangedInfo.HasBulletItemId` 对应实现
（技能表集中在 `SkillIds`，显示位 bit6 判断保留在 `AttackRangedInfo`）。

### 3.3 bullet 位置细节（`GetProperBulletPosition`，0x949B5D）

- 返回值 → L（USE 栏槽位）；
- `*a4` → O 的 `v206`（USE 栏子弹的 itemId；仅 `v198`(SHADOW_CLAW) 为真且技能不在跳过表时才写入包）；
- `*a5` → M 的 `v194`（CASH 栏槽位）；
- `*a6` → CASH 子弹 itemId（客户端内部使用，不写入包）；
- 当 SOULARROW（`v208`，SecondaryStat+0x2B8，`var_B0`；0x953b7a `cmp [ebp+var_B0],0`）为真时，或 `sub_7667EE(skill)` 为真时，不调用该函数，`ProperBulletPosition`/`v194`/`v206`/`v203` 保持初始值 0。
  注：SHADOW_CLAW（`v198`，SecondaryStat+0x654）为真**不会**跳过该函数，它只控制 O 是否写入（见 §2.3.1）。

---

## 4. H 之后的 I/J/K 字段（Melee / Magic / TouchMonster）

除 Ranged（§3）外，其余三种类型在 H 后都写 3 个字段（6 字节），服务端统一由
`AttackPacketDecoder.Decode` 读取：

```csharp
p.readByte();              // I：攻击速度档位 [CUserLocal+0x4F8]（原样丢弃）
ret.speed = p.ReadSByte(); // J：速度值（Ranged 为 get_attack_speed_degree）
p.skip(4);                 // K：get_update_time()
```

客户端实测：

- **Melee（0x950921）**：H 之后依次 `Encode1([CUserLocal+0x4F8])`、`Encode1(get_attack_speed_degree)`、
  `Encode4(var_3C)`；服务端 `readByte + ReadSByte + skip(4)` 与之对齐，`ret.speed` 来自
  `get_attack_speed_degree`（已由 0x951024 处 `var_8C` 证实）。
- **Magic（0x95571F）**：G 写 `Encode1(0)`；H 之后依次 `Encode1(v202 = this[318] = [CUserLocal+0x4F8])`、
  `Encode1(v211 | (16 * a3))`（`v211 = clamp(fuse+6, 0..12)`，`a3` 来自调用参数/高半字节）、
  `Encode4(v237 = get_update_time())`。服务端继续把它按 `sbyte` 读入 `ret.speed`，广播行为保持不变。
- **TouchMonster（`sub_95F135`，0x2F）**：H 之后依次 `Encode1([CUserLocal+0x4F8])`、
  `Encode1(0)`（J 固定写 0，0x95f6f2 压入清零的 ebx）、`Encode4(get_update_time())`。它没有 F 字段，
  B 固定为 `(16 * 目标数) | 1`（每目标 1 段伤害）；G 写 0（0x95f6d2 压入 ebx=0），
  H 为 `Encode2(([CUserLocal+0x570] & 1) << 15)`（低 15 位 action 为 0，只保留 facing 位）；
  服务端按低/high 字节拆成 `direction=0`、`stance=facing<<7`，读入 `ret.speed = 0`。

---

## 5. 每目标段与 Meso Explosion

`TryDoingMeleeAttack`（0x9529D3 起）、`TryDoingShootAttack`（0x9552F8 起）、
`TryDoingMagicAttack`（0x956F11 起）以及 TouchMonster `sub_95F135` 结构一致：

```c
Encode4(oid);                                  // 怪物 oid
Encode1(target[1]);                            // 受击动作编号
Encode1((flag1 << 7) | (currentAction & 0x7F));
Encode1(target[3]);                            // 当前动作索引
Encode1((flag2 << 7) | mobField & 0x7F);
Encode2(curPos.x);  Encode2(curPos.y);         // 当前位置（2 short）
Encode2(prevPos.x); Encode2(prevPos.y);        // 上一位置（2 short）
Encode2(delay);                                // 受击动画延迟
Encode4(damage[0]); ...                        // numDamage 行纯伤害（无 bit31）
Encode4(crc);                                  // 4 字节 CRC（sub_6711AC(mob) 模板 CRC32）
```

服务端 `AttackPacketDecoder.DecodeTargets` 已对齐：

```csharp
int oid = p.readInt();
p.skip(4);                       // 受击动作等 4 字节
p.readPos();                     // curPos.x/y
p.readPos();                     // prevPos.x/y
short delay = p.readShort();     // target[+0x10] 延迟（[edi+0x10h] / 0x952afa）
for (int j = 0; j < ret.numDamage; j++) { DamageLine.Decode(p.readInt()); ... }
p.skip(4);                       // 每目标段末尾 CRC
```

旧文档 §3.1 标为“待核实”的 ⑥⑨ 顺序已确认：客户端在 4 字节动作字段后写 4 个 short 坐标、
再写 1 个 short 延迟，服务端 `readPos ×2 + readShort` 正好对应；`delay` 取
`target[+0x10]`，不是 `mob[8]`。旧服务端末尾那段全 `||` 恒真条件（`ret.skill != RAPID_FIRE ||
...`）已清理成无条件 `p.skip(4)`。

**Meso Explosion（4211006，客户端 `sub_96B3FB`）** 是唯一例外：同样先写公共包头 A~H 和 I/J/K（6 字节），
目标段是 `oid int + 4 字节动作 + 4 个 short 坐标 + Encode1(行数)`（没有 delay，行数位置不同于标准段），
随后 `numDamageC` 个伤害 int + CRC；目标段之后依次 `Encode2(char.x)/Encode2(char.y)`、
`Encode1(explodedMesoCount)`、逐枚 `Encode4(mesoOid) + Encode1(byte)`、`Encode2(attackDelay)`。
服务端 `AttackPacketDecoder.DecodeMesoExplosionTargets` 在公共 I/J/K 之后直接按此读取
（不再需要旧 `parseMesoExplosion` 的 `skip(6)`）；旧 `skip(4)` 实际是 char.x/y，现在存入
`AttackInfo.AttackerPosition`。Meso 伤害行的免疫/上限重写由 `AttackDamageValidator.Validate` 的独立分支处理。

**伤害位**：客户端发包不写暴击位（bit31），`AttackPacketDecoder` 先用 `DamageLine.Decode` 还原补丁客户端
可能写入的 bit31 并保存原始伤害；随后 `AttackDamageValidator.Validate` 按职业/技能公式推算最大伤害、
推断暴击、执行 Autoban 与免疫重写。详见
`docs/ida/CUserRemote_OnAttack_暴击伤害编码_分析与实现.md`。

---

## 6. 包尾

目标循环之后：

| 包类型 | 客户端包尾 | 服务端实现 |
|--------|-----------|-----------|
| Ranged（Shoot） | `Encode2(char.x)`、`Encode2(char.y)`、`Encode2(v222)`、`Encode2(v223)`；`v223 = char.y - 28`，`v222` 按技能有 x 偏移；若 `skill == 15111006`（SPARK）再 `Encode4(*(CUserLocal+0x2BB0))` | `AttackRangedInfo.ReadTail(p, attack)`：char.x/y 存入 `attack.AttackerPosition`，`ShotOrigin` 保存 v222/v223；SPARK 额外读 4 字节 `SparkUpdateTime` |
| CloseRange（Melee） | `Encode2(char.x)`、`Encode2(char.y)`；若 `skill == 14111006`（POISON_BOMB）且客户端 `StringW != 0` 再写 2 个 short 目标坐标 | `DecodeTail` 总是读取 char.x/y 到 `AttackerPosition`；POISON_BOMB 分支按剩余 `p.available() >= 4` 读取 `position` 两个 short（服务端看不到 StringW，用剩余字节判断） |
| Magic | `Encode2(char.x)`、`Encode2(char.y)`；若 `[CUserLocal+0x1F30] != 0`（`this[1996]`）再写 2 个 short 目标坐标 | `DecodeTail` 总是读取 char.x/y 到 `AttackerPosition`；按 `p.available() >= 4` 读取 `position` 两个 short（`TryDoingMagicAttack` 尾声 `v163[1996]` 分支） |

**2026-12-19 IDA 复核（`available()` 判据的安全性）**：

- `CUserLocal::TryDoingMagicAttack`（0x95571F）0x95708b–0x95710a：先 `Encode2(char.x)`、`Encode2(char.y)`，随后
  `0x9570bf mov eax,[edi+1F30h]; test; jz 0x9570fd` —— 仅当 `[CUserLocal+0x1F30]` 非空时调用
  `0x9570db`/`0x9570f8` 两次 `Encode2` 写目标坐标，紧接着 `SendPacket`。两个 `virtual` 调用经 vtable `[eax+10h]`
  取同一 `GetPosition()` 对象（同 Ubah/pos 类上下文），两次都读 `*(vptr)`（x），故是同一对象的 x/y（与 `OnAttack`
  解码侧 `Encode2(x)` 后两个 `Decode2` 的读法一致；需要确认第二次是否应为 `+4`（y）偏移——当前反编译显示两侧都
  取 `[eax]`，若客户端确实两次写 x，广播侧坐标会错位，需实机封包采样最终确认）。
- `CUserLocal::TryDoingMeleeAttack`（0x950921）0x952b58–0x952bd5：目标段之后 `Encode2(char.x)`、`Encode2(char.y)`；
  `cmp [ebp+var_10], word_D7511E`（14111006 POISON_BOMB）且 `arg_18 != 0`（`StringW`）时才额外 `Encode2/Encode2`，
  与文档 §6 一致（`arg_18` 来源为 `StringPool::GetStringW(0xAFD)`，0x952cb8–0x952cc3）。
- `CUserLocal::TryDoingNormalAttack`（0x95719B）正反汇编：`COutPacket(44)`（0x95773d）→ A→B=1→C=D=E=0→G=0→
  `Encode2(([CUserLocal+0x696]<<15)|action)`（0x9577a6，`var_24`=方向位、action 来自寄存器）→ I=`[CUserLocal+0x4F8]`
  （0x9577b1）→ J=`attack_speed_degree`（0x9577b6）→ K=`get_update_time()`（0x9577c1）→ `Encode2(char.x)`（0x9577dd）
  → `Encode2(char.y)`（0x9577f1）→ `SendPacket`；无目标段。服务端按 CloseRange 解 B=1（`numAttacked=0,numDamage=1`）
  时标准段循环不执行，`DecodeTail` 读 4 字节 char.x/y，与客户端一致。
- **服务端 `available()` 判据**：`PacketDecoder.Decode`（`src/Application.Shared/Net/Encryption/PacketDecoder.cs`）
  按 `MapleAESOFB.GetLengthFromPacketHeader(header)` 截取**精确长度**的 `byte[] packet` 再 `new ByteBufInPacket(packet)`，
  因此 `ReadableBytes` 不会包含粘包/填充，`p.available() >= 4` 等价于“客户端是否写了可选坐标”。该判据正确，但依赖
  `ByteBufInPacket` 只由该解码器按精确长度构造（benchmark / 测试构造时也需保持这一点）。
| TouchMonster | 仅 `Encode2(char.x)`、`Encode2(char.y)`，无其它尾字段 | `DecodeTail` 读取到 `AttackerPosition` |

`TryDoingNormalAttack`（0x95719B，OutPacket 44）是普通动作攻击：`0x957738` 处 `COutPacket(44)`，
依次写 A `[get_field+0x134]`、B=1（`numAttacked=0, numDamage=1`）、C/D/E 均为 0、G=0、
H=`Encode2(([CUserLocal+0x570]&1)<<15 | action)`（`0x9577a6`）、I=`[CUserLocal+0x4F8]`、
J=`get_attack_speed_degree`、K=`get_update_time()`，最后只有 `Encode2(char.x)/Encode2(char.y)`，
没有目标段；服务端按 CloseRange 解码时 `numAttacked=0`，正确消费 I/J/K 和角色坐标包尾。

SPARK（15111006）包尾额外 4 字节的来源：`TryDoingShootAttack` 在
`COutPacket::Encode4(v225, *(v6 + 2796))` 处读 `CUserLocal + 2796`（dword 下标 2796，即字节偏移
**`0x2BB0`**，反汇编 `0x95549E: push dword ptr [ebx+2BB0h]`）。`sub_9579C3` 此前在满足条件的
非 SPARK 远程射击后把 `get_update_time()` 写到 `+0x2BB0`（同时写 `+0x2BA0`、`+0x2BA8`、`+0x2BAC`）；
SPARK 发包时再用 `*(v6+2794)` / `*(v6+2795)`（`+0x2BA8` / `+0x2BAC`）推出包尾的 `v222` / `v223`。
旁观者收包侧（`CUserRemote::OnAttack` 的 opcode 187 分支 / `OnShootAttack`）没有对应的时间戳字段，
只有 `v54 = Decode2`、`v56 = Decode2` 两个坐标，所以服务端解析并保留 `SparkUpdateTime`，但不广播。

---

## 7. 服务端 → 旁观者：`CUserRemote::OnAttack`（0x9803AB）

服务端 `PacketCreator.addAttackBody(OutPacket p, AttackInfo attack, int projectile)` 写出的包与客户端解码逐字段对应：

```text
Decode1  numAttackedAndDamage          <- p.writeByte(attack.numAttackedAndDamage)
Decode1  level（存入 *(this+10976)）  <- p.writeByte(attack.Attacker.Level)
Decode1  skillLevel                     <- p.writeByte(attack.skilllevel)
if skillLevel > 0: Decode4 skill        <- p.writeInt(attack.skill)
Decode1  & 0x20 display                 <- p.writeByte(attack.display)
Decode2  H：bit15=facing, low15=action  <- p.writeByte(attack.direction); p.writeByte(attack.stance)
Decode1  speed（交给 SetAttackAction） <- p.writeByte(attack.speed)
Decode1  v61（武器精通档位 mastery）  <- p.writeByte(attack.MasteryTier)
Decode4  projectile                     <- p.writeInt(projectile)
目标循环：Decode4 oid + Decode1 + 4*numDamage（bit31=crit）
```

`direction`/`stance` 必须来自客户端原始 H 的高/低字节；**删除了 `rangedirection` 特判**，
所有远程技能统一传 `attack.stance`（配合 `attack.direction` 恢复 Encode2 原值）。

- **opcode 187（Ranged）额外字段**：`v54 = Decode2`、`v56 = Decode2`（共 4 字节）。
  `OnShootAttack` 中这两个值默认被忽略；只有 skill == SPARK（15111006）分支会把它们写入
  弹道起点的 `v219[1] / v219[2]`（对应发包侧包尾 `v222 / v223`），默认起点本来是射手自身
  `v217/v218`。`PacketCreator.rangedAttack(attack, projectile)` 现在统一写两个 short
  （`attack.RangedInfo?.ShotOrigin.X/Y ?? 0`），不再由处理器传 `originX/originY`，修复 SPARK 起点恒为 `(0,0)` 的问题。
- **魔法末尾 `v53 = Decode4`**：仅 2121001/2221001/2321001/22121000/22151001 读取；
  `PacketCreator.magicAttack(attack)` 仅在 `SkillIds.IsMagicKeydownSkill(attack.skill)` 为真时写
  `attack.charge`，与解码器读取 F 的条件一致。
- **四种广播 opcode 与方法**：`CloseRangeDamageHandler` → `closeRangeAttack(attack)`（opcode 186），
  `RangedAttackHandler` → `rangedAttack(attack, visProjectile)`（187），
  `MagicDamageHandler` → `magicAttack(attack)`（188），
  `TouchMonsterDamageHandler` → `BodyAttack(attack)`（opcode 189，对应旁观者 `OnBodyAttack`；
  客户端发包 opcode 为 47/0x2F，见 §1）。四个方法及 `addAttackBody` 都改为直接接收 `AttackInfo`。`
- **`v61` 残影档位（原固定 `0x0A`）**：`OnAttack` 对四种攻击都会读 v61 并传给各 `On*Attack`；
  `OnMeleeAttack` / `OnBodyAttack` 把它传给 `sub_936F34`，使用 `CUserLocal/CUserRemote+0x508`
  的武器残影名拼接 `Character/Afterimage/<武器残影名>/<v61>`（技能有专属残影时走
  `SKILLENTRY+0x8C` 路径），而 `OnShootAttack` / `OnMagicAttack` 的参数只声明未使用。
  **`v61` 已由发包侧证实为武器精通档位 mastery**：`TryDoingMeleeAttack`（`0x951045` → `0x95109e`）、
  `TryDoingNormalAttack`（`0x957443`）和 `TryDoingShootAttack`（`0x953d48`）先调用
  `sub_764795(CharacterData, weaponItemId, a3, skillId, ...)` 计算，再把返回值传给 `sub_936F34`；
  `sub_764795` 经 `sub_764AFE` 读取 `SKILLLEVELDATA` +292（WZ `mastery` 字段，+316 为 `x`），
  按武器类型/职业/精通技能返回 `0..10`（基础精通满级 10）或 `11..16`（Bow Expert / Marksman Boost /
  High Mastery 等），恰好对应 `Character.wz/Afterimage` 下的数字目录。
- **服务端实现**：`AttackMasteryResolver.Resolve(Player, skillId, isShoot)` 复刻 `sub_764795`
  （见 `AttackMasteryResolver.cs`），`SkillLevelData.Mastery` 绑定 WZ `mastery`（`SkillLevelData.cs`）；
  `AttackInfo.SetSkill` 之后写入 `MasteryTier`，`PacketCreator.addAttackBody` 改以
  `p.writeByte(attack.MasteryTier)` 发送，不再固定 `0x0A`。分支与客户端逐项对应：

  | 武器类型（`ItemId.GetWeaponType`） | 条件（`isShoot` = 客户端 a3） | `mastery` 来源 |
  |---|---|---|
  | 44 长枪/矛 | 远程仅限 `COMBO_SMASH/FENRIR/TEMPEST` | Aran 职业（`job/100==21 \|\| job==2000`）：`POLEARM_MASTERY` 与 `HIGH_MASTERY` 二选一（高级非 0 取高级）；否则 `Spearman.POLEARM_MASTERY` + `DarkKnight.BEHOLDER` |
  | 45 弓 | 必须远程 | 骑士团（`job/1000==1`）：`BOW_MASTERY`/`BOW_EXPERT`；否则 `Hunter.BOW_MASTERY`/`Bowmaster.BOW_EXPERT`（进阶非 0 取进阶，否则基础） |
  | 46 弩 | 必须远程 | `CROSSBOW_MASTERY`/`MARKSMAN_BOOST`（进阶非 0 取进阶，否则基础） |
  | 47 拳套 | 近战仅限 `NightWalker.POISON_BOMB` | 骑士团：`NightWalker.CLAW_MASTERY`；否则 `Assassin.CLAW_MASTERY` |
  | 48 指虎 | 远程仅限 `Buccaneer.ENERGY_ORB` / `ThunderBreaker.SHARK_WAVE` | 骑士团：`ThunderBreaker.KNUCKLER_MASTERY`；否则 `Brawler.KNUCKLER_MASTERY` |
  | 49 枪 | 近战仅限 `Corsair.AERIAL_STRIKE` | `Gunslinger.GUN_MASTERY` |
  | 43 矛 | 必须近战 | `Spearman.SPEAR_MASTERY` + `DarkKnight.BEHOLDER` |
  | 30/40 剑 | 远程仅限 `DawnWarrior.SOUL_BLADE` | `Fighter.SWORD_MASTERY` → `Page.SWORD_MASTERY` → `DawnWarrior.SWORD_MASTERY` 取首个非 0 |
  | 31/41 斧 | 必须近战 | `Fighter.AXE_MASTERY` |
  | 32/42 钝器 | 必须近战 | `Page.BW_MASTERY` |
  | 33 短刀 | 必须近战 | `Bandit.DAGGER_MASTERY` |
  | 其它（含 37/38/39 杖、非法类型） | — | `0` |

  `sub_764AFE` 的等级读取对应服务端 `player.getSkillLevel(skill)` + `SkillTemplate.LevelData[level-1].Mastery`。
  TouchMonster 发包侧未直接调用 `sub_764795`（其 `onBodyAttack` 仍消费 v61），服务端按近战 `isShoot=false` 计算；
  `OnShootAttack` / `OnMagicAttack` 虽不消费 v61，服务端仍写入当前解析值（Ranged 的 `isShoot=true`）。（详见
  `CUserRemote_OnAttack_暴击伤害编码_分析与实现.md` §2.6）

---

## 8. 本次改动与验证

本次重构将原 `AbstractDealDamageHandler.parseDamage` / `parseMesoExplosion` 拆成两部分：

- **`AttackPacketDecoder.Decode`**：只按 `AttackPacketType` 解码公共包头、各类型 I/J/K、目标段和包尾；
  不再包含伤害公式、暴击推断和 Autoban。
- **`AttackDamageValidator.Validate`**：使用解码后的 `AttackInfo.targets` 做最大伤害计算、暴击推断、
  Autoban 检测、怪物免疫/Dojo 上限重写（`ResetDamageValue`），Meso Explosion 走独立分支。
- **`AbstractDealDamageHandler`**：改为抽象属性 `AttackType`，`HandlePacket` 先调用解码器，再调用校验器；
  各攻击处理器覆写 `AttackType`。

| 文件 | 改动 |
|------|------|
| `src/Application.Core/Game/Gameplay/AttackPacketType.cs` | 新增攻击包类型枚举：`CloseRange / Ranged / Magic / TouchMonster` |
| `src/Application.Core/Game/Gameplay/AttackInfo.cs` | 构造函数改为 `AttackInfo(Player, AttackPacketType)`，公开 `Attacker`/`AttackType`，新增 `AttackerPosition`（包尾 char.x/y）并保留 `position`（Poison Bomb / Magic 可选目标坐标）；新增 `MasteryTier`（广播包 v61），在构造与 `SetSkill` 中交由 `AttackMasteryResolver` 计算 |
| `src/Application.Core/Game/Gameplay/AttackMasteryResolver.cs` | 新增；复刻客户端 `sub_764795`/`sub_764AFE`，按武器类型、职业、技能与 `isShoot` 选择精通技能并从 `SkillLevelData.Mastery` 取值 |
| `src/Application.Templates/Skill/SkillLevelData.cs` | 新增 `[WZPath("~/mastery")] Mastery` 映射 WZ `mastery` 字段 |
| `src/Application.Core/Game/Gameplay/AttackRangedInfo.cs` | 新建（一文件一类型）；按 I~O 重写字段，补全 O 的 `display bit6 && !SkillIds.IsProjectileSkillIgnoringBulletItem(skill)` 条件；`ReadTail(p, attack)` 读取 `AttackInfo.AttackerPosition`、`ShotOrigin` 与 SPARK 额外 `SparkUpdateTime` |
| `src/Application.Core/Channel/Net/Handlers/AttackPacketDecoder.cs` | 新增；按攻击类型解码：F 判定（Magic 5 技能 / Touch 无 F / 其它 16 技能）、I/J/K、标准目标段（`DamageLine.Decode` 保存原始伤害和 bit31 暴击标记）、Meso 目标段及包尾、各类型包尾（Ranged/CloseRange/Magic/Touch） |
| `src/Application.Core/Channel/Net/Handlers/AttackDamageValidator.cs` | 新增；承接原 `parseDamage` 的伤害公式、Combo/能量/增益、元素与 WK_CHARGE、暴击推断、SNIPE/BARRAGE/BAMBOO、Autoban 与 `ResetDamageValue`；Meso 独立分支只做免疫/上限重写 |
| `src/Application.Shared/Constants/Skill/SkillIds.cs` | 集中公共技能 id 判定：`IsKeydownSkill`（16 技能）、`IsMagicKeydownSkill`（5 技能）、`IsProjectileSkillIgnoringBulletItem`（12 技能） |
| `src/Application.Core/Channel/Net/Handlers/AbstractDealDamageHandler.cs` | 移除 `parseDamage` / `parseMesoExplosion` / keydown 判定 / `ResetDamageValue`；新增 `protected abstract AttackPacketType AttackType`，`HandlePacket` 调用 `AttackPacketDecoder.Decode` + `AttackDamageValidator.Validate` |
| `src/Application.Core/Channel/Net/Handlers/CloseRangeDamageHandler.cs` | 覆写 `AttackType => CloseRange`，调用 `PacketCreator.closeRangeAttack(attack)` |
| `src/Application.Core/Channel/Net/Handlers/MagicDamageHandler.cs` | 覆写 `AttackType => Magic`，删除 charge 局部判断，调用 `PacketCreator.magicAttack(attack)` |
| `src/Application.Core/Channel/Net/Handlers/RangedAttackHandler.cs` | 覆写 `AttackType => Ranged`，删除 originX/Y 局部变量，4 处统一调用 `PacketCreator.rangedAttack(attack, visProjectile/0)` |
| `src/Application.Core/Channel/Net/Handlers/TouchMonsterDamageHandler.cs` | 覆写 `AttackType => TouchMonster`，调用 `PacketCreator.BodyAttack(attackInfo)` |
| `src/Application.Core/tools/PacketCreator.cs` | `BodyAttack` / `closeRangeAttack` / `rangedAttack` / `magicAttack` 及 `addAttackBody` 改为接收 `AttackInfo`；ranged 尾部写 `attack.RangedInfo?.ShotOrigin` 两个 short；magic 尾部仅 `SkillIds.IsMagicKeydownSkill` 时写 `attack.charge`；`addAttackBody` 的 v61 改为写 `attack.MasteryTier` |
| `docs/ida/CUserLocal_攻击包_客户端发包结构_分析.md` | 更新四种发包类型、各包尾/目标段/Meso 布局、`SkillIds` 集中判定与解码/校验拆分记录 |

构建验证：`dotnet build "./src/Application.Host/Application.Host.csproj"` 通过（0 错误）。
（按 AGENTS.md 约定未构建 `src/modules/` 与整个解决方案。）

---

## 9. 已确认 vs 未确认

### 已确认（客户端反汇编/反编译证明）

1. 发包公共顺序：A 平台标志 `Encode1(*(get_field()+0x134))`、B numAttackedAndDamage、C skillId、
   D `sub_75C017`、E `sub_7608E6`、F 条件 keydown int、G flags/display、H Encode2 action/facing。
2. `is_keydown_skill`（0x4FB08F）16 个技能精确集合；Magic 只对 5 个技能写 F；
   TouchMonster `sub_95F135` 没有 F 字段。
3. Shoot 包 G 位图：bit1=SOULARROW（`v208`，SecondaryStat+0x2B8 的 fuse≠0）、bit2=a4（`arg_C`）、
   bit3=v201（+0x42C = SHADOWPARTNER，掩码位 26，VAMPIRE 强制 0）、bit6=v198（+0x654 = SHADOW_CLAW，掩码位 40）、
  bit7=v210（+0x9C4 = SPARK，掩码位 61）；v201 为真且 skill != 4121003 时射击起点 x 偏移 ±30（达到循环上限 2）。
4. Ranged 字段 I~O 类型/宽度及 O 的条件 `display & 0x40（SHADOW_CLAW）&& !sub_7667EE(skill)`，12 个跳过技能；
   O 的值 = `GetProperBulletPosition` 的 USE 槽 itemId（`v206`），该函数只在 `!SOULARROW && !sub_7667EE(skill)` 时执行，
   否则 `v206` 为 0、O 写出 0。飞侠普攻（无 SHADOW_CLAW）不带 O，服务端不读 O、走 `GetProperBulletItem` 推断子弹是对的。
   旁观者收包侧（`CUserRemote::OnAttack`）对 v44（O）不做任何判断：`Decode4` 读完只作为 `v44` 传给 `OnShootAttack`，
   `OnShootAttack` 内既不用 `OnAttack` 的 `v45 = Decode1 & 0x20`，也不使用 `v44`（广播包中 O 只被读取、被忽略）。
5. H 的 16 位打包方式；服务端拆两字节并原样写回可恢复原值。TouchMonster 的 H 只写
   `Encode2(facing << 15)`（action 低 15 位为 0）。
6. 目标段顺序（oid、4 字节动作、4 个 short 坐标、short delay、伤害、CRC），`delay` 来源 `target[+0x10]`；
   TouchMonster 共用该结构，且每目标固定 1 段伤害（B=`(16*目标数)|1`）。
7. `AttackInfo.speed`（客户端 J）来自 `get_attack_speed_degree`（Melee/Ranged/NormalAttack）；
   Magic 的 J=`v211 | (16*a3)`，TouchMonster 的 J 固定为 0；服务端广播的 speed 是收包侧 v50。
8. `GetProperBulletPosition` 的四个输出对应 L/M/O 及内部字段。
9. Ranged 包尾结构：`char.x/char.y`（4 字节）+ `v222/v223` 2 short；SPARK 额外 4 字节
   `*(CUserLocal+0x2BB0)`（`sub_9579C3` 写入的 `get_update_time()`，字节偏移 `0x2BB0`，`0x95549E` 可证）。
10. 旁观者 `OnShootAttack` 仅对 SPARK 使用 opcode 187 尾部 `v54/v56` 作为弹道起点，其它技能忽略；
    该额外 4 字节时间戳在旁观者接收路径中无对应字段。
11. 广播包 v61（原固定 `0x0A`）在 `OnMeleeAttack` / `OnBodyAttack` 中用于 `sub_936F34`
    的残影路径后缀 `Character/Afterimage/<武器残影名>/<v61>`，`OnShootAttack` / `OnMagicAttack` 不使用。
    发包侧已确认 `v61` 是 `sub_764795` 计算出的武器精通档位：`sub_764AFE` 读取
    `SKILLLEVELDATA +292`（WZ `mastery`，`+316` 为 `x`），基础精通满级 `10`、进阶精通 `11..16`，
    与 `Character.wz/Afterimage` 数字目录对应；服务端 `AttackMasteryResolver` 已按 `sub_764795`
    迁移分支（含技能白名单、职业分支与精通技能优先级），由 `AttackInfo.MasteryTier` 发送。
12. `SkillTemplate.HasKeydown` 的 WZ 来源与客户端 `is_keydown_skill` 集合不一致，不可互换。
13. CloseRange 包尾：Melee 总是写 `char.x/char.y`，`POISON_BOMB (14111006)` 且客户端 `StringW != 0` 时
    再写两个 short 目标坐标；NormalAttack (`0x95719B`, OutPacket 44) 无目标段，但写完整公共头、
    I/J/K 与 `char.x/char.y` 包尾。
14. Magic 包尾（`TryDoingMagicAttack` `0x95708b` 起）：总是写 `char.x/char.y`，当
    `[CUserLocal+0x1F30]`（`this[1996]`）非空时再写两个 short 目标坐标；G 固定写 0。
15. TouchMonster 包尾（`sub_95F135` `0x95f85a` 起）只有 `char.x/char.y`，无其它字段。
16. Meso Explosion 发包函数 `sub_96B3FB` (OutPacket 44)：公共头/I/J/K 后目标段为
    `oid + 动作4字节 + 4 short 坐标 + 1字节行数 + 行伤害 + CRC`，随后 `char.x/y`、爆炸数量、
    逐枚 `mesoOid + 1字节`、`short attackDelay`。
17. `TryDoingNormalAttack`（0x95719B）发送 opcode 44 而非 47；`sub_95F135` 才是 opcode 47，
    由 `CUserLocal::Update`（0x94A144）在 0x94B493 / 0x94B51A 调用（BodyPressure 21101003 等）。
18. 2301002 Heal 在一次 `DoActiveSkill_Heal` 内先后发送 0x5B（SpecialMove，队伍 bitmap）与 0x2E
    （MAGIC_ATTACK，Heal 专用目标矩形 `sub_94BEBB`/`dbl_AF82C8`/`sub_678760`，无目标也会发包）；
    `TryDoingMagicAttack` 不检查 pending 标志。详见 §2.2.1 与 0x5B 文档 §3.4/§4.5。

### 仍未确认 / 待后续

1. ~~SecondaryStat `+0x42C`、`+0x654`、`+0x9C4` 的 BuffStat 名称~~（已确认：`+0x654` = 位 40 **SHADOW_CLAW**、
   `+0x42C` = 位 26 **SHADOWPARTNER**、`+0x9C4` = 位 61 **SPARK**，见 ^§2.3.1^）。
2. `sub_75C017(skill)` 读取的 SKILLENTRY 字段具体语义（疑似 `+0x34`）；`sub_7608E6` 哈希算法细节。
3. Magic 包 J 字节 `(a3 << 4) | v211` 的高半字节参数 `a3` 的调用语义（当前服务端按字节原样记录 `speed`）。
4. Ranged 包尾 `v222/v223` 各技能的具体偏移公式（目前只确认 SPARK 使用 `+0x2BA8/+0x2BAC`）；
   SPARK `SparkUpdateTime` 在服务端是否用于其它逻辑（加入包尾时间戳校验等）。
5. `CUserLocal::Update` 调用 `sub_95F135` 时除 BodyPressure 21101003 外的另一个触发技能 id
   （`dword_E66864` 符号解析未成功，IDA 读出 `0xffffffff`，未确认）。
6. `TryDoingMagicAttack` 的 H 字段在 0x956ec1 固定使用 `random_magic_attack_action`，而 `OnMagicAttack`
   旁观者侧对 `direction`/`stance` 的消费是否还有技能特例尚未逐一展开。
7. 召唤兽攻击 `CSummoned::TryDoingAttack` 0x7A5C99 / `ProcessAttack` 0x7A4412 尚未展开。
8. `sub_95F135`（TouchMonster 发包）内部是否单独计算过 v61 尚未确认（`sub_764795` 的调用者中没有它）；
   服务端目前按近战 `isShoot=false` 计算并写入广播包。
