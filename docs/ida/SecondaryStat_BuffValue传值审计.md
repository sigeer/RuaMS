# SecondaryStat / ExtendedStat Buff 数值传值审计（v83 客户端）

> IDA 数据库: Angel.idb（模块 `Angel.exe`，base 0x400000，v83 客户端）
> 相关文档：[CWvsContext_OnTemporaryStatSet_分析.md](CWvsContext_OnTemporaryStatSet_分析.md)、[CalcDamage_BERSERK_FURY_分析.md](CalcDamage_BERSERK_FURY_分析.md)

## 1. 结论

以客户端是否实际消费该字段为依据，逐个审计了 `StatEffect` 里 `BuffStat` 的传值（`statups.Add/普通赋值`），结论：

1. **已确认并修复的传值错误**
   - `HOMING_BEACON`（Outlaw 5211006）：WZ 没有 `x`，服务端原本传 `0`。客户端特殊对象把 **value 存放在对象 +0x0C，`IsActive()` 判断 `value != 0`**；
     value 为 0 时 `OnTemporaryStatSet` / `CMob::Init` 都不会调用 `CMob::SetGuided`，Homing Beacon 的标记目标、优先攻击效果失效。
     现改为 `x != 0 ? x : 1`（Bullseye 5220011 的 x=1..20 原样传）。
   - `MONSTER_RIDING` 的服务端误用（非 pack 格式问题）：`Character.isRidingBattleship()` 用
     `getBuffedValue(MONSTER_RIDING) == Corsair.BATTLE_SHIP` 判断，但 activeBuffs 里保存的是坐骑道具 ID（Battleship = 1932000），
     技能 ID 在 `Effect.getSourceId()`。已改为 `getBuffSource(BuffStat.MONSTER_RIDING) == Corsair.BATTLE_SHIP`。
   - `BERSERK_FURY`（1011 系列）：上一任务已确认应传 `200`（见 [CalcDamage_BERSERK_FURY_分析.md](CalcDamage_BERSERK_FURY_分析.md)）。
2. **只做存在性判断（value 数值客户端不消费）的字段**：`THAW`、`DRAGONBLOOD`、药水 `BERSERK`、`MESO_UP_BY_ITEM` / `ITEM_UP_BY_ITEM`、`DEFENSE_STATE` 等。
   服务端按 WZ 传值不影响客户端行为，只影响服务端自身对 `Effect.getX()` 的使用，保持现状。
3. **其余已审计字段的传值（x/y/prop/SkillLevel/固定 1）与客户端消费方式一致**，见第 4 节表格。
4. **附带观察（未修改）**：`Character.handleEnergyChargeGain()` 中满能量时给局部变量 `value = 15000`，但没有写回 `effectHolder.Value`；
   服务端多处用 `getEnergyBar() == 15000` 判断满能量（`AttackDamageValidator.cs`、`Character.getTotalWatk`、
   `TouchMonsterDamageHandler.cs`、`PacketCreator.writeForeignBuffs` 的 Energy Charge 满标志）。客户端能量条上限由
   `sub_794130` 返回 `10000`（0x2710），客户端只要求 0..10000，这不是客户端解码问题；是否修复需另行决定（修复时同时会消除
   满能量后每次攻击重复调度重置定时器的问题）。

## 2. 客户端特殊对象解码（bit 82~88）的字段顺序（IDA 已验证）

`sub_793EF2` 是所有扩展 buff 对象的 vtable[6] 解码核心：

```c
// sub_793EF2 (0x793EF2)，this 为 C++ 对象指针
DecodeBuffer(packet, this + 12, 4);   // +0x0C: value（int）
DecodeBuffer(packet, this + 16, 4);   // +0x10: source / encodeId（技能 ID 或道具 ID）
this[5] = sub_77BBF1(packet);         // +0x14: 过期时间（Decode1 sign + Decode4 delta）
```

之后派生类再读各自额外字段，例如 bit 87 `sub_77C442` 读 `this[9]`（+0x24）= mob OID。

**value 的语义**：对象虚表槽 1（各特殊类如 `off_AFE644 + 4` → `0x794018`）是 `IsActive()`：

```asm
; 0x794018
call ZFatalSection::Lock   ; Lock(this) 返回 this + 12（0x725194）
cmp  dword ptr [eax], 0
setnz al                   ; IsActive = (obj->value != 0)
```

因此扩展位的 value 至少要非零，才能让客户端把该特殊 buff 视为激活（创建/显示、参与伤害和引导等逻辑）。
注意：`CWvsContext_OnTemporaryStatSet_分析.md` 早期版本把这两个 4 字节误标成先 nID 后 nValue，实际顺序是
**value 在前、source 在后**（与服务端 `EffectBase.EncodeSpecial` 写 `Value`、`GetEncodeId()` 一致），本任务已修正该文档。

标准位（0~81）的 value 由 Decode2 读入 `SecondaryStat` 每组第 0 个 DWORD（secure key 在 +8），服务端直接写 `BuffPackets`
的 value 即可，客户端各消费点按下面表格核对。

## 3. 重点特殊位逐项分析

### 3.1 bit 87 HOMING_BEACON（vtable off_AFE644）

| 地址 | 符号/作用 |
|------|-----------|
| `off_AFE644` | HOMING_BEACON 对象虚表；槽 1 (`0x794018`) = IsActive（`value != 0`） |
| `sub_77C442` | 解码派生字段：`this[9]`（+0x24）= mob OID |
| `sub_6635CD` | 读对象 +0x24 返回 mob OID |
| `sub_672293` | 返回对象 +0x10（source / encodeId） |
| `0xA20623 ~ 0xA20678` | `OnTemporaryStatSet`：`IsActive()` 为假直接跳过；否则按 oid `CMobPool::GetMob` → `CMob::SetGuided(mob, 0, sourceId)` |
| `0x663430 ~ 0x663464` | `CMob::Init`：新刷出的怪若被当前 Homing 对象标记，同样 `SetGuided` |
| `sub_6798ED`（`OnTemporaryStatReset` 调用） | 清除对应 mob 的 guided 状态 |
| `sub_78DEA6`（PDamage/MDamage 调用） | Bullseye：要求 `GetSkillLevel(5220011) > 0`、Homing 对象非空、`IsActive()`、mob OID 匹配，然后 `damage *= (levelData + 0x13C + 100) * 0.01`（% 来自技能等级数据，不来自对象 value） |
| `sub_6789ED` / `sub_678AEC` | 近战/远程选怪：若 Homing 对象 `IsActive`，把其 mob OID 作为优先目标传给 `FindHitMobInRect` |

WZ：5211006（Outlaw.Homing Beacon）每个等级只有 `damage/range/mpCon/time`，**没有 `x`**；5220011（Corsair.Bullseye）有 `x=1..20`。
服务端原代码 `statups[BuffStat.HOMING_BEACON] = x;` 对 5211006 得到 0，导致 `IsActive()` 为假：
引导标记不生效、攻击优先目标失效。**已改为 `x != 0 ? x : 1`**。
Bullseye 的伤害倍率由客户端读技能等级数据，服务端传 1..20 仅作激活标志，20 以内不受影响。

### 3.2 bit 85 MONSTER_RIDING

- 客户端特殊对象（`off_AFE698`）value 用于坐骑显示/骑乘类型，服务端发送的是坐骑道具 ID（`ItemId.BATTLESHIP = 1932000`，由
  `StatEffect.applyBuffEffect` 中 `activeBuffs[MONSTER_RIDING] = ridingMountId` 覆盖 `statups` 初始的 `sourceid`）。
- `PacketCreator.writeForeignBuffs` 中其他玩家看到的坐骑另行写 `mount.getItemId()` + `mount.getSkillId()`，与 value 一致。
- 服务端 `Character.isRidingBattleship()` 原比较 `getBuffedValue(...) == Corsair.BATTLE_SHIP(5221006)` 永远为假
  （value 是 1932000），已改为比较 `getBuffSource(BuffStat.MONSTER_RIDING) == Corsair.BATTLE_SHIP`；
  `EffectBuff.OnMounted` 本来就用 `Effect.getSourceId() == Corsair.BATTLE_SHIP`，修正后保持一致。

### 3.3 bit 82 ENERGY_CHARGE

- 对象虚表 `off_AFE6D4`：槽 2 `0x794130` 返回 `0x2710`（能量上限 10000）；槽 1 IsActive 判 value != 0；
  `CUserLocal::OnTemporaryStatChanged`（0x95f065，0x95f09a 起）在置位时 `UI_Open(20)` 并调用
  `CUIEnergyBar::SetEnergy(max=10000, current=obj->value)`。
- `SecondaryStat::GetIncPAD`（0x77dd8c）及 `sub_77DE1C` / `sub_77DEB2`（0x77de1c/0x77deb2）在 ENERGY_CHARGE
  `IsActive()` 时取对应技能等级数据（+0x1C/+0x4C/+0x58）与基础 WATK/MATK 取 max。
- 服务端初始 `statups[ENERGY_CHARGE] = 0`（首次攻击前客户端不显示能量条），之后 `handleEnergyChargeGain` 每次 +102 发送
  `GiveBuff`，封顶 10000，与客户端模型匹配。
- 附带观察见第 1 节第 4 条：服务端内部 15000 满能量哨兵未被写回 holder，属于服务端状态问题，未在本次改动。

### 3.4 bit 83/84 DASH2 / DASH

- 客户端 `SecondaryStat::GetSpeed`（0x8c457c）：`fuse(+0x150) + max(fuse(SPEED +0x15C), DASH2对象value +0xCAC)`；
  `sub_8C45E8` 跳跃计算：`fuse(+0x180) + max(fuse(JUMP +0x18C), DASH对象value +0xCB4)`。
- 服务端 `statups[DASH2] = x`（速度）、`statups[DASH] = y`（跳跃）。WZ 5001005/15001003 1级 `x=12 y=1` 等，
  x/y 方向与客户端一致。

### 3.5 bit 86 SPEED_INFUSION

- WZ 5121009（Buccaneer）与 15111005（ThunderBreaker）的 `x` 为负数（-1/-2 等），语义同 BOOSTER 的攻速档位；
  服务端原样传 x。
- Corsair 5221010 在 v83 WZ 中是残留的同名占位技能：`time=1`、`cooltime=600`、无 `x`，服务端会传 0。
  这不是代码错误（按 WZ 取值），5221010 正常也无学习途径，记录为 WZ 数据遗留。
- `EffectBase.EncodeSpecial` 对 SPEED_INFUSION 额外写一字节 0 + 四字节 0，对应客户端 `sub_793E28` 的第二个
  `sub_77BBF1`（当前无偏移），字段长度一致。

## 4. Buff 传值审计表

| BuffStat / 来源 | 服务端传值 | 客户端消费（IDA / 逻辑） | 结论 |
|---|---|---|---|
| BERSERK_FURY / 1011 系列 | `200` | PDamage `value*0.01`、MDamage 非零 ×2（+0x800/0x7F8） | 已修复，见专门文档 |
| HOMING_BEACON / 5211006、5220011 | `x != 0 ? x : 1` | IsActive（+0x0C）、SetGuided、Bullseye 等级数据 +0x13C | 本轮修复 5211006 的 0 值 |
| MONSTER_RIDING / 坐骑技能 | 坐骑道具 ID | 特殊对象（off_AFE698）、spawn 包 mount itemId+skillId | 客户端正确；服务端 isRidingBattleship 已修 |
| ENERGY_CHARGE / 5110001、15100004 | 初始 0，之后 +102 至 10000 | 能量条 SetEnergy(max=10000, value)、GetIncPAD | 客户端正确；服务端 15000 哨兵见观察项 |
| DASH2 / DASH / 5001005 等 | x=速度，y=跳跃 | GetSpeed / sub_8C45E8 与 SPEED/JUMP 取 max | 正确 |
| SPEED_INFUSION / 5121009 等 | x=-1/-2；5221010 为 0 | 攻速档位（同 booster 负值约定） | 正确（5221010 为 WZ 占位） |
| ELEMENTAL_RESET / 12101005 等 | x（5..100） | `sub_790660` / `sub_790782`：`damage*(1 - x*0.01)`（按元素类型） | 正确 |
| CONCENTRATE / 3121008 | x（2..50） | 客户端 MP 消耗 `(100-value)*mpCost*0.01` | 正确 |
| HYPERBODYHP/MP / 1301007 | x、y（百分比） | 客户端按百分比提升 HP/MP 上限 | 正确 |
| MAGIC_GUARD / 12101001 等 | x（11..80） | 服务端 PlayerLife 用 `value/100`；客户端仅显示 | 正确 |
| MESOGUARD / 4211005 | x（90..78） | 服务端 PlayerLife 用 `value/100`（受保护部分） | 正确 |
| MESOUP / 4111001 | x（103..138 %） | 服务端 MapleMap `mesos * value / 100f` | 正确 |
| HOLY_SYMBOL / 2311003 | x（2..50 %） | 服务端 Monster 用 `1 + value/100` | 正确 |
| EXP_BUFF / 物品 expBuff | 200（WZ） | 服务端 Monster `value/100` = 2 倍 | 正确 |
| PICKPOCKET / 4211003 | x（105..200） | 服务端 AbstractDealDamageHandler 作为最大金钱/触发 | 正确 |
| SHADOWPARTNER / 4111002 | x（20..80） | 客户端存在性判断 + 服务端伤害拆分 | 正确 |
| SHADOW_CLAW / 4121006 | x=1 | 存在性 | 正确 |
| SPARK / 15111006 | x=1 | 存在性 | 正确 |
| WIND_WALK + DARKSIGHT / 13101006、14001003 | x=1 | 客户端 Presence + 技能等级 damage；服务端隐身/速度处理 | 正确 |
| COMBO / 1111002、1120003 | 初始 1，后续 orb 数 | 客户端连击图标数字上限取技能 x；服务端校验 orb 数 | 正确 |
| ARAN_COMBO / 21100000 等 | 初始 0 | 客户端/服务端按连击数 | 正确 |
| HOLY_SHIELD / 2321005 | x=1 | 存在性 | 正确 |
| MANA_REFLECTION / 2121002 等 | SkillLevel | 客户端按技能等级读取数据 | 正确 |
| WK_CHARGE / 1211004 等 | x（1 等） | 元素由技能 ID 决定，value 非零；服务端按技能 ID 处理元素 | 正确 |
| STANCE / 1120003 等 | prop（%概率） | 客户端显示图标，服务端判定按 Effect.getProp | 正确 |
| POWERGUARD / 1101007 | x（11..） | 服务端 TakeDamageHandler `x%` 反伤；客户端仅显示 | 正确 |
| COMBO_DRAIN / 21100005 | x（1..） | 服务端吸收 `damage * x / 100` | 正确 |
| COMBO_BARRIER / 21120007 | x（916..，千分比） | 服务端 `x / 1000.0` 减伤 | 正确 |
| SMART_KNOCKBACK / 21111001 | x=90 等 | 客户端显示；服务端判定 | 正确 |
| BODY_PRESSURE / 21101003 | x（5..） | 服务端存在性判断 | 正确 |
| THAW / 地图保护 | WZ thaw（含 -6、1、10） | 本地客户端仅用于 buff 栏图标/时长显示（普通 VIEWELEM，按掩码位）；无 SecureFuse 消费者；decHP 防护判定全在服务端 `buffMapProtection()`（10=寒冷，-6=水下） | 值仅服务端使用，客户端只需掩码位存在，已更新注释 |
| DRAGONBLOOD / 1301008 | x | 客户端仅存在性（0x3C0/0x3C8 的 SecureFuse 命中均非 SecondaryStat）；服务端扣血用 Effect.getX | 正确 |
| BERSERK / 药水 spec/berserk | 200..500（及 booster -1..-4） | 客户端无 SecondaryStat 数值消费者 | 值无影响 |
| RESPECT_PIMMUNE / 怪物卡 | Prob（%） | PDamage 中对相应怪物免疫概率用 `value` 比较（0x78e481 区域） | 正确 |
| RESPECT_MIMMUNE / 怪物卡 | Prob（%） | MDamage 同上 | 正确 |
| DEFENSE_ATT / 怪物卡 | Prob（%），另带字符 | `CalcBuffDefenseAttr`（0x95fa8b）读 +0x914/0x91C：`dmg += dmg * value / -100`（依字符 I/F/L/S） | 正确 |
| DEFENSE_STATE / 怪物卡 | Prob（%），另带字符 | 无 SecureFuse 数值消费者（仅 +0x940 存在性/字符） | 值无影响 |
| MESO_UP_BY_ITEM / 金币道具 | Prob | 客户端无 SecondaryStat 数值消费者；服务端使用模板 Prob | 值无影响 |
| ITEM_UP_BY_ITEM / 掉落道具 | Prob（1..3 另作 selector） | 客户端无 SecondaryStat 数值消费者；服务端 getCardRate 使用模板 Prob | 值无影响 |
| BOOSTER / 药水及 booster 技能 | x（负数 -1..-4） | 服务端攻速计算加负值变快，客户端仅图标 | 正确 |
| PUPPET / SUMMON / DIVINE_BODY 等 | 1 | 存在性 + 技能来源 | 正确 |
| MAP_CHAIR | 1 | 存在性 | 正确 |
| MORPH / GHOST_MORPH | applyBuffEffect 覆盖为实际 morph ID / ghost ID | 客户端按 morph ID 显示外观（PacketCreator、writeForeignBuffs 同步） | 正确 |
| SHARP_EYES | `x << 8 \| y` | 客户端按高低字节拆暴击率/暴伤（沿用 Cosmic 打包格式） | 沿用上游，本轮未发现异常 |
| EVAN 技能等本仓库 WZ 缺失数据的项 | 以模板字段为准 | 本任务的 WZ 资源未包含对应 img，无法逐级核对 | 未证实（不影响现有可用职业） |

## 5. 客户端验证 vs 未证实

**客户端已验证**：
- `sub_793EF2` 中特殊对象字段顺序：value@+0x0C、source@+0x10、time@+0x14；`IsActive()`（如 `0x794018`）= value != 0。
- HOMING_BEACON：`OnTemporaryStatSet`（0xA20623 起）与 `CMob::Init`（0x663430 起）以 `IsActive` 为门控再 `CMob::SetGuided`；
  `sub_78DEA6` 使用技能 5220011 的等级数据 `+0x13C` 计算增伤；`sub_6789ED`/`sub_678AEC` 用 guided mob 作为选怪目标。
- MONSTER_RIDING：服务端发送坐骑道具 ID 的语义（EffectBase.EncodeSpecial 注释与 client 特殊对象）及服务端的 `isRidingBattleship` bug。
- ENERGY_CHARGE：对象上限 `0x2710`（10000），UI 通过 `SetEnergy(max, current)` 接收；`GetIncPAD` 等在 IsActive 时取等级数据 pad。
- DASH/DASH2 与 SPEED/JUMP 的 max 关系、ELEMENTAL_RESET 计算、CONCENTRATE MP 公式、DEFENSE_ATT/Monster Card 概率与减伤公式、
  THAW/DRAGONBLOOD/药水 BERSERK/物品 MESO_UP/ITEM_UP/DEFENSE_STATE 无 SecureFuse 数值消费者。

**未证实 / 备注**：
- 5211006 的 WZ 没有 x，官方服务端是否也发送固定非零值无法从客户端证明；客户端侧只要求非零（任意非零均可通过 `IsActive`），
  Bullseye 的增伤读取等级数据而非该值。
- Corsair 5221010 在 v83 WZ 中是残留占位（无 x、time=1），5221010 正常无学习途径，未改动。
- 服务端 `handleEnergyChargeGain` 的 15000 满能量哨兵未写回 holder（见第 1 节观察项），属于服务端状态逻辑，未在本次修改。
- SHARP_EYES 的双字节打包、以及 EVAN 系技能（WZ 资源缺失）为沿用上游 / 未逐地址复核。

## 6. 本次代码修改

- `src/Application.Core/Server/StatEffect.cs`
  - `Outlaw.HOMING_BEACON` / `Corsair.BULLSEYE`：`statups[BuffStat.HOMING_BEACON] = x != 0 ? x : 1;`（附注释说明客户端 IsActive 语义）。
  - `THAW` 注释更新：客户端只检查掩码位，不读取 value。
- `src/Application.Core/Game/Players/Character.cs`
  - `isRidingBattleship()`：改为 `getBuffSource(BuffStat.MONSTER_RIDING) == Corsair.BATTLE_SHIP`。

构建验证：`dotnet build src/Application.Core/Application.Core.csproj` 通过（0 个错误）。
