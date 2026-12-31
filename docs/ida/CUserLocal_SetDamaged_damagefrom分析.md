# CUserLocal::SetDamaged 与 TAKE_DAMAGE 的 damagefrom（-2 / -3 / -4）分析

> IDA 数据库: `Angel.idb`（`Angel.exe`，v83，基址 `0x400000`）  
> 服务端: `src/Application.Core/Channel/Net/Handlers/TakeDamageHandler.cs`  
> 关联: `src/Application.Shared/Battle/AttackIndex.cs`、`src/Application.Core/Tools/PacketCreator.cs`  
> 关联文档: `docs/ida/CMob_OnStatSet_分析.md`（反伤本地显示）、`docs/ida/怪物攻击动画_其他玩家不可见_分析.md`（`CUserRemote::OnHit` 解码）

---

## 1. 结论速览

| damagefrom | 客户端何时发送 | 说明 |
|---|---|---|
| `>= -1` | `CUserLocal::Update` 碰撞（`a8 = -1`）、`sub_666362` 怪物范围攻击（`a8 = 攻击序号`） | 有 `CMob*`，走怪物分支，damagefrom 就是 `a8` |
| `-3` | **地图障碍伤害、雪球地图伤害、摔落伤害** | 无 `CMob*`，`a11 = 1`、`a12 = 1`，`Encode1((a11 == 0) - 3)` = `-3` |
| `-2` | **本客户端不会发送** | 只有 `sub_953595`（武器/魔法反伤的本地显示）传 `a11 = 0`，但它同时传 `a12 = 0`，SetDamaged 直接返回、不建包 |
| `-4` | **不可能产生** | 客户端公式只有 `(a11 == 0) - 3`，取值只能是 `-2` 或 `-3` |

结论：v83 客户端 → 服务端方向，无怪物伤害只会是 **-3**（地图障碍 / 雪球 / 摔落）；**-2 不可达**；**-4 不存在**。  
`AttackIndex.Obstacle = -3` 与客户端一致；`AttackIndex.Counter = -2` 只用于服务端 → 客户端（`PacketCreator.DamagePlayerFromCounter`），客户端收到 `attackIndex <= -2` 时走"无怪物字段"分支（见 §6）。

---

## 2. 客户端发包函数：`CUserLocal::SetDamaged`（0x9581A9）

- 符号：`?SetDamaged@CUserLocal@@UAEXJJJKPAVCMob@@JJJHH@Z`，大小 0x155F。
- 虚表：`CUserLocal` 虚表基址 `0xB3D20C`，槽 18 即 `[vptr+0x48]`（`0xB3D254` → `0x9581A9`）。全部调用点都是虚调用 `call dword ptr [reg+48h]`。
- 签名（按 `ebp+8` 起的 10 个栈参数，mangled 类型 `JJJKPAVCMob@@JJJHH`）：

```c
void CUserLocal::SetDamaged(
    long damage,      // arg_0  传入伤害（无怪物分支直接使用）
    long vx,          // arg_4  （函数内会被清零重算，见 §4.1 注）
    long vy,          // arg_8
    unsigned long a6, // arg_C  Encode2 的 extra 字段
    CMob* mob,        // arg_10 非 NULL 走怪物分支
    long attackIndex, // arg_14 怪物分支的 damagefrom（= a8）
    long dir,         // arg_18
    long pgmr,        // arg_1C
    int  a11,         // arg_20 0 → damagefrom = -2，非 0 → damagefrom = -3
    int  sendPacket); // arg_24 非 0 才建包发送
```

（IDA 反编译器多显示一个 `a2`（edx）伪参数，可忽略。）

### 2.1 入口检查（0x9581BD 起，不满足直接 return）

```c
if (a11 != 0) {
    if (TSecType<long>::GetData(this + 0x1EB8) != 0) return;
    if ((*(DWORD*)(this + 0x570) & ~1) == 0x12) return;
}
now = get_update_time();
if (*(this + 0x1F58) && now - *(this + 0x1F58) < 0) return;
if (now - *(this + 0x1F58) > 500) *(this + 0x1F58) = 0;
if (*(this + 0x1F5C) && now - *(this + 0x1F5C) < 0) return;
*(this + 0x1F5C) = 0;
if (*(this + 0x2B34) && *(this + 0x2B40)) return;
if (mob && (sub_670C06(mob) || *(mob + 202))) return;
if (CAffectedAreaPool::IsSmokeAreaByPoint(...)) return;   // 烟雾/无敌区域
```

`a11 != 0`（所有真实伤害来源）才会做这些前置检查；`a11 == 0`（反伤本地显示）跳过检查。

### 2.2 伤害值处理

- `mob != NULL`：`GetAttackInfo(attackIndex)` 有效时用 `sub_79345E` 重算伤害，无效（如 `attackIndex = -1` 碰撞）时用 `sub_79309F` 重算；随后叠元素抗性/技能修正。
- `mob == NULL`：跳过重算，直接使用传入的 `damage`；在 LABEL_191（0x958FF6）处 `if (!v186 && damage <= 1) damage = 1`（无怪物路径 `v186` 恒为 0），所以无怪物伤害**至少为 1**。
- 最终发包值：`v131 = CUserLocal::CalcBuffDefenseAttr(this, element, damage)`（0x95FA8B）；无怪物时 `element = 0`（`v174` 只在怪物分支从 `MobAttackInfo+32` 赋值）。

### 2.3 发包（0x9593EE 起，仅 `sendPacket != 0`）

```c
COutPacket p(0x30);                          // TAKE_DAMAGE
p.Encode4(get_update_time());
if (mob != NULL) {
    p.Encode1(attackIndex);                  // arg_14
    p.Encode1(element);                      // v174 = MobAttackInfo+32
    p.Encode4(v131);                         // CalcBuffDefenseAttr 结果
    p.Encode4(mobTemplateId);                // TSecType fuse(*(mob+98)+12, +20)
    p.Encode4(mobOid);                       // fuse(*(mob+380), *(mob+97))
    p.Encode1(direction);                    // v179 ? v178 : (dir < 0)
    p.Encode1(pgmr);                         // arg_1C
    p.Encode1(guard);                        // !v181 ? 0 : v175 + 1
    if (pgmr || guard) {
        p.Encode1(pgmr != 0 && arg_18 != 0); // is_pg
        p.Encode4(mobOid);
        p.Encode1(action);
        p.Encode2(hitX); p.Encode2(hitY);
        p.Encode2(playerX); p.Encode2(playerY);
    }
    p.Encode1(stance);                       // v182 (0/1)
} else {
    p.Encode1((a11 == 0) - 3);               // 0x95941A: cmp arg_20,0 / setz al / add eax,-3
    p.Encode1(0);                            // element
    p.Encode4(v131);                         // damage
    p.Encode2(a6);                           // extra
    p.Encode1(0);                            // stance
}
CClientSocket::SendPacket(dword_BE7914, &p);
```

`(a11 == 0) - 3` 的反汇编在 0x95941A–0x959428：

```asm
cmp [ebp+arg_20], ebx    ; ebx = 0
setz al                  ; a11 == 0 → 1，否则 0
add eax, 0FDh            ; -3
```

→ `a11 == 0` 得 **-2**，`a11 != 0` 得 **-3**；**不存在 -4**。

---

## 3. 全部调用点

全量扫描 `call/jmp [reg+0x48]`（76 个函数、221 处）后，落在 `CUserLocal` 对象上的 `SetDamaged` 调用只有下面 7 处（其余为 `IsKindOf`/UI 虚表槽 0x48）：

| 调用点 | 所在函数 | damage (arg_0) | mob (arg_10) | attackIndex (arg_14) | a11 | send | 实际 damagefrom |
|---|---|---|---|---|---|---|---|
| 0x94B5BB | `CUserLocal::Update`（0x94A144） | 0（怪物分支内重算） | 碰撞怪 | -1 | 1 | 1 | -1（碰撞） |
| 0x94B764 | `CUserLocal::Update` | `var_14`（`sub_642710` 输出） | NULL | 0 | 1 | 1 | **-3** |
| 0x574EE9 | `CField_SnowBall::Update`（0x574DF1） | 30..40 | NULL | 0 | 1 | 1 | **-3** |
| 0x9CBCA0 | `CVecCtrlUser::OnAttachedObjectChanged`（0x9CBB9F） | `36 - 336/(h-18)`，最小 1 | NULL | 0 | 1 | 1 | **-3** |
| 0x6670C3 / 0x66727A / 0x6673A9 / 0x6674A4 | `sub_666362`（`CMob::Update` 0x6675A8 调用，怪物范围攻击） | 0 | 该怪 | 攻击序号 | 1 | 1 | >= 0 |
| 0x9535A6 | `sub_953595`（反伤本地显示） | `arg_0` | NULL | 0 | 0 | **0** | **不发包**（若发会是 -2） |

---

## 4. 无怪物伤害（damagefrom = -3）的三个触发场景

### 4.1 地图障碍 / 陷阱（`CUserLocal::Update` → `sub_642710` → 0x94B764）

`CUserLocal::Update` 在 0x94B5C0–0x94B5E8 每帧（受 2 秒冷却 `*(this+0x3118)` 限制）调用：

```c
sub_642710(CField* this, RECT* playerBodyRect,
           int* outDamage,      // var_14
           DWORD* outExtra,     // var_30
           int outKnockback[2], // var_7C / var_78
           int* outTransferField, // var_3C
           0 /*a7: 0=玩家, 1=怪物*/);
```

`sub_642710`（0x642710）：

```c
for (entry = last .. first) {                       // CField+0x108 数组，元素 28 字节
    if (a7 && !*(obj + 24)) continue;               // 怪物只吃 obj+24
    if (!dword_BF04A8(playerBodyRect, rect, entry)) continue;
    damage = a7 ? *(obj + 24) : *(obj + 20);
    if (damage > 10) damage = damage - damage/10 + rand() % (2*(damage/10)+1); // ±10%
    *outDamage = damage;
    *outExtra = (damage > 0 && *(obj+32) && *(obj+36))
              ? (*(BYTE*)(obj+32) << 8) | *(BYTE*)(obj+36) : 0;
    outKnockback[0] = entry[4]; outKnockback[1] = entry[5];
    *outTransferField = *(obj + 48);
    if (!a7 && *(obj + 40) >= 0)                     // "扣到剩 X 血"型陷阱
        *outDamage = curHP - *(obj + 40);
    return 1;
}
```

回到 `CUserLocal::Update`：

- `sub_642710` 返回 0 或 `damage <= 0` → 不触发；
- `damage > 0` 且 entry 自带击退为 0 时，默认击退 `vx = 朝向 ? -270 : 270`、`vy = -270`（0x94B610–0x94B658）；
- 0x94B764 调 `SetDamaged(damage, vx, vy, extra, NULL, 0, 0, 0, 1, 1)` → **-3**；
- 之后若 `outTransferField != 0` → `CField::SendTransferFieldRequest(field, id, 0, 0, 0)`（传送门/强制换图陷阱）。

> 注：`SetDamaged` 在 0x958670/0x958676 把 `a4/a5`（传入的 vx/vy）清零，再按 `arg_18 (dir)` 重算（`dir = 0` → `vx = +270, vy = -270`），所以 `Update` 传进去的击退实际不生效。  
> `sub_642710` 同时被 `CMob::Update`（0x667D23）以 `a7 = 1` 调用，走怪物分支发 0xBF（怪物场地伤害），与玩家无关。

**障碍对象字段来源（`CMapLoadable::MakeObstacles`，0x63C741）**：调用链 `CMapLoadable::MakeObj`（0x63AD16，地图 `obj` 层加载）→ `MakeObjLayer`（0x63C212）→ 对每个 obj 条目调 `MakeObstacles(条目属性, layer, ...)`（0x63C619 唯一调用点）。条目带 `obstacle`（`SP_1502_OBSTACLE`）属性时创建一个 52 字节的障碍对象（`ZAllocEx::Alloc(52)`），加入 `CMapLoadable+0x78` 的障碍链表（头指针在 `+0x84`，见 `sub_64518E` 写 `this[3]`）；随后 `CMobPool::Update`（0x679138，每 tick）调 `CMapLoadable::UpdateObstacleInfo`（0x642264）遍历该链表，按 WZ 画布 LT/RB 算出包围盒 + `dir` 换算的击退，往 `CMapLoadable+0x108` 的 ZArray 里重建 28 字节 entry（`sub_644E6C`，唯一调用点 0x6426C7；entry = `[0..3]` rect、`[4]` vx、`[5]` vy、`[6]` 障碍对象指针），即 `sub_642710` 扫描的那张表。

WZ 属性与字段一一对应（StringPool 索引 → `off_BDC9D4[id]`，首字节为旋转量，其后为 XOR 加密串；静态 IDB 里读不到明文，但各串长度与枚举名完全吻合）：

| WZ 属性（StringPool） | 对象偏移 | 用途 |
|---|---|---|
| `obstacle` (SP_1502) | — | 非 0 才创建障碍对象 |
| `damage` (SP_1503) | `obj+20` | 对玩家伤害 |
| `mobDamage` (SP_1504) | `obj+24` | 对怪物伤害（`sub_642710` 的 `a7 = 1` 路径） |
| `dir` (SP_1505) | `obj+28` | 方向（`UpdateObstacleInfo` 里换算成击退/旋转向量） |
| `disease` (SP_2863) | `obj+32` | 疾病类型（MobSkill/Disease id） |
| `level` (SP_1611) | `obj+36` | 疾病等级 |
| `forceHp` (SP_4890) | `obj+40` | "扣到剩 X 血"型陷阱（默认 -1 = 无） |
| `targetField` (SP_5116) | `obj+48` | 命中后强制换图（`SendTransferFieldRequest`） |

`sub_642710` 的 `outExtra`（`a4`）就是 `(disease << 8) | level`（`HIBYTE = obj+32`、`LOBYTE = obj+36`，仅当 `damage > 0` 且两者都非 0 才填，否则为 0），经 `SetDamaged` 的 `Encode2(a6)` 发给服务端，即 TAKE_DAMAGE 无怪物分支里的 `extraField`。线上字节序为 `[level, disease]`（小端 short），服务端 `readShort()` 得到 `(disease << 8) | level`：`extraField >> 8` = disease，`extraField & 0xFF` = level。

客户端自己不再解析这个值（`SetDamaged` 里 `a6` 只出现在 `Encode2`），设计上是由服务端据此给玩家上对应的 MobSkill 减益（与怪物分支 `MobSkillFactory.GetMobSkill(attackInfo.Disease, attackInfo.Level)` → `applyEffect` 同一套路）。`disease`/`level` 虽然通常和怪物技能成对出现，但这里是地图 `obj` 条目的 WZ 属性（陷阱类障碍也可以配减益，如毒/眩晕/减速），与怪物无关——怪物分支（`a7 != NULL`）的 `a6` 在所有调用点都是 0，且怪物分支根本不编码 `a6`。雪球/摔落/无疾病障碍时 `extraField = 0`。服务端 `DAMAGE_PLAYER`（0xC0）没有这个字段，`CUserRemote::OnHit` 也不读它，所以 `PacketCreator.DamagePlayer` 不需要它。

> 数据实例：`Map.wz/Obj/trap.img.xml`（BeiDou 的 `wz` 目录 / 客户端 `Client-WZ`，本仓库 `src/Application.Resources/wz/Map.wz` 只有 `Map/`，不含 `Obj/`）里大量 `obstacle=1` 的条目带 `damage`，其中 `disease=123`（STUN）`level=3/6`、`disease=125`（POISON）`level=3/6`。`Skill.wz/MobSkill.img.xml` 中 123 有 1..23 级（3 级 time=5s、6 级 time=1s，prop=100），125 有 1..10 级（3 级 time=60s x=30 prop=100，6 级 time=15s x=25 prop=80），等级均存在。
>
> 服务端处理：`TakeDamageHandler` 无怪物分支在 `damage > 0 && extraField != 0` 时按 `(disease, level)` 取 `MobSkillFactory.GetMobSkill`，经 `MobSkill.applyDiseaseTo(chr)`（`makeChanceResult` → `Player.giveDebuff`）施加疾病。客户端本地不做任何疾病处理，只发 `extraField`，所以这一步只能由服务端完成。BeiDou 的 Java `TakeDamageHandler` 在 `-3` 分支根本不读这两个字节，没有可参考的实现。

### 4.2 雪球地图伤害（`CField_SnowBall::Update`，0x574DF1 → 0x574EE9）

```c
if (dword_BF0484(&this->rect, playerPoint)) {        // 玩家在雪球判定框内
    dmg = CRand32::Random() % 11 + 30;               // 30..40
    SetDamaged(dmg, 270, -270, 0, NULL, 0, 0, 0, 1, 1);   // → -3
}
```

### 4.3 摔落伤害（`CVecCtrlUser::OnAttachedObjectChanged`，0x9CBB9F → 0x9CBCA0）

```c
if (a2 /*CStaticFoothold*/ && CVecCtrl::IsFreeFalling(this) && *(this + 146) > dword_BF15B8) {
    // dword_BF15B8 = dbl_B3EAF0 / *(*(dword_BEBFA0 + 8) + 104) * dbl_B3E3B0（按屏幕尺寸懒初始化）
    noDamage = (get_field() && (*(field + 326) & 0x10));   // 地图标志位：免摔落伤害
    dmg = 36 - 336 / (*(this + 146) - 18);
    if (dmg <= 1) dmg = 1;
    if (user && !noDamage)
        SetDamaged(dmg, (*(user + 0x570) & 1) ? -270 : 270, -270, 0, NULL, 0, 0, 0, 1, 1);  // → -3
}
```

---

## 5. 反伤（`sub_953595`）：为什么 -2 不可达

`sub_953595`（0x953595）是 14 字节的 thunk：

```asm
mov edx, [ecx]
xor eax, eax
push eax  × 9
push [esp+24h+arg_0]
call dword ptr [edx+48h]
```

即 `SetDamaged(damage, 0, 0, 0, NULL, 0, 0, 0, 0, 0)`：`a7 = NULL`、`a11 = 0`、`a12 = 0`。

- 若 `a12` 为 1，按 §2.3 会发出 `damagefrom = -2` —— 这就是 `-2` 的"设计含义"（无怪物、但由反伤触发）。
- 但 `a12 = 0`，`SetDamaged` 在 0x9593EE `cmp [ebp+arg_24], 0; jz` 直接跳过建包，只做本地表现（`MakeIncDecHPEffect` 等）。
- 调用方：`TryDoingMeleeAttack`（0x952826）、`TryDoingShootAttack`（0x955118）、`TryDoingMagicAttack`（0x956B13）、`sub_95F135`（0x95F5F7）、`sub_96B3FB`（0x96BADD）—— 打中带反伤的怪之后本地弹数字。

与 `docs/ida/CMob_OnStatSet_分析.md` 的结论一致：反伤包服务端收不到，反伤由服务端自己扣（`AbstractDealDamageHandler` → `PacketCreator.DamagePlayerFromCounter`）。

---

## 6. 与服务端的对应

### 6.1 `TakeDamageHandler` 读包顺序

与 §2.3 一一对应：

```
readInt  update_time
ReadSByte damagefrom
readByte element
readInt  damage
if (damagefrom >= -1) { mobId, oid, ... }   // 怪物分支
else                  { extraField(2), stance(1) }   // 无怪物分支
```

- 无怪物分支 `element` 客户端恒写 0，`stance` 恒写 0，`extraField` 即 `a6`（障碍陷阱的 `obj+32/36`，其余场景为 0）。
- `damage` 是 `CalcBuffDefenseAttr(this, 0, a3)` 的结果（已过增益减伤、未过 Achilles），且客户端保证 `>= 1`。
- 服务端 0x380 行 `if (damagefrom != -3 && damagefrom != -4)` 跳过 Achilles / HighDefense：客户端本地预测（0x959321 `GetAchillesReduce`，`v197` 在 `TryConsumePetHP` 里减掉）对无怪物伤害**会**减 Achilles，因此带 Achilles 时客户端本地预测掉血略少于服务端实扣，随后以服务端 HP 同步为准。此分支与 Cosmic Java 原版一致，本次未改。

### 6.2 服务端广播 `DAMAGE_PLAYER`（0xC0）与 `CUserRemote::OnHit`（0x9832E3）

`PacketCreator.DamagePlayer` 仅在 `attackIndex > -2` 时写 mobId/direction/pgmr/[...]/stance；`attackIndex <= -2` 时只写 `cid, attackIndex, damage, finalDamage`（以及 `damage == -1` 时的 `fake`）。

客户端 `CUserRemote::OnHit`（0x9832E3）：

```asm
call Decode1              ; attackIndex
call Decode4              ; damage
cmp edi, 0FFFFFFFEh       ; -2
jle loc_9835DB            ; attackIndex <= -2 → 直接 Decode4(finalDamage) + MakeIncDecHPEffect
```

与 `PacketCreator.DamagePlayer` 的写入顺序一致；`DamagePlayerFromCounter`（写 -2、damage、damage）也是合法包：客户端读到 -2 后只读 finalDamage 并掉血。

> `docs/ida/怪物攻击动画_其他玩家不可见_分析.md` §3.2 原先的伪代码把 `[1] pgmr` 写在 `if (attackIndex >= -1)` 外面，已按本节修正为整段（pgmr..stance）都在 `attackIndex >= -1` 分支内。

---

## 7. 客户端已验证 vs 未确认

**已由客户端代码验证：**

- `SetDamaged` 签名、`a11`/`a12` 语义、无怪物分支 `Encode1((a11 == 0) - 3)` 及后续字段顺序（§2.2/§2.3）。
- 全部 `SetDamaged` 调用点及各自参数（§3）。
- 三个无怪物伤害场景的触发条件与伤害公式（§4）。
- 障碍对象的 WZ 属性映射（`CMapLoadable::MakeObstacles` 0x63C741）及 `extraField = (disease << 8) | level` 的来源（§4.1）。
- 反伤 thunk 不发包（§5）。
- `CUserRemote::OnHit` 对 `attackIndex <= -2` 的解码（§6.2）。

**未确认（不影响结论）：**

- `a11` 的原始命名；入口检查用到的 `this+0x1EB8` 计时器、`this+0x570 & ~1 == 0x12`、`this+0x1F58`/`0x1F5C`、`this+0x2B34`/`0x2B40` 的业务含义。
- 其他 v83 版本是否存在 `a11 = 0, a12 = 1` 的反伤发包路径。
- 官方服务端收到 `extraField` 后施加减益的细节（触发概率是否走 MobSkill 的 `prop`、是否受 Holy Shield 影响等）：客户端只负责上报，这里按怪物分支同款 `MobSkill` 流程处理，无客户端代码可证。

---

## 8. 本次修改

- 新增本文档（不加入 `RuaMS.slnx`）。
- `src/Application.Core/Channel/Net/Handlers/TakeDamageHandler.cs`：修正无怪物分支的注释（原注释把 `a11 = 0/1` 对应的 -2/-3 写反，且称 -2 为"反击"、-3 为"完全无攻击来源"）；无怪物分支按 `extraField` 的 `(disease, level)` 调用 `MobSkill.applyDiseaseTo(chr)` 施加陷阱减益。
- `src/Application.Core/Server/Life/MobSkill.cs`：抽出 `getDiseaseBuffStat()`（`applyEffect` 共用），新增 `applyDiseaseTo(Player)`（不依赖怪物的疾病施加入口）。
- `src/Application.Shared/Battle/AttackIndex.cs`：补充 `Counter` 仅用于服务端 → 客户端、`Obstacle` 即客户端上报的 -3 的说明。
- `docs/ida/怪物攻击动画_其他玩家不可见_分析.md` §3.2：修正 `CUserRemote::OnHit` 解码顺序并交叉引用本文；`docs/ida/CMob_OnStatSet_分析.md` 反伤段落补充交叉引用。
