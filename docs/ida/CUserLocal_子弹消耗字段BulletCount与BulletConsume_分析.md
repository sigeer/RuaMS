# SKILLLEVELDATA `bulletCount`（+0x10C）与 `bulletConsume`（+0x118）客户端差异分析

> IDA 数据库：`Angel.i64`（v83，镜像基址 `0x400000`）
> 服务端对照：`src/Application.Core/Server/StatEffect.cs`（`CanApply` 的 bullet 段、`ApplyCasterCost`）、
> `src/Application.Core/Server/life/PlayerAttackEffect.cs`、`src/Application.Core/Game/Gameplay/AttackRangedInfo.cs`、
> `src/Application.Core/Game/Players/Item.cs`（`GetProperBulletItem`）、`src/Application.Core/Game/Skills/SkillFactory.cs`
> 关联文档：`docs/ida/CUserLocal_攻击包_客户端发包结构_分析.md`（§2.3 / §3.3 / §8，同一组射击发包与
> `GetProperBulletPosition` 的调用上下文）、`docs/ida/CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md`
> （4121006 `nSpiritJavelinItemID` 在 0x5B 包体中的位置与完整解析）

---

## 1. 结论速览

1. 客户端只有一个“本次射击需要消耗的子弹数量”计算点：**`CUserLocal::GetProperBulletPosition`（0x949B5D）**。
   它按固定优先级读两个字段：
   `v45 = fuse(LevelData + 280 /*bulletConsume / +0x118*/)`；为 0 时取 `fuse(LevelData + 268 /*bulletCount / +0x10C*/)`；仍为 0 取 1。
   **两个字段对这个函数的语义完全相同**（“本次需要持有多少发子弹/飞镖”），`bulletConsume` 只是优先级更高。
2. 紧接着（0x949C02）：**只要 SHADOWPARTNER（SecondaryStat `+0x2560` = `+0x42C` 位 26）的 fuse 值非 0，`v45 *= 2`**。
   这一步对 `bulletConsume` 来源的 `v45` 与 `bulletCount` 来源的 `v45` **一视同仁**，客户端没有对 `bulletConsume` 豁免影子分身的加倍。
3. `bulletCount`（+0x10C）另有第二个客户端用途：**伤害行数**。
   `TryDoingShootAttack`（0x954370 附近）与旁观者 `CUserRemote::OnShootAttack`（0x9813E9 附近）都用
   `max(1, fuse(LevelData + 0x10C))` 作为每目标伤害段数的乘数之一；`bulletConsume`（+0x118）**不参与**伤害行数计算。
4. 客户端对 `bulletConsume` 唯一一处技能特化：**4121006（NightLord.SHADOW_STARS 暗器伤人）** 的施放前置检查
   `sub_949F5C`（由 `CUserLocal::DoActiveSkill_StatChange` 0x969E21 在 0x96A260 比较 `skill == 4121006` 后调用，
   0x96A26E）。它读 `fuse(LevelData + 0x118)`（200），**不乘 SHADOWPARTNER**，要求爪类武器（weapon_type == 47），
   并把 USE 栏里**同 itemId 的 207xxxx 飞镖各槽数量求和** ≥ 200 才算可施放；返回该 itemId 作为
   `SendSkillUseRequest` 的 `nSpiritJavelinItemID`（ct 包 0x5B 中仅 4121006 额外写的 4 字节）。不足则聊天提示并中止。
5. 服务端的 `StatEffect.CanApply` 现在是 `bulletCount = BulletCount + BulletConsume`，然后
   `if (!IsBuff && (SOULARROW || SHADOW_CLAW)) bulletCount = 0;` 与
   `if (bulletCount > 0 && !IsBuff && SHADOWPARTNER) bulletCount *= 2;`。
   对 **攻击类技能**（4111005 / 5201001 / 14111002：非 buff、纯 `bulletConsume`）这与客户端 `GetProperBulletPosition`
   一致（有影子分身时需要 2 倍持有量，服务端也扣 2 倍，`bulletConsume` 不豁免）。
   对 **4121006（IsBuff=true，`SkillFactory` 白名单）** `!IsBuff` 不成立：SOULARROW / SHADOW_CLAW 不会清零，
   SHADOWPARTNER 也不加倍，服务端固定要求并扣除 `bulletConsume` = 200，与客户端 `sub_949F5C` 只要求总持有量 ≥ 200、
   不乘影子分身的结论一致。

---

## 2. 客户端证据（函数 / 地址 / 行为）

### 2.1 `CUserLocal::GetProperBulletPosition`（0x949B5D，返回 USE 槽，`*a4` 输出 USE 子弹 itemId，`*a5/*a6` 输出 CASH 栏子弹）

反编译关键片段（示意，字段偏移以 SKILLLEVELDATA 起始为基准）：

```c
result = is_shooting_weapon(*(this + 315));           // 0x949B90 非射击武器直接返回 0
if (result) {
    if (!a2 /* skillEntry */) {
        v45 = 1;                                      // 普攻（skill=0）：0x949BEC 分支
    } else {
        LevelData = SKILLENTRY::GetLevelData(a3);     // 0x949BA4..0x949BAF
        v45 = fuse(LevelData + 280 /*0x118*/);        // bulletConsume 优先：0x949BB5 add eax,118h
        if (v45 == 0) {
            LevelData = SKILLENTRY::GetLevelData(a3); // 0x949BD4
            v45 = fuse(LevelData + 268 /*0x10C*/);    // 回退到 bulletCount
        }
        if (v45 == 0) v45 = 1;
    }
    if (fuse(CWvsContext + 0x2560 /* SHADOWPARTNER, SecondaryStat +0x42C */))  // 0x949BF5..0x949C12
        v45 *= 2;
    ...
    // USE 栏扫描：is_correct_bullet_item(weaponType, itemId) && quantity >= v45 && IsAbleToConsume(itemId, 0)
    // 火焰喷射器/冰霜喷射器 5211004 / 5211005 先按 2331xxx / 2332xxx 弹丸类型筛
    // SHADOW_CLAW (fuse(+0x654) > 0) 分支去 USE 栏找 itemId == 2069999 + fuseValue（0x949C43 起）
}
```

- 普通分支按**单槽**校验 `quantity >= v48`（0x949D58 取值、0x949D5B `jl` 跳过；另一武器分支 0x949E48/0x949E4B 相同），
  不会把同 itemId 的多个槽相加：两个 `A×1` 的槽使用 `bulletCount=2` 的双飞斩（4001344 / 14001004）时，每槽均为 1 < 2，
  `GetProperBulletPosition` 返回 0，`TryDoingShootAttack` 无法发出攻击包。
- `LevelData + 280`（0x118 / 换算为 4 字节下标 70）对应 WZ `bulletConsume`；`LevelData + 268`（0x10C / 下标 67）对应 WZ `bulletCount`
  （依据见 §2.3 的取值对照）。
- 0x949C15 起读 `CWvsContext + 0x2788/+0x2790`（SecondaryStat + 0x654 / 位 40 = SHADOW_CLAW）决定是否走 `2069999 + v` 的分支。
- **调用点**（用于确认 `GetProperBulletPosition` 在客户端是“可用性检查”而非“扣品动作”）：
  - `TryDoingShootAttack`（0x953BCA）：发包前校验，`v45` 即本次射击所需数量；若 SOULARROW 或 `sub_7667EE(skill)` 为真则跳过。
  - `CUserLocal::Update`（0x94BB0C）：`GetProperBulletPosition` 返回 0 且 SOULARROW 未开时聊天 `0xB21`（“子弹不足”）。
  - `CUserLocal::HandleCtrlKeyDown`（0x94E3C6）、`DoActiveSkill_ShootAttack`（0x969867 / 0x969925）、`DoActiveSkill_Prepare`（0x96AD59）：
    同样只看返回的 USE 槽是否为 0，而不是扣数量。
  - `CUIItem::Draw`（0x81E04D）、`sub_5C22E2`（0x5C262A）：仅用于 UI/图标上的飞镖展示。
- 客户端从不修改背包数量（物品扣除由服务端下发 `modifyInventory` 等包），所以客户端只通过这些前置检查拦住“数量不够”的射击。

### 2.2 `CUserLocal::TryDoingShootAttack`（0x9537D5）对 `+0x10C` 的使用：伤害行数

```text
0x953B21..0x953B4A : var_B0 = fuse(+0x2B8)!=0 (SOULARROW) ; var_E4 = fuse(+0x654)!=0 (SHADOW_CLAW) ;
                     var_D8 = fuse(+0x42C)!=0 (SHADOWPARTNER)，skill == 14101006 时强制清零
0x954370..0x954397 : var_84 = max(1, fuse(LevelData + 0x10C /*bulletCount*/))     // 0x954375 push [eax+114h]; add eax,10Ch
0x9543D5..0x9543F1 : var_94 += (SP ? 60 : 0) ... var_34 = 2 当 SHADOWPARTNER 且 skill != 4121003（0x3EE1AB）
0x954791..0x9547DB : var_8C = max(1, fuse(LevelData + 0x100 /* +0x108 fuse key */))
                     var_1C+4 = min(15, var_8C * var_34 * var_84)   // 每目标伤害段数的上限
```

- OnShootAttack 0x9813E9 读 `+0x10C`、0x98141F 读 `+0x100` 并同样取 `max(1, .)`；随后 0x981447 读 `+0x42C`（SHADOWPARTNER）
  使 `var_3C = 2`，用于逐目标伤害段数的断言/解码。
- 对照 WZ：
  - 4121007 Triple Throw：WZ 只有 `bulletCount=3`（没有 `attackCount`），三连三发 → 伤害段数 3（有影子分身 6）。
  - 4111005 多重飞镖：WZ `bulletConsume=3, mobCount=4`，没有 `bulletCount` → `fuse(+0x10C)=0` → `max(1, 0)=1`，每目标 1 段（×2 影子分身）。
  - 5201001 Invisible Shot：`bulletConsume=1, mobCount=3` → 每目标 1 段。
  - 4111002 / 14111000 影子分身本身没有 `bulletCount` / `bulletConsume` 字段；加倍是 `fuse(CWvsContext + 0x2560) != 0` 触发的代码逻辑。
- 注：`+0x10C` 与 WZ `bulletCount` 的对应关系以 `GetLevelData` 读取偏移和 `ZtlSecureFuse` 参数互证
  （`0x954375 push [eax+114h]`、`0x95437B add eax, 10Ch` 中的 `+0x114` 是 fuse 的 key，不是独立字段）。
- `+0x100` 尚未确认对应 WZ 字段（服务端当前模板里 `AttackCount` 默认 1，`wz/Skill.wz` 中只有少数职业模组 WZ 有 `attackCount`；
  未影响本次 `bulletCount`/`bulletConsume` 的结论）。

### 2.3 4121006 暗器伤人（SHADOW_STARS）的专用前置检查 `sub_949F5C`

```c
// sub_949F5C(CUserLocal* this, void** skillEntry, int skillLevel)
if (!a2 || get_weapon_type(*(this + 315)) != 47) return 0;            // 必须爪类武器
LevelData = SKILLENTRY::GetLevelData(a3);
v18 = fuse(LevelData + 280 /* bulletConsume = 200 */);                 // 0x949FB0
if (v18 <= 0) return 0;
// USE 栏（GetItem 类型 2，槽位 1..limit）：对每个 Data/10000 == 207 && quantity > 0 && IsAbleToConsume(itemId, 0) 的槽 i：
//   v25 = 槽 i 当前数量
//   再累加后续槽 j = i+1..limit 中完整 itemId 相同者（GetData(+0xC) 相等）的数量
//   若 v25 >= v18（200）→ 返回槽 i 的完整 itemId
return 0;
```

- `IsAbleToConsume(itemId, 0)`（**0xA10579**）调用 `CItemInfo::CheckUseRequirement(itemInfo, itemId, 0) == 0`，即物品使用条件（等级/地图等要求）校验通过；第二参数 0 表示不弹聊天提示。
- 选择规则是**同一 itemId 跨多个 USE 槽累计**总数 ≥ `bulletConsume`（例如两个槽各 120 个也可），不是要求某个单槽数量 ≥ 200；扫描按槽位 1→limit 顺序，返回第一个累计达标槽位的 itemId。
  具体顺序：对每个候选槽 i 先取自身数量 `v26`（0x94A079），再内层循环 j=i+1..limit 累加完整 itemId 相同的槽（0x94A07F..0x94A0D4），
  达到阈值即跳到 0x94A0F1 返回槽 i 的 itemId（0x94A0D9/0x94A0DC）。因此 USE 槽位依次为 `A×1、B×200、A×199` 时，
  i=槽1 得到的 A 合计为 `1+199=200`，直接返回 **A**，不会改选槽2自身已有 200 的 B；若 A 合计不足（如 `A×1、B×200、A×198=199`），
  i=槽1 失败后才到 i=槽2 返回 B。服务端 `GetProperBulletItem` 用 `OrderedDictionary` 按首次出现顺序筛选总持有量 ≥ `useCount` 的 itemId，与此一致。

- 调用方：`CUserLocal::DoActiveSkill_StatChange`（0x969E21）在 `0x96A260 cmp [edi], 3EE1AEh`（4121006）命中后 0x96A26E 调用；
  返回值非 0 才走到 0x96A2BF 的 `SendSkillUseRequest(..., nSpiritJavelinItemID = 返回值)`（0x96A2D4）；
  为 0 时 0x96A27A.. 聊天 `0xB1A` 并返回 0 中止。`SendSkillUseRequest`（0x96D480）中 `if (*v11 == 4121006) Encode4(nSpiritJavelinItemID)`（0x96D622）正是
  ct 0x5B 包的特例字段。
- `DoActiveSkill_StatChange` 内对 4121006 **只有**这一个子弹相关分支（对整个 0x969E21..0x96A33A 扫描 `GetProperBulletPosition` / `L0x10C` / `fuse` 偏移均无其它命中），
  且 4121006 不经过 `GetProperBulletPosition`（该函数 8 个调用点中没有 `DoActiveSkill_StatChange`）。
- **跨槽累计只与技能 ID 4121006 绑定，与字段类型无关**：`DoActiveSkill_StatChange` 在 `0x96A260` 直接用技能常量
  `0x3EE1AE`（4121006）判断并调用 `sub_949F5C`，不复用 `GetProperBulletPosition`。若其它带 `bulletConsume` 的技能
  （如 4111005 `bulletConsume=3`）走 `GetProperBulletPosition`，仍按单槽 `quantity >= v48` 校验，不会跨槽相加。
- `sub_949F5C` 对 `v18` 的用法是 `v25 >= v18` 的**总持有量下限**，不是“扣除 200”：既不读 SHADOWPARTNER（`+0x2560`），
  也不读 SHADOW_CLAW / SOULARROW。客户端没有任何“影子分身让暗器伤人扣 400”的代码。
- 对比：旧版服务端（重构前，`4ddb496eb` 及之前的 `StatEffect.ApplyEffect`）在 `isShadowClaw()` 分支里直接
  `GetProperBulletItem(getBulletConsume())` 扣除，没有乘法；本次重构（`005264db9`）统一为
  `bulletCount += BulletConsume; if (SHADOWPARTNER) bulletCount *= 2;`。

### 2.4 客户端其它可能读取这两个字段的地方（已排除）

- 在 0x700000..0x9B0000 范围所有 `GetLevelData` 调用者里检索 `+0x118` 的读操作：仅 `GetProperBulletPosition`（0x949BB5）与 `sub_949F5C`（0x949FBB）两处。
- 检索 `+0x10C` 的读操作：`GetProperBulletPosition`（0x949BDA）、`TryDoingShootAttack`（0x95437B）、`OnShootAttack`（0x9813F4）三处。
- 技能常量 `4121006`（0x3EE1AE）在 .text 中的直接引用只有 `DoActiveSkill_StatChange` 与 `SendSkillUseRequest` 两处。
- `CSkillInfo::CheckConsumeForActiveSkill`（0x764256）读 LevelData 的 `mpCon/hpCon/moneyCon/itemCon/itemConNo/x`（+0xA0/+0x94/+0xAC/+0xB8/+0xC4/+0x13C），
  不涉及 `+0x10C` / `+0x118`；4111002 的引用（0x76456A）是其对 4111004（Shadow Meso）让影子分身提高 ***MP 消耗*** 的 `x` 字段分支，不是子弹。
- 技能“消耗子弹”的扣减在客户端不存在；扣多少完全由服务端决定并下发背包变化。

### 2.5 平衡之怒（BALANCED_FURY = 2070018）的“自动补充”客户端证据

客户端二进制中**没有**任何针对 2070018 的硬编码分支，也没有“剩余 <= 10 自动补满”的逻辑：

- 在整个映像（`0x401000`~`0xe95000`，代码与数据段）搜索 32 位立即数 `0x1F9602`（2070018）无命中；同法搜索 4121006 (`0x3EE1AE`) 可在 `0x96A262` 命中，证明搜索方式有效。
- 客户端函数名中无 Recharge / 平衡之怒的专门函数；子弹校验 `GetProperBulletPosition`（0x949B5D）与 `sub_949F5C`（0x949F5C）均未引用 2070018（`sub_949F5C` 只判断 `itemId/10000 == 207` 与 `IsAbleToConsume`）。
- WZ 数据：`String.wz/Consume.img.xml` 中 `2070018` 的描述为 “Ancient Shadowknight throwing stars made from black crystal. These can be recharged when used up.\nAttack+30”（与普通飞镖 2070016 的 “Once they run out, they need to be recharged.” 同类，只是说明用完后可充能）；`Item.wz/Consume/0207.img.xml` 的 `02070018/info` 只有 `slotMax=800`、`unitPrice=1`、`incPAD=30`、`reqLevel=70`，没有自动补充专用字段。
- 客户端不负责扣除弹药数量（扣除由服务端下发），也没有触发自动补充的客户端请求，因此“剩余 <= 10 时自动补满”是服务端实现规则（`InventoryManipulator.RechargeBalanceFury`），客户端侧唯一相关文字只有物品描述，无法从客户端推出 `<= 10` 阈值或“自动补满”本身。

---

## 3. WZ 字段分布（`wz/Skill.wz`）

| 字段 | 技能 | 值 | 备注 |
|------|------|----|------|
| `bulletConsume` | 4111005 多重飞镖（Hermit） | 3 | 无 `bulletCount`，mobCount=4 |
| `bulletConsume` | 4121006 暗器伤人（NightLord） | 200 | 有 `time`（buff），无 `bulletCount` |
| `bulletConsume` | 5201001 快枪手 Invisible Shot | 1 | 无 `bulletCount`，mobCount=3 |
| `bulletConsume` | 14111002 多重飞镖（NightWalker） | 3 | 无 `bulletCount`，mobCount=4 |
| `bulletCount` | 3001005(2)、3111006(4)、3211006(4)、4001344(2)、4121007(3)、5001003(2)、5210000(3)、5221007(3)、13001003(2)、13111001(4)、13111007(3)、14001004(2)、14111005(3) | … | 无 `bulletConsume` |

没有任何技能同时拥有两个字段；因此客户端“先 0x118 再 0x10C”的优先级在当前 WZ 中不产生组合效果。
`+0x118` 之前是否还有别的值：不是，0x949BB5 紧接 `GetLevelData` 后唯一读的就是它。

## 4. 与服务端代码的映射

| 客户端行为 | 服务端位置 | 当前实现 | 一致性 |
|------------|-----------|----------|--------|
| `v45 = bulletConsume ?: bulletCount ?: 1` | `StatEffect.CanApply` 行 ~926-943 | `bulletCount = skillLevelData.BulletCount; bulletCount += skillLevelData.BulletConsume;`（无字段时由外层 `> 0` 跳过） | 基本一致；无字段的技能不走子弹校验（客户端普攻/无字段技能相当于需要 1 发，但只对 `is_shooting_weapon` 且会发射的路径生效） |
| `!IsBuff && (SOULARROW || SHADOW_CLAW)` → 0 | 行 938 | `if (!IsBuff && (soulArrow || shadowClaw)) bulletCount = 0;` | 与客户端 `TryDoingShootAttack` 0x953B98–0x953BAA（SOULARROW 经 `sub_7667EE` 跳过 GetProperBulletPosition）对应；服务端按 `HasBuff(SHADOW_CLAW)` 判断 buff 是否存在，不依赖 buff 值（当前 `statups[SHADOW_CLAW] = x`，曾设为 0，用 `HasBuff` 两种取值都成立）；对 IsBuff 技能不适用（客户端 4121006 走 `sub_949F5C`，不读这两个状态） |
| SHADOWPARTNER → `v45 *= 2`（仅非 buff） | 行 943–946 | `if (bulletCount > 0 && !IsBuff && applyfrom.HasBuff(BuffStat.SHADOWPARTNER)) bulletCount *= 2;` | 攻击技能与 `GetProperBulletPosition` 0x949BF5–0x949C12 一致（包括对 bulletConsume 也加倍）；4121006 因 `!IsBuff` 不成立而与 `sub_949F5C` 一致（不乘 SP，只要求 200） |
| 4121006 前置：总持有 ≥ `fuse(+0x118)`，不乘 SP | `StatEffect.CanApply`（IsBuff=true，见 §4 末条） | 要求并扣 `BulletConsume` = 200（不加倍、不被 SOULARROW/SHADOW_CLAW 清零）；`GetProperBulletItem` 按同 itemId 跨 USE 槽累计返回 itemId，再用 `removeById` 扣除 | 与 `sub_949F5C` 的 200 阈值和“同 itemId 多槽累计”一致；剩余细微差异见 §5 |
| 普通攻击每次消耗 1（SP ×2） | `PlayerAttackEffect.ApplyTo` | `bulletCount = (HasBuff(SOULARROW) \|\| HasBuff(SHADOW_CLAW)) ? 0 : 1; bulletCount > 0 && HasBuff(SHADOWPARTNER) ? *= 2`，再用 `RangedInfo.GetBulletItem(bulletCount)`（返回 itemId）；仅 `bulletCount > 0` 才 `removeById` + `RechargeBalanceFury(attacker, itemId)` | 与 `GetProperBulletPosition` 普攻分支 `v45=1`（0x949BEC）及 SP 加倍一致；用 `HasBuff` 判断 buff 存在，不依赖 buff 值，bulletCount 为 0 时只校验 `GetBulletItem(0)` 的存在、不扣也不充值 |
| 伤害行数 `min(15, max(1, +0x10C) × (SP ? 2 : 1) × max(1, +0x100))` | `AttackDamageValidator.Validate` 行 ~436 | `maxattack = max(1, max(effect.getBulletCount(), effect.getAttackCount())); if (shadowPartner) maxattack *= 2;` | 与客户端基数来源不完全一致（见 §5）：成员 `bulletCount` 在构造时仅取 `skillData.BulletCount`（`StatEffect.cs` 行 350），不包含 `BulletConsume`，而 `CanApply` 的局部 `bulletCount = BulletCount + BulletConsume` 不改成员；对 4111005（`bulletConsume=3`）等纯 `bulletConsume` 技能，客户端 `+0x10C=0 → 1`，服务端 `max(getBulletCount()=0, getAttackCount()=1)` 恰好也得 1；若某技能有 `bulletCount` 同时还有 `bulletConsume` 才会差 |

已确认的服务端实现要点（读代码核对）：

- `StatEffect` 构造（`src/Application.Core/Server/StatEffect.cs` 行 348-351）：`attackCount = skillData.AttackCount; bulletCount = (short)skillData.BulletCount;`。
- `CanApply`（行 925-956）：`int bulletCount = 0; if (skillLevelData.BulletCount > 0 || skillLevelData.BulletConsume > 0) { ... bulletCount += skillLevelData.BulletCount; bulletCount += skillLevelData.BulletConsume; if (!IsBuff && (soulArrow || shadowClaw)) bulletCount = 0; if (bulletCount > 0 && !IsBuff && applyfrom.HasBuff(BuffStat.SHADOWPARTNER)) bulletCount *= 2; }`
  随后 `attackInfo?.RangedInfo != null ? attackInfo.RangedInfo.GetBulletItem(bulletCount) : applyfrom.GetProperBulletItem(bulletCount)`；`checkingItems.BulletCount = bulletCount;`。
- `ApplyCasterCost`（行 1348-1352）：改为 `InventoryManipulator.removeById(..., checkItems.BulletItemId, checkItems.BulletCount, false, true)` 后 `RechargeBalanceFury(applyfrom, checkItems.BulletItemId)`（按 itemId 跨槽扣除；平衡之怒剩余 <=10 的槽自动补满）。
- `Player.GetProperBulletItem(int useCount)`（`src/Application.Core/Game/Players/Item.cs` 行 474）：返回 itemId（0 表示无）；按 USE 槽位 1→limit 扫描，对同一完整 itemId 的多个槽累计数量，达到 `useCount` 即返回该 itemId（对齐客户端 `sub_949F5C` 的总持有判定）；保留“射击武器 + 同类型子弹 + `Level >= ReqLevel` + 非冰/火弹丸”筛选（`quantity > 0`），不做 5211004/5211005 的弹丸类型优先筛选，也不处理 SHADOW_CLAW 的 `2069999 + v` 分支。
- `PlayerAttackEffect.ApplyTo`（`src/Application.Core/Server/life/PlayerAttackEffect.cs` 行 15-43）：普攻（只有远程攻击包才会走；`RangedInfo == null` 直接返回 true）`bulletCount = (HasBuff(SOULARROW) || HasBuff(SHADOW_CLAW)) ? 0 : 1; bulletCount > 0 && HasBuff(SHADOWPARTNER) ? *= 2`，`RangedInfo.GetBulletItem(bulletCount)` 返回 itemId（0 → false），`bulletCount > 0` 时 `InventoryManipulator.removeById(...)` + `RechargeBalanceFury(attacker, itemId)`。
- `SkillFactory.loadFromData`（`src/Application.Core/Game/Skills/SkillFactory.cs` 行 56-320）：`SkillType == 2` 或白名单 → `isBuff = true`；4121006 在 `SkillFactory` 的白名单里（`case NightLord.SHADOW_STARS:` 与 `Hermit.SHADOW_PARTNER` 等一起 `isBuff = true`，行 227），因此 `StatEffect.IsBuff`（= `overTime` = 构造参数 `isBuff`，行 162–171）为 true。`IsBuff` 目前只有 `CanApply` 这一处读取；4121006 是 WZ 中唯一同时具备 `bulletConsume` 与 `time` 的技能（其余 bullet 技能都没有 `time`，`SkillType` 为 -1，走白名单 / `default` 得 `IsBuff=false`），所以 `!IsBuff` 实际等价于“攻击类射击技能”。

---

## 5. 结论与未确认项

### 客户端已确认（反汇编/反编译）

- `GetProperBulletPosition`（0x949B5D）对两个字段的读取顺序与 SHADOWPARTNER 无差别加倍（0x949BB5 / 0x949BD4 / 0x949BF5 / 0x949C12）。
- `TryDoingShootAttack` 0x954370 与 `OnShootAttack` 0x9813F2 用 `+0x10C` 作伤害行数基数（`bulletConsume` 不进入此公式）。
- `sub_949F5C` 只对 4121006 生效，要求爪类武器、`fuse(+0x118)=200` 为阈值、同 itemId 的 207xxxx 飞镖各槽数量求和 ≥ 200，不受 SHADOWPARTNER 影响。
- 4121006 的 `SendSkillUseRequest` 额外 `Encode4(nSpiritJavelinItemID)`（0x96D622）值是 `sub_949F5C` 找到的飞镖 itemId。
- 客户端不实现任何子弹扣减。

### 未确认 / 需要与服务端现状对齐

- `GetProperBulletPosition` 中 SHADOWPARTNER 加倍的准确含义是“**本次射击需要持有这么多**”（`quantity >= v45` 的筛选条件）而不是“一次消耗 2 倍”；
  对纯攻击技能（服务端 `ApplyCasterCost` 实际扣除）而言，服务端以服务端逻辑为准，客户端只保证不会在没有足够数量时发出攻击包。
  客户端并没有暴露“扣多少”这一数据；所以“bulletConsume 是否吃 4111002 加倍”的客户端答案是：**在持有量校验层面会吃（同一行代码），
  但客户端没有扣减逻辑**。
- **4121006 + 影子分身（已处理）**：曾一度 `if (bulletCount > 0 && SHADOWPARTNER) bulletCount *= 2` 会让 4121006 检查并扣除 400；
  目前代码用 `!IsBuff` 排除 4121006，固定要求/扣除 200，与 `sub_949F5C` 只验证总持有 ≥ 200、不乘影子分身一致。
  原版服务端在影子分身下实际扣 200 还是 400 无法从客户端代码得出（扣数量在服务端），此处按客户端前置检查语义取 200。
- **4121006 的“总持有”判定（已对齐）**：客户端 `sub_949F5C` 对同一 itemId 的 207xxxx 飞镖多槽求和后要求 ≥ 200；服务端 `GetProperBulletItem(200)` 已改为按同一 itemId 跨 USE 槽累计并返回 itemId，`ApplyCasterCost` / `PlayerAttackEffect` 用 `removeById` 跨槽扣除 `BulletCount`。
  仍存差异：`GetProperBulletItem` 按 `Level >= ReqLevel` 校验且不强制爪类武器（客户端 `get_weapon_type == 47` + `IsAbleToConsume`/`CheckUseRequirement`）；`BulletPosition > 0` 的主路径扣除改用 `removeById`，若同一飞镖跨槽，实际扣除的槽可能与客户端指定的 `BulletPosition` 不同（总量一致）。
- **SHADOW_CLAW / SOULARROW 对 IsBuff 技能**：客户端 4121006 经 `sub_949F5C`，不读 `+0x654`/`+0x2B8`；
  服务端 `!IsBuff` 条件保证这两项不会把 4121006 的 200 清零（此前的 `if (soulArrow || shadowClaw) bulletCount = 0` 会在暗器伤人期间时重新施放只校验 0，属于额外漏洞，已随本次修改消除）。
- `+0x100`（`var_8C` / `v216`）对应的 WZ 字段（疑为 `attackCount`）尚未用带该字段的技能实测确认；
  不影响 `bulletCount`/`bulletConsume` 的结论，因为 `bulletCount` 是 0x10C 已由 4121007 Triple Throw、4211002/其它技能的连续三发公式旁证。
- `StatEffect` 的成员 `bulletCount` 是否参与伤害行数上限（`getBulletCount()`）以及是否会因 `BulletConsume` 未加入而漏算，
  属于服务端代码问题，需另行核对（本次未改代码）。
- `AttackDamageValidator`（`src/Application.Core/Channel/Net/Handlers/AttackDamageValidator.cs` 行 436）：
  `maxattack = max(1, max(getBulletCount(), getAttackCount())); if (shadowPartner) maxattack *= 2;`
  这里的成员 `bulletCount` 只取 `skillData.BulletCount`（`StatEffect.cs` 行 350），不含 `BulletConsume`；`IsBuff`（4121006）不走攻击包，
  因此与本次 `!IsBuff` 改动无冲突。若以后出现“bulletConsume 且走攻击包”的技能，客户端 `TryDoingShootAttack` 用
  `max(1, fuse(+0x10C))`（不含 bulletConsume），服务端 `max(getBulletCount()=0, getAttackCount()=1)` 也得 1，仍一致。
- `sub_766722` / `sub_7666CB` / `sub_766867` / `sub_7668B7` 的技能表用于判断某些技能是否走 `FindHitMobInRect` 矩形查找、
  是否跳过 `GetProperBulletPosition` / 是否用特殊子弹类型；它们与 `bulletConsume`/`bulletCount` 的数值计算无关。

## 6. 本次改动

- 代码：`src/Application.Core/Server/StatEffect.cs` `CanApply` 的 bullet 段改为
  `if (!IsBuff && (soulArrow || shadowClaw)) bulletCount = 0;` 与
  `if (bulletCount > 0 && !IsBuff && applyfrom.HasBuff(BuffStat.SHADOWPARTNER)) bulletCount *= 2;`
  ——IsBuff 技能（4121006 暗器伤人）不再被影子分身加倍（200，而非 400），也不再被 SOULARROW / SHADOW_CLAW 清零；
  攻击类技能（4111005 / 5201001 / 14111002）行为不变。附一行说明客户端 `GetProperBulletPosition` 与 `sub_949F5C` 对应关系的注释。
- 代码：`src/Application.Core/Server/life/PlayerAttackEffect.cs` 的 `ApplyTo`：
  `RangedInfo == null` 直接返回 true；SOULARROW / SHADOW_CLAW 改用 `HasBuff` 判断（服务端 `statups[SHADOW_CLAW] = 0`，
  `getBuffedValue(...) != null` 对值 0 也返回非 null，恒为真；客户端 `TryDoingShootAttack` 0x9537D5 用 fuse 值判断，
  值 0 视为未开启，这是客户端与服务端的已知差异）；`bulletCount > 0` 时才 `removeFromSlot` + `RechargeBalanceFury`；
  `var` 改为显式 `int`。
- 文档：本文 §1.5、§4 表格、§5 与 §6 已按上述实现更新；`CUserLocal_攻击包_客户端发包结构_分析.md` 中 `sub_788156` 对
  `0x654/0x65C` 的描述按 IDA 更正为只读 `encodeId`（不读值）；未修改 `RuaMS.slnx`（`docs/ida` 不加入解决方案）。
- 后续（当前工作区）：`GetProperBulletItem`/`GetBulletItem` 改为返回 itemId 并支持同 itemId 跨 USE 槽累计（对齐 `sub_949F5C`），
  消耗改走 `InventoryManipulator.removeById`，`RechargeBalanceFury` 改按 itemId 查找剩余 <=10 的平衡之怒槽（见 §2.5、§4、§5）。
