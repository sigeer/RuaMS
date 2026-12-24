# SPECIAL_MOVE (0x5B) 中坐骑技能尾部 2 字节：`tDelay` 分析

> IDA 数据库：`D:\walker\code\Angel\Angel.idb`（v83，module `Angel.exe`，imagebase `0x400000`）
> 服务端对应：`src/Application.Core/Channel/Net/Handlers/SpecialMoveHandler.cs:93`（保持原实现未改）
> 关联文档：`docs/ida/CUserLocal_技能内置CD_分析.md`（2.3、2.7 节）、
> `docs/ida/CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md`（0x5B 全部写入点与完整包体解析）

---

## 1. 结论

`SpecialMoveHandler` 里：

```csharp
else if (skillid % 10000000 == 1004)
{
    p.readShort();
}
```

读的是客户端 `CUserLocal::SendSkillUseRequest`（**0x96d399**）在 `SPECIAL_MOVE`（opcode `0x5B`）包**末尾无条件写入的 2 字节 `tDelay`**（动作延迟，`Encode2`，无符号 16 位）。

> 说明：曾实现过按技能家族完整解析包体的版本，但评估后认为 `0x5B` 中除 Monster Magnet 目标列表与当前召唤落点外，其余字段服务端并不使用或应由服务端自行计算，已整体回滚 `SpecialMoveHandler` / `SkillIds` 的服务端改动；完整客户端写入分析保留在 `CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md`。

`skillid % 10000000 == 1004` 对应全部 `MONSTER_RIDER` 坐骑技能：

| 技能 ID | 十六进制 | 说明 |
|---------|---------|------|
| `1004` | `0x3EC` | Beginner MONSTER_RIDER |
| `10001004` | `0x989A6C` | Noblesse MONSTER_RIDER |
| `20001004` | `0x13130EC` | Legend MONSTER_RIDER |
| `20011004` | `0x13157FC` | Evan MONSTER_RIDER |

这几个技能在 `DoActiveSkill` 的 switch 中全部落到同一个 `case 1004`（`loc_968B9D`，`0x96791C` 跳转表与 `0x96852B`/`0x968AE7`/`0x968B97` 等入口均跳到这里）。

## 2. 客户端证据

### 2.1 坐骑技能的发送路径

`CUserLocal::DoActiveSkill`（**0x966F7A**）→ `case 1004`（**0x968B9D**）：

1. 校验已装备的 TamingMob 鞍/马具（`GetEquipItem` / `IsItemSuitedForTamingMob`），失败时 `CHATLOG_ADD` 并返回 0；
2. 校验通过后调用 `CUserLocal::DoActiveSkill_StatChange(this, pSkill, nSLV, a5 = 1)`（**0x969E21**，调用点 **0x968DDE**）；
3. `DoActiveSkill_StatChange` 中 `a5 = 1`：`(a5 & 2)` 与 `(a5 & 4)` 均不成立，因此 `Party = 0`（dwAffectedMemberBitmap）、`HitMobInRect = -1`（nMobCount）；
4. 调用 `CUserLocal::SendSkillUseRequest(this, pSkill, nSLV, 0, -1, NULL, 0, 0)`（**0x96A2D4**）。

### 2.2 `SendSkillUseRequest`（0x96D399）组包顺序

```c
COutPacket(0x5B);
Encode4(get_update_time());
Encode4(skillId);
Encode1(skillLevel);
if (is_antirepeat_buff_skill(skillId)) { Encode2(x); Encode2(y); }   // 0x96D5E7
if (skillId == 4121006) Encode4(nSpiritJavelinItemID);              // 0x96D622
if (dwAffectedMemberBitmap) {                                       // 0x96D633
    Encode1(bitmap);
    if (skillId == 2311001) Encode2(tDelay);
}
if (nMobCount >= 0) {                                               // 0x96D653
    Encode1(nMobCount);
    for (i = 0; i < nMobCount; i++) Encode4(mobId);
}
Encode2(tDelay);                                                    // 0x96D67A / 0x96D680
SendPacket();
```

对 `MONSTER_RIDER`：

- `is_antirepeat_buff_skill(1004 / 10001004 / 20001004 / 20011004)`（**0x96D6CA**）均返回 0（这些 ID 不在其硬编码比较表中）；
- `skillId != 4121006`；
- `dwAffectedMemberBitmap == 0`、`nMobCount == -1`，两个分支都被跳过。

因此坐骑技能的 `0x5B` 包体实际只有：

```
int32  update_time
int32  skillId
int8   skillLevel
int16  tDelay          <-- SpecialMoveHandler 的 p.readShort() 读的就是这里
```

共 11 字节，`skillLevel` 之后恰好 2 字节。

### 2.3 `tDelay` 是什么

`tDelay` 在 `SendSkillUseRequest` 开头置 0；若 `SKILLENTRY::IsActionAppointed(pSkill)` 为真，则按 `ACTIONDATA`（表 `0xBEC620`，162 条 × 24 字节）与 `ACTIONINFO` 计算动作总时长：

```c
v23   = 24 * actionCode + 0xBEC620;
tDelay = *(v23 + 16) * ACTIONINFO_totalDuration / *(v23 + 12);
```

与 `docs/ida/CUserLocal_技能内置CD_分析.md` 2.3 节记录的是同一个字段。它属于客户端动作帧时长信息，不是技能效果参数，也不是坐标；服务端当前没有消费它（读取后丢弃）。

补充：`SKILLENTRY::IsActionAppointed`（**0x76611c**）仅在技能等级数据带有固定 `action` 值或动作列表时返回 1；且只有 `CAvatar::GetOneTimeAction > -1`（当前没有正在播放的一次性动作）时才会走这段计算并把动作码写入 `CUser[349]`、调用 `PrepareActionLayer(6, 100, 0)`。因此：
- 没有配置动作的技能 `tDelay` 保持 0；配置了动作的技能才得到按动作帧总时长换算出的毫秒数；
- 客户端本地已用同一套 `ACTIONINFO` 帧时长（`CAvatar::Update` 递减剩余帧时间）实现本地动作锁，**不依赖**服务端回传或确认 `tDelay`；服务端解锁技能请求靠 `STAT_CHANGED(enableActions=1)` / `SKILL_USE_RESULT`，不回传 `tDelay`；
- 服务端若想利用它，只能作为“客户端上报的动作耗时”参考（如估算动作锁/反加速）或用于延迟 `enableActions`；但数值完全由客户端控制（可伪造），且召唤/磁石/Heal/TownPortal/SmokeShell/RecoveryAura 等特化路径根本不写 `tDelay`，不能作为通用冷却或技能时序依据。服务端目前以 `StatEffect` 的 WZ 时长 + 既有内置 CD/-action 校验为准，不使用客户端 `tDelay`。
- **不建议直接把 `tDelay` 当作 `InnerCooldown`**：`InnerCooldown` 是服务端“两次使用之间的最短间隔”（默认 `GameConstants.SkillInnerCooldown=150ms`、全局 150ms，个别技能 5000ms 或 `x*1000-500`），而 `tDelay` 是客户端动作动画总时长，两者语义不同。若把 `now + tDelay` 写进 `_nextSkill`：① 伪造 `tDelay=0` 即可绕过，防刷形同虚设；② 无 `action` 技能的 `tDelay` 为 0，特化包路径又没有该字段，覆盖不完整；③ 正常客户端本身已有 `CanSendExclRequest(300/200/1000ms)`、`CAvatar` 动作锁以及 pending 未解锁不发包，服务端再加 `tDelay` 只会影响网络延迟/动画速度差异下的合法玩家；④ 要读到它必须完整解析各技能家族包体，维护成本高。若要防加速/刷技能，应使用服务端自身时间戳间隔（现有 `CheckInnerCooldown`）或按 WZ 动作数据/技能 `cooltime` 由服务端计算期望值，而不是信任客户端上报值。

## 3. 与服务端代码的映射

| 客户端行为 | 服务端 `SpecialMoveHandler.cs` |
|-----------|-------------------------------|
| 坐骑技能包末尾 `Encode2(tDelay)` | `else if (skillid % 10000000 == 1004) p.readShort();`（第 93 行） |
| 其余技能同样有尾部 `Encode2(tDelay)` | 服务端未读取（保持原实现）；各技能家族布局见 `CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md` §2 |

说明：`p.available() == 5` 的坐标读取分支不是坐骑技能路径——坐骑技能在 `readShort()` 之后剩余字节为 0，不会进入该分支；该分支的来源是召唤/闪光家族（`sub_96B140`，`skillLevel` 后写 `x(2)+y(2)+facing(1)`），服务端保持原实现读取 `x,y` 并忽略 `facing`。

## 4. 已验证与未确认

**客户端已验证：**

- `DoActiveSkill` 中 1004 / 10001004 / 20001004 / 20011004 均进入 `case 1004`（`loc_968B9D`），并调用 `DoActiveSkill_StatChange(..., a5 = 1)`。
- `DoActiveSkill_StatChange` 对坐骑技能传入 `dwAffectedMemberBitmap = 0`、`nMobCount = -1`。
- `SendSkillUseRequest` 末尾固定 `Encode2(tDelay)`，且 `is_antirepeat_buff_skill` 对坐骑技能返回 0。
- `tDelay` 的计算公式与 `CUserLocal_技能内置CD_分析.md` 2.3 节一致。

**未确认 / 推断：**

- 旧服务端 `p.available() == 5` 分支的来源技能已查明：召唤/闪光家族（`sub_96B140`，21 个技能）在 `skillLevel` 后写 `x(2)+y(2)+facing(1)`，详见 `docs/ida/CUserLocal_SendSkillUseRequest_SPECIAL_MOVE_0x5B_包体分析.md` §2.3；本次未逐一核对各召唤技能 WZ 中 `summon` 节点与客户端列表的字段差异。
- `tDelay` 在坐骑技能上是否恒为 0（取决于坐骑技能是否配置 `action`）未逐个 WZ 核对；但无论数值如何，字段宽度恒为 2 字节。
