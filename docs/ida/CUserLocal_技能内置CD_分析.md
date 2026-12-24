# 技能施放节流 / 内置 CD（CUserLocal::DoActiveSkill 等）分析与服务端对照

> IDA 数据库：`D:\walker\code\Angel\Angel.idb`（v83，module `Angel.exe`，imagebase `0x400000`）
> 服务端：`src/Application.Core/Game/Players/Skill.cs`、`src/Application.Core/Server/StatEffect.cs`、
> `src/Application.Core/Channel/Net/Handlers/BeholderHandler.cs`、
> `src/Application.Core/Channel/Net/Handlers/AbstractDealDamageHandler.cs`
> 关联文档：`docs/ida/CUserLocal_攻击包_客户端发包结构_分析.md`、
> `docs/ida/CUserLocal_SendSkillUseRequest_坐骑技能尾部tDelay_分析.md`、
> `docs/ida/CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md`、
> `docs/ida/RecvOpcode未定义数据包_客户端发包定位.md`

---

## 1. 结论速览

客户端并没有一个“从 Skill.wz/effect/N/delay 累加出来的统一技能内置 CD”。
技能连续施放的间隔由以下几层共同决定：

| 层 | 客户端位置 | 数值 / 条件 | 说明 |
|----|-----------|-------------|------|
| 全局请求节流 | `CWvsContext::CanSendExclRequest`（**0x485bf7**） | interval 参数，毫秒 | 要求 pending flag `+0x20A4 == 0`，且 `get_update_time() - +0x20A8 >= interval` |
| 技能入口节流 | `CUserLocal::DoActiveSkill`（**0x966f7a**）入口 | `200ms` | 调用 `CanSendExclRequest(200, 0)` |
| 发包节流 | `CUserLocal::SendSkillUseRequest`（**0x96d399**） | `300ms` | 调用 `CanSendExclRequest(300, 0)`，发送 opcode `0x5B` 后置 pending |
| 服务器响应解锁 | `CWvsContext::OnStatChanged`（opcode `0x1F`）、`OnSkillUseResult`（opcode `0x25`） | 首字节非 0 时清除 pending | 服务端只发 `STAT_CHANGED`（enableActions），从未发送 `SKILL_USE_RESULT` |
| 动作动画锁（前摇/后摇） | `CUser::SetAttackAction`（**0x92edb2**）、`CUserLocal::TryDoing*Attack`、`CAvatar::PrepareActionLayer`（**0x453ad1**）、`CAvatar::Update`（**0x4522a6**） | Character.wz 动作帧时长 × 攻速修正 | 一次性动作（one-time action）播放期间 `GetOneTimeAction() > -1`，攻击/技能会被直接拒绝 |
| 硬编码额外延迟 | `get_cool_time`（**0x9535e3**） | 0 / 400 / 450 / 500 / 1000 / 1500 / 2000ms | 只对少数技能返回非 0，不是从 WZ 读取 |
| Preparation 技能延迟 | `CUserLocal::DoActiveSkill_Prepare`（**0x96a86e**） | 动作延迟累加 | 写入 `CUserLocal+2747 = now + actionDelay` 和 `+2746 = skillId`，并发送 opcode `0x5D` |
| Skill.wz effect delay | `CUser::ShowSkillEffect`（**0x933990**）→ `CAnimationDisplayer::Effect_SkillUse`（**0x43d72a**） | WZ `effect/N/delay` | 仅加载/播放视觉动画图层，未发现累加后用于限制下一次施放 |

**判定：用户猜测的 `Skill.wz/**/effect/N/delay` 确实存在，但客户端消费它的路径只到动画显示层。
真正限制连发的“前摇/后摇”来自 Character.wz 的 `action` 动作帧时长（受攻速影响），
以及全局 200/300ms 请求门 + 服务器 `STAT_CHANGED`(enableActions) 解锁。**

---

## 2. 客户端证据

### 2.1 全局请求节流 `CWvsContext::CanSendExclRequest`（0x485bf7）

- `CWvsContext+0x20A4`：pending flag，必须为 0。
- `CWvsContext+0x20A8`：上一次请求的 update_time。
- `CWvsContext+0x20B8`：CharacterData 指针；当 `arg3 == 0` 时还要求 `SecureFuse<short>(CharacterData+0x61, CharacterData+0x65) > 0`。
- 时间判断：`get_update_time() - lastTime >= arg1`（毫秒）。

调用点：

- `CUserLocal::DoActiveSkill` 入口 `0x96759c-0x9675ac`：`CanSendExclRequest(200, 0)`。
- `CUserLocal::SendSkillUseRequest` 入口 `0x96d3bd`：`CanSendExclRequest(300, 0)`。

`SendSkillUseRequest` 发送成功后写入：

```c
CWvsContext+0x20A4 = 1;
CWvsContext+0x20A8 = get_update_time();
```

### 2.2 pending 清除与服务端包

- `CWvsContext::OnStatChanged`（opcode `0x1F`，`0xA1FB52`）：先 `Decode1`，仅当首字节非 0 时清除 `+0x20A4`，并把 `+0x20A8` 更新为 `get_update_time()`；首字节为 0（`enableActions=false`）时**不**解锁。
- `CWvsContext::OnSkillUseResult`（opcode `0x25`，`0xA209B2`，分发点 `0xA07A8C`，case 37）：**无条件**清除 `+0x20A4 = 0` 并写入 `+0x20A8 = get_update_time()`，随后仅 `Decode1` 消费 1 字节，包内没有其它字段，该字节也不影响行为。它是纯粹的“技能请求已完成/解锁”确认包。
- 服务端 `SendOpcode.STAT_CHANGED = 0x1F`，由 `PacketCreator.updatePlayerStats(..., enableActions: true, ...)` / `enableActions()` 发送（`PacketCreator.cs` 中 `p.writeBool(enableActions)` 位于包体首字节）；`SendOpcode.SKILL_USE_RESULT = 0x25` 仅在枚举中定义，仓库内没有任何发送点。
- 因此客户端下一次技能请求能否通过，还取决于服务端处理完技能后多快回 `STAT_CHANGED(enableActions=1)` 或 `SKILL_USE_RESULT`；如果服务端拒绝/处理了技能却不发这两种包，客户端的 pending 会保持 1，后续主动技能请求会被挡住，直到出现下一次解锁包。

### 2.3 动作动画锁（前摇/后摇）

- `CUserLocal::TryDoingMagicAttack`（**0x95571f**）在 `0x9559cf` 调用 `CAvatar::GetOneTimeAction`，结果 `> -1` 时跳到失败返回（`0x955ADD`）。
- `CUser::SetAttackAction`（**0x92edb2**）开头检查 `CAvatar::GetOneTimeAction(this+136) > -1`，成立直接返回 0。
- `CUser::SetAttackAction` 调用 `CAvatar::PrepareActionLayer(avatar, nActionSpeed, 100, 0)`（虚函数 `+20`）。
- `CAvatar::PrepareActionLayer`（**0x453ad1**）从 `CActionMan::LoadCharacterAction` 读取 Character.wz 动作帧的每帧 delay，构建 `ACTIONINFO` 帧时长：
  - 分支 1：攻速参数 clamp 到 `[2, 10]`，帧时长 `= frameDelay * (speed + 10) / 16`；
  - 分支 2：参数 clamp 到 `[70, 140]`，帧时长 `= 100 * frameDelay / arg`；
  - 累加总时长到 `ACTIONINFO+8`。
- `CAvatar::Update`（**0x4522a6**）：每次将当前选中 `ACTIONINFO` 的帧剩余时间（`CAvatar+0x4F4`）减 30，推进帧索引；到达帧数上限且 `GetOneTimeAction() > -1` 时清除 `+0x4EC = -1`、`ClearActionLayer(1)`、`PrepareActionLayer(this, 6, 100, 0)`。
- 攻速来源之一 `get_attack_speed_degree`（**0x765066**）：`clamp(a4 + a3 + a1, 2, 10)`，特定武器 `4001334` 额外 -2。
- 动作码来源：
  - 技能自带 `action` 字符串（例如 WZ `1121001` 的 `action=dash`）；
  - 无显式 action 时使用 `get_random_melee_attack_action` / `get_random_magic_attack_action` / `get_random_shoot_attack_action` 选择默认动作码（如 `0x4B`、`0x42`、`0x43` 等）；
  - `SetAttackAction` 将动作码写入 `CUser+349` 并交给 `CAvatar::PrepareActionLayer`。
- 攻击发包前会计算动作延迟：取 `s_aCharacterActionData[nAction]`（`0xBEC620`，162 条 × 24 字节 `ACTIONDATA`），
  `tDelay = *(actionData+0x10) * ACTIONINFO[selected].totalDuration / *(actionData+0x0C)`；
  `ACTIONINFO` 位于 `CAvatar+0x4F0` 两张各 `0x5DC`(1500) 字节表，按 `GetOneTimeAction() > -1` 选表（对 `CUserLocal` 偏移 `+0x580` / `+0xB5C`）。
  该 `tDelay` 会随 `SendSkillUseRequest` 写入包的 `Encode2(tDelay)` 字段。

### 2.4 特殊技能硬编码延迟 `get_cool_time`（0x9535e3）

- `get_cool_time` 根据技能 ID 返回额外延迟：`1121001` / `1221001` / `1321001`（等冲刺类）返回 `2000ms`，另有一批技能返回 `1000 / 400 / 450 / 500 / 1500ms`，其余返回 `0`。
- 调用点：`TryDoingMeleeAttack`（**0x950921** 内 `0x951905` / `0x95191f`）、`TryDoingShootAttack`（**0x9537d5** 内 `0x953a79` / `0x954336`）、`DoActiveSkill_Prepare`（**0x96a86e**）。
- 这些时间用于写入本地冷却表（`ZMap<long,long,long>::GetAt` 检查 `update_time < end`）或 `CUserLocal+2747`。
- 该表是客户端硬编码列表，不是从 WZ `cooltime` 以外的动画 delay 推导。

### 2.5 Preparation 技能 `DoActiveSkill_Prepare`（0x96a86e）

- 入口调用 `CanSendExclRequest(300, 0)`。
- 计算动作延迟后写 `CUserLocal+2747 = now + actionDelay`、`CUserLocal+2746 = skillId`。
- 对特定技能用 `get_cool_time` 写入本地冷却 map。
- 发送 opcode `93`（`0x5D`，对应服务端 `RecvOpcode.SKILL_EFFECT`）。

### 2.6 Skill.wz `effect/N/delay` 的真实用途

- `CUser::ShowSkillEffect`（**0x933990**）负责按 `SKILLENTRY::GetEffectUOL` / `GetScreenEffectUOL` 等加载动画，大量调用 `CAnimationDisplayer::Effect_SkillUse`。
- `CAnimationDisplayer::Effect_SkillUse`（**0x43d72a**）：
  - 循环 `i = -1 .. a7`，拼出 `effect/i` 等路径；
  - `CAnimationDisplayer::LoadLayer` 读取 WZ 画布/动画图层；
  - 创建图层并加入动画显示器播放。
- WZ 中确实存在这些数据：
  - `1001004` 的 `effect` 下各帧 `delay=50/90` 等；
  - `2001005` 4 帧 `delay=80/90/120/150`；
  - `1320008` / `1320009` 的 `effect` 帧 `delay=60`。
- 但在 `Effect_SkillUse` / `ShowSkillEffect` 中，没有把 `effect` 各帧 `delay` 求和写回 `CUserLocal`、`CAvatar`、冷却 map 或动作结束时间的代码；`delay` 只被动画图层消费。
- 因此：**`Skill.wz/**/effect/N/delay` 是视觉特效帧时长，不是客户端技能内置 CD。**

### 2.7 客户端发包字段（技能使用请求）

`CUserLocal::SendSkillUseRequest`（**0x96d399**）组包 opcode `91`（`0x5B`，对应服务端 `RecvOpcode.SPECIAL_MOVE`）：

1. 4 字节 `update_time`；
2. `skillId`；
3. `skillLevel`；
4. 按技能需要附加 affected bitmap、mob 列表、`Encode2(tDelay)` 等。

`tDelay` 来自 2.3 的 `ACTIONDATA/ACTIONINFO` 公式，不是 Skill.wz `effect` delay 累加。

### 2.8 2301002（Cleric Heal）的双包与内置 CD 冲突

2301002 不走普通的 `SendSkillUseRequest` 单包路径：`DoActiveSkill_Heal`（0x96A69D）先发 0x5B
`SPECIAL_MOVE`（写 pending `+0x20A4/+0x20A8`），随后同一函数立即调用 `TryDoingMagicAttack`
（0x95571F）发 0x2E `MAGIC_ATTACK`。`TryDoingMagicAttack` 不检查 `CanSendExclRequest` 的 pending
标志，因此一次施放会在同一帧连续发出两个包（详见 `CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md`
§3.3–§3.4）。

服务端 `SpecialMoveHandler` 处理 0x5B 后会 `CommitInnerCooldown(now, effect)`（当前默认 150ms，全局也
150ms）；修复前紧随其后的 0x2E 在 `AbstractDealDamageHandler.HandlePacket` 中先做 `CheckInnerCooldown`
就会被判失败；即使因排队超过 150ms 通过，`ApplyAttackSkill` 的 `Cleric.HEAL` 空分支也会落到
`return false`，导致 `PACKET_EDIT` 并提前返回。

**已修复**：`SpecialMoveHandler` 在 2301002 的 0x5B `applyTo` 成功后发放一次性 Heal 跟随攻击令牌
（`Player.Skill.cs` 的 `MarkHealFollowUpAttack`/`TryConsumeHealFollowUpAttack`，2000ms 有效）；
`AbstractDealDamageHandler.HandlePacket` 对 HEAL 消费令牌、跳过重复的 `CheckInnerCooldown`/
`CommitInnerCooldown`，无令牌的伪造 0x2E 被拒绝；`ApplyAttackSkill` 的 Heal/跳过 applyTo 分支改为
`return true`，从而恢复 0x2E 的攻击广播与不死系伤害结算且不重复扣 MP。详见 0x5B 文档 §4.5。

---

## 3. 与服务端代码的映射

| 客户端机制 | 服务端对应 | 说明 |
|-----------|-----------|------|
| `DoActiveSkill` 200ms / `SendSkillUseRequest` 300ms | `Skill.cs` 中的内置 CD 校验（`_innerCooldownLastUseTime`） | 服务端原先在 `StatEffect.InnerCooldown` 默认给 `100ms`、且使用 `coolDowns` + 1.5s tick 清理；已改为默认 0，只对显式配置的技能生效，并用精确时间戳字典避免 1.5s tick 导致长时间锁技能/误封。注意 200ms 是 `CanSendExclRequest` 的**全局共享**请求门槛（所有主动请求共用 `+0x20A4/+0x20A8`），且其后还有 300ms 门槛，不能等价为某个 `StatEffect` 的 per-skill `InnerCooldown` |
| 动作动画锁（Character.wz action 帧 + 攻速） | 未完整复制 | 服务端只沿用客户端 `action` 校验（`AttackInfo` 的 `getAction` 检查），无法逐帧复现客户端动画时长；因此不应把动画时长直接当服务端硬 CD，否则攻速/动画差异会误判 |
| `get_cool_time` 少数技能硬延迟 | `StatEffect.cs` 的 `InnerCooldown` | 目前只对 `DarkKnight.AURA_OF_BEHOLDER` / `HEX_OF_BEHOLDER` 使用 `getX() * 1000`（WZ `x` 表示秒级间隔，分别 10..6 / 48..22 秒）；`HEX` 的 `time` 是 Buff 持续时间 20/40/60 秒，不应混用 |
| `STAT_CHANGED` enableActions 清除 pending | `PacketCreator.updatePlayerStats(..., enableActions: true, ...)` | 服务端处理完技能/攻击后发 `STAT_CHANGED` 即会让客户端下一帧可再次请求 |
| 技能使用请求 opcode `0x5B` | `RecvOpcode.SPECIAL_MOVE = 0x5B` | `SpecialMoveHandler` 接收主动技能请求（含 `AURA_OF_BEHOLDER` / `HEX_OF_BEHOLDER` 由 `BeholderHandler` 处理对应路径） |

> 当前 HEAD（`9d9d301d2` 重构后）的实际实现：`StatEffect.InnerCooldown` 默认取
> `GameConstants.SkillInnerCooldown`（150ms），`GlobalSkillInnerCooldown` 也为 150ms；`Skill.cs` 的
> `CheckInnerCooldown` / `CommitInnerCooldown` 在 `SpecialMoveHandler`、`AbstractDealDamageHandler`、
> `BeholderHandler`、`Summon` / `Monster` 等入口成对调用。下方“相关服务端改动”保留的是更早一轮迭代的
> 记录（当时 `InnerCooldown = 0`、仅 Beholder 等例外），与当前实现不同，以本节说明为准；2301002 的
> 双包冲突见 §2.8。

相关服务端改动（当前工作区未提交）：

- `StatEffect.cs`：`public int InnerCooldown { get; } = 0;`，仅 `AURA_OF_BEHOLDER` / `HEX_OF_BEHOLDER` 赋值 `getX() * 1000`。
- `Skill.cs`：`_innerCooldownLastUseTime` 记录 `skillId -> 上次使用时间`，仅在 `InnerCooldown > 0` 且距离上次不足时 `AddPoint(AutobanFactory.FAST_ATTACK, ...)` 并返回 `false`；不再污染 `coolDowns`、不再发 `skillCooldown(skillId, 0)`。另增加临时简化防护 `GlobalSkillUseCooldown = 150ms` 与 `_lastSkillUsedTime`，在 `SkillUsed` 入口对所有技能/攻击请求做全局最小间隔校验（覆盖 `skillId == 0` 的普通攻击，后续可替换为基于动作帧的计算）。
- `Player.cs`：`ClearExpiredSkillCooldown(now)` 移到每次 tick 开头执行，避免 1.5s 周期延迟。
- `AttackInfo.cs`：WZ `action` 校验失败改报 `AutobanFactory.FAST_ATTACK`。
- `BeholderHandler.cs`：白名单仅允许两个 Beholder 技能、校验 `summon.getSkill() == DarkKnight.BEHOLDER` 与 `summon.getOwner() == c.OnlinedCharacter`，`summon == null` 时 `clearSummons()` 并返回。

---

## 4. 已验证与未确认

**客户端已验证：**

- `CanSendExclRequest` 的字段偏移、时间比较与两个调用点（200ms / 300ms）。
- `SendSkillUseRequest` 发送 `0x5B`、设置 pending 与时间戳，且计算 `tDelay` 使用 `ACTIONDATA/ACTIONINFO`。
- `OnStatChanged` / `OnSkillUseResult` 清除 pending 的条件。
- `GetOneTimeAction` 在攻击入口与 `SetAttackAction` 的阻塞检查。
- `Effect_SkillUse` 循环 `effect/i` 仅做 `LoadLayer` 视觉播放，没有汇总 delay 写回逻辑。
- `get_cool_time` 的硬编码返回值范围与调用点。
- `DoActiveSkill_Prepare` 写入 `CUserLocal+2746/+2747` 与 `0x5D` 发送。

**仍属未确认 / 推断：**

- 客户端各种技能在无显式 `action` 时的精确默认动作码选择（涉及 `get_random_*_action` 与武器类型分支），未逐个技能枚举。
- 是否存在除上述路径外的其它减速/节流分支（如特殊技能脚本/移动状态检查）；目前掌握的证据里没有 Skill.wz effect delay 参与 CD 计算的路径，但未对全二进制所有引用做穷尽证明。
- `tDelay` 在服务端当前未消费（服务端只处理技能效果），若要在服务端复现动画级前摇/后摇，需要 Character.wz 动作帧数据与攻速同步，客户端公式已记录在本文件 2.3 节。

---

## 5. 防篡改客户端攻击加速的设计要点

基于上述客户端证据，服务端不能用客户端包内的 `speed`、`attackDelay` 或 `update_time` 做合法性依据（都可被改包伪造），也不能把 Skill.wz `effect/N/delay` 当动作锁；应按以下方式在服务端自行计算最小合法间隔：

1. **动作时长来源**：解析 Character.wz 动作帧（身体 `00002000.img.xml` 等）每帧 `delay`，按 `CAvatar::PrepareActionLayer` 公式生成总时长。反编译 `0x453ad1` 已确认：
   - 速度参数 clamp 到 `[2, 10]`：`v23 = (speed + 10) * frameDelay / 16`；
   - 帧时长数组写入 `ACTIONINFO+0xC`，总时长累加到 `ACTIONINFO+8`；
   - `speed` 越小动作越快，合法最快为 `2`，因此保守下界可用 `rawSum * 12 / 16 = rawSum * 0.75`（WZ 中个别负 `delay` 帧需按客户端处理或保守 clamp 到 0）。
2. **动作名来源**：
   - 技能显式 `action`：`SkillTemplate.ActionData.Str0` / `PrepareAction`（如 `1121001` 的 `dash`、`alert4` 等）；
   - 无显式 action 时由武器/攻击类型选择默认动作，客户端对应 `get_random_melee_attack_action`（`0x766031`，表 `0xBDAFD8`）、`get_random_magic_attack_action`（`0x7662F5`，表 `0xBDB2A8`）、`get_random_shoot_attack_action`（`0x766272`，表 `0xBDB188`）。
3. **玩家级记录**：动作时长依赖玩家武器/攻速/技能，不能放在跨玩家共享的 `StatEffect.InnerCooldown` 静态值中；应在 Player 上保存“上次动作时间”（按 skillId 或 action 维度）+ 全局请求时间，并加上 `get_cool_time` 的硬编码额外延迟与客户端 200/300ms 请求下限。
4. **服务端现有 `Skill.getAnimationTime()`**：它累加的是 Skill.wz `effect/N/delay`，在 `AbstractDealDamageHandler.damageMonsterWithSkill` 中用于延迟伤害结算，不是客户端动作锁；不能直接作为攻击间隔。
5. **持续型技能**（如 Hurricane / Rapid Fire）可能不走完整动作锁或使用特殊动作，需单独核对客户端发送路径后再决定阈值，避免统一阈值误伤。
