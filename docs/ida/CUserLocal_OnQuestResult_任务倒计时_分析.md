# 任务剩余时间倒计时（CUserLocal::OnQuestResult 0xD3）客户端生命周期分析与服务端对照

> IDA 数据库：`D:\walker\code\Angel\Angel.idb`（v83，module `Angel.exe`，imagebase `0x400000`）
> 服务端：`src/Application.Core/Game/Packets/QuestPacket.cs`（`AddQuestTimeLimit` / `RemoveQuestTimeLimit` / `QuestExpire`）、
> `src/Application.Core/Game/Players/Quest.cs`（`CheckQuestExpire` / `ReloadQuestExpirations` / `expireQuest`）、
> `src/Application.Core/Server/quest/Quest.cs`（`forceStart` / `forfeit` / `forceComplete`）、
> `src/Application.Core/Channel/Services/DataService.cs`（`CompleteLogin`）、
> `src/Application.Core.Login/Services/LoginService.cs`（`PlayerLogin` → `LoginInfo.LastChannel`）、
> `src/Application.Core/Tools/PacketCreator.cs`（`getCharInfo` / `getWarpToMap` / `getChannelChange`）
> 关联文档：无（此前 `docs/ida/` 下没有任务倒计时 / `UPDATE_QUEST_INFO` 的专题文档）

---

## 1. 结论速览

**服务端发送一次 `AddQuestTimeLimit`（opcode `0xD3` / `UPDATE_QUEST_INFO`，mode 6）之后，玩家切换地图（同频道）或切换频道都不需要重发该包。**

| 客户端行为 | 是否销毁倒计时窗口 | 证据 |
|------------|--------------------|------|
| 同一频道切换地图（`SET_FIELD` 0x7D） | **否** | `CStage::OnSetField`（**0x776020**）走 `set_stage(CField)`，不调用 `OnLeaveGame` / `sub_A24F6C` |
| 切换频道（`MigrateCommand` 0x10 → 重连 → `SET_FIELD`） | **否** | `CClientSocket::OnMigrateCommand`（**0x496701**）切到 `CInterStage` 调 `set_stage`，命中的是 `OnGameStageChanged`（**0xA0400E**），不是 `OnLeaveGame` |
| 退回登录界面 / 退出游戏 | **是** | `CWvsContext::OnLeaveGame`（**0xA041FF**）→ `sub_A24F6C`（**0xA24F6C**）销毁列表内全部倒计时窗口 |
| 进入商城 / ITC | **是** | `CWvsContext::ClearFieldUI`（**0xA04920**）→ `sub_A24F6C`；仅由 `CCashShop::Init`（**0x468F3E**）、`CITC::Init`（**0x59E771**）调用 |

卸载后（重新登录、从商城返回）客户端列表里已经没有窗口，**这时才需要服务端重发 `AddQuestTimeLimit`**，否则任务仍在计时，但界面上看不到倒计时。

补充要点：

- 倒计时窗口不属于 `CField`，而是挂在 `CWvsContext` 全局列表（`CWvsContext + 3501*4`）上，每帧在窗口自己的 `Update`（**0x88EA75**）里用 `timeGetTime()` 本地递减，**不依赖服务端持续推包**；包里的 `time` 只是初始剩余毫秒数。
- 进度条总长度（分母）从客户端本地 `Quest/QuestInfo.img` 的 `timeLimit`（`CQuestMan` 加载）读取，与服务端无关。
- **客户端没有对同一 questId 去重**：每收到一次 mode 6 就新建一个窗口并插入列表。因此**不要**在地图加载、切频道、登录时无条件重发——会叠出多个倒计时窗口。重发应以“客户端当前没有该窗口”为前提（登录/商城返回等重建场景）。
- 服务端现状：`Quest.forceStart`（`src/Application.Core/Server/quest/Quest.cs`）计算 `expirationTime` 后调用一次 `chr.CheckQuestExpire(now, newStatus, true)`（`src/Application.Core/Game/Players/Quest.cs`），过期时 `expireQuest`，未过期且 `showQuestClock` 为真且 `quest.getTimeLimit() > 0` 时发 `AddQuestTimeLimit`（`timeLeft` 钳到 `int.MaxValue`）。`DataService.CompleteLogin` 总是调用 `player.ReloadQuestExpirations(now, playerObject.LoginInfo.LastChannel <= 0)`：所有登录都检查过期，但只有 `LastChannel <= 0` 时才补发倒计时窗口。`LastChannel` 来自 master 侧 `CharacterLiveObject.Channel`：登出为 `0`，在商城/ITC 为 `-1`，正常在线为频道号（正数）；切图/切频道不会补发窗口。

---

## 2. 客户端证据

### 2.1 分发链

`CClientSocket::ProcessPacket`（**0x4965F1**）→ 当前 stage（`dword_BEDED4`）`CField::OnPacket`（**0x531325**）→ `CUserPool::OnPacket`（**0x97208C**，160..235）→ `CUserPool::OnUserLocalPacket`（205..234）→ `CUserLocal::OnPacket`（**0x950747**，switch 205..234）→ case 211 (`0xD3`) → `CUserLocal::OnQuestResult`（**0x959A73**）。

### 2.2 `CUserLocal::OnQuestResult`（0x959A73）包体解码顺序

`Decode1` = mode：

| mode | 后续字段 | 客户端处理 |
|------|----------|------------|
| 6 | `Decode2 count`；循环 count 次 { `Decode2 questId`, `Decode4 time(ms)` } | `sub_A24D5D(questId, time)`（**0xA24D5D**）：新增倒计时窗口 |
| 7 | `Decode2 count`；循环 count 次 { `Decode2 questId` } | `sub_A24E33(questId)`（**0xA24E33**）：销毁对应窗口 |
| 15 (0x0F) | `Decode2 questId` | `sub_A24E33(questId)` + 聊天栏提示 SP_4076 `THE__S__QUEST_EXPIRED_BECAUSE_THE_TIME_LIMIT_ENDED` |
| 16 (0x10) | `Decode2 questId` | `sub_A24ED3(questId)`（**0xA24ED3**）：把窗口剩余时间重置为 WZ `timeLimit`（`CQuestMan + 0x198` 查表，`sub_7227BD`）。服务端未发送该 mode |
| 8/9/10/11/13/14 | — | 任务消息对话框 |
| 其它 | — | 忽略 |

与服务端 `QuestPacket` 对照（`src/Application.Core/Game/Packets/QuestPacket.cs`）：

- `AddQuestTimeLimit(short quest, int time)`（71-79）：`UPDATE_QUEST_INFO`，`writeByte(6)`，`writeShort(1)`，`writeShort(quest)`，`writeInt(time)` —— 与 mode 6 解码一致。调用方 `Quest.ShowQuestClock` 传入 `seconds * 1000`，单位毫秒，与客户端 `Decode4 time` 一致。
- `RemoveQuestTimeLimit(short quest)`（81-88）：`writeByte(7)`，`writeShort(1)`，`writeShort(quest)` —— 与 mode 7 解码一致。
- `QuestExpire(short quest)`（144-150）：`writeByte(0x0F)`，`writeShort(quest)` —— 与 mode 15 解码一致。

### 2.3 窗口创建 `sub_A24D5D`（0xA24D5D）

- `sub_88E2DE`（**0x88E2DE**）构造 1524 字节窗口对象：
  - `CUIWnd` 基类构造，x/y 存入 `[364]`/`[365]`；`[371] = timeGetTime()`；
  - `[374]` 指向一个结构体：`[0] = questId`，`[8] = 包里的 time(ms)`；
  - `CWnd::CreateWnd(this, x, y, 52, 12, 10, 1, 0, 0)`：顶层窗口（挂在桌面 CWndMan 上，vtable `0xB3AD00`），**不挂在 CField / 地图 UI 下**。
- `sub_A2B561` 把窗口节点插入 `CWvsContext` 的倒计时列表（表头 `CWvsContext + 3501*4`，节点 `+4` 指向窗口；链表操作 `sub_A2BF63` / `sub_A2BFA1`）。若 `CWvsContext[3500] != 0`，坐标取 `CWvsContext[3502]` 指针 `+1456/+1460`，否则默认 `(700, 50)`。窗口 52×12。
- **未发现按 questId 去重**：每次 mode 6 都新建并插入。重复发包 = 多个重叠窗口。
- `CWvsContext + 3498` 也被 `sub_A24F6C` 清零（与列表配套的状态字段）。

### 2.3.1 对同一任务重复发送 mode 6 的行为（客户端已验证）

`sub_A24D5D` 开头**没有**遍历 `CWvsContext + 3501*4` 查找同 questId 的逻辑，按顺序无条件执行：

1. `ZAllocEx::Alloc(1524)` 分配新窗口对象 → `sub_88E2DE(a2, a3, x, y)` 构造。每次构造都走 `CWnd::CreateWnd`（**0x9DE4D2**），内部 `++dword_BF1604` 取新窗口号、`IWzGr2D::CreateLayer` 新建独立的 `IWzGr2DLayer`（z = 10）、`CWndMan::InsertWindow` 挂到桌面 CWndMan。
2. `sub_A2B561` 往 `CWvsContext + 3501*4` 再插入一个节点（`sub_A2BF63` 只做节点分配/链接，无去重）。
3. 坐标取自 `CWvsContext[3500] != 0` 时的 `CWvsContext[3502]->+1456/+1460`（拖动后的位置会回写到这里），否则默认 `(700, 50)` → 两个窗口**完全重叠在同一位置**、同一 z（10）。

结果：

- **会生成两个独立的窗口实例，两者都会被 Update 和绘制**（各自持有自己的 layer，各自每帧 `sub_88EA75` 本地递减）。因为位置、内容、剩余时间几乎一致，视觉上看起来像一个倒计时；两层半透明内容和文字叠在一起，边缘/文字会略粗或略亮。
- 两个窗口的 `[371] = timeGetTime()` 各自初始化，剩余时间分别递减，会有毫秒级差异（取决于两个包到达的间隔）。
- tooltip 是全局单例 `CUIToolTip::SetToolTip_String_MultiLine`，两个窗口共用，悬浮时显示的是最上层窗口的内容。
- **移除时只删一个**：`sub_A24E33` 遍历列表命中第一个 questId 后 `CWnd::Destroy` + `sub_A2BFA1` 摘下节点并**立即 return**。所以重复 N 次后，一次 `RemoveQuestTimeLimit`（或 `QuestExpire` 的 mode 15）只销毁一个，其余重复窗口仍在屏幕上继续倒计时，直到再次收到对应次数的移除包，或退出登录/进商城/ITC 被 `sub_A24F6C` 全清。

### 2.4 窗口创建回调 `sub_88E501`（0x88E501，vtable slot 3）

- 读取 UI WZ：`UI/UIWindow.img/Quest/TimeQuest`（SP 4069）、`Quest/QuestInfo.img`（SP 3232）；
- 调用 `sub_72104F`（**0x72104F**，ecx = `CQuestMan` 单例 `dword_BED614`）：在 `CQuestMan + 0x198` 的表中查 questId，存在则把总时长（`sub_7227BD`，**0x7227BD**）写入 `[374]+4`。该表在 `CQuestMan::LoadQuestInfo`（**0x722823**）里从 WZ `QuestInfo` 的 `timeLimit`（`1000 * int` → 毫秒）填充；
- 创建子窗口 `sub_88D2CE`（**0x88D2CE**）绘制进度条；设置声音标志。

> 即：**进度条总长度完全由客户端 WZ `Quest/QuestInfo.img/<id>/timeLimit` 决定**。包里 `time` 只决定当前填充比例（`remaining / (total/48) + 1` 格，共 48 格）。若某任务 WZ 没写 `timeLimit`，`[374]+4` 为 0——`sub_88EA75` 中会按 0 处理（无进度条，仅数字倒计时）。

### 2.5 每帧更新 `sub_88EA75`（0x88EA75，vtable slot 0 = Update）

```c
Time = timeGetTime();
remaining([374]+8) -= ([371] - Time);   // 本地按真实毫秒递减
if ((int)remaining < 0) remaining = 0;
[371] = Time;
v4 = remaining / (total / 48) + 1;      // 48 格进度条
if (v4 != [370]) CWnd::InvalidateRect(this, ...);
// 每 500ms 调一次 sub_88EF78(0x88EF78) 刷新 tip：
//   sub_88EEB4(0x88EEB4) 用 remaining/1000 秒格式化 SP_4075_TIME_LEFT_DDD（"TIME LEFT DDD"）
```

绘制函数 `sub_88EB12`（**0x88EB12**）只读取 `this[370]` 与 `this[374]+4`；销毁回调 `sub_88E8F8`（**0x88E8F8**）销毁子窗口。**整个倒计时过程没有任何服务端包参与**。

### 2.6 销毁与清空

- `sub_A24E33`（**0xA24E33**，mode 7 / 15）：遍历 `CWvsContext + 3501*4` 列表，比较 `**(node+4 + 1496)`（窗口 `[374]` 的 questId），命中则销毁窗口并摘除节点后**立即返回**（一次只移除第一个匹配；若有重复窗口只删一个）。
- `sub_A24F6C`（**0xA24F6C**）：销毁列表中**全部**倒计时窗口并清空列表（同时清 `CWvsContext + 3498`）。xrefs 仅有：
  - `CWvsContext::OnLeaveGame`（**0xA041FF**，调用点 **0xA046A8**）；
  - `CWvsContext::ClearFieldUI`（**0xA04920**，调用点 **0xA04D86**）。
- `CWvsContext::ClearFieldUI` 的调用者只有 `CCashShop::Init`（**0x468F3E**）和 `CITC::Init`（**0x59E771**）→ 进入商城/ITC 会清空。
- `CWvsContext::OnLeaveGame` 的调用者是 `set_stage`（**0x777347**）的兜底分支和 `CWvsContext::UI_Menu`（**0xA06735**，回登录界面）。

### 2.7 阶段切换时各路径是否触碰倒计时列表

RTTI 链标记：`&dword_BED874` = `CInterStage` token，`&dword_BED758` = `CField` token（`IsA` 走 `(*(*(stage+4)+72))(stage+4, &token)`）。`set_stage`（**0x777347**）逻辑：

- 新 stage 是 `CInterStage` → 有角色数据时调 `CWvsContext::OnGameStageChanged`（**0xA0400E**）（重建迷你地图/状态栏/QuestAlarm 等），**不触碰 3501 列表**；
- 新 stage 是 `CField`（`dword_BED758` / `dword_BEC310` / `dword_BED87C`）→ 无角色数据时调 `OnEnterGame`（**0xA03935**）；有角色数据时直接对应同场景切图流程（`CStage::OnSetField` 不会走到 `OnLeaveGame`）；
- 其它 → 有角色数据时调 `OnLeaveGame`（销毁倒计时）。

`CStage::OnSetField`（**0x776020**，opcode `0x7D`）：按 `channel`、`byte`、`byte bCharacterData`、`short` 消息数+字符串，`bCharacterData=1` 再读 3 个 int 种子、字符串与 `CharacterData::Decode`（`getCharInfo` 包体）；`bCharacterData=0` 再读 `mapId`、`spawnPoint`、`HP` 等（`getWarpToMap` 包体）。随后先切到 `CInterStage`（此时有角色数据 → `OnGameStageChanged`），再 `FieldFactory` 建新 `CField` 并 `set_stage(CField)`。**全程不调用 `OnLeaveGame` / `sub_A24F6C`**。→ 同频道换图、切频道后落地，倒计时窗口都保留。

`CClientSocket::OnMigrateCommand`（**0x496701**，opcode `0x10`，对应 `PacketCreator.getChannelChange`）：`Decode1 flag`；当前 stage 不是 `CInterStage` 时创建 `CInterStage` 并 `set_stage(CInterStage, 0)`（有角色数据 → `OnGameStageChanged`，**不是** `OnLeaveGame`）；然后 `Decode4 ip`、`Decode2 port`、`CWvsContext::IssueConnect`（**0xA032DF**）。→ 切频道不断开时也不清倒计时。

`CWvsContext::OnEnterField`（**0xA03EBA**）同样不触碰 3501 列表。`CWvsContext::Update`（**0xA03350**）里对 `dword_BF0FF4`（`CUIQuestAlarm`，任务到达提醒 UI，位于 `0x884D53..0x8881CB`，由 `OnGameStageChanged` 重建）的 `RemoveOldQuest` 与倒计时窗口列表无关。

---

## 3. 与服务端对照

| 服务端位置 | 行为 | 依据 |
|------------|------|------|
| `src/Application.Core/Server/quest/Quest.cs` `forceStart` | 先按 `timeLimit` / `TimeLimit2` 计算 `expirationTime`，两者任一 `> 0` 时调一次 `chr.CheckQuestExpire(now, newStatus, true)` | 过期走 `expireQuest`；未过期且 `quest.getTimeLimit() > 0` 时发 mode 6。只调一次，避免 `timeLimit` 与 `TimeLimit2` 同时存在时重复发包叠窗口；无时限任务不调用 |
| `src/Application.Core/Server/quest/Quest.cs` `forfeit` / `forceComplete` | `timeLimit > 0` 时发 `RemoveQuestTimeLimit`（mode 7） | 匹配客户端 `sub_A24E33` |
| `src/Application.Core/Game/Players/Quest.cs` `expireQuest` | 先 `forfeit`（会发 mode 7），再发 `QuestExpire`（mode 0x0F） | 客户端 mode 15 也调 `sub_A24E33`（附聊天提示）；先到的 mode 7 已移除窗口，mode 15 再找时匹配不到，无害 |
| `src/Application.Core/Game/Players/Quest.cs` `CheckQuestExpire(long now, QuestStatus mqs, bool showQuestClock)` | `expire > 0` 时 `long timeLeft = expire - now`；`<= 0` → `expireQuest`；否则 `showQuestClock && quest.getTimeLimit() > 0` 时 `AddQuestTimeLimit(id, (int)Math.Min(timeLeft, int.MaxValue))` | 单位毫秒；`long` 避免 24.8 天回绕，发送前钳到 `int.MaxValue`；`showQuestClock = false` 时只做过期处理 |
| `src/Application.Core/Game/Players/Quest.cs` `ReloadQuestExpirations(long now, bool showQuestClock)` | 对 `getStartedQuests()`（`ToList()` 快照）逐个调 `CheckQuestExpire(now, mqs, showQuestClock)` | 所有登录都检查过期；仅 `showQuestClock = true` 时补发窗口 |
| `src/Application.Core/Channel/Services/DataService.cs` `CompleteLogin` | 总是调用 `player.ReloadQuestExpirations(now, playerObject.LoginInfo.LastChannel <= 0)` | `LastChannel <= 0`（登出 `0` 或商城/ITC `-1`）才补发窗口，与客户端 `OnLeaveGame` / `ClearFieldUI` 销毁窗口的时机一致；`LastChannel > 0` 只处理过期 |
| `src/Application.Core/Channel/Net/Handlers/PlayerLoggedinHandler.cs` | 登录初始化整体移入 `DataService.CompleteLogin`；不再使用 `IsNewCommer` | `LoginInfo.LastChannel` 取代 `isNewCommer` proto 字段（字段号改为 3，保留 1） |
| 切图 / 切频道 | 不重发 `AddQuestTimeLimit`（`LastChannel > 0` 时 `showQuestClock = false`） | 正确：客户端本来就保留窗口；过期任务仍会被 `expireQuest` 关闭 |
| 商城/ITC 返回 | `LastChannel == -1` → `showQuestClock = true` 补发 | 客户端 `ClearFieldUI` 已销毁窗口，返回时由补发重建 |

---

## 4. 结论的确定性

**客户端已验证（反编译/disasm 直接得到）**：

- `0xD3` mode 6/7/15/16 的包体布局及对应处理函数；
- 窗口由 `sub_88E2DE` 创建、挂在 `CWvsContext + 3501*4` 列表，每帧 `sub_88EA75` 本地递减；
- 进度条总长取自 `CQuestMan + 0x198`（WZ `QuestInfo.img` 的 `timeLimit * 1000`）；
- `sub_A24F6C` 只在 `OnLeaveGame` 与 `ClearFieldUI`（`CCashShop::Init` / `CITC::Init`）被调用；
- `CStage::OnSetField`、`CClientSocket::OnMigrateCommand`、`OnGameStageChanged`、`OnEnterField` 均不触碰倒计时列表；
- `sub_A24D5D` 无去重；`sub_A24E33` 命中第一个即返回。

**尚未在真机抓包/实测验证（推断）**：

- 切频道后 `OnGameStageChanged` 重建的 UI 层是否会遮挡已存在的顶层倒计时窗口（从窗口为独立顶层 CWnd、坐标固定看不会，但未实机确认）；
- 若任务 WZ 未配置 `timeLimit`，`[374]+4 == 0` 时 `sub_88EA75` 除零保护细节（是否只显示数字不显示进度条）未逐指令确认；
- 客户端本地每帧递减，与服务器 `expirationTime` 会随帧率/切图停帧产生偏差，`expireQuest` 的 mode 0x0F 是最终的强制关闭。

---

## 5. 本次改动

依据以上结论对服务端做了以下调整（与任务倒计时直接相关的部分）：

- `src/Application.Core/Game/Players/Quest.cs`
  - 删除 `questTimeLimit` / `questTimeLimit2` / `forfeitExpirableQuests`，统一为 `CheckQuestExpire(long now, QuestStatus mqs, bool showQuestClock)`：用 `long` 计算剩余时间（先判 `<= 0` 走 `expireQuest`），未过期且 `showQuestClock` 为真且 `quest.getTimeLimit() > 0` 时补发 `AddQuestTimeLimit`，发送值钳到 `int.MaxValue`。
  - `ReloadQuestExpirations(long now, bool showQuestClock)` 对 `getStartedQuests()` 逐个调用 `CheckQuestExpire`；所有登录都会处理过期，但只有 `showQuestClock = true` 时才补发倒计时窗口。
  - `ClearExpiredQuests` 增加 `getStatus() == STARTED` 过滤，并按 `Quests.Values` 枚举。
- `src/Application.Core/Server/quest/Quest.cs`
  - `forceStart` 不再直接发倒计时包，改为先计算 `expirationTime`，仅在 `timeLimit > 0 || TimeLimit2 > 0` 时统一调一次 `CheckQuestExpire(now, newStatus, true)`（避免无时限任务传 `0` 误判过期，也避免 `timeLimit` + `TimeLimit2` 同时存在时重复发包）；调试输出改为 `chr.Debug(NoticeType.Notice, ...)`（仅 GM 可见）。
- `src/Application.Core/Channel/Services/DataService.cs` + `PlayerLoggedinHandler.cs`
  - 登录初始化整体移入 `DataService.CompleteLogin`，在整个登录流程入口取一次服务器时间 `now` 供 buff 恢复与任务检查共用；`ReloadQuestExpirations(now, LastChannel <= 0)` 在 `addPlayer` 之后、`CheckJail` / `recallEventInstance` 换图之前调用：`LastChannel > 0`（切频道进入）只处理过期，`<= 0`（登出 `0` 或商城/ITC `-1`）才补发窗口。普通切图路径不经过 `CompleteLogin`。
- `src/Application.Core.Login/Services/LoginService.cs` + `src/Application.Protos/Model/PlayerGetter.proto`
  - `LoginInfoProto.isNewCommer` 改为 `lastChannel`（字段号 `3`，`reserved 1`），值取 master 侧 `CharacterLiveObject.Channel`（`MasterModule.OnPlayerLogoff` 登出时置 `0`）。
  - `PlayerGetterProto.buff`（字段 24）在 `PlayerLogin` 里由 `BuffManager.Get(characterId)` 填充，`DataService.RecoverCharacterBuff` 改为直接使用该字段，移除 `IChannelServerTransport.GetBuffObject`。

未改动：普通切图/切频道路径不发送 `AddQuestTimeLimit`（客户端保留窗口，重发会叠窗口）。
