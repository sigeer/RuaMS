# CMob::OnAffected（0xF5 sub_66C675）用途分析

> IDA 数据库: ``Angel.idb``（v83，基址 `0x400000`）
> 输入: ``C:\Users\Admin\Desktop\v83 Server\`Angel.exe``
> 服务端: `src/Application.Shared/Net/SendOpcode.cs`（`AffectMob = 0xF5`）
> 关联文档: `docs/ida/CMob_OnStatSet_分析.md`（0xF2/0xF3 与 `UpdateAffectedSkillList` 的 `Decode2` 尾字段）、`docs/ida/CWvsContext_OnTemporaryStatSet_分析.md`（bit 87 `HOMING_BEACON` → `SetGuided`）

---

## 1. 结论速览

| 项目 | 值 |
|------|-----|
| 封包 | 服务端 → 客户端，opcode **0xF5（245）**；`SendOpcode.AffectMob` |
| 客户端入口 | `CMobPool::OnPacket` → `CMobPool::OnMobPacket`（**0x67936D**） |
| 分发 | `Decode4` → oid → `CMobPool::GetMob`；`switch(a2)` **case 245**（`0x6793C3`）→ `call sub_66C675` |
| 处理函数 | **sub_66C675**（`0x66C675`，`CMob::OnAffected`），`this` = `CMob*`（OnMobPacket 在 switch 前 `mov ecx, eax`），参数只有 `CInPacket*` |
| 读包顺序 | `Decode4` skillId → `Decode2` duration（`movsx` 有符号） |
| 作用 | 往 **`CMob+0xB0` 的 `ZList<CMob::AFFECTEDSKILLENTRY>`** 尾部追加一条「怪物被某技能影响」记录：`{skillId, now + duration, layer=0}` |
| `duration` 的真实语义 | **延迟**，不是有效期：`expireTime = get_update_time() + (int16)duration`（恰为 0 写成 1）。`CMob::Update` 里的 `sub_66E9F7` 在 `expireTime != 0 && expireTime <= now` 时，按 skillId 加载 `Skill/%03d.img/skill/%07d/affected` 图层挂到怪身上，并把 `expireTime` 清零（只触发一次）。`layer = 0` 表示本包不带图层对象 |
| 与 `SetGuided` 的关系 | 同一个列表、同一个 `AddTail`（`sub_672B51`）；区别是 `SetGuided` 还会把新节点写入 `CMob+0x114`（当前导航/引导节点），`sub_66C675` 不写。**导航/引导行为只认 `CMob+0x114`，0xF5 不参与** |
| 与导航 BUFF 的关系 | 导航（Homing Beacon 5211006 / Bullseye 5220011）由**玩家 buff 位 87** 驱动：`CWvsContext::OnTemporaryStatSet`（0xA202BE）读 bit 87 → `GetMob(MobOId)` → `CMob::SetGuided(mob, 技能ID, 0)`，后者自己往同一张列表写节点并设 `CMob+0x114`。服务端只发玩家 buff（`BuffStat.HOMING_BEACON`），**不需要 0xF5** |
| 服务端现状 | 枚举值已定义（`SendOpcode.AffectMob`，注释即 `sub_66C675 CMob::OnAffected`），**没有任何发送方**；`MobPackets` / `MobBuffPackets` 里没有 0xF5 的编码函数 |

---

## 2. 反汇编与伪代码

`OnMobPacket`（0x67936D）分发片段：

```asm
679377  call CInPacket::Decode4          ; oid
67937f  call CMobPool::GetMob
679384  mov  ecx, eax                    ; ecx = CMob*
679386  test ecx, ecx
679388  jz   loc_679411                  ; 怪不存在 → 丢弃
67938e  mov  eax, [esp+8+arg_0]          ; opcode
679392  add  eax, 0FFFFFF11h             ; -239
679397  cmp  eax, 10h
...
6793c3  push esi                         ; CInPacket*
6793c4  call sub_66C675                  ; case 245 (0xF5)
```

`sub_66C675`（27 条指令，0x66C675–0x66C6C1）：

```c
int* __thiscall CMob::OnAffected(CMob* this /*ecx*/, CInPacket* p) {
    int now   = get_update_time();            // *(CWvsApp::ms_pInstance + 24)
    int skill = p->Decode4();                 // 技能 ID（u32）
    int dur   = (int16)p->Decode2();          // movsx esi, ax —— 有符号 16 位，毫秒
    Entry* e  = ZList_AddTail(this + 0xB0);   // sub_672B51
    e->skillId    = skill;                    // [eax+0]
    e->expireTime = now + dur;                // [eax+4]
    if (e->expireTime == 0)                   // 相加恰为 0（无符号/整数回绕）
        e->expireTime = 1;                    // 立即过期
    e->pLayer     = 0;                        // [eax+8] 不挂图层
    return e;
}
```

要点：

- **只读 6 字节**：`int32 skillId` + `int16 duration`。`duration` 按有符号扩展，负数 = 已过期（下次 `sub_66E9F7` 立即触发）。
- 不修改 `CMob+0x114`（`SetGuided` 会写），因此 0xF5 不会替换当前的导航目标。
- `pLayer = 0` 只是「此刻还没有图层」：`sub_66E9F7` 在到期（`expireTime <= now`）时按 skillId 查 WZ `affected` 节点并回填 `pLayer`；如果该技能在 WZ 里没有 `affected` 节点，则什么也不会显示（见 §4.2）。

---

## 3. 数据结构：`CMob+0xB0` 的 `ZList<AFFECTEDSKILLENTRY>`

`ZList` 对象布局（以 `this + 0xB0` 为基址，`this[n]` 为 `_DWORD` 下标）：

| 偏移 | 字段 | 说明 |
|------|------|------|
| `+0xB0` | `[0]` | 占位/虚表（`sub_672B51` 不碰） |
| `+0xB4` | `[1]` | 占位 |
| `+0xB8` | `[2]` | 节点计数（`sub_67585A` 里 `++this[2]`；`sub_672B8F` 里 `--this[2]`） |
| `+0xBC` | `[3]` | 头指针（`UpdateAffectedSkillList` 从这里开始遍历） |
| `+0xC0` | `[4]` | 尾指针（`SetGuided` 把它写入 `CMob+0x114`） |

节点：池化分配，头 16 字节（`+0` 前驱、`+4` 后继），有效载荷从 `节点+16` 开始（`sub_672B51` 返回的就是载荷指针）。载荷字段（按使用处反推）：

| 载荷偏移 | 字段 | 写入方 |
|---------|------|--------|
| `+0` | `skillId` | `sub_66C675` / `SetGuided` |
| `+4` | `expireTime`（`get_update_time()` 时间轴） | `sub_66C675` / `SetGuided` |
| `+8` | `pLayer`（`IWzGr2DLayer*`，0 表示无图层） | `sub_66C675` 写 0；`sub_66E9F7` 写真实图层 |
| `+12` | 标志位（0/1，决定到期时从 `CMob+0xEC` 还是 `CMob+0x100` 图层列表摘除） | `sub_66E9F7` |
| `+16`、`+32` | `sub_66E9F7` 使用的其它字段 | `sub_66E9F7` |

辅助函数：

| 地址 | 符号/用途 |
|------|----------|
| `sub_672B51` | `ZList<AFFECTEDSKILLENTRY>::AddTail`：`sub_67585A(tail, 0)` 取新节点 → 链到尾部（空表则同时写头）→ 返回载荷指针 |
| `sub_67585A` | 从空闲池 `sub_67773F` 取节点（池为空时 `sub_677A33` 初始化，`sub_403196(36, 16)`），`++count` |
| `sub_672B8F` | `ZList::Remove(node)`：摘链、`--count`、归还节点 |
| `sub_6729B6` | 另一张哈希表（`UpdateAffectedSkillList` 内的临时表）的删除 |
| `sub_66C500` | 同一 switch 的 case 244（`0xF4`，`RESET_MONSTER_ANIMATION`），与 0xF5 无关 |

同一列表的其它写入方：

- `CMob::SetGuided`（**0x671121**，`void SetGuided(int mobOid?, int dur)`）：
  `e = AddTail(this+0xB0); e->skillId = a2; e->expire = now + a3 (0→1); e->pLayer = 0; *(this+0x114) = list->tail;`
  调用方：`CMob::Init`（**0x663464**，出生时若本地玩家的 buff 目标就是这只怪）与 `CWvsContext::OnTemporaryStatSet`（**0xA20673**，bit 87 `HOMING_BEACON` → `GetMob` → `SetGuided(mob, x, 0)`，见 `CWvsContext_OnTemporaryStatSet_分析.md`）。

---

## 4. 列表的消费方

### 4.1 `CMob::UpdateAffectedSkillList`（**0x665CFD**）—— 与 MobStat 的 skillId 集合做对账

调用方：`ProcessStatSet`（`arg1` = 0xF2 尾部的 `Decode2`）、`ProcessStatReset` / `Init` / `SetTemporaryStat`（`arg1` = 0）。**它不按 `expireTime` 比较**，而是：

1. 先把 `CMob+0x1C8/0x1CC`、`+0x1D8/0x1DC` … 等一串 MobStat 的 skillId 字段用 `sub_47CCB7` 插进临时哈希表（`[ebp+var_38]`）。
2. 遍历 `CMob+0xBC` 列表（`0x6660CD`–`0x666157`）：
   - `sub_474D3B(hash, node)` 按 `*node`（skillId）查表；命中 → `sub_6729B6` 从哈希表删除，**保留**该列表节点；
   - 未命中 → `sub_76662D(skillId)` 为真（**5211006 Homing Beacon / 5220011 Bullseye / 22151002 Evan Killer Wings**）→ **保留**；
   - 否则移除：`pLayer != 0` 时先按标志从 `CMob+0xEC`（标志 0）或 `CMob+0x100`（标志 1）摘图层，再 `sub_672B8F` 移除节点。
3. 遍历哈希表里剩下的条目（`0x666190` 起）：每个都 `AddTail` 一个新节点 `{skillId, get_update_time() + arg1, pLayer=0}`（`arg1` 为 0 时写 1，立即触发）。

所以 `arg1`（0xF2 的 `Decode2`）是**新补进来的 affected 条目的触发延迟**，不是有效期。0xF5 写入的条目如果 skillId 不在 MobStat 哈希里，会被这一步清掉；`SetGuided` 写入的 3 个特判 skillId 永远不会被清。

### 4.2 `CMob::Update` 内的 `sub_66E9F7`（调用点 **0x66845D**）

- 同样遍历 `CMob+0xBC` 列表；对 `expireTime != 0 && expireTime <= now` 的条目，按 skillId 拼 `Skill/%03d.img/skill/%07d/affected`（`SP_966_SS`），经 `sub_66936E` 加载动画图层（`CAnimationDisplayer::LoadLayer` / `RegisterFootHoldAnimation`），把图层挂进 `CMob+0xEC` / `+0x100` 并回填条目的 `pLayer` / 标志位，同时把条目的 `expireTime` 清零（只触发一次）；部分技能 ID（如 2121003 Fire Demon → 颜色 `0xC0FF`、5211004 Flamethrower → `0xFFA0A0`、2211006 / 21111005 / 21120006 / 22121000 等）在此分支改写条目颜色字段。WZ 里没有 `affected` 节点的技能（如 5211006 Homing Beacon、5220011 Bullseye 都没有）加载失败，直接跳过。
- 结论：0xF5 写出的条目 `pLayer = 0` 只是「未加载」，到期后 `sub_66E9F7` 会按 skillId 去 WZ 找 `affected` 图层并挂到怪身上；之后条目留在列表里（`expireTime` 已清零，不再触发），直到 `UpdateAffectedSkillList` 对账时该 skillId 不在 MobStat 哈希里被移除（§4.1）、或 `OnDie` 的 `RemoveAll` 整表清空。因此 0xF5 的真实用途是：**服务器告诉客户端「这只怪在 duration 毫秒后要显示 skillId 的 affected 特效，并一直挂到下一次 0xF2/0xF3 对账」**。

### 4.3 清理路径

- `sub_671166`（由 `sub_6798ED` 调，`CMobPool::GetMob` 后触发）：若 `CMob+0x114`（当前引导节点）非空，先按标志从图层列表摘图层，再 `ZList::Remove(this+0xB0, node)` 并把 `+0x114` 置 0。
  `sub_6798ED` 的唯一调用点是 `CWvsContext::OnTemporaryStatReset`（**0xA207D6**）：bit 87 `HOMING_BEACON` 的 buff 被重置时，用它取 `EffectGuideBullet.MobOId`（`sub_6635CD`）并清掉该怪的引导节点。
- `ZList<CMob::AFFECTEDSKILLENTRY>::RemoveAll`（`0x672CA1`）在 `OnDie`（**0x663B5D**）、`sub_662637`（析构路径）、`sub_6621D9`（创建路径）调用，整表释放。

### 4.4 `CMob+0x114`（引导节点）的消费方 —— 导航 BUFF 走的是这条，不走 0xF5

`CMob+0x114` 只在 `SetGuided` 里被写入（指向列表尾部的新节点）；`sub_66C675` 从不碰它。读它的地方：

| 地址 | 函数 | 读什么 / 干什么 |
|------|------|-----------------|
| `0x6625AE` | `CMob::GetZMass`（虚表） | `*(CMob+0x114 - 12 + 0x134)`，无节点时返回默认 308（该偏移是否落在节点载荷内未确认，见下） |
| `0x66B6B0` | 虚表项 `off_AF8254` | `arg+0xC == [this+0x114]` 时调用 `sub_664E35`（疑似怪物动作/状态重置） |
| `0x671166` | 清引导节点（见 §4.3） | 摘图层（`+8`）、按 `+0xC` 标志从 `+0xEC`/`+0x100` 摘、删节点、置 0 |

注意：`ShowHitEffect`（0x66FB4D）和 `sub_671210` 读的是 `[CMob+0x188]`（或 `+0x18C`）+0x10C 的 secure 值（怪物模板侧字段），**不是** `CMob+0x114`；它们在 `OnHit` 里由 `sub_76662D(skillId)` 对 5211006/5220011/22151002 特判后触发，与引导节点无关。

`CMob+0x114` 指向的节点就是 `SetGuided` 创建的 `AFFECTEDSKILLENTRY`（skillId = 触发引导的技能 ID，`expireTime = now + 0` 即写 1）。也就是说：**导航 BUFF 的客户端标记挂在 `CMob+0x114` 这个节点上；0xF5 创建的节点即使 skillId 写成 5211006 / 5220011，也不会成为引导节点**（`SetGuided` 是唯一写 `+0x114` 的路径），只在列表里占个位，之后被 §4.1 的对账清掉或保留。

---

## 5. 与服务端代码的对应

| 位置 | 现状 |
|------|------|
| `src/Application.Shared/Net/SendOpcode.cs:428` | `AffectMob = 0xF5`，注释 `sub_66C675 CMob::OnAffected` —— 与客户端一致，已确认 |
| `src/Application.Core/Channel/Net/Packets/MobPackets.cs` | 无 0xF5 构建函数 |
| `src/Application.Core/Channel/Net/Packets/MobBuffPackets.cs` | 只处理 0xF2 / 0xF3；`ApplyMonsterStatus` 里 `Decode2` 尾字段写 `writeShort(0)`，即 `ProcessStatSet → UpdateAffectedSkillList(0)`，对应上面 §4.1 |
| `src/Application.Core/Game/Life/Monster.cs` | 没有「被某技能影响」的列表；`AllBuffs` 是 0xF2/0xF3 的 monster status，与 `AFFECTEDSKILLENTRY` 不是同一结构 |
| Homing Beacon / Bullseye | 服务端 `StatEffect.applyBeaconBuff` 只改玩家自身 buff（`BuffStat.HOMING_BEACON`，bit 87）的 `EffectGuideBullet.MobOId`；客户端在 `OnTemporaryStatSet` 里用该 oid 调 `SetGuided`（写同一个列表 + `CMob+0x114`），不需要服务端发 0xF5 |

也就是说：**0xF5 是「服务器告诉客户端：这只怪在 duration 毫秒后要显示 skillId 的 affected 特效」的独立通知**，客户端在 `CMob+0xB0` 的 `AFFECTEDSKILLENTRY` 列表里记一条无图层记录，到期由 `sub_66E9F7` 加载 WZ `affected` 图层，条目留到下一次 0xF2/0xF3 对账（§4.1）或死亡清表。它与 0xF2 的 monster status 掩码无关，也不会修改 `MobStat`；服务端目前不发送该包，客户端也没有任何回包。

**和技能「导航」BUFF 的关联**：导航（Homing Beacon 5211006 / Bullseye 5220011）走的是**玩家 buff 位 87**，不走 0xF5。服务端 `StatEffect.applyBeaconBuff` 把 `BuffStat.HOMING_BEACON` 的 `EffectGuideBullet.MobOId` 改成目标怪的 oid 并下发玩家 buff 包；客户端 `CWvsContext::OnTemporaryStatSet` 见到 bit 87 → `GetMob(MobOId)` → `CMob::SetGuided(mob, skillId, 0)`，后者往同一张 `CMob+0xB0` 列表 `AddTail` 一个节点并把 `CMob+0x114` 指向它；`GetZMass` / `sub_66B6B0` / `sub_671166` 读的都是 `CMob+0x114`（`ShowHitEffect` / `sub_671210` 读的是 `[CMob+0x188]/[+0x18C]` 模板对象 `+0x10C` 的 secure 值，与引导节点无关）。导航 buff 取消时 `OnTemporaryStatReset` 的 bit 87 分支走 `sub_6798ED → sub_671166` 把该节点摘掉。**0xF5 不写 `CMob+0x114`，所以它既不能建立导航，也不能替代/取消导航**；它只是复用同一张列表来托管「到点显示 affected 图层」的条目，而 5211006 / 5220011 在 WZ 里本来也没有 `affected` 节点。

### 已由客户端证实 vs 未确认

- **已证实**（逐指令/伪代码核对）：0xF5 在 `OnMobPacket` 的 case 245 分发到 `sub_66C675`；读 `Decode4 + Decode2`；写入 `CMob+0xB0` 列表节点 `{skillId, now+duration, 0}`；`duration` 有符号且 `expire==0` 时写 1；与 `SetGuided` 共用 `sub_672B51`，但 0xF5 不写 `CMob+0x114`；`sub_66E9F7` 在 `expireTime <= now` 时按 skillId 加载 WZ `affected` 图层并回填 `pLayer`、清零 `expireTime`；`UpdateAffectedSkillList` 不比较 `expireTime`，而是用 MobStat 的 skillId 集合对账（命中保留、特判 5211006/5220011/22151002 保留、其余移除，哈希里未命中的 skillId 以 `arg1` 延迟 `AddTail`）；`sub_76662D` 特判 5211006 / 5220011 / 22151002；`CMob+0x114` 的唯一写入方是 `SetGuided`，读取方为 `GetZMass` / `sub_66B6B0` / `sub_671166`（`ShowHitEffect` / `sub_671210` 读 `[CMob+0x188]/[+0x18C]+0x10C`，不是 `+0x114`）。
- **未确认**：
  - `UpdateAffectedSkillList` 开头 `sub_47CCB7` 插入的 `CMob+0x1C8 …` 系列字段分别对应哪些 `MobStat` 状态（只确认是 MobStat 里的 skillId 槽位，未逐一映射）。
  - `GetZMass` 在 `CMob+0x114` 非空时读取 `*(ptr - 12 + 0x134)`，该偏移超出 `AFFECTEDSKILLENTRY` 载荷（20 字节）范围，疑似此处 `CMob+0x114` 或基址不同，未进一步验证。
  - 客户端是否存在按 `AFFECTEDSKILLENTRY` 做数值判定（例如 Bullseye 对 Homing Beacon 标记目标加伤）的读取点——已追踪 `CMob+0x114` 的全部读取点，未发现按列表节点做加伤的分支；`sub_671210` 读的是模板对象 `+0x10C` 的 secure 值，是否与 Bullseye 加伤有关未验证。

---

## 6. 本次改动

- 新增本文档 `docs/ida/CMob_OnAffected_0xF5_分析.md`（按约定不加入 `RuaMS.slnx`）。
- 未修改 `src/`：服务端无 0xF5 发送逻辑，`SendOpcode.AffectMob` 注释已正确，无需改动。
- 在 `docs/ida/CMob_OnStatSet_分析.md` 的关联文档中补链本文档。
- 二轮修订：更正 `duration` 语义（是 `sub_66E9F7` 的触发延迟，不是有效期）；重写 §4.1 `UpdateAffectedSkillList`（与 MobStat skillId 集合对账，不是按 `expireTime`）；补 §4.4 `CMob+0x114` 消费方表与导航 BUFF 关联结论。
- 三轮修订：更正 `ShowHitEffect` / `sub_671210` 的读取对象——它们读 `[CMob+0x188]/[+0x18C]` 所指向模板对象的 `+0x10C`（key `+0x114`）secure 字段，**不是** `CMob+0x114` 引导节点；`CMob+0x114` 的读取方改为 `GetZMass` / `sub_66B6B0` / `sub_671166`，并把 `GetZMass` 的偏移归属列为未确认。
