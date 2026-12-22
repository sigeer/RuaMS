# CWvsContext::OnInventoryOperation — 首字节 `updateTick` 分析

> 函数：`?OnInventoryOperation@CWvsContext@@QAEXAAVCInPacket@@@Z`，地址 `0xa1ead9`，大小 `0x832`
>
> 相关服务端入口：`PlayerBag.RemoveItemCore` / `Character.SyncClientInventory` / `PacketCreator.InventoryOperation`
>
> 相关文档：[UseItem.md](UseItem.md)
>
> 命名变更：服务端参数原名 `fromDrop`（历史命名，与客户端实际行为不符），现已统一重命名为 `updateTick`；`UseItemHandlerBase.FromDropOnUse` 重命名为 `UpdateTickOnUse`。下文仅在说明历史命名时保留 `fromDrop` 字样。

**验证记录**（ida-083，IDA Pro 8.3）：

```
IDB:  D:\walker\code\`Angel\`Angel.idb
输入: C:\Users\Admin\Desktop\v83 Server\`Angel.exe`（v83，imagebase 0x400000）
```

## 1. 结论

`INVENTORY_OPERATION`（服务端 → 客户端，`SendOpcode.INVENTORY_OPERATION = 0x1D`）的第一个字节控制客户端的独占请求门闩和时间戳，作用在 `CWvsContext::OnInventoryOperation` 开头：

```text
Decode1() == 0:
    跳过
Decode1() != 0:
    [CWvsContext + 0x20A4] = 0
    [CWvsContext + 0x20A8] = get_update_time()
```

- `CWvsContext + 0x20A4`：客户端“独占请求（exclusive request）尚未收到响应”的门闩标志。
- `CWvsContext + 0x20A8`：上一次独占请求/响应的 `get_update_time()` 时间戳。
- 两个字段由 `CWvsContext::CanSendExclRequest(this, cooldownMs, bypass)` 读取，用来阻止客户端在前一个请求未完成或冷却未到时再次发送请求。
- 因此：
  - 首字节为 **true**：清除“请求未完成”标志，并把“上次请求时间”重置为当前时间（重新开始冷却计时）。
  - 首字节为 **false**：这两个字段完全不变。
- 对当前这一包里的背包变化本身（增、删、改数量、移动、装备耐久/经验）没有区别；无论首字节是 true 还是 false，后续的指令解码、角色数据更新、`ValidateStat`、UI 刷新都会正常执行。

> 字段的具体源码符号名（例如是否叫 `m_bExclRequestSent` / `m_dwExclRequestTime`）IDB 中没有，本文按 `CanSendExclRequest` 的调用方式命名；偏移和行为是客户端验证的，精确字段名属于推断。

## 2. 客户端解码与字段行为

### 2.1 `CWvsContext::OnInventoryOperation`（`0xa1ead9`）

`0xa1eaf4` 调用 `CInPacket::Decode1`，`0xa1eafe/0xa1eb00` 判断结果是否为 0，随后：

```asm
0xa1eaf4  call ?Decode1@CInPacket@@QAEEXZ
0xa1eafe  cmp  eax, ebx               ; ebx = 0
0xa1eb00  jz   loc_A1EB13             ; 首字节为 0：跳过
0xa1eb02  mov  [esi+20A4h], ebx       ; 首字节非 0：标志清零
0xa1eb08  call ?get_update_time@@YAJXZ
0xa1eb0d  mov  [esi+20A8h], eax       ; 记录当前时间
0xa1eb13: ...
```

`0xa1eb13` 之后才进入背包指令处理，不再使用首字节的结果。

服务端 `PacketCreator.InventoryOperation` 的字段顺序（`src/Application.Core/Tools/PacketCreator.cs:2331`）与客户端解码对应：

| 顺序 | 服务端字段 | 客户端解码 | 说明 |
|---|---|---|---|
| 1 | `p.writeBool(updateTick)` | `Decode1` | 进入 `CWvsContext+0x20A4/0x20A8` 分支 |
| 2 | `p.writeByte(commands.Count())` | `Decode1` | 指令条数 |
| 3 | 每条指令 `writeByte(cmd.Mode)` | `Decode1` | 0=add，1=update quantity，2=move，3=remove，4=equip exp |
| 4 | `writeByte((byte)cmd.InventoryType)` | `Decode1` | 背包类型 |
| 5 | `writeShort(cmd.CurrentPosition)` | `Decode2` | 槽位 |
| 6 | 按 mode 的负载 | 见下 | 0：`GW_ItemSlotBase::Decode`（正槽位再带数量）；1：`Decode2` 新数量；2：`Decode2` 新槽位；3：无负载；4：`Decode4` 经验 |
| 7 | 可选移动标记字节 | `Decode1`（仅装备移动/脱下有值） | 服务器在 `addMovement > 0` 时写入 |

### 2.2 `get_update_time`（`0x987257`）

```asm
mov eax, ?ms_pInstance@?$TSingleton@VCWvsApp@@@@1PAVCWvsApp@@A   ; 0xbe7b38
mov eax, [eax+18h]
retn
retn 3 条指令，返回 CWvsApp+0x18 的时间值（int）。
```

### 2.3 `CanSendExclRequest`（`0x485bf7`，大小 `0x48`）

```asm
0x485bfa  cmp dword ptr [esi+20A4h], 0
0x485c01  jnz loc_485C39              ; 已有请求未完成 → false
0x485c03  cmp [esp+4+arg_4], 0        ; bypass（第 3 个参数）
0x485c08  jnz 0x485c23
0x485c0a  mov eax, [esi+20B8h]        ; 一项角色/状态相关的安全值检查
...
0x485c23  call get_update_time
0x485c28  sub eax, [esi+20A8h]        ; 当前时间 - 上次时间
0x485c2e  cmp eax, [esp+4+arg_0]      ; 与 cooldown 比较
0x485c32  jl  loc_485C39              ; 不足冷却 → false
0x485c34  push 1 / pop eax            ; true
```

也就是：`CanSendExclRequest` 只有在 `[+0x20A4] == 0`、`bypass != 0` 或角色状态检查通过、且 `get_update_time() - [+0x20A8 >= cooldown`（反编译为 `get_update_time() - *(this+2090) >= a2`）时返回 true。

> IDA 反编译伪代码出现的 `*(this + 2089)` / `*(this + 2090)` 是 `_DWORD*` 索引写法，分别等于字节偏移 `2089 * 4 = 0x20A4`、`2090 * 4 = 0x20A8`，与 `UseItem.md` 中 `this+2089 = 1`、`this+2090 = get_update_time()` 是同一对字段。

## 3. 请求发送与响应清除

### 3.1 发送独占请求时设置门闩

客户端在多个请求入口先调用 `CanSendExclRequest`，发包成功后执行 `[+0x20A4] = 1`、`[+0x20A8] = get_update_time()`：

| 函数 | 地址 | 冷却/包 | 置位位置 |
|---|---|---|---|
| `CWvsContext::SendStatChangeItemUseRequest` | `0xa092fb` | `CanSendExclRequest(this, 200, 0)` 后发 OP `0x48 (72)` | `0xa09522` `[+0x20A4]=1`；`0xa09532` `[+0x20A8]=now` |
| `CWvsContext::SendChangeSlotPositionRequest`（装备/道具移动，丢弃道具也走这里） | `0xa0900a` | `CanSendExclRequest(this, 500, 0)` 后发 OP `0x47 (71)` | `0xa090eb` `[+0x20A4]=1`；`0xa090fd` `[+0x20A8]=now` |
| `CWvsContext::SendPetFoodItemUseRequest` | `0xa09905` | `CanSendExclRequest(this, 200, 0)` 后发 OP `0x4C (76)` | 发送后置位 |
| `CWvsContext::SendDropMoneyRequest` | `0xa23de5` | `CanSendExclRequest(this, 200, 0)` 后发 OP `0x5E (94)` | 发送后置位 |

例如双击消耗品：`CDraggableItem::OnDoubleClicked`（`0x4efd25`）在消耗品分支调用 `SendStatChangeItemUseRequest`（`0xa092fb`），该函数先检查 `CanSendExclRequest(this, 200, 0)`，发出 OP 72 后立即置 `+0x20A4 = 1` 并记录时间。丢弃道具：`CDraggableItem::ThrowItem`（`0x4f31a5`）先检查 `CanSendExclRequest(this, 500, 0)`，再调用 `SendChangeSlotPositionRequest`（`0xa0900a`），发 OP 71 后同样置位。

### 3.2 响应包首字节为真时清除

同一个 `Decode1` → 清 `+0x20A4` / 写 `+0x20A8` 的模式出现在多个响应处理器里：

| 函数 | 地址 | 首字节与清零 |
|---|---|---|
| `CWvsContext::OnInventoryOperation` | `0xa1ead9` | `0xa1eaf4 Decode1`；`0xa1eb02 / 0xa1eb0d` |
| `CWvsContext::OnStatChanged` | `0xa1fb52` | `0xa1fb6e Decode1`；`0xa1fb7a / 0xa1fb86` |
| `CUserLocal::OnTeleport` | `0x959727` | `0x959735 Decode1`；`0x95973e / 0x95974a` |

所以 `CWvsContext+0x20A4/+0x20A8` 是协议层面的“请求/响应同步门闩”，不是某个包独有的字段。

## 4. 与服务端 `updateTick`（原 `fromDrop`）的对应关系

服务端只把 `updateTick`（原参数名 `fromDrop`）原样转发到 `INVENTORY_OPERATION` 首字节，没有其他逻辑使用它：

| 位置 | 行为 |
|---|---|
| `src/Application.Core/Game/Players/PlayerBag.cs` `RemoveItemCore` | `await Owner.SyncClientInventory(removeRes, updateTick);` |
| `src/Application.Core/Game/Players/PlayerBag.cs` 批量 `RemoveFromInventory` | `await Owner.SyncClientInventory(ops, updateTick);` |
| `src/Application.Core/Game/Players/Character.cs` `SyncClientInventory` | 把 `updateTick` 传给 `PacketCreator.InventoryOperation(updateTick, ops)` |
| `src/Application.Core/Tools/PacketCreator.cs` `InventoryOperation` | 第一个字段 `p.writeBool(updateTick)` |

因此：

- `updateTick`（原 `fromDrop`）不影响服务端的数量校验、`consume/allowZero`、`showMessage`、删格/减数量/数据库结算等；
- 它只决定 `INVENTORY_OPERATION` 的首字节；
- 当前服务端默认层：
  - `PlayerBag.RemoveFromInventory(...)` 的 `updateTick` 默认 `true`；
  - `UseItemHandlerBase.UpdateTickOnUse` 默认 `false`（`UseMountFoodHandler` 重写为 `true`），其 `HandlePacket` 最后固定发送 `enableActions()`；
  - `ScrollHandler` 消耗卷轴时 `updateTick: false`，但随后 `forceUpdateItem` 走默认 `updateTick = true` 的背包包；
  - `StorageProcessor` 存入时 `updateTick: false`，随后发送存储界面专用包；
  - `StatEffect` 消耗子弹时 `updateTick: false`；
  - GM 清格 / 模块中也有 `updateTick: false` 调用（模块当前不在编译范围，未同步旧参数名）。

## 5. 客户端表现 / 差异

### 5.1 两种取值的实际表现

- **当前包内的道具变化**：true / false 完全一样。`OnInventoryOperation` 在首字节分支之后继续解码所有指令、更新 CharacterData、刷新 UI、调用 `ValidateStat`，不因首字节不同而跳过或改变。
- **首字节 true（`updateTick: true`）**：
  - 将 `[CWvsContext+0x20A4]` 清零，解除“独占请求未完成”状态；
  - 将 `[CWvsContext+0x20A8]` 设为当前 `get_update_time()`，后续请求的冷却从收到这个响应包的时刻重新计算（例如药水 200ms、丢弃/移动 500ms）。
- **首字节 false（`updateTick: false`）**：
  - 不清 `[+0x20A4]`，也不更新时间戳；
  - 如果这个背包包是客户端之前某个独占请求（如双击药水 OP 72、丢弃道具 OP 71 等）的响应，并且之后没有任何首字节为 true 的包（如 `STAT_CHANGED(enableActions=true)`、`OnTeleport` 等）再来清除，则 `[+0x20A4]` 一直为 1：
    - `CanSendExclRequest` 永远返回 false；
    - 客户端下一次需要独占请求门的动作（再次双击使用道具、丢弃道具等）在发送前就被本地拦截，不会发包，也没有服务端报错，表现为“没反应”；
  - 如果此前 `[+0x20A4]` 本来就是 0（例如服务端主动发起的清理），则唯一差异是时间戳不刷新，下一次请求的冷却从更早的时间点算起，可能更早被允许发送。
- 需要注意：`UseItemHandlerBase.HandlePacket` 在物品使用后总会发 `enableActions()`，它是 `STAT_CHANGED` 包，首字节/第一字段为 true（`PacketCreator.updatePlayerStats(..., enableActions: true, ...)`，见 `PacketCreator.cs:736-751`），客户端 `OnStatChanged` 也会执行同一套清零并更新时间。因此当前药水类 handler 即使 `UpdateTickOnUse = false`，通常也会在紧随其后的 `STAT_CHANGED` 中清除门闩，玩家不会看到“卡住”。但这只是后续包恰好兜底，`INVENTORY_OPERATION` 自身的 true/false 仍然只控制 `+0x20A4/+0x20A8`。
- 该字段没有额外的客户端视觉/音效表现；`fromDrop` 是历史参数名，已重命名为 `updateTick`。

### 5.2 验证边界

- **客户端已验证**：
  - `INVENTORY_OPERATION` 首字节经 `Decode1` 读取；为真时写 `CWvsContext+0x20A4 = 0`、`+0x20A8 = get_update_time()`；为假时跳过；
  - `CanSendExclRequest` 读取 `+0x20A4`、`+0x20A8` 并进行冷却比较；
  - OP 72、OP 71、OP 76、OP 94 的发送路径在发完包后置 `+0x20A4 = 1`、`+0x20A8 = now`；
  - `OnInventoryOperation`、`OnStatChanged`、`CUserLocal::OnTeleport` 使用相同首字节清零模式；
  - 服务端 `PlayerBag` → `Character.SyncClientInventory` → `PacketCreator.InventoryOperation` 的 `updateTick` → `writeBool` 映射（原参数名 `fromDrop`）。
- **仍属推断 / 未实机验证**：
  - `CWvsContext+0x20A4/+0x20A8` 的原始字段名；
  - 所有使用该门闩的请求入口是否都在其对应响应中收到首字节 true（未逐一穷举所有 handler）；
  - `StorageProcessor` 等 `updateTick: false` 且后续没有明显 true 背包包的路径，在真实客户端中是否可能触发门闩残留（未实机复现）；
  - 是否存在本会话未扫描到的定时器会重置 `+0x20A4`（目前观察到的清除点均为响应包处理器）。

## 6. 本次改动

- 新增/更新 `docs/ida/` 文档与交叉引用。
- 服务端将 `fromDrop` 参数重命名为 `updateTick`，`UseItemHandlerBase.FromDropOnUse` 重命名为 `UpdateTickOnUse`，并在 `PlayerBag`、`InventoryManipulator.removeById`、`Character.SyncClientInventory`、`UseItemHandlerBase` 等处补充注释说明其客户端语义；未改变运行逻辑。
- `docs/ida/` 文档不加入 `RuaMS.slnx`。

## 7. 关键地址一览

| 地址 | 名称 |
|---|---|
| `0xa1ead9` | `CWvsContext::OnInventoryOperation` |
| `0x485bf7` | `CWvsContext::CanSendExclRequest` |
| `0x987257` | `get_update_time`（读取 `CWvsApp+0x18`） |
| `0xa0900a` | `CWvsContext::SendChangeSlotPositionRequest`（OP `0x47`） |
| `0xa092fb` | `CWvsContext::SendStatChangeItemUseRequest`（OP `0x48`） |
| `0xa09905` | `CWvsContext::SendPetFoodItemUseRequest`（OP `0x4C`） |
| `0xa23de5` | `CWvsContext::SendDropMoneyRequest`（OP `0x5E`） |
| `0x4efd25` | `CDraggableItem::OnDoubleClicked` |
| `0x4f31a5` | `CDraggableItem::ThrowItem` |
| `0xa1fb52` | `CWvsContext::OnStatChanged` |
| `0x959727` | `CUserLocal::OnTeleport` |
| `0xbe7b38` | `TSingleton<CWvsApp>::ms_pInstance` |
| `0xbe7918` | `CWvsContext` 单例（`dword_BE7918`） |
