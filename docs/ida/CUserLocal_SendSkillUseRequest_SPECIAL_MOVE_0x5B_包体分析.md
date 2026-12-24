# SPECIAL_MOVE (0x5B) 客户端写入点与 `SpecialMoveHandler` 包体解析分析

> IDA 数据库：`D:\walker\code\Angel\Angel.idb`（v83，module `Angel.exe`，imagebase `0x400000`）
> 服务端对应：`src/Application.Core/Channel/Net/Handlers/SpecialMoveHandler.cs`（保持原实现，未改；曾实现过的完整包体解析已回滚）、
> `src/Application.Core/Game/Players/Item.cs`（`GetProperBulletItem`，已按客户端 `sub_949F5C` 同 itemId 跨槽累计口径修正）
> 状态：本文档保留客户端写入分析；服务端 `SpecialMoveHandler` / `SkillIds` 改动已整体回滚（见 §4.4）
> 关联文档：`docs/ida/CUserLocal_SendSkillUseRequest_坐骑技能尾部tDelay_分析.md`、
> `docs/ida/CUserLocal_技能内置CD_分析.md`、`docs/ida/CUserLocal_子弹消耗字段BulletCount与BulletConsume_分析.md`

---

## 1. 结论速览

客户端 v83 中所有写入 `COutPacket(91)`（`0x5B`，服务端 `RecvOpcode.SPECIAL_MOVE`）的位置共 **8 处**。包体前 9 字节在所有路径上都相同：

```
int32  update_time      // get_update_time()
int32  skillId
int8   skillLevel
```

`skillLevel` 之后的布局由技能家族决定，**不存在一个统一的“兜底 5 字节坐标 / 尾部 2 字节”格式**：

| 写入函数 | 地址 | 适用技能 | skillLevel 之后 |
|---------|------|---------|----------------|
| `CUserLocal::SendSkillUseRequest` | **0x96D399** | 绝大多数技能（`DoActiveSkill_StatChange`、坐骑、瞬移、二段跳、翅膀等） | 见 §2.1 的通用组合 |
| `sub_96A33A` | **0x96A33A** | Echo of Hero ×4、GM 技能 6 个 | `count(1) + count×targetId(4) + tDelay(2)` |
| `sub_96B140` | **0x96B140** | 召唤/闪光类 21 个技能 | `x(2) + y(2) + facing(1)` |
| `sub_96C215` | **0x96C215** | Monster Magnet ×3 | `count(4) + count×(mobOid(4) + success(1)) + direction(1)` |
| `DoActiveSkill_Heal` | **0x96A69D** | 2301002 Heal | `partyBitmap(1) + 0(2)` |
| `DoActiveSkill_TownPortal` | **0x969BF9** | 2311002 Mystic Door | `x(2) + y(2)`（施法者当前位置） |
| `DoActiveSkill_SmokeShell` | **0x96C742** | 4221006 Smoke Screen | `x(2) + y(2)`（施法者当前位置） |
| `DoActiveSkill_RecoveryAura` | **0x96C917** | 22161003 Recovery Aura | `x(2) + y(2)`（施法者当前位置） |

`DoActiveSkill`（**0x966F7A**）的 switch 跳转表把每个技能分派到上述路径之一；`Beholder` 的 AURA/HEX（1320008/1320009）不走特殊格式，由 `SendSkillUseRequest` 按通用规则发包。

`skillLevel` 之后带 `facing` 字节的**只有** `sub_96B140`（21 个召唤/闪光技能），且 `x(2)+y(2)+facing(1)` 恰好 5 字节。TownPortal / SmokeShell / RecoveryAura 虽然也发 `x(2)+y(2)`，但只有 4 字节、没有 `facing`，而且写的是施法者当前位置；反重复 buff 虽然在包体前部写 `x(2)+y(2)`，但后面还有 bitmap/count/mobIds/tDelay 等字段，总长不会等于 5。因此 `SpecialMoveHandler` 的 `p.available() == 5` 分支只会命中 21 个召唤技能。

---

## 2. 各写入函数详解

### 2.1 `CUserLocal::SendSkillUseRequest`（0x96D399）

调用者（xrefs 到 0x96d399）：

| 调用点 | 调用者 | 说明 |
|--------|--------|------|
| 0x957B1E | `TryDoingWings` | 翅膀/滑翔类技能，Party=0、nMobCount=-1 |
| 0x958056 | `TryRegisterTeleport` | 瞬移/闪现类，Party=0、nMobCount=-1 |
| 0x969B96 | `sub_969B55` | 通用主动技能，Party=0、nMobCount=-1 |
| 0x96A2D4 | `DoActiveSkill_StatChange` | 状态/buff 类，参数由调用方决定 |
| 0x96BFA7 | `DoActiveSkill_BoundJump` | 二段跳，Party=0、nMobCount=-1 |
| 0x96DA6F | `DoActiveSkill_CombatStep` | 战斗步，Party=0、nMobCount=-1 |

组包顺序（反编译 `CUserLocal::SendSkillUseRequest` 原文顺序）：

```c
if (!CanSendExclRequest(300, 0)) return 0;              // 300ms 发包节流
... GetSkillLevel / 动作延迟 tDelay 计算 ...
if (skillId == 2321006 && !dwAffectedMemberBitmap) return 1; // 不发包
if (is_antirepeat_buff_skill(skillId)) {                // 0x96D6CA，46 个技能
    if (!CAntiRepeat::TryRepeat(...)) return 0;         // 反重复
}
COutPacket(91);
Encode4(update_time);
Encode4(skillId);
Encode1(skillLevel);
if (is_antirepeat_buff_skill(skillId)) { Encode2(x); Encode2(y); }
if (skillId == 4121006) Encode4(nSpiritJavelinItemID);
if (dwAffectedMemberBitmap) {
    Encode1(bitmap);
    if (skillId == 2311001) Encode2(tDelay);
}
if (nMobCount >= 0) {
    Encode1(nMobCount);
    for (i = 0; i < nMobCount; i++) Encode4(mobId);
}
Encode2(tDelay);                                        // 末尾无条件写
SendPacket();
```

`DoActiveSkill_StatChange`（**0x969E21**）的 `a5` 位标记决定哪些字段出现：

```c
Party = 0; HitMobInRect = -1;
if (a5 & 2) Party = FindParty(...);                     // FindParty 0x96DB3F
if (a5 & 4) HitMobInRect = FindHitMobInRect(...);       // FindHitMobInRect 0x678476，返回目标数量（可为 0）
if (skillId == 4121006) {
    a2 = sub_949F5C(...);                               // 0x949F5C：同 itemId 的 207xxxx 飞镖跨 USE 槽累计数量 >= bulletConsume(200) 才返回该 itemId
    if (a2 == 0) { CHATLOG; return 0; }                 // 没有飞镖不发包
}
SendSkillUseRequest(..., Party, HitMobInRect, mobIds, a2, 0);
```

`sub_949F5C`（**0x949F5C**）的选取规则：要求爪类武器（weapon type 47）；`LevelData + 0x118` 的 `bulletConsume` = 200 为阈值；按槽位 1→limit 扫描 USE 栏，对 `207xxxx`、数量 > 0、`IsAbleToConsume(itemId, 0)`（`CheckUseRequirement == 0`）的槽，把**当前槽数量 + 后续同完整 itemId 槽位数量**累加，≥ 200 即返回该 itemId。**不是**只找单槽数量 ≥ 200 的物品；客户端不负责扣除，扣除由服务端决定。

`DoActiveSkill` 内 `StatChange` 的 4 个调用点：

| `a5` | 出现位置 | 产生的字段（skillLevel 之后） | 长度 |
|------|---------|-------------------------------|------|
| 1 | `LABEL_247`（坐骑、普通位移、隐身等） | 仅 `tDelay(2)` | 2 |
| 2 | `LABEL_782`（需要队伍 bitmap 的 buff） | `bitmap(1) + tDelay(2)` | 3 |
| 4 | `LABEL_602`（需要命中目标的 debuff，如 1211009、1311007、4121004、4221004 等） | `count(1) + count×mobId(4) + tDelay(2)` | 3 + 4n |
| 6 | 仅 `case 2311001`（Dispel，反编译第 929 行） | `bitmap(1) + tDelay(2) + count(1) + count×mobId(4) + tDelay(2)` | 6 + 4n |

叠加 `is_antirepeat_buff_skill`（前置 `x(2)+y(2)`）与 `4121006`（前置 `itemId(4)`）后：

- **反重复技能**（46 个，见 §3.1）：`x(2)+y(2)` + 上表对应格式；
  - 例：2311001 Dispel 既是反重复又走 `a5=6` → `x,y,bitmap,tDelay,mobCount,mobIds,tDelay`，总长 10+4n；
  - 例：14101003、2101001、1321000 等走 `a5=2` → 总长 4+3=7。
- **4121006 Spirit Javelin**：不在反重复表中，`a5=1` → `itemId(4) + tDelay(2)`，总长 6。
- **2321006**：不在反重复表中，`a5=2`；`FindParty` 仅在存在 GM 目标时返回非 0 bitmap，否则上面 `return 1` 不发包，因此收到的包 `bitmap != 0`，总长 3。
- **其余普通技能**：`tDelay(2)`（2 字节），或 `3` / `3+4n` 字节（见上表）。

由于各长度互不混淆（2、3、3+4n、反重复 4+{2,3,3+4n}、4121006 的 6、2311001 的 6+4n），服务端可由**剩余字节数 + 技能分类**唯一确定字段布局。

`FindParty`（**0x96DB3F**）补充：无队伍时直接返回 `128`（`0x80`，自身位）；有队伍时按 6 个队伍槽位累积 bitmap；技能 2321006 只统计 GM 职业目标。`FindHitMobInRect`（**0x678476**）按传入上限（`effect/LevelData` 的目标数限制）收集矩形内怪物，数量可达上限，客户端栈数组为 15 槽（`v38[15]` / `v39[15]`）。

### 2.2 `sub_96A33A`（0x96A33A）

```c
Encode4(update_time);
Encode4(skillId);
Encode1(skillLevel);
Encode1(count);                      // 无目标时为 0
for (i = 0; i < count; i++) Encode4(id);   // 远程玩家对象池 dword_BEBFA8 内、矩形范围内的对象（+4520 字段）
Encode2(tDelay);                     // v42
```

前置校验：`skillId/1000 % 10` 既非 0 也非 9、`CanSendExclRequest(300, 0)`、动作锁。技能 9101005 只收集 `(target+1392 job) & ~1 == 18`（GM 职业）的目标。

唯一调用点 `0x968F8F`（`LABEL_704`）。按 `DoActiveSkill` 反编译确认进入 `LABEL_704` 的技能：

- Echo of Hero：1005（`case 1005`）、10001005、20001005、20011005
- GM：9101000、9101001、9101002、9101003、9101005、9101008
- 说明：9101004（Hide）走 `skillId == 9101004 → LABEL_741 → LABEL_764 → StatChange(a5=1)`，**不属于**本路径。

### 2.3 `sub_96B140`（0x96B140）

```c
Encode4(update_time);
Encode4(skillId);
Encode1(skillLevel);
Encode2(x);
Encode2(y);
Encode1(facing);                     // [this+0x570] & 1
```

反编译中 `this[348] & 1` 即 `+0x570` 的低位。`+0x570` 是角色的姿态/动作字节（`CUserRemote::Init` 从出生包 `Decode1` 直接写入该偏移，服务端出生包 `PacketCreator` 对应写入 `chr.getStance()`；低位为朝向：**0 = 面向右，1 = 面向左**，与 `AbstractAnimatedMapObject.isFacingLeft()` 的 `Math.Abs(stance)%2==1`、以及 `sub_94289F` 里 `((this[348] & 1) != 0 ? -25 : 25) + x` 的用法一致）。包尾写入的 `facing` 与计算落点偏移用的是同一个位，因此该字节是冗余的，服务端可由 `chr.isFacingLeft()` 推出。

`x` / `y` 不是直接读取玩家坐标，而是客户端算出的召唤落点（`v26` / `v27`）：

- `x = 玩家 x + (±200 或 ±45)`：多数技能偏移 200，`sub_766612` 判定为 puppet 类技能（3111002、3211002 等）时偏移 45；`facing == 0`（面向右）取 `+偏移`，`facing == 1`（面向左）取 `-偏移`；先钳制到地图 `dword_BEBFA0+36..+44` 的左右边界，再从偏移点向玩家方向每步 15 像素寻找 `CWvsPhysicalSpace2D::GetFootholdUnderneath/GetFootholdAbove` 的平台；
- `y` 从玩家 y 开始，若找到脚下/上方平台则调整到对应平台边缘（±1）；
- 因此服务端若要改用服务端计算落点，需要复现这套偏移 + 地图 foothold 吸附逻辑；当前服务端仍是把客户端 `(x,y)` 传给 `Summon` 构造（但 `Summon.Mount` 会把坐标重置为 `owner.getPosition()`，见 §4.3）。
- 前置校验：`([esi+0x570] & 0xFFFFFFFE) == 0x12` 时直接返回 0——这不是职业/GM 判定，而是动作字节处于坐姿 `SitR=18 / SitL=19`（`StanceConstant.SitR/SitL`，低位朝向被屏蔽后只剩 0x12），即坐在椅子上时不能施放召唤；另有游戏时间 `% 100 == 9` 时拒绝、`CanSendExclRequest(300, 0)`、动作锁。

唯一调用点 `0x9689E7`（`LABEL_612`）。进入 `LABEL_612` 的技能（反编译 + 地址常量换算 + 跳转表核对）：

- 1321007（0x967C1C）、2121005、2221005、2311006、2321003、3111002、3111005、3121006、3211002、3211005、3221005
- 5211001、5211002（条件 `5211000 < id <= 5211002`）、5220002
- 11001004、12001004、12111004、13001004、13111004、14001005、15001004

共 21 个，与 Skill.wz 中带 `<imgdir name="summon">` 的正式技能完全一致。WZ 另有测试技能 10001013、20001013 也带 summon 节点，但客户端 `DoActiveSkill` 对它们落到 default，不会发送本格式包，因此服务端不列入。

### 2.4 `sub_96C215`（0x96C215，Monster Magnet）

```c
Encode4(update_time);
Encode4(skillId);
Encode1(skillLevel);
Encode4(count);                      // count > 15 时函数提前 return 0，不发包
for (i = 0; i < count; i++) { Encode4(mobOid); Encode1(*v43 == 3); }  // success 为 0/1
Encode1([this+348] & 1);             // direction
```

没有尾部 `tDelay`。仅由 `OnKeyDownSkillEnd` 调用。适用技能：1121001、1221001、1321001（Hero/Paladin/DarkKnight MONSTER_MAGNET）。

### 2.5 `DoActiveSkill_Heal`（0x96A69D）

```c
Encode4(update_time); Encode4(skillId); Encode1(skillLevel);
Encode1(FindParty bitmap);
Encode2(0);                          // 固定 0
```

仅技能 2301002（Cleric HEAL，反编译分支 `if (nSkillID_1 == 2301002) DoActiveSkill_Heal`）。

### 2.6 `DoActiveSkill_TownPortal`（0x969BF9）

```c
Encode4(update_time); Encode4(skillId); Encode1(skillLevel);
Encode2(x); Encode2(y);              // 施法者当前位置
```

`CanSendExclRequest(200, 0)`；仅技能 2311002（`case 2311002`）。

### 2.7 `DoActiveSkill_SmokeShell`（0x96C742）

```c
Encode4(update_time); Encode4(skillId); Encode1(skillLevel);
Encode2(x); Encode2(y);              // 施法者当前位置
```

`CanSendExclRequest(1000, 0)`；仅技能 4221006（`nSkillID - 0x406849 == 5` 即 4221001+5）。

### 2.8 `DoActiveSkill_RecoveryAura`（0x96C917）

```c
Encode4(update_time); Encode4(skillId); Encode1(skillLevel);
Encode2(x); Encode2(y);              // 施法者当前位置
```

`CanSendExclRequest(1000, 0)`；仅技能 22161003（`if nSkillID > 22161002 && nSkillID != 22161003 goto default`）。22161003 在当前仓库 Skill.wz 中不存在，仍由客户端硬编码保留。

---

## 3. 辅助函数

### 3.1 `is_antirepeat_buff_skill`（0x96D6CA）

反汇编为比较树 + 区间，返回 1 的技能共 **46 个**：

```
1001003, 1101006, 1111007, 1121000, 1201006, 1211009,
1221000, 1301006, 1301007, 1311007, 1321000,
2101001, 2101003, 2121000, 2201001, 2201003, 2221000,
2301004, 2311001, 2311003, 2321000, 2321005,
3121000, 3121002, 3221000, 4101004, 4111001,
4121000, 4201003, 4221000, 5121000, 5121009, 5221000,
11001001, 11101003, 12100996..12101001 (区间 0xB8A584..0xB8A589), 14101003,
15111005, 21121000, 22171000, 22181000
```

与仓库常量对照：

- `1001003` 是 Warrior IRON_BODY（v83 一转为 1001xxx）；仓库 `Warrior.IRON_BODY = 1000003` 与客户端不符，且该技能不在当前仓库 Skill.wz 中 → 服务端用字面量 `1001003`。
- `12100996..12100999`、`22171000`、`22181000` 在当前仓库 Skill.wz 中不存在；`12101000`、`12101001` 存在但无常量 → 按客户端硬编码保留区间/字面量。

### 3.2 `DoActiveSkill`（0x966F7A）分派

- 坐骑 `1004 / 10001004 / 20001004 / 20011004` 统一进 `case 1004`（`loc_968B9D`）→ `DoActiveSkill_StatChange(..., a5 = 1)`（调用点 0x968DDE）。
- 1321007 在 `0x967C1C` 直接跳到 `LABEL_612`（`sub_96B140`）。
- 5211001/5211002 在 `LABEL_612` 条件区间内。
- 9101004（Hide）→ `LABEL_741 → LABEL_764 → LABEL_247`（`StatChange a5 = 1`）。
- 14101003 → `LABEL_782`（`StatChange a5 = 2`）。
- 2301002 → `DoActiveSkill_Heal`（调用点 `0x967E33`）；2311002 → `DoActiveSkill_TownPortal`（`0x967EAD`）；4221006 → `DoActiveSkill_SmokeShell`（`0x968211`）；22161003 → `DoActiveSkill_RecoveryAura`（`0x96921F`）。
- Echo of Hero / GM 技能 → `sub_96A33A`（调用点 `0x968F8F`）；召唤/闪光类 21 技能 → `sub_96B140`（调用点 `0x9689E7`）。

---

### 3.3 0x5B 的触发条件（DoActiveSkill 0x966F7A 入口）

**不是所有技能都会触发 `SPECIAL_MOVE`。** 客户端只有通过 `CUserLocal::DoActiveSkill`（0x966F7A）且分派到“主动技能/状态/位移/召唤/治疗/定点”分支的技能才会发送 0x5B；攻击技能走攻击包，Preparation 技能走 0x5D。

`DoActiveSkill` 入口（反编译第 149–480 行）的主要拒绝条件：

1. 当前地图禁止技能：`CField::IsSkillForbiden(field, skillId)` → 客户端提示并返回。
2. 暗影/特殊禁止状态：`*(this+3210) && sub_766986(skillId)`、`CUser::IsDarkSight(this)` 且不在允许例外内等 → 返回。
3. 角色不能行动/被强制状态：`*(this+3179)`、`*(this+2003) > 0`、`CUserLocal::IsImmovable`、`IsAttract && !is_heros_will_skill`、`*(this+2746)`（正在 preparation/keydown）→ 返回。
4. 载具/骑乘和变身状态：按技能 ID 白名单限制（`CMorphTemplate::IsSuperMan` 等变身分支也只允许白名单技能）。
5. 客户端请求节流：`CWvsContext::CanSendExclRequest(200, 0)`（pending `+0x20A4 == 0` 且距上次请求 ≥200ms；2311001 在部分条件中例外）→ 不满足直接返回。
6. 技能等级：`CSkillInfo::GetSkillLevel` 必须 >0（Aran 的 `21000002` / `21100001` 会用被动/组合技等级覆盖有效 SkillLevel）；SkillLevel ≤0 返回。
7. 客户端本地冷却：`LevelData +444` 非 0 且 `ZMap<long,long,long>::GetAt(skillId)` 命中 → 提示“YOU MAY NOT USE THE SKILL YET”并返回。
8. 消耗检查：`CSkillInfo::CheckConsumeForActiveSkill(...)` 必须返回 1；HP/MP/mesos/道具不足时客户端显示对应提示并返回（失败后 2 秒内 `timeGetTime() - *(this+3138) <= 0x7D0` 还会抑制重复提示）。
9. 施法中：若 `CUserLocal::IsDashing`，先 `SendSkillCancelRequest(DashingSkill)`。

通过上述入口后，`DoActiveSkill` 按技能 ID switch 到具体处理函数，**只有部分分支写 0x5B**：

| 分支/处理函数 | 地址 | 产物 |
|---------------|------|------|
| `DoActiveSkill_StatChange` → `SendSkillUseRequest` | 0x969E21 / 0x96D399 | **0x5B**（buff/状态/坐骑/瞬移/隐身等，按 `a5` 决定附加字段） |
| `sub_969B55` → `SendSkillUseRequest` | 0x969B55 | **0x5B**（通用主动技能，参数 31/30/32/43/44/38/45/46/33/48/49/47 等） |
| `TryDoingWings` / `TryRegisterTeleport` / `DoActiveSkill_BoundJump` / `DoActiveSkill_CombatStep` → `SendSkillUseRequest` | 0x957B1E / 0x958056 / 0x96BFA7 / 0x96DA6F | **0x5B** |
| `sub_96A33A` | 0x96A33A | **0x5B**（Echo of Hero / GM） |
| `sub_96B140` | 0x96B140 | **0x5B**（召唤/闪光 21 技能，带 x,y,facing） |
| `DoActiveSkill_Heal` / `TownPortal` / `SmokeShell` / `RecoveryAura` | 0x96A69D / 0x969BF9 / 0x96C742 / 0x96C917 | **0x5B** |
| `OnKeyDownSkillEnd` → `sub_96C215` | 0x95C04F / 0x96C215 | **0x5B**（Monster Magnet，不经过 DoActiveSkill 普通按键分支） |
| `DoActiveSkill_MeleeAttack` / `ShootAttack` / `MagicAttack` / `VehicleShootAttack` | 0x969465 / 0x9696A2 / 0x969B10 / 0x969A57 | **攻击包**（0x2C/0x2D/0x2E，不是 0x5B） |
| `DoActiveSkill_Prepare` | 0x96A86E | **0x5D**（SKILL_EFFECT/准备技能，不是 0x5B） |

具体处理函数还有各自的附加门槛（除入口 200ms 外）：

- `SendSkillUseRequest`：`CanSendExclRequest(300, 0)` 再节流；反重复 buff 46 技能 `CAntiRepeat::TryRepeat`；`2321006` 无有效团队 bitmap 时不发包；`4121006` 必须 `sub_949F5C` 取到飞镖 itemId。
- `DoActiveSkill_Heal`（详见 §3.4）：`CanSendExclRequest(300, 0)`、技能等级 >0、职业组 `skillId / 1000 % 10` 非 0 且非 9、`GetOneTimeAction() <= -1`、不在梯子/绳索上。
- 召唤 `sub_96B140`：地图/时间校验、`CanSendExclRequest(300, 0)`、动作锁、坐下检测等（见 §2.3）。
- 定点技能：TownPortal `CanSendExclRequest(200, 0)`；SmokeShell / RecoveryAura `CanSendExclRequest(1000, 0)`。

---

### 3.4 2301002（Cleric Heal）的双包：0x5B + MAGIC_ATTACK（0x2E）

2301002 是“既走 SpecialMove 又走 MagicDamage”的特例。`DoActiveSkill` 在 `0x967E33` 分派到 `CUserLocal::DoActiveSkill_Heal`（**0x96A69D**），后者依次做两件事：

1. 校验并通过后，构造并发送 **0x5B**：
   ```c
   COutPacket(91);
   Encode4(update_time); Encode4(skillId); Encode1(skillLevel);
   Encode1(FindParty bitmap);       // 无队伍时 0x80；有队伍按 6 个槽位
   Encode2(0);                      // 固定 padding
   *(this+0x20A4) = 1;              // pending flag
   *(this+0x20A8) = update_time;
   SendPacket();
   ```
   随后 `CUser::ShowSkillEffect(...)` 播放技能特效。
2. 同一函数内立即调用 `CUserLocal::TryDoingMagicAttack`（**0x95571F**，魔法攻击发包函数）。该函数对 2301002：
   - 计算/选择 `random_magic_attack_action`；坐姿 `(stance & 0xFFFFFFFE) == 18`、`GetOneTimeAction() > -1`、游泳时在梯/绳上、动作选择失败时返回 0；2301002 在 `!v20[68]` 的离地/平台判定中作为特例跳过该检查（`v238 != 2301002` 条件）。
   - `CUser::SetAttackAction` + `ShowSkillEffect` + `CAntiRepeat::TryRepeat` 后，用 **Heal 专用矩形** `sub_94BEBB(levelData)`（技能范围矩形 × `dbl_AF82C8`）和 `sub_678760` 收集目标：`sub_678760(&v224, v200, v212)`，与普通魔法技能的 `CMobPool::FindHitMobInRect` 不同。
   - 最后走 `LABEL_286` 的通用魔法发包：**`COutPacket(46)`**（`0x2E`，服务端 `RecvOpcode.MAGIC_ATTACK`），公共头后按 `v232 = HitMobInRect` 写目标段；即使 `HitMobInRect == 0` 也会发送没有目标段的 0x2E（接着进入 `LABEL_200` 组包发送）。
   - 如果 `TryDoingMagicAttack` 返回 0，`DoActiveSkill_Heal` 在末尾按 `IsActionAppointed` 补做随机 appointed action / `PrepareActionLayer`，保证本地动作动画照常播放。
   - `TryDoingMagicAttack` 内不检查 `CanSendExclRequest` 的 pending 标志，因此 0x5B 刚写入 `+0x20A4=1` 不会阻止同一帧随后发送 0x2E。

所以 2301002 的一次释放正常会发出两个包，顺序固定为：**先 0x5B（治疗/队伍、技能状态、MP 消耗）→ 后 0x2E（对不死系怪物的伤害/攻击广播数据）**。两者职责不同：0x5B 的 `partyBitmap` 只携带队伍选择，客户端不把 HP 数值交给 0x5B；0x2E 携带目标/伤害供服务端校验并广播。注意 2301002 与 `SuperGM.HEAL_PLUS_DISPEL`（9101000）不是同一路径，后者属于 `sub_96A33A` 的变长格式（见 §2.2、§4.1）。

---

## 4. 与服务端代码的映射与最终处理

### 4.1 旧实现的问题（记录用；最终未改动）

原 `SpecialMoveHandler` 的解析：

```csharp
int num = p.readInt();                       // Magnet：未校验 count 上限 15，未要求剩余字节恰好匹配
...
else if (skillid == SuperGM.HEAL_PLUS_DISPEL) p.skip(11);   // 错误：该技能实际走 sub_96A33A 变长格式
else if (skillid % 10000000 == 1004) p.readShort();          // 只覆盖坐骑；其余技能尾部 tDelay 未读
Point? pos = null;
if (p.available() == 5) pos = new Point(p.readShort(), p.readShort()); // 只对剩余 5 字节生效，且未读 facing
```

观察到的偏差：

1. `HEAL_PLUS_DISPEL`（9101000）实际是 `sub_96A33A` 的 `count(1)+count×4+tDelay(2)`，固定 `skip(11)` 会错位或越界；同家族其余 9 个技能未处理。
2. 召唤类剩余 5 字节（x,y,facing）时旧代码读了 x,y 却没消费 facing；其它家族（靶向列表、反重复、2311001、4121006、Heal、TownPortal 等）剩余字节未被消费。
3. `p.available() == 5` 并非任何客户端路径的专属特征；反重复 + `tDelay`、靶向等也可能出现 5 字节残差，造成错误解析坐标。
4. Monster Magnet 用 `> p.available()` 判断允许包尾多余字节，未做精确长度校验。

### 4.2 曾实现的完整解析方案（已回滚）

曾按各技能家族实现 `TryReadSkillPayload` 完整校验/消费 `0x5B` 包体，并在 `SkillIds` 增加 `IsSummonPlacementSkill` / `IsTargetListSkill` / `IsAntirepeatBuffSkill`：

| 分类 | 判定 | 解析 |
|------|------|------|
| Monster Magnet | `Hero/Paladin/DarkKnight.MONSTER_MAGNET` | `count(4)` + `count×(mobOid(4)+success(1))` + `direction(1)`；校验 `0 <= count <= min(effect.getMobCount(), 15)`、`count*5+1 == available`、`success<=1`、`direction<=1`、无多余字节 |
| 召唤/闪光 | `IsSummonPlacementSkill`（21 个） | `x(2), y(2), facing(1)`；校验 `facing<=1`、无多余字节；`pos = (x,y)` 传给 `effect.applyTo` 生成 `Summon` |
| 目标列表 | `IsTargetListSkill`（10 个） | `count(1)` + `count×4` + `tDelay(2)`；校验 `available == count*4+2` |
| Heal | `Cleric.HEAL` | `partyBitmap(1)` + `0(2)`；校验 padding==0、无多余字节 |
| 定点技能 | `Priest.MYSTIC_DOOR` / `Shadower.SMOKE_SCREEN` / `Evan.RECOVERY_AURA` | `x(2), y(2)`；校验无多余字节；不设置 `pos`（效果不使用该坐标） |
| 通用 `SendSkillUseRequest` | 其余 | ① `IsAntirepeatBuffSkill` 先读 `x(2), y(2)`；② `4121006` 读 `itemId(4)`（必须 >0）+ `tDelay(2)`；③ `2311001` 读 `bitmap(1), tDelay(2), count(1)`，校验 `available>=6 && (available-6)%4==0`、`count == (available-6)/4`、`bitmap != 0`，跳过 `count×4` 再读 `tDelay(2)`；④ 其余按剩余长度：`2`→`tDelay(2)`；`3`→`byte(bitmap 或 count=0)+tDelay(2)`；`3+4n`→校验 `count == n`、跳过 `n×4`、读 `tDelay(2)`；其它长度 → PACKET_EDIT |

该实现后经 §4.3 评估认为对服务端没有必要，**代码已整体回滚**（`SpecialMoveHandler.cs` 与 `SkillIds.cs` 恢复原状），分析保留作为协议参考。

### 4.3 各字段的服务端用途与“是否有必要解析”的评估

和攻击伤害包（客户端先算伤害并展示，服务端必须接收大量客户端数值再校验）不同，`0x5B` 的绝大部分字段服务端**完全不使用**，或者本来就可以由服务端自行计算：

| 字段 | 服务端是否使用 | 评价 |
|------|---------------|------|
| `update_time` | 仅消耗 | 无需信任 |
| `skillId` / `skillLevel` | 是（查找技能效果） | 既有逻辑使用客户端上报等级，属于既有信任点，未改 |
| Monster Magnet `count/mobOid/success/direction` | 是（决定抓取目标、广播 `catchMonster` 与方向特效） | 目标选择无法由服务端凭空得出，是唯一功能上必需的客户端输入；若后续要改，应优先加强该分支的校验 |
| 召唤 `x/y/facing` | 仅 `x/y` 作为 `pos` 传给 `Summon`；`facing` 被忽略 | 服务端当前依赖客户端算好的落点（`sub_96B140` 的偏移 + foothold 吸附）。若要“服务端计算”，需复现该算法；否则保留原读取。`facing` 可由玩家当前朝向得出（`chr.isFacingLeft()`），无需读取；`SpecialMoveHandler` 在 `available() == 5` 时只读 `x(2)+y(2)`，剩余 1 字节不消费。另外 `Summon` 基类 stance 固定为 0，且 `Summon.Mount(IMap)` 会 `setPosition(owner.getPosition())`，所以当前服务端即便传了 `pos`，召唤物落点/朝向最终也被重置回施法者位置/默认朝向 |
| 目标列表 `targetId` | 否 | 不必读 |
| Heal `partyBitmap` | 否（服务端自己算队伍与治疗对象） | 不必读 |
| TownPortal / SmokeShell / RecoveryAura `x/y` | 否（服务端用施法者自身位置） | 不必读 |
| `tDelay` | 否 | 不必读 |
| 反重复 `x/y` | 否 | 不必读 |
| 4121006 `itemId` | 否（服务端应自行按背包决定消耗哪种飞镖） | 不应信任客户端物品 ID；服务端选出飞镖的逻辑已按客户端 `sub_949F5C` 修正，见 §4.4 |

结论：全量解析**不是游戏逻辑正确性的必要条件**；`InPacket` 按包独立，不读剩余字节不影响后续包。对不使用或可由服务端计算的字段，信任客户端反而降低严谨性，因此最终决定回滚 `SpecialMoveHandler` 的解析改动，并单独修正 4121006 依赖的服务端选弹逻辑。

### 4.4 最终处理：回滚 SpecialMove + 修正 `GetProperBulletItem`

**回滚：**

- `src/Application.Core/Channel/Net/Handlers/SpecialMoveHandler.cs`、`src/Application.Shared/Constants/Skill/SkillIds.cs` 恢复为改动前实现。

**4121006 选弹逻辑对齐客户端 `sub_949F5C`（已完成）：**

| 文件 | 修改 |
|------|------|
| `src/Application.Core/Game/Players/Item.cs` `GetProperBulletItem(int useCount)` | 返回值由 `Item?` 改为 `int`（itemId，0 表示没有）；按 USE 槽位 1→limit 扫描，按完整 itemId 累计同一 itemId 的多个槽数量（要求 `quantity > 0`、`Level >= ReqLevel`、`IsCorrectBulletItem`、排除冰/火弹丸），按首次出现顺序返回第一个累计 `>= useCount` 的 itemId，不再要求单槽数量达标 |
| `src/Application.Core/Game/Gameplay/AttackRangedInfo.cs` `GetBulletItem(int bulletCount)` | 返回 `int` itemId；`BulletPosition > 0` 仍校验该槽 `quantity >= bulletCount` 与武器匹配；`BulletPosition == 0` 回退到 `GetProperBulletItem`；`DisplayBulletItemId` 使用 itemId |
| `src/Application.Core/Game/Players/Character.cs` | 飞镖加成改为通过 `ItemInformationProvider.GetItemTemplate(activeBullet)` 取 `BulletItemTemplate` |
| `src/Application.Core/Server/StatEffect.cs` | `CheckItems.BulletItem` → `BulletItemId`；`CanApply` / `ApplyCasterCost` 使用 itemId，消耗改走 `InventoryManipulator.removeById(...)`，`RechargeBalanceFury` 传 itemId |
| `src/Application.Core/Server/life/PlayerAttackEffect.cs` | 使用 `GetBulletItem` 返回的 itemId，消耗改走 `InventoryManipulator.removeById(...)`，`RechargeBalanceFury` 传 itemId |
| `src/Application.Core/Client/inventory/manipulator/InventoryManipulator.cs` | `RechargeBalanceFury(Player, int bulletItemId)` 改为按 itemId 在 USE 栏查找剩余数量 `<= 10` 的平衡之怒槽并补充；`removeById` 按 itemId 跨槽累计扣除 |

与客户端 `sub_949F5C` 仍存在的细微差异（服务端多用途函数，未强求逐字一致）：

- 客户端要求 `weapon_type == 47`（爪）且 `IsAbleToConsume(itemId, 0)`（`CheckUseRequirement == 0`）；服务端 `GetProperBulletItem` 同时服务弓/弩/枪等射击武器（`IsShootingWeapon` + `IsCorrectBulletItem`），等级要求走 `ReqLevel`，未实现地图等使用限制。
- 客户端累计只对 4121006 生效；服务端 `GetProperBulletItem` 作为统一回退（含 `AttackRangedInfo` 的 `BulletPosition == 0` 回退、`Character` 攻击力计算）也采用累计口径；`BulletPosition > 0` 的主路径仍按客户端指定槽 `quantity >= bulletCount` 校验。
- `removeById` 按 itemId 从槽位顺序扣除，若同一飞镖分散在多个槽，扣除的槽可能与客户端 `BulletPosition` 指定的槽不同（扣除总量一致）。

### 4.5 2301002 双包在服务端处理现状与修复

> 以下先记录修复前（`9d9d301d2` 重构后）的现状，再记录已应用的修复；客户端协议依据见 §3.4。

0x5B 到达 `SpecialMoveHandler`（`src/Application.Core/Channel/Net/Handlers/SpecialMoveHandler.cs`）：

1. `HandlePacket` 只解析前 9 字节（`update_time`、`skillid`、`clientSkillLevel`）；2301002 剩余 3 字节（`partyBitmap(1)+padding(2)`）当前不解析，`p.available()` 为 3，不会进入 `available() == 5` 的 `pos` 读取，也不属于 Magnet / 9101000 / `%10000000 == 1004` 分支。
2. `GetPlayerSkillEffect(skillid, clientSkillLevel, !chr.isGM())`（`Skill.cs:69`）会校验技能存在、非 GM 的职业可用性、玩家已学等级 ≥ 客户端上报等级且 >0；随后 `CanUseSkill()`（存活 + 非无法攻击的变身）、`CheckInnerCooldown(now, effect)`。
3. `effect.applyTo(chr, pos)`（`StatEffect.cs` → `ApplySkill`）执行 `CanApply`、`GetAffectedPlayers`（按 `isPartyBuff` + 施法者朝向/范围选择队伍成员）、队伍成员治疗/自身治疗、`CalcMpRecovery`、`ApplyCasterCost` 扣 MP；有 MP 消耗时 `applyHpMpChange` → `UpdateStats(..., true)` 会发 `STAT_CHANGED(enableActions=1)`。
4. `chr.CommitInnerCooldown(now, effect)`（`Skill.cs:307`）写入 `_nextSkill[2301002] = now + GameConstants.SkillInnerCooldown`（当前为 150ms）以及 `_nextSkillGlobal = now + GameConstants.GlobalSkillInnerCooldown`（150ms）。`SpecialMoveHandler` 末尾没有 2301002 专属分支。

紧接着 0x2E 到达 `MagicDamageHandler` → `AbstractDealDamageHandler.HandlePacket`（`src/.../AbstractDealDamageHandler.cs`）：

1. `AttackPacketDecoder.Decode(p, chr, AttackPacketType.Magic)` 解码魔法包（支持 `numAttacked == 0` 的 Heal 无目标包）；`attack.Validate()` 从 `SkillFactory` 取 `Skill` 并设置 `RawAttackEffect = mySkill.getEffect(skilllevel)`；`AttackDamageValidator.Validate` 中已有 Heal 专用最大伤害公式（`AttackDamageValidator.cs:114`，`speed = 7`）与目标校验。
2. `HandlePacket` 第 89 行执行 `chr.CheckInnerCooldown(now, attack.RawAttackEffect)`。正常情况下 0x5B 与 0x2E 是同一帧先后发出的，距 `CommitInnerCooldown` 不足 150ms（且全局 CD 也已写入），因此 **MagicDamage 会先被判定“无视了内置CD”并 `AddPoint(FAST_ATTACK, ...)` 后直接 return**；即使服务端排队使间隔超过 150ms 通过这一关，下一步仍会失败。
3. `ApplyAttackSkill`（`AbstractDealDamageHandler.cs:165-191`）对 `RawAttackEffect is StatEffect` 的分支中，`attack.skill == Cleric.HEAL` 是空分支，随后落到函数末尾 **`return false`**；`HandlePacket` 第 96–100 行据此 `AddPoint(PACKET_EDIT, "释放技能未通过服务端校验")` 并 return，**不会执行 `CommitInnerCooldown`、`HandleAttack`（`MagicDamageHandler` 广播 `PacketCreator.magicAttack`）和 `applyAttack` 伤害结算**。
4. 同为空分支的 `Aran.BODY_PRESSURE`、`Marauder.ENERGY_CHARGE`、`ThunderBreaker.ENERGY_CHARGE`、`DawnWarrior.FINAL_ATTACK`、`WindArcher.FINAL_ATTACK` 也都会落到同一个 `return false`。重构前（`9d9d301d2^`）这些技能是在 `if (attack.skill != Cleric.HEAL) { ... }` 内**跳过 `attackEffect.applyTo` 后继续执行攻击广播/伤害**（`BodyPressure`/`EnergyCharge`/`FA` 由专门分支跳过 applyTo 但继续后续流程）；当前实现把“跳过技能效果”误写成了“返回 false”。

**客户端验证的行为要求**：2301002 的治疗、队伍治疗与 MP 消耗已由 0x5B 的 `applyTo` 完成；随后的 0x2E 只应校验目标/伤害、广播并结算对不死系怪物的伤害，**不能再次调用 `attackEffect.applyTo`（否则重复扣 MP/治疗），也不能被前一个包刚提交的同一技能/全局内置 CD 挡住**。修复前服务端对 2301002 的实际效果是：0x5B 的治疗与扣蓝生效，但 0x2E 的伤害/广播被拒绝并产生 Autoban 点数。

**已应用的修复（2026-12-24）：**

| 文件 | 修改 |
|------|------|
| `src/Application.Core/Channel/Net/Handlers/AbstractDealDamageHandler.cs` `ApplyAttackSkill` | Heal、BodyPressure、EnergyCharge、DawnWarrior/WindArcher FA 这些“跳过 `applyTo` 但继续攻击流程”的分支改为 `return true`，不再落到函数末尾 `return false` |
| `src/Application.Core/Game/Players/Skill.cs` | 新增一次性 Heal 跟随攻击令牌 `MarkHealFollowUpAttack(now)` / `TryConsumeHealFollowUpAttack(now)`（有效期 `HealFollowUpAttackWindow = 2000ms`），与 `_nextSkill` 一起位于 Player 技能 partial |
| `src/Application.Core/Channel/Net/Handlers/SpecialMoveHandler.cs` | 0x5B 的 `effect.applyTo` 成功后，若 `skillid == Cleric.HEAL`，在 `CommitInnerCooldown` 前调用 `chr.MarkHealFollowUpAttack(now)`；失败或非 Heal 不发放令牌 |
| `src/Application.Core/Channel/Net/Handlers/AbstractDealDamageHandler.cs` `HandlePacket` | 对 `attack.skill == Cleric.HEAL` 且启用内置 CD 校验的处理，必须先成功消费上述令牌；无令牌视为“Heal 攻击包缺少对应的 SPECIAL_MOVE”并 `PACKET_EDIT` 返回。令牌有效时跳过该包的 `CheckInnerCooldown` 与 `CommitInnerCooldown`（同一施放的 0x5B 已完成校验并提交 CD），但仍走解码、伤害校验、`ApplyAttackSkill`（返回 true 且不重复 applyTo）、广播与 `applyAttack` 结算 |

行为变化：合法客户端的一次 2301002 施放（0x5B → 0x2E）现在 0x5B 负责治疗/扣 MP 并提交 150ms 冷却，0x2E 消费令牌后完成魔法攻击广播与不死系伤害，不再触发 FAST_ATTACK/PACKET_EDIT；单独伪造的 0x2E（没有成功执行的 0x5B）会被拒绝。构建验证：`dotnet build "./src/Application.Host/Application.Host.csproj"` 0 错误。

---

## 5. 已验证与未确认

**客户端已验证（反编译/反汇编 + 跳转表）：**

- 全二进制写入 `COutPacket(91)` 的 8 个函数及各自包布局（§2.1–§2.8）。
- `SendSkillUseRequest` 的字段出现顺序、`2321006` 无 bitmap 时不发包、`4121006` 必须取到 itemId。
- `is_antirepeat_buff_skill` 的 46 个技能 ID（比较树逐条解码，区间 0xB8A584..0xB8A589 等）。
- `DoActiveSkill_StatChange` 的 `a5` 位语义与 4 个调用点的参数；仅 2311001 使用 `a5=6`。
- `sub_96A33A` / `sub_96B140` 的调用点与技能分派列表；9101004 不走 `sub_96A33A`；`sub_96B140` 的落点计算（偏移 ±200/±45、地图边界钳制、foothold 吸附）。
- `sub_96C215` 的 count 上限 15、success 为 `*v43 == 3`、direction 取 `[this+348]&1`。
- `sub_949F5C`：爪类武器、`bulletConsume`（+0x118）=200、USE 栏 207xxxx、`IsAbleToConsume` = `CheckUseRequirement == 0`、同一 itemId 跨槽累计 ≥ 200 返回 itemId。
- `DoActiveSkill_Heal` / `TownPortal` / `SmokeShell` / `RecoveryAura` 仅对应单一技能 ID。
- `FindParty` 的空队伍 bitmap = `0x80`、2321006 的 GM 过滤；`FindHitMobInRect` 数量可为 0。
- `DoActiveSkill`（0x966F7A）入口拒绝条件（地图禁用、暗影/禁行动、`CanSendExclRequest(200,0)`、技能等级/本地 CD/消耗校验等）与分派表：0x5B 仅由主动技能/状态/召唤/治疗/定点分支发出；攻击技能走 44/45/46，`DoActiveSkill_Prepare` 走 0x5D；Monster Magnet 由 `OnKeyDownSkillEnd` 调 `sub_96C215` 发 0x5B。
- 2301002 `DoActiveSkill_Heal`（0x96A69D）的完整条件与顺序：先发 0x5B（`partyBitmap(1)+0(2)`，写 pending `+0x20A4/+0x20A8`）→ 立即 `TryDoingMagicAttack`（0x95571F）发 0x2E MagicAttack；Heal 特效矩形走 `sub_94BEBB`/`dbl_AF82C8`/`sub_678760`，无目标也发送 0 目标 0x2E；`TryDoingMagicAttack` 不检查 pending。
- 服务端 2301002 双包修复（§4.5）：0x5B 成功后发放一次性 Heal 跟随攻击令牌；0x2E 必须消费令牌并跳过重复的 `CheckInnerCooldown`/`CommitInnerCooldown`；`ApplyAttackSkill` 的 Heal 与其他跳过 `applyTo` 分支返回 `true`，攻击广播/伤害结算恢复，同时拒绝缺少 0x5B 的伪造 Heal 攻击包。

**未完全确认 / 依赖推断：**

- 没有逐个技能从 `DoActiveSkill` 的 7 万余字节反编译中穷举出全部 4xx/5xx 技能的 `a5` 取值；如果未来重新实现完整解析，只对 `2311001` 按 ID 特判，若发现另一技能使用 `a5=6` 会被 4 字节余数分支误判。
- `sub_96A33A` 中目标列表对象（`dword_BEBFA8` 对象池 +4520 字段）的精确语义未做字段级验证。
- `22161003`、`1001003`、`12100996..12100999`、`22171000`、`22181000` 在当前仓库 Skill.wz 中缺失；若重新实现解析需按客户端硬编码保留。
- 各技能 `tDelay` 具体数值（ACTIONDATA/ACTIONINFO 计算）未逐一核对。
- 服务端 `GetProperBulletItem` 未实现客户端 `CheckUseRequirement` 的全部条件（仅 `ReqLevel`）；`removeById` 与客户端指定 `BulletPosition` 槽的扣除差异见 §4.4。

---

## 6. 本次改动文件（最终状态）

- 已回滚：`src/Application.Core/Channel/Net/Handlers/SpecialMoveHandler.cs`、`src/Application.Shared/Constants/Skill/SkillIds.cs`（恢复到改动前）。
- 保留的代码改动（参与 4121006 选弹与消耗链路）：`Item.cs`、`AttackRangedInfo.cs`、`Character.cs`、`StatEffect.cs`、`PlayerAttackEffect.cs`、`InventoryManipulator.cs`（详见 §4.4）。
- 文档：新增本文件；更新 `docs/ida/CUserLocal_SendSkillUseRequest_坐骑技能尾部tDelay_分析.md`、`docs/ida/CUserLocal_技能内置CD_分析.md`、`docs/ida/CUserLocal_子弹消耗字段BulletCount与BulletConsume_分析.md`、`docs/ida/CUserLocal_攻击包_客户端发包结构_分析.md` 的关联引用与结论。本文件按约定不加入 `RuaMS.slnx`。
- 本次 2301002 触发条件与双包修复：更新文档 §3.3、§3.4、§4.5、§5；修改 `SpecialMoveHandler.cs`、`AbstractDealDamageHandler.cs`、`Skill.cs` 三个服务端文件。
