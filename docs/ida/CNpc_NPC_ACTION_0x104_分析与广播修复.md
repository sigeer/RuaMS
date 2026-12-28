# NPC_ACTION（0xC5 → 0x104）：客户端本地是否已绘制 / 是否需要回发给发送者

> IDA 数据库：`` `Angel.i64 ``（v83，`Angel.exe`，基址 0x400000）
> 相关代码：`src/Application.Core/Channel/Net/Handlers/NPCAnimationHandler.cs`、`src/Application.Core/Game/Life/NPC.cs`
> 关联文档：`CField_Init_PLAYER_MAP_TRANSFER_分析.md`（`isChangingMaps` 早退）

---

## 1. 结论

**客户端没有在本地把 NPC 动作画完，发送者自己也需要收到服务端回发的 0x104。**

客户端 `CNpc::GenerateMovePath` 只负责把「动作 + 可选的移动路径」打包成 `0xC5` 发给服务端并置 `this+0x98 = 1`（pending），它**不会**在本地设置这个动作：

* 选择出来的主动作 / 闲聊动作由服务端回发的 0x104 在 `CNpc::OnMove` 里才写入 `this+0xEC` 并调用 `PrepareActionLayer`；
* 闲聊气泡只在 `CNpc::OnMove` 里通过 `sub_6D271F` 显示（该函数只有 `OnMove` 两个调用点，见 §3.2）；
* `GenerateMovePath` 发送前 `CMovePath::Flush` 会把本地移动路径链表清空，需要 0x104 的 `CMovePath::OnMovePacket` 回灌路径才能继续走；
* pending 标志（`this+0x98`）只有 `CNpc::OnMove`（以及 `SetActive`）会清零，`CNpc::Update` 只在它为 0 时才继续发包。

因此修复方向不是像 `MovePlayerHandler` 那样“广播给其他人、排除自己”，而是**广播给地图内所有能看到该 NPC 的玩家（包含发送者）**。

> 之所以原版 OdinMS/Cosmic 只发给 `c` 也“看起来能用”，是因为修改前 `NPC.sendSpawnData` 对每个进图玩家都发
> `SPAWN_NPC (0x101)` + `SPAWN_NPC_REQUEST_CONTROLLER (0x103, flag=1)`，即每个客户端都把 NPC 当成自己的 controller
> 各自本地模拟；服务端只回发给发送者相当于给 controller 客户端做一次状态机闭环，其他玩家的画面则来自他们各自的本地模拟。
> 这会导致不同玩家的 NPC 动作不同步，且发送者的动作别人永远收不到。
> 现在已配合 §4.3 的 controller 单玩家分配一起修复。

---

## 2. 收包分发链（IDA 验证）

| 地址 | 函数 | 作用 |
|------|------|------|
| 0x4965f1 | `CClientSocket::ProcessPacket` | 读 2 字节 opcode；`0x1D..0x7C` → `CWvsContext::OnPacket`，其余交给 `dword_BEDED4`（field/stage 对象的 `OnPacket`） |
| 0x531325 | `CField::OnPacket` | `257..264` → `CNpcPool::OnPacket`（其余区间分发给 CUserPool / CMobPool 等） |
| 0x6d9734 | `CNpcPool::OnPacket` | `257` EnterField、`258` LeaveField、`259` ChangeController、`260..262` → `OnNpcPacket`、`263` TemplatePacket |
| 0x6d98de | `CNpcPool::OnNpcPacket` | `Decode4()` 读 NPC oid → `GetNpc(oid)` → `260` 调 `CNpc::OnMove`、`261` 调 `CNpc::OnUpdateLimitedInfo`、`262` 调 `CNpc::OnSetSpecialAction` |
| 0x6d2e07 | `CNpc::OnMove` | 服务端 → 客户端的 0x104（260）处理入口，见 §3.2 |
| 0x6d3273 | `CNpc::GenerateMovePath` | 客户端 → 服务端的 0xC5（197）唯一构造点，见 §3.1 |

opcode 数值与仓库一致：`RecvOpcode.NPC_ACTION = 0xC5 (197)`、`SendOpcode.NPC_ACTION = 0x104 (260)`。

---

## 3. 客户端证据

### 3.1 客户端 → 服务端 0xC5：`CNpc::GenerateMovePath`（0x6d3273）

对 `COutPacket::COutPacket`（0x6ec9ce）所有调用点的 opcode 常量扫描中，**只有 0x6d3273 一处**用 `COutPacket(197)` 构包；
`COutPacket::COutPacket(197)` 在 0x6d3312 附近内联为 `push 0C5h`。

编码顺序（`COutPacket` 操作一一对应）：

```
COutPacket(197)
Encode4( oid )          // this[41]，NPC 的 objectId
Encode1( action )       // a2，动作编号：-1(0xFF)=闲聊/特殊，>=2 为动作帧表索引+2
Encode1( arg )          // a3，帧索引 / 闲聊索引
if ( template+12 != 0 ) // NPC 模板带移动路径数据
    CMovePath::Flush(CVecCtrl+428, packet, 0, 0)
SendPacket()
this[38] = 1            // pending 标志
```

* 不带移动路径时 payload 正好是 **6 字节**（4 oid + 1 action + 1 arg），即服务端注释的 “NPC Talk”；
* 带移动路径时 payload 为 `6 + CMovePath::Encode 长度`，即 “NPC Move”。

`CMovePath::Flush`（0x68a88d）调用 `CMovePath::Encode`（0x68a563）：

```
Encode2(startX) Encode2(startY)        // 4 字节（this+0 / this+8）
Encode1(elemCount)                     // 1 字节（this+6）
for each elem:
    Encode1(type)                      // 按 type 编码若干 Encode2
    Encode1(attr)
    Encode2(duration)
Encode1( *(this+9) 数组长度 )          // 1 字节
for (i = 0; i < 长度; i += 2):         // 每字节塞 2 个 4-bit：
    Encode1( a[i] & 0xF | (i+1 < len ? a[i+1] << 4 : 0) )
Encode2(this+24) Encode2(this+26) Encode2(this+28) Encode2(this+30)  // 8 字节
```

发送后 `Flush` 末尾对元素链表调用 `sub_68B7A4`（0x68b7a4，清空链表），也就是本地已经把路径“交出去”了。
接收端 `CMovePath::Decode`（0x68a33c）只读到 `elemCount` 个元素为止，**不读取尾部**的列表与 8 字节字段。

### 为什么服务端固定 `-9`

尾部三段分别是：

1. `Encode1(this+9 长度)`：`this+9` 是一个按 4-bit 打包的按键状态数组（ZArray），只由
   `CMovePath::SetKeyPadState`（0x68ada5 → `sub_68B550` 0x68b550 追加 `a2 | 2*(a3 | 2*(a4 | 2*a5))`）写入；
   `SetKeyPadState` 的 xrefs **只有** `CVecCtrlUser::WorkUpdateActive`（0x9cbefb，调用点 0x9cbf24、0x9cc0cd），
   即只有玩家移动会填充它。
2. `ceil(长度 / 2)` 字节的 nibble 压缩数据。
3. 8 字节：`Encode2(this+24 / this+26 / this+28 / this+30)` 四个字段。

NPC 的移动由 `CVecCtrlNpc`（其 `WorkUpdateActive` 为 0x9c211e，不写按键状态）驱动，`this+9` 在 NPC 路径上恒为空，
所以 NPC 的尾部恒为 `1（长度 0）+ 0 + 8 = 9` 字节。`NPCAnimationHandler` 的 `length - 9 - 4`（再减去 4 字节 oid）
正好把这段 `Decode` 不会读取的数据剥掉。注意这是 NPC 场景下的固定值；若换成玩家路径且按键数组非空，
尾部长度应为 `9 + ceil(len / 2)`，不能一律减 9。

补充：`CNpc::OnMove` 调完 `CMovePath::OnMovePacket` 后直接置 `this[38]=0` 并返回，`Decode` 按 `elemCount` 读完后
不检查剩余字节，也没有“包必须读完”的校验，因此把这 9 字节原样转发给其他客户端也会被忽略；服务端保留 `-9`
只是去掉 NPC 不使用的字段、输出规范化包，避免把客户端附带的任意尾字节继续扩散给其他客户端。

调用者只有两处：

| 调用点 | 触发 |
|--------|------|
| `CNpc::Update` 0x6d2918（调用 0x6d2a22） | 每个 tick 更新 NPC 时：先 `CVecCtrl::UpdatePassive`、`SetMoveAction(this, vecCtrl+0x148, 0)`；若 `this[38] == 0`，在模板无移动路径或 `updated == -1` 时用 `sub_6D2C8C`（0x6d2c8c）随机选一个动作/闲聊，再调 `GenerateMovePath(action, arg)` |
| `CNpc::OnSetSpecialAction` 0x6d590d（调用 0x6d598f） | 收到服务端 0x106（262）的特殊动作名字符串，匹配模板动作名后调 `GenerateMovePath(i + 2, 0)` |

两处都**没有**在本地设置被选中的动作或显示气泡。

### 3.2 服务端 → 客户端 0x104：`CNpc::OnMove`（0x6d2e07）

先由 `CNpcPool::OnNpcPacket` `Decode4` 取 oid，再进入 `OnMove`，解码顺序：

```
Decode1(action)        // v3
Decode1(arg)           // v4

if (action == -1) {
    if (arg >= 0) {                        // 闲聊/气泡
        list = template + 92;              // 闲聊文本列表
        elem = *sub_6D608A(list) + 4*arg;  // (0x6d608a: *this + 4*a2)
        sub_6D271F(elem);                  // 显示聊天气泡
    }
} else if (action >= 0) {
    this[48] = 0;
    this[44] = action;                     // 写入当前动作
    if (action - 2 >= limit) this[48] = 1;
    CNpc::PrepareActionLayer();            // 0x6d232a：重建动画层并 Animate
    // 从 arg 或随机值选择帧，sub_6D271F(...)
}

if (template + 12 != 0)                    // 有移动路径
    CMovePath::OnMovePacket(CVecCtrl+428, packet);  // 0x68b371 → Decode 路径并写入链表

this[38] = 0;                              // 清除 pending 标志
```

其中：

* `sub_6D271F`（0x6d271f）最终调用 `CChatBalloon::MakeBalloon` 和 `CAnimationDisplayer::LoadLayer`，
  xrefs 只有 `CNpc::OnMove` 的两个调用点（0x6d2f1e、0x6d322d），别处不会触气泡；
* `sub_6D21A6`（0x6d21a6）判断是否存在 one-time action：有则 `GetCurrentAction` 返回 `this[44]`，否则返回基础动作 `0/1`；
* `CNpc::SetMoveAction`（0x6d215e）只更新基础移动动作 `this[43]`；它和 `GenerateMovePath` 里的随机/特殊动作不是同一套状态。

### 3.3 pending 标志与本地路径

* 写入 `this[38]` 的位置：`GenerateMovePath` = 1；`SetActive` = 0；`OnMove` = 0；`Update` 仅读取 `== 0` 才允许再次生成。
  也就是说**只有收到 0x104 才会解除下一次发包限制**，若服务端不回发给发送者，该客户端第一次发包后 NPC 就不再上报动作/移动。
* `CMovePath::Flush` 发送时清空了 CVecCtrl+428 的元素链表，本地继续移动依赖 `OnMove` 里 `CMovePath::OnMovePacket`
  → `Decode` 把服务端回发的路径重新 `AddTail` 进链表。
* `CNpc::SetActive`（0x6d2024，清 `this[38]`）由 `CNpcPool::OnNpcChangeController`（0x6d9a83）→
  `SetLocalNpc`（0x6d9549）/`SetRemoteNpc`（0x6d95ee）调用；修改前 `NPC.sendSpawnData` 会给每个进图玩家都发
  `spawnNPC` + `spawnNPCRequestController(..., true)`，因此每个客户端都会本地模拟全部 NPC（现已改为 §4.3 的单 controller 分配）。

### 3.4 服务端特殊动作 0x106：`CNpc::OnSetSpecialAction`（0x6d590d）

`CNpcPool::OnPacket`（0x6d9734）在 257 / 259 之外，把 `260..262` 交给 `CNpcPool::OnNpcPacket`（0x6d98de）：
先 `Decode4(oid)` 找 NPC，再按 opcode 分发 260 接 `CNpc::OnMove`、261 接 `CNpc::OnUpdateLimitedInfo`、
262 接 `CNpc::OnSetSpecialAction`。仓库枚举里对应 `SendOpcode.SetSpecialAction = 262`（目前服务端没有发送处）。

`CNpc::OnSetSpecialAction` 做的事：

1. 若 `this[48] != 0`（当前有动作/一次性动作尚未结束）直接忽略；
2. 从包中 `DecodeStr` 取一个**动作名字符串**（服务端包体：4 字节 oid + 字符串）；
3. 遍历 NPC 模板的动作名表（`template` 的字符串数组），大小写不敏感 `_strcmpi` 查找；
4. 命中下标 `i` 后调用 `CNpc::GenerateMovePath(this, i + 2, 0)`——动作索引是 `i + 2`（0/1 留给基础移动动作）；
5. `GenerateMovePath` 仍然只是把 `(oid, action=i+2, arg=0, 可选移动路径)` 以 0xC5 发回服务端并置 `this[38]=1`。
   客户端仍不会在本地直接播放，需要服务端把随后收到的 0xC5 广播成 0x104，`CNpc::OnMove` 才会应用该动作。

因此 0x106 的用途是：**服务端/脚本按“名字”命令 NPC 播放 WZ 动作表中的某个特殊动作（非随机动作）**。
常见实现是只发给当前 controller（若发给多个客户端，它们会各自回一个 0xC5 造成重复广播）；
由于客户端最终仍走 `GenerateMovePath` → 服务端回 0x104 的闭环，它也必须依赖 §4.1 的广播修复才能在所有客户端生效。

---

## 4. 服务端对应与修改

### 4.1 NPC_ACTION（0x104）广播

**修改前：**

```csharp
OutPacket op = OutPacket.create(SendOpcode.NPC_ACTION);
// ... 原样抄 6 字节或 length - 9 字节 ...
await c.SendPacket(op);      // 只发给发送者自己
```

其他玩家收不到该客户端上报的 NPC 动作/移动；而发送者依赖这次回发才能结束 pending 并播放动作。

**修改后：** `src/Application.Core/Channel/Net/Handlers/NPCAnimationHandler.cs`

* 先读 4 字节 `npcOid` 写入新包；
* 6 字节包抄 2 字节；大于 6 字节包按 `length - 9 - 4` 拷贝剩余部分（保持原来去除尾部 9 字节的行为）；
* 用 `c.OnlinedCharacter.getMap().getMapObject(npcOid)` 取出 NPC，调用 `npc.BroadcastMap(op)`。
  `AbstractMapObject.BroadcastMap` 默认 `exceptCId = -1`，**不排除发送者**，并按可见性（`MessageScopeLevel`）分发给地图内玩家；
* 增加 `length < 6` 与 `moveLength < 0` 的保护，避免畸形包抛异常。

### 4.2 客户端 controller 语义（IDA 验证）

`CNpcPool::OnPacket`（0x6d9734）中与 controller 相关的只有 0x101（257）和 0x103（259）：

| opcode | 客户端处理 | 客户端行为 |
|--------|-----------|-----------|
| `SPAWN_NPC (0x101)` | `CNpcPool::OnNpcEnterField`（0x6d9993） | 建立 NPC 对象并 `CNpc::Init`（0x6d089a）解码：4 字节 oid、4 字节 templateId、2 字节 x、2 字节 cy、1 字节 flip、2 字节 foothold、2 字节 rx0、2 字节 rx1、1 字节；**flags = 1（仅可见），不激活本地模拟** |
| `SPAWN_NPC_REQUEST_CONTROLLER (0x103)` | `CNpcPool::OnNpcChangeController`（0x6d9a83）：`Decode1(flag)`、`Decode4(oid)` | `flag != 0` → `SetLocalNpc`（0x6d9549）：若 NPC 已存在则 `flags |= 2` 并 `SetActive(npc, 1)`，不再读后续字节；不存在则新建条目 `flags=2`，再按 `CNpc::Init` 解码完整模板/位置数据并 `SetActive`。`flag == 0` → `SetRemoteNpc`（0x6d95ee）：清 bit2，`SetActive(npc, 0)`，若 flags 变 0 则从池中移除 |
| `REMOVE_NPC (0x102)` | `CNpcPool::OnPacket` | 移除 NPC 对象 |

`CNpc::SetActive`（0x6d2024）把 active 标志传给 `CVecCtrlNpc`、重置计时器并清零 pending `this[38]`：
`SetActive(npc, 1)` 后该客户端才会在 `CNpc::Update` 里随机选动作并 `GenerateMovePath` 上报 0xC5；
`SetActive(npc, 0)` 则停止本地模拟。也就是说 **一个 NPC 只需要一个玩家收到 0x103 flag=1**，
其他玩家只收 0x101 建立静态可见对象，再通过服务端广播的 0x104 跟随动作/路径即可。

### 4.3 服务端 controller 单玩家分配

修改文件：

* `src/Application.Core/Game/Life/NPC.cs`
  * 新增 `WeakReference<Player>` controller，`Controller` 不再抛 `NotImplementedException`；
  * `sendSpawnData(client)`：先向该客户端发 `spawnNPC (0x101)`；若当前没有有效 controller 且该玩家可见、未隐身、在线则设为其 controller；仅当 `IsController(chr)` 时再补发 `spawnNPCRequestController(this, true)`（0x103 flag=1 + 完整数据）；
  * `sendDestroyData(client)`：发 `removeNPCController`（0x103 flag=0）和 `removeNPC`；若被销毁的正是 controller，则在该 NPC 仍挂在地图上时从其他可见玩家中重新挑一个（视野裁剪的玩家离开视野时发生）；
  * `SwitchController(newController)` / `TryAssignController()`：统一切换逻辑，旧 controller 收到 0x103 flag=0 停止本地模拟，新 controller 收到 0x103 flag=1，候选条件为同地图、在线、未隐身、`IsVisibleForPlayer`；
* `src/Application.Core/Game/Players/Character.cs`
  * `releaseControlledNpcs()`：遍历地图 NPC，对当前玩家持有的 NPC 调 `SwitchController(null)` 重新分配；
  * `Player.OnUnmounted` 离开地图时与 `releaseControlledMonsters()` 一起释放；
  * GM `Hide(true)` 时释放、`Hide(false)` 后对无 controller 的 NPC 调 `TryAssignController()`；
* `src/Application.Core/Game/Maps/MapleMap.cs`
  * `SpawnNpc` 的 `AddMapObject` 回调从 `sendPacket(spawnNPC)` 改为 `npc.sendSpawnData(c)`，让运行时动态刷出的 NPC 也带上 controller 分配；
* `src/Application.Core/Channel/Internal/Handlers/PLifeHandlers.cs`
  * PLife 创建 NPC 的回调同样改为 `npc.sendSpawnData(c)`。

未改：

* `PlayerNpc`（玩家 NPC，独立于 `NPC`，静态模板）仍按原逻辑向每个玩家发 controller；本次只处理标准 `NPC`；
* `MapleMap.destroyNPC` 仍向所有玩家发 `removeNPCController` + `removeNPC`，NPC 已从 `mapobjects` 移除，不需要再分配；
* `PacketCreator.spawnNPC` / `spawnNPCRequestController` 包格式本身与客户端 `CNpc::Init`、`0x103` 分支一致，未改动。

验证：`dotnet build ./src/Application.Host/Application.Host.csproj` → 0 个错误。

---

## 5. 已验证 / 未确认

**客户端已验证：**

* 0xC5（197）唯一构造点为 `CNpc::GenerateMovePath`，0x104（260）处理入口为 `CNpc::OnMove`；
* 0xC5 与 0x104 的字段解码顺序、`length == 6`（无移动路径）与 `> 6`（带 `CMovePath`）；
* `CMovePath::Encode` 尾部结构：`Encode1` 数组长度 + nibble 压缩字节 + 4×`Encode2` 共 8 字节；`Decode` 不读取该尾部；
* 按键状态数组只由 `CMovePath::SetKeyPadState` 写入，其 xrefs 仅在 `CVecCtrlUser::WorkUpdateActive`，因此 NPC 路径下长度恒为 0，尾部恒为 9 字节；
* 发送者本地不会应用动作/闲聊气泡，动作与气泡只在 `OnMove` 中处理；pending 标志只在 `OnMove`/`SetActive` 清零；`Flush` 会清空本地移动路径链表；
* 0x101 只建立可见异地步对象，0x103 flag=1/0 控制本地模拟的开启/关闭，故 controller 应单玩家分配。

**未确认（不影响本次修改）：**

* `CMovePath::Encode` 尾部 4×`Encode2`（`this+24/26/28/30`）的具体字段含义（`DiscardByInterrupt` 等会写其中部分字段），但不被 `Decode` 读取，不影响分包长度；
* `sub_6D271F` 的气泡文本格式与 `this[48]` 阈值（属于表现细节，与广播路由无关）。

**刻意未改：**

* `RecvOpcode`/`SendOpcode` 枚举；
* `isChangingMaps()` 早退逻辑；
* `MovePlayerHandler` 及 `AbstractAnimatedMapObject.BroadcastMovement`（它们对应的玩家/怪物移动由客户端本地应用，排除 controller 是正确的）；
* `PlayerNpc` 的 controller 发送策略（静态玩家 NPC，不在本次标准 NPC controller 改造范围内）。
