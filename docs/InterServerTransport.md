# 频道服 ↔ 中心服 通信契约

> 说明 `Application.Host`（中心服）与 `Application.Host.Channel` / 单进程频道之间消息传输的分工、
> 顺序保证及其边界。依据 `src/Application.Core/ServerTransports/`、`src/Application.Core.Login/Servers/`、
> `src/Application.Core/Channel/Internal/` 下的现有实现。
> 最后核对：2026-11-28，分支 `refactor/server_trade`（`44313b179`）。

---

## 1. 一句话契约

> **需要顺序的写操作用一元 gRPC 且必须 `await`；双向流只负责中心服 → 频道的推送，以及不需要顺序的上行通知。**

顺序的正确来源是 `await` 的**完整往返**语义，不是传输层：

```csharp
await Transport.SyncPlayer(dto, LeaveChannel);   // 返回时中心服已处理完
await Transport.UpdateAccountState(accId, LOGIN_NOTLOGGEDIN);  // 一定在其后
```

一元调用的 `await` 只有在「对端**处理完**才返回」时才成立。所以中心服侧所有入口都必须
`await _server.Send(...)` 进命令循环，而不是入队就返回 —— 见 §4。

---

## 2. 两条通道

### 2.1 频道 → 中心服：一元 gRPC

| 类别 | 例子 | 要求 |
|---|---|---|
| 角色在线状态 | `SyncPlayer`、`BatchSyncPlayer`、`CompleteLogin`、`UpdateAccountState` | **必须**一元 + `await` |
| 需要返回值的写 | `SendBuyCashItem`、`GainCash`、`ReigsterNameChange`、`TakeCashItem`、`MtsBuy` | 一元 + `await` |
| 读 | `GetShop`、`GetGuild`、`GetTeam`、`LoadMobDropData`、`GetOnlinedPlayers` | 一元，并行执行 |

`SyncService` 里与登录/登出相关的四个方法是这条契约的核心：

```protobuf
rpc SyncPlayer(SyncPlayerRequest) returns(google.protobuf.Empty);
rpc BatchSyncPlayer(BatchSyncPlayerRequest) returns(google.protobuf.Empty);
rpc CompleteLogin(CompleteLoginRequest) returns(google.protobuf.Empty);
rpc UpdateAccountState(UpdateAccountStateRequest) returns(ProtoModel.AccountLoginStateProto);
```

**为什么必须是同一组**：`SyncPlayer` 改角色快照、`CompleteLogin` 清 `LoggedOut`、
`UpdateAccountState` 置账号下线并清理在线角色。三者若分处两条连接，迟到的那条会覆盖先到的结果
（这正是原始缺陷：登出后到达的旧快照把角色写回在线）。

### 2.2 中心服 → 频道：双向流

`SystemService.Connect()` 建立，`RemoteChannelNodeServer` 承载。用途：

- 推送：公会/联盟/队伍/聊天室变更、上下线通知、计时器、TV 喇叭、世界事件
- 上行通知：`SyncMap`、`SetMonitor`、`Ban`、`SendReport` 等**不参与登录/登出顺序**的写

`InternalSession` 只负责：建立连接、读循环分发推送、`SendAsync` 单向写。
**不再有 `requestId` / pending 表 / 写队列** —— 需要返回值的调用一律走一元。

---

## 3. 两条硬规则

### 规则 1：中心服处理器不得等待频道命令循环

```
频道命令 ──await──▶ 中心服命令 ──await──▶ 频道命令   ← 互锁
```

频道命令可能正 `await` 一个一元调用等中心服；中心服处理这条请求时若反过来等频道命令，两边永久阻塞。
所以两侧分发都是「入队即返回」：

- `AbstractChannelNodeServer.HandleAsync` → `MessageDispatcherNew.DispatchAsync`（中心服侧）
  只 `_server.Post(new HandleChannelPacketCommand(...))`，不 await
  （用 `Post` 而不是 `Send`：这条路径从不等待结果，`Send` 会为每条上行消息分配一个没人等的完成源）
- `InternalSession.ReadLoopAsync` → `_ = DispatchPushAsync(message)`，显式丢弃，不 await
- `InProgressNodeServer.SendMessage` 同样是 `_ = DispatchSafeAsync(...)`，与多进程语义对齐

丢弃不 await 后仍有顺序：`Send` 内部在第一个 `await` 之前就完成了 `TryWrite`，
所以「读取顺序 = 入队顺序」成立。

### 规则 2：`MasterServer.Send` 的非泛型重载不可删

```csharp
public Task Send(Func<MasterServer, Task> action, string? name)   // 必须有
public Task<T> Send<T>(Func<MasterServer, Task<T>> action, string? name = null)
```

只留泛型版本时，`Send(ctx => ctx.Manager.UpdateAsync(), name)` 里 `UpdateAsync` 返回 `Task`，
编译器会选中 `Send<T>` 并令 `T = Task`，得到 `Task<Task>`：

- 调用方 `await` 到的是**外层**
- 真正的命令在它内部第一个 `await` 处就「完成」了，后续逻辑仍在跑
- 结果：gRPC 提前返回成功，而状态还没改完

`test/ServiceTest/Infrastructure/Pipeline/MasterServerSendOverloadTests.cs` 用反射锁住这个重载。
同类风险也存在于 `WorldChannelServer.Send`、`WorldChannel.Send`、`MapleMap.Send`（目前只有一参版本，
暂无可乘之机，但新增带 `name` 的重载时必须同步加非泛型版）。

---

## 4. 中心服入口的串行化范围

| 入口 | 是否进命令循环 |
|---|---|
| `SyncGrpcService` 的 `SyncPlayer` / `BatchSyncPlayer` / `CompleteLogin` / `UpdateAccountState` | ✅ `await _server.Send(...)` |
| `SyncGrpcService` 其余方法（读 + `SyncPlayerShop` / `BatchSyncPlayerShop` / `PushPlayerBuffers` / `SetCharacterTransition`） | ❌ 直接调用 manager |
| `SystemGrpcService` 推送流读取 | ✅ 经 `DispatchAsync` 入队 |
| **单进程 `LocalChannelServerTransport` 的写** | ✅ `_server.Send(...)`，与多进程一致（§6.1） |
| 单进程 `LocalChannelServerTransport` 的读 | ❌ 直连，不占队列 |
| **登录服 Netty handler** | ❌ 直接调用 manager，见 §6.4 |
| Admin REST / Quartz 任务 | ❌ 见 §6.4 |
| **落库（`Commit`）** | ❌ 独立后台循环，见 §6.4.1 |

即：**频道服发起的写操作全部进命令循环，读操作不进**；中心服进程内部的登录/REST/Quartz 入口
仍是并发直接调用。这是有意的取舍（把慢的 DB 读写塞进单读者队列会拖住登录/登出），
但代价是那些入口与命令循环之间没有互斥 —— 改动它们时需要自行确认线程安全。

命令循环内**禁止**再调用 `Send`（单读者自锁）：
`CommandLoop.RegisterCore` 用 `AsyncLocal` 检测重入并抛 `InvalidOperationException`。
同理，命令内部也**不能再 `Send(new CommitDBCommand())`** —— 提交现在是一个方法调用
`ServerManager.RequestCommit()`，不经过队列。

### 4.1 跨所有者方向校验（频道节点的三层所有者）

频道节点内部有三个互相独立的单读者循环，各自带层级：

| 所有者 | 层级 | 定义 |
|---|---|---|
| `WorldChannelServer`（节点） | L0 | `WorldChannelServer.cs:191` |
| `WorldChannel`（频道） | L1 | `WorldChannel.cs:165` |
| `MapleMap`（地图） | L2 | `MapleMap.cs:180` |

`CommandLoop` 用 `AsyncLocal` 记录「当前执行流属于哪个所有者」，并在 `Register`（即 `Send`）时做方向校验：

- 同所有者 → 直接内联执行（避免单读者自锁）；
- 祖先 → 后代（`OwnerLevel` 更大，如 节点→频道、频道→地图）→ **允许 await**；
- 后代 → 祖先/同辈 → **抛 `InvalidOperationException`**：
  `跨所有者 await Send 被拒绝：A(Lx) -> B(Ly)，命令=C。后代→祖先/同辈请改用 Post。`

因此 `WorldChannel.NodeActor`（频道→节点）**只能 `Post`，不能 `await Send`**。
`Broadcast` / `BroadcastAsync` / `PushChannelCommandAsync` 传入的委托本身就运行在频道循环（L1）里，
在委托内 await 节点（L0）就会命中这条校验。

> 崩溃实例：`PlayerShopTask` 在 `Broadcast(async w => …)` 委托里
> `await w.NodeActor.Send(new InvokeSyncPlayerShopCommand(r))`，
> 报 `CommandLoop<WorldChannel>(L1) -> WorldChannelServer(L0)，命令=InvokeSyncPlayerShopCommand`。
> 已改为 `Post`。同类还有 `ItemInformationProvider.canWearEquipment`（地图/频道→节点）、
> 三个远征脚本的胜利公告、`AbstractExpeditionEventTemplate.OnBattleStarted`。

**判断口诀**：`NodeActor` / 祖先方向的调用一律 `Post`；需要返回值或顺序保证的，说明层级判断错了，
应该在**祖先**侧发起向下 `Send`，而不是让后代等祖先。

### 4.2 会等待玩家回包的逻辑必须脱离命令循环

玩家上行包由 `ChannelClient.ChannelRead0` 投递到**所在地图的命令循环**（`MapModel.Post`），
因此「脚本对话等待玩家点下一步」是**在循环里等一个也排在该循环里的命令**，直接 `await` 必然自锁：

```
地图循环 ──await──▶ 脚本 SayNext ──await──▶ 玩家回包(NPC_TALK_MORE) ──Post──▶ 地图循环  ← 永远轮不到
```

症状是对话第一步之后整张地图卡死（连地图 tick、怪物都停）。所有「发起后要等玩家回包」的入口
都必须用 `ActorDetach`（`Application.Utility.Pipeline`）脱离循环执行，而不是 `await`：

- NPC 对话：`NPCTalkHandler` → `StartNpcConversation`
- 任务对话：`QuestActionHandler`（case 4/5）→ `ProcessQuestConversation`
- 道具脚本：`ScriptedItemHandler` / 拾取 `runOnPickup` → `PluginManager.ItemScript`
- 传送门脚本：`GenericPortal.enterPortal` → `PluginManager.EnterPortal`（脚本可能弹对话）
- 临时对话：`TempConversation.CreateScope`（GM 命令菜单、`Player.Dialog`）
- 回包本身：`NPCMoreTalkHandler` → `MoreNpcConversation`（`Response` 写入容量 1 的通道，阻塞会堵死循环）

`ActorDetach.Start` 与裸 `_ =` 的区别：

1. **同步前缀仍在调用线程上跑**到第一个未完成的 `await`，所以「占锁 / 判重」
   （如 `c.NPCConversationManager = talk`）依旧由循环串行保护，不会两个对话同时通过检查；
2. 启动前把 `ActorContext` 置空，脱离出去的续体不再被判定为「循环内」——
   否则它对同一所有者的 `Send` 会就地执行，绕过串行化；
3. 异常不外抛，只记日志。

因此被脱离的方法**不应把「对话已结束」当作返回值语义**：需要结果的操作写在脚本/委托内部；
`PluginManager.EnterPortal` 因无法同步得知是否传送，返回 `false` 让调用方立即 `enableActions`。

> 回归：`test/ServiceTest/Infrastructure/Pipeline/ActorDetachTests.cs` 锁住「同步前缀在调用线程、
> 续体不再看到循环帧、对话不阻塞循环、异常不外抛」四条行为。

---

## 5. 登出链路的完整顺序保证

登出要挡住的是「旧快照在登出之后到达，把角色写回在线」。三处协同：

1. **`BatchSyncManager` 的刷出是可等待的**（见 §6.2）。`DiscardAndWaitAsync` 会等到
   「已经交给传输层的那批」也落地，返回后该角色不再有任何旧快照在途中。
2. `ChannelClient.LeaveWorld` 里 `await DiscardPendingSync(...)` **在** `SyncCharAsync(LeaveChannel)` **之前**，
   所以后面这次 `LeaveChannel` 同步一定排在所有旧快照之后，而登出的 `UpdateAccountState` 又排在它之后。
   `SaveChar` 另有一道 `!player.IsOnlined` 拒绝。
3. **`LoggedOut` 标记**：走过一次登出后置 `true`，`CompleteLogin` 清除。
   `CharacterManager.Update` 在 `LoggedOut && obj.Channel != 0` 时丢弃迟到快照并告警。
   不能用 `Channel == 0` 判断 —— 首次登录前也是 0，会误杀正常登录。

第 1、2 条让顺序在正常路径上成立；第 3 条是**兜底断言**，覆盖第 1 条也兜不住的情况
（例如某个新调用点绕过了 `DiscardAndWaitAsync`，或未来又出现 fire-and-forget 的刷出）。

> 三条都是需要的：只靠 1、2 时，任何新的 fire-and-forget 调用都会悄悄破坏顺序；
> 只靠 3 时，迟到快照虽然被丢弃，但日志噪音和「已丢弃」的语义会掩盖真正的顺序问题。

---

## 6. 已知残留缺口

### 6.1 单进程模式已与多进程对齐

`LocalChannelServerTransport` 原先 **0 处** `_server.Send`，158 个方法里 124 行直接调
`_server.XxxManager.*`，也就是频道线程直接改中心服状态，与中心服命令循环并发。

现在 **95 处 `_server.Send`**，规则与多进程一致：

| 类别 | 处理 |
|---|---|
| 写（含 `void` 接口、`Task<T>` 接口） | `_server.Send(ctx => ...)`；`void` 用 `_ = Send(...)` |
| 读（`GetState`、`GetGuildFull`、`GetTeamDto`、`LoadMobDropDto`、`OwlSearch` …） | 保持直连，不占命令循环 |

剩余直连清单（共 29 处，全部是读或「预约型」操作）：
`GetOnliendClientInfo`、`GetOnlinedPlayers`、`Get`(buff)、`GetMostSellerCashItems`、
`GetGachaponData`、`LoadGifts`、`GetAllianceDto`、`GetGuildFull`、`LoadRankedGuilds`、
`ChangePage`、`LoadWanted`、`GetOwlSearchedItems`、`GetPlayerHiredMerchant`、`OwlSearch`、
`GetActiveRewards`、`LoadAutobanIgnoreData`、`LoadMonitorData`、`GetTeamDto`、
`LoadAllReactorDrops`、`LoadMobDropDto`、`CheckCharacterName`、`CreateAllianceCheck`、
`CreateTeam`、`CreateDueyPackage`、`GetServerState`、`GetCurrentTime`、`GetChannelEndPoint`。

> `CreateTeam` / `CreateDueyPackage` 是「中心服建好对象、再由它自己推给频道」的预约型操作，
> `GetCashShopState` 与 `SendBuyCashItem` 配对使用时读的是中心服已提交的状态，都保持直连。

**为什么现在不会互锁**：master 侧所有 `await Transport.SendMessageN/BroadcastMessageN`
在多进程下落到 `TryWrite`（§6.4.2），在单进程下落到 `InProgressNodeServer.SendMessage`
的 `_ = DispatchSafeAsync(...)` + `return Task.CompletedTask`。两条路径都**不等待频道处理完**，
所以「频道命令 → await 中心服命令 → 广播回频道」不会形成等待环。

### 6.2 批量刷出必须可等待（已修复）

历史问题：`_processBatch` 曾是 `Action<List<TModel>>`，而 `Transport.BatchSyncPlayer` 返回 `Task`，
这个 `Task` 被**静默丢弃**；`FlushNow` 里的 `ContinueWith` 同样不 await。于是：

1. 定时器到点 → 取出快照 → `_itemMap.Clear()` → **立刻返回**
2. `DiscardPendingSync` 已摘不到这批数据（不在 map 里了）
3. 频道发起登出，`UpdateAccountState` 先到中心服
4. 那批快照姗姗来迟 → 把已下线角色写回在线

**现状**（`BatchSyncManager`）：

```csharp
private readonly Func<List<TModel>, Task> _processBatch;   // 可等待

_lastFlushTask = _lastFlushTask
    .ContinueWith(_ => FlushCoreAsync(itemsToFlush), ...)
    .Unwrap();                                             // 批次串行且可被外部 await

public async Task DiscardAndWaitAsync(TKey key)            // 摘除 + 等已发出批次落地
```

配套改动：
- `BatchSyncManager.FlushCoreAsync` 捕获并记录批次异常，**不让一个批次失败卡死后续批次**
- 定时器回调走 `FlushNow()` 自行加锁，`Enqueue` 路径走 `FlushNowLocked()`（已持锁）
- `DataService.DiscardPendingSync` 返回 `Task`，`ChannelClient.LeaveWorld` 已 `await`
- `WorldChannelServer.Shutdown` 在 `CompleteChannelShutdown` 之前 `await` 两个队列的
  `DisposeAsync()`，否则关服时最后一批快照会被直接丢掉

回归测试：`test/ServiceTest/Infrastructure/Pipeline/BatchSyncManagerTests.cs` 覆盖
「在途批次未落地时 `DiscardAndWaitAsync` 不得返回」「批次按序」「失败不阻塞后续」「dispose 后不再接收」。

`LoggedOut` 仍保留（§5 第 3 条），但已从「唯一防线」降级为兜底断言。

### 6.3 三组「整组未迁」的一元调用

以下留在一元 gRPC 上，且**整组必须同时迁或同时不迁**：

| 组 | 组成 | 拆分后的后果 |
|---|---|---|
| 切服登记 | `SetCharacteridInTransition` / `HasCharacteridInTransition` / `GetPlayerObject` | 登记未处理时校验已读到，合法登录被判非法 |
| 公会排队 | `PutGuildQueued` / `RemoveGuildQueued` / `IsGuildQueued` | 入队后立即读，读到未入队结果 |
| 心跳 | `HealthCheck` | 需按「来源频道节点」记账，节点名来自 gRPC 请求头；走流后信息丢失，节点心跳静默失效 |

### 6.4 其他入口未串行化

登录服 Netty handler（`src/Application.Core.Login/Net/**`）、Admin REST、Quartz 任务都直接调用
manager 方法，与中心服命令循环并发修改同一批对象。这些入口天然在 Master 进程内，
串行化的收益和成本需要单独评估。

### 6.4.1 落库已移出命令循环（重要）

以前 `CommitDBCommand` 在命令循环里 `await CommitAllImmediately()`：遍历二十多个 `IDataStorage`、
跑一个事务，而且还要和周期存档抢同一把信号量——抢不到最多阻塞 20 秒。期间所有登录/登出/同步全部排队。

现在：

| 位置 | 行为 |
|---|---|
| `CommitDBCommand` | 只 `ServerManager.RequestCommit()`，立即完成 |
| `ServerManager` 后台循环 | 合并请求 → 跑事务；与命令循环完全解耦 |
| `ServerManager.HandleRun`（周期存档） | 也走 `RequestCommit()`，不自己跑事务 |
| 关服 | `StopCommitLoopAsync()` 停循环，再同步 `CommitAllImmediately()` 落最后一次 |

**由此引入的新约束**：`Commit` 现在与命令循环并发执行，所以
`DataStorageBase` / `MemoryDataStorageBase` 的 `Commit` 必须做「版本快照 + 条件降级」：

```csharp
var snapshot = unit.Snapshot();       // Data / Flag / Version 一次读出
...
if (unit.TryMarkCached(snapshot.Version))   // 期间没改动才降级为 Cached
    ...
```

否则落库期间到达的更新会被 `Flag = Cached` 抹掉，永远不会写库（静默丢数据）。
`StoreUnit` 的 `Data` / `Flag` / `Version` 三者必须在同一把锁内读写，理由同上。
删除的条目仍要真正移出缓存（否则 `Find` 会把已删数据当 `Cached` 返回）。

回归测试：`test/ServiceTest/Infrastructure/StoreUnitTests.cs`。

### 6.4.2 频道出站队列不再阻塞命令循环

`RemoteChannelNodeServer` 的出站队列原先是 `BoundedChannelFullMode.Wait`，而
`BroadcastMessageN` 等调用大多发生在命令循环内部：

```
命令循环 → BroadcastMessageN → 每个节点 SendMessage → WriteAsync（队列满则挂起）
```

一个卡住/挂掉的频道进程就能把整个中心服冻住。现在改为 `DropWrite` + `TryWrite`：
队列满时丢这条消息并记日志（按梯度告警，不刷屏），同步路径绝不阻塞。
连接已断开时仍抛 `BusinessServerOfflineException`，不让调用方误以为发出去了。

代价：**广播类消息在极端情况下会丢**。这是有意的取舍——推送本身可丢；
不能丢的是 `SyncPlayer` / `UpdateAccountState` 这类关键写，它们走一元 gRPC，不经过这条队列。

### 6.5 频道命令循环内 await 中心服（已修复）

```csharp
// 改前：src/Application.Core/Channel/Commands/InvokeStartSyncAllPlayerCommand.cs:21
await ctx.Node.Transport.BatchSyncPlayer(list, _saveDB);
```

频道命令循环阻塞等中心服。虽然当前不互锁（§6.1 末尾），但这是同一类脆弱点。
现已改为 `_ = SendSafeAsync(...)` + 失败记日志：全服存档的批量上报不需要回填结果给命令循环，
但失败必须记录，否则丢的是整批玩家数据。

---

## 7. 迁移历史（为什么是现在这个形态）

1. 最初：角色同步走双向流，`UpdateAccountState` 走一元 gRPC → 两条连接，顺序不可控。
2. 尝试 A：只把 `UpdateAccountState` 搬进命令循环 → 顺序问题仍在。
3. 尝试 B：给双向流加 `requestId` / pending 表 / 写队列，把所有 gRPC 请求迁到流上。
   **已回退** —— 收益只有「不 await 的写也有序」，而这点可以用 `await` 换到；
   代价是自建 RPC 内核（deadline、状态码、拦截器、可观测性全要自己写），
   并且引入队头阻塞与单连接单点故障。性能上一元 gRPC 与流的差距很小（HTTP/2 本就多路复用）。
4. 现状：请求/响应回退到一元，同时把 `SyncPlayer` / `BatchSyncPlayer` / `CompleteLogin`
   从流迁到一元 —— 这一步才是真正修掉原始缺陷的改动。
5. 收尾：`BatchSyncManager` 的刷出改成可等待，`DiscardPendingSync` 会等已发出批次落地
   —— 堵住最后一条 fire-and-forget 路径（§6.2）。
6. 性能：落库移出命令循环（§6.4.1）、频道出站队列不再阻塞调用方（§6.4.2）。
   这两项之后，中心服命令循环里不再有 DB 事务和阻塞式网络写。
7. 一致性：单进程 `LocalChannelServerTransport` 的写路径全部改走 `_server.Send`（§6.1），
   与多进程模式的行为对齐；频道命令循环内不再 `await` 中心服（§6.5）。

**回退掉的（不要重做）**：`PacketWrapper` 的 `requestId` / `status` / `error` 字段、
`InternalSession` 的 pending 表与出站写队列、`InternalRequestDispatcher` 与
`IInternalSessionMasterRequestHandler` 那一套。它们能工作，但收益不抵成本：
- 收益仅「不 await 的写也有序」，而这类写可以用 `await` 改造（websocket 类推送除外）
- 代价：自建 RPC 内核（deadline / 状态码 / 拦截器 / 可观测性），
  队头阻塞（一条大快照挡住全部请求），单连接单点故障（断流全挂）
- 性能差距很小：HTTP/2 本就多路复用，一元省下的只是每 call 的 HEADERS 往返

---

## 8. 改动检查清单

新增或修改跨服调用时确认：

- [ ] 这个写操作需要顺序吗？需要 → 一元 + `await`，不要放流上
- [ ] 它和哪些操作构成一组？组内必须同传输（§6.3）
- [ ] 中心服入口是否 `await _server.Send(...)`？入队就返回会破坏 §1
- [ ] 这个 `Task` 有没有被 `Action` / `_ =` 丢掉？（§6.2 就是这么产生竞态的）
- [ ] 是否在命令循环内部调用了 `Send`？（会抛重入异常）
- [ ] 是否从后代（地图 L2 / 频道 L1）`await Send` 了祖先（频道 / 节点 L0）？（§4.1，必须改 `Post`）
- [ ] 新增的「等待玩家回包」的入口（对话/脚本/弹窗）是否用了 `ActorDetach` 而不是 `await`？（§4.2）
- [ ] 是否新增了 `Send(xxx, name)` 重载而没补非泛型版？（§3 规则 2）
- [ ] 单进程模式是否也走同一条路径？（§6.1）
- [ ] 这条写操作会与命令循环并发吗？会 → 需要自己的线程安全保证（§4 表格）
- [ ] 有没有在删 `LoggedOut` 相关的判断？（§5 说明它仍是兜底断言，不可删）
- [ ] 新增的批量/延迟刷出是否可等待？`Action` 接 `Task` 方法会静默丢弃（§6.2）
- [ ] 命令循环里有没有 `await` 落库或阻塞式网络写？（§6.4.1、§6.4.2）
- [ ] 新增 `IDataStorage.Commit` 有没有做「版本快照 + 条件降级」？（§6.4.1）
- [ ] 新增的推送是否可丢？关键写必须走 gRPC，不能依赖出站队列（§6.4.2）
