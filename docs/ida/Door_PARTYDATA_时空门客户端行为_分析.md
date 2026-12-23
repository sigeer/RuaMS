# Door / PARTYDATA 时空门字段客户端行为分析

> IDA 数据库: `Angel.idb`（v83 客户端 `Angel.exe`，映像基址 `0x400000`）
> 分析入口: `CWvsContext::OnPartyResult`、`CWvsContext::OnTownPortal`、`CField::OnTownPortalChanged`、`CTownPortalPool`
> 服务端对应: `src/Application.Core/Server/Maps/Door.cs`、`src/Application.Core/Game/Maps/DoorObject.cs`、
> `src/Application.Core/Channel/Net/Packets/TeamPacketCreator.cs`、`src/Application.Core/Channel/Services/TeamManager.cs`、
> `src/Application.Core/Channel/Net/ChannelClient.cs`、`src/Application.Core/Channel/Commands/InvokeRemoveDoorCommand.cs`
>
> 关联文档: [portal_pt_类型_客户端行为_分析.md](./portal_pt_类型_客户端行为_分析.md)（地图 WZ `pt=6` 时空门落点与 `CField+94`）
>
> 目的：查清服务端 `PARTY_OPERATION` / `AddPartyStatus` 为什么必须携带每个队员的 Door 信息，以及客户端收到这些信息后做什么。
> 结论全部来自反编译/反汇编。

---

## 1. 结论速览

1. **客户端的 `PARTYDATA` 结构里固定包含 6 个队伍槽位的门信息**，每个槽位 16 字节：`{ 城镇地图 id, 区域地图 id, X, Y }`（4 个 int）。不是可选的附加包，而是 `PARTY_OPERATION` 全量队伍状态包的固定组成部分。
2. `CWvsContext::OnPartyResult` 在所有携带 `PARTYDATA` 的子类型（7/34 状态与上线、8 创建队伍、12 离开/踢出、15 加入等）最后都会调用 `CField::OnTownPortalChanged`。
3. `CField::OnTownPortalChanged` 依据 `PARTYDATA` 中每个槽位的门信息，决定**在当前地图为哪个队员绘制/移除时空门入口视觉**（位置取地图 WZ `pt=6` 时空门落点 `CField+0x178` 的第 slot 个点，带队员名字、使用技能 2311002 的 `MDOOR`/`FRAME` 资源）。`CUserLocal::Init` 与 `HandleUpKeyDown` 也会读取该门信息来决定出生点与按上键使用门。
4. 因此关闭门时必须通知队友刷新队伍状态（`silentPartyUpdate` → `PARTY_OPERATION` subtype 7 → `AddPartyStatus`）：服务端只把 `SPAWN_DOOR/REMOVE_DOOR/SPAWN_PORTAL` 发给门所在的区域地图与城镇地图里的玩家，把 `partyPortal`（subtype `0x25`）发给门所在地图里的队友；**不在这些地图里的队友客户端仍缓存着旧的 `PARTYDATA` 门字段**。不刷新就会在后续收到任意队伍包/城镇传送门包时，或进入城镇/出生点判定时，把旧门当成仍然存在。
5. 玩家离开频道时 `LeaveWorld` 已先把角色从 `Players/PlayerStorage` 摘除，原 `Door.Destroy()` 再按 `ownerId` 回查 `getCharacterActor` 必然落空，导致队伍不刷新；所以 `Door` 需要持有 `Player Owner` 引用。

---

## 2. 分包与结构

### 2.1 `PARTY_OPERATION` (0x3E = 62)

`CWvsContext::OnPacket` (**0xA07A08**) case 62 → `CWvsContext::OnPartyResult` (**0xA3E31C**)。

读首字节子类型后，涉及 `PARTYDATA` 的分支：

| subtype | 含义 | 客户端解码顺序 | 对 PARTYDATA 的处理 |
|---------|------|----------------|----------------------|
| `0x08` (8) | 创建队伍成功 | `Decode4 partyId`；`Decode4 townMapId`；`Decode4 areaMapId`；`Decode2 X`；`Decode2 Y` | `memset(PARTYDATA,0,0x12A)`，把创建者的门写到 slot 0（`+0xCA` 起 4 个 int）；同时填入自己的角色 id/名字/职业/等级/频道/leaderId/mapId[0] |
| `0x07` / `0x22` (7/34) | 状态更新 / 上线 | `Decode4 partyId`；`PARTYDATA::Decode` | **直接原样拷贝 0x12A 字节**（`CInPacket::DecodeBuffer(dst, 0x12A)`，`0x4E43E8`） |
| `0x0C` (12) | 离开 / 踢出 | `Decode4 partyId`；`Decode4 targetId`；`Decode1 hasTarget`；有成员离队时 `Decode1 kicked`、`DecodeStr name`、`PARTYDATA::Decode` | 同上原样拷贝 0x12A 字节 |
| `0x0F` (15) | 加入队伍 | `Decode4 partyId`；`DecodeStr name`；`PARTYDATA::Decode` | 同上原样拷贝 0x12A 字节 |
| `0x25` (37) | 单人时空门坐标变化 | `Decode1 slot`（`>=6` 抛 `CDisconnectException`）；`Decode4 townMapId`；`Decode4 areaMapId`；`Decode2 X`；`Decode2 Y` | 只更新该 slot 的门记录（X/Y 从 short 符号扩展成 4 字节 int）；并置“强制刷新/移除”标志（a5 = 1） |

分支末尾统一执行（`0xA3EE58` 附近）：

```
CField::OnTownPortalChanged(field, partyId != 0, PARTYDATA, TOWNPORTAL, forceRemove)
// forceRemove = 仅 0x25 分支为 1，其余队伍包为 0
```

### 2.2 `PARTYDATA` 内存布局（`CWvsContext+0x2ED8`，共 0x12A 字节）

`CWvsContext+0x2ED4` 是 `partyId`。`PARTYDATA::Decode` 是整块 `memcpy(0x12A)`，服务器 `AddPartyStatus` 必须按相同字节顺序写：

| 偏移 | 大小 | 字段 | 服务端 `AddPartyStatus` 写入 |
|------|------|------|------------------------------|
| `+0x000` | 6×4 | 6 个成员角色 id | `writeInt`（无成员写 0） |
| `+0x018` | 6×13 | 6 个成员名字（定长 13 字节含 NUL） | `writeFixedString` |
| `+0x066` | 6×4 | 6 个成员职业 | `writeInt` |
| `+0x07E` | 6×4 | 6 个成员等级 | `writeInt` |
| `+0x096` | 6×4 | 6 个成员频道（`channel-1`，离线/异频道 `-2`） | `writeInt` |
| `+0x0AE` | 4 | `leaderId` | `writeInt(party.LeaderId)` |
| `+0x0B2` | 6×4 | 6 个成员所在地图 id（`999999999` = NONE） | `writeInt(getMapId() ?? 0)` |
| `+0x0CA` | 6×16 | **6 个队员的门记录**：`{ int townMapId, int areaMapId, int X, int Y }` | 有门：写 `townMapId`、`areaMapId`、**区域地图侧门坐标**（`AreaDoor.getPosition()`）；无门：`writeInt(NONE), writeInt(NONE), writeInt(0), writeInt(0)` |

> 注意：`AddPartyStatus` 中 X/Y 写的是 **int**（对应 `PARTYDATA::Decode` 的整块内存拷贝）；而 `partyPortal`（subtype `0x25`）和 `PartyCreated`（subtype 8）是逐字段解码，X/Y 是 **short**。服务端现有代码与客户端两种格式均吻合（`writePos` 写两个 short）。
> 客户端判空的统一哨兵是 `999999999`，服务端 `MapId.NONE = 999999999`，一致。

### 2.3 `SPAWN_PORTAL` (0x43 = 67)

`CWvsContext::OnPacket` case 67 → `CWvsContext::OnTownPortal` (**0xA226A6**)：

```
Decode4 townMapId
Decode4 areaMapId
if (townMapId != 999999999 && areaMapId != 999999999) {
    Decode2 X
    Decode2 Y
} else { X = Y = 0; }
写入 CWvsContext+0x2EC0 的 TOWNPORTAL { townMapId, areaMapId, X, Y }
调用 CField::OnTownPortalChanged(field, partyId != 0, PARTYDATA, TOWNPORTAL, 1)
```

服务端 `PacketCreator.removeDoor(id, town=true)` 发送的正是 `0x43 + int NONE + int NONE`（不写 X/Y）；客户端因哨兵相等跳过读取，符合协议。

### 2.4 `SPAWN_DOOR` (0x113 = 275) / `REMOVE_DOOR` (0x114 = 276)

`CField::OnPacket` (**0x531325**) 把 0x113/0x114 路由到 `CTownPortalPool::OnPacket` (**0x7BD6A1**)：

- 275 → `CTownPortalPool::OnTownPortalCreated` (**0x7BD6C6**)
  - 解码顺序：`Decode1 launched`、`Decode4 id`、`Decode2 X`、`Decode2 Y`
  - 用 `id` 在池内哈希表查找（`sub_7BE739`）；按坐标找 foothold，创建技能 2311002 的 `MDOOR`/`FRAME` 动画图层。
  - 客户端只把 `id` 当作 `CTownPortalPool` 的 key 保存并原样回传（区域地图侧 `USE_DOOR`），**没有要求它必须是 owner 角色 id**；服务端当前传 `DoorObject.getObjectId()`，只要 spawn/remove/USE_DOOR 三处一致即可。
- 276 → `CTownPortalPool::OnTownPortalRemoved` (**0x7BE064**)
  - 解码顺序：`Decode1 flag`（服务端固定写 0）、`Decode4 id`
  - 按 `id` 查池；当 `flag == 0` 时播放移除动画并销毁画布/图层。

这两个包只负责**区域地图上的可见门实体**；城镇侧的门不是地图对象，而是由 `PARTYDATA` / `TOWNPORTAL` 驱动的图层。

`SPAWN_DOOR` / `REMOVE_DOOR` 里的 `id` 在客户端只作为 `CTownPortalPool` 哈希表的 key 使用（`sub_7BE739` 按 `Decode4` 的值查池），没有与角色 id 做任何关联，因此服务端只要 spawn/remove 使用同一个值即可。当前服务端两处都传 `DoorObject.getObjectId()`，与客户端行为一致。

### 2.5 客户端上行 `USE_DOOR` (0x85 = 133) 的 int 字段：两种门含义不同

`CUserLocal::HandleUpKeyDown` (**0x94DF9B**) 在按下上键且附近没有普通 portal 时，根据 `CField+0x154` 走两条路径：

| 路径 | 触发条件 | 客户端发送 | int 字段含义 |
|------|----------|------------|--------------|
| 城镇侧 | `CField+0x154 != 0` | `sub_5375ED` (**0x5375ED**) | `PARTYDATA.memberId[slot]`，即**门主人角色 id**；byte 固定 `1` |
| 区域地图侧 | `CField+0x154 == 0` | `sub_7BD594` (**0x7BD594**) | `CTownPortalPool` 记录的 `[record+8]`，即服务端 `SPAWN_DOOR` 下发的 **DoorObject OID**；byte 固定 `0` |

- `sub_5375ED` 通过 `sub_A3F9DC(slot)` 取 `PARTYDATA` 对应槽位记录，确认 `doorTownMapId == 当前地图`、`doorAreaMapId != 0 && != 999999999` 后，把 `PARTYDATA.memberId[slot]` 编码为 int 发送。
- `sub_7BD594` 遍历 `CTownPortalPool` 的哈希表，命中玩家脚下 40×100 矩形后，把池记录的 `id`（`OnTownPortalCreated` 时从包内 `Decode4` 写入）编码为 int 发送。
- 结论：**客户端对 `SPAWN_DOOR` 下发值的语义要求是“服务端自洽的 key”**（spawn、remove、区域侧 USE_DOOR 回传三处一致即可）；**城镇侧 USE_DOOR 明确发送的是门主人角色 id**，不是地图对象 OID。

---

## 3. 客户端如何消费 PARTYDATA 中的门信息

### 3.1 `CField::OnTownPortalChanged` (**0x5365C8**)

参数：`(int hasParty, const PARTYDATA&, const TOWNPORTAL&, int forceRemove)`。

入口先检查 `CField+0x178`（地图 WZ `pt=6` 时空门落点数组，见关联文档）存在且非空。

**有队伍（hasParty != 0）**：遍历 slot 0..5，逐个判断该队员的门是否应当在本地图显示：

```
valid = memberId[slot] != 0
     && memberMapId[slot] != 999999999
     && PARTYDATA.door[slot].townMapId == 当前地图 id (CField+0x138)
```

- `valid` 且该槽位图层尚未创建：
  - 位置：`CField::GetTownPortalPos(field, slot)` (**0x5377FA**) —— 取 `CField+0x178` 数组第 slot 个 `(x,y)`；索引越界时从普通 portal 列表随机取一个落点。
  - 使用 `SP_2714_...MDOOR` / `SP_2715_...FRAME`（Skill.wz `231.img/skill/2311002`）生成画布，`DrawTextA` 用 `PARTYDATA+0x18+13*slot` 的**队员名字**画标签，在 `(x - width/2, y - 136)` 创建图层并播放出现动画。
- `!valid` 且 `forceRemove != 0`（来自 subtype `0x25` 的 `partyPortal` 或 `0x43` `OnTownPortal`）：
  - 对该槽位已创建的画布/图层执行 `RemoveCanvas` + 移除动画。

**无队伍（hasParty == 0）**：检查 `TOWNPORTAL.townMapId == 当前地图 id` 且 `areaMapId` 合法，用同样方式在 slot 0 位置绘制自己的城镇门入口；不匹配且 `forceRemove != 0` 时移除。

> 结论：`PARTYDATA` 里的门字段决定“**当前地图要不要显示某个队员的时空门入口以及显示名字**”。状态更新包（subtype 7）本身 `forceRemove=0`，不会单独播移除动画；已存在视觉由地图的 `0x43`/`0x114`/`partyPortal` 移除，而刷新后的 `PARTYDATA` 保证之后不会再触发/复活该门。

### 3.2 `sub_A3F9DC` (**0xA3F9DC**)：按槽位取门信息

```
bool sub_A3F9DC(CWvsContext* ctx, int slot, TOWNPORTAL* out)
{
    if (partyId != 0 && memberId[slot] == 0) return false;
    out = (partyId != 0) ? PARTYDATA.door[slot] : TOWNPORTAL;
    return true;
}
```

调用点：

- `CUserLocal::Init` (**0x949513**，调用 `0x9495C3`)：初始化本地角色出生点时，若槽位号 `< 6` 且该槽位门信息有效（town/area 均非 0 且非 999999999）：
  - 当 `CField+0x154 != 0` 时用 `GetTownPortalPos(field, slot)` 作为出生坐标；
  - 否则直接用记录中的门 `X,Y` 作为出生坐标。
- `CUserLocal::HandleUpKeyDown` (**0x94DF9B**) → `sub_5375ED` (**0x5375ED**)：检查玩家是否站在某个 `pt=6` 落点的 `[x±20, y±50]` 矩形内，且该槽位门记录有效、`townMapId` 等于当前地图、`areaMapId` 非 0/999999999，则发送客户端包 **0x85 `USE_DOOR`**：`Encode4(PARTYDATA.memberId[slot])` + `Encode1(1)`；无队伍时用自己角色 id + `1`。
- 对照：`CTownPortalPool` 对区域地图可见门的按上键处理是 `sub_7BD594`，发送 `Encode4(门对象 OID)` + `Encode1(0)`。
- **城镇侧按上键不依赖门画布是否存在**：`sub_5375ED` 只检查 `CField+0x178` 落点数组非空、玩家站在某个 `pt=6[slot]` 的 `[x±20, y±50]` 矩形内、`sub_A3F9DC` 返回的门记录有效；不会检查图层/画布。而切换地图后客户端不会主动调用 `CField::OnTownPortalChanged`（只有 `OnPartyResult` 与 `OnTownPortal`/0x43 调用），所以「`PARTYDATA` 还留有门数据，但切图时没收到 `partyPortal`/`spawnPortal`」时：
  - 城镇侧 UI 不会因 `PARTYDATA` 单独存在而出现（旧地图的画布已随 `CField` 销毁），除非之后又收到 `0x43`/`0x25`/队伍包触发 `OnTownPortalChanged`；
  - 城镇侧按上键仍会按 `PARTYDATA` 发 `USE_DOOR`，服务端若无对应 `DoorObject` 则回 `BlockMapMessage(6)`（`DoorHandler`），若有则仍会传送；
  - 区域地图侧（`CField+0x154 == 0`）走 `CTownPortalPool`，没有 `spawnDoor` 就既无 UI 也不能按上键，与 `PARTYDATA` 无关。

### 3.3 门记录 X/Y 的语义：区域地图侧坐标（`PartyCreated` vs `AddPartyStatus`）

`PARTYDATA` 的门记录固定 16 字节 `{ townMapId, areaMapId, X, Y }`，但两种发包含义要分开：

- **`PartyCreated`（subtype `0x08`）**：`loc_A3E6DA` 逐字段解码 `Decode4 partyId`、`Decode4 townMapId`、`Decode4 areaMapId`、`Decode2 X/Y`（符号扩展为 int），`memset(PARTYDATA,0,0x12A)` 后写入 `CWvsContext+0x2FA2`（即 `PARTYDATA+0xCA` 的 slot 0 门记录）：`[+0]=townMapId`、`[+4]=areaMapId`、`[+8]=X`、`[+0C]=Y`。
- **`AddPartyStatus`（subtype 7/15/12 等）**：客户端 `PARTYDATA::Decode`（`0x4E43E8`）整块 `memcpy(0x12A)`，6 个门记录按同样布局写入。

客户端对记录字段的消费（引用 `sub_A3F9DC` 的两个调用方）：

- `CField::OnTownPortalChanged` 只读 `PARTYDATA.memberId[slot]`、`memberMapId[slot]` 和门记录的 `townMapId`；**不读 `areaMapId` 与 `X/Y`**，绘制位置固定取 `GetTownPortalPos(field, slot)`（`pt=6[slot]`）。
- `HandleUpKeyDown/sub_5375ED` 只检查门记录 `townMapId == 当前地图`、`areaMapId` 合法以及玩家位于 `pt=6[slot]` 的 `[x±20, y±50]` 矩形内，**不读 `X/Y`**。
- **`CUserLocal::Init`**（`0x949513`）在 `spawnPoint` 高位为 1 且门记录有效（town/area 非 0/NONE）时：
  - `CField+0x154 != 0`（城镇侧，与 `HandleUpKeyDown` 走 `sub_5375ED` 的条件一致）：用 `GetTownPortalPos(field, slot)`，忽略 `X/Y`；
  - `CField+0x154 == 0`（区域地图侧，与 `HandleUpKeyDown` 走 `CTownPortalPool` 的条件一致）：直接把门记录里的 `X/Y`（`sub_A3F9DC` 拷贝到 `dest+8/+0xC`）作为出生坐标。

因此门记录里的 `X/Y` 语义是**区域地图侧门的坐标**，供进入区域地图（`CField+0x154 == 0`）时初始化出生点使用；城镇侧位置由 `pt=6[slot]` 决定。服务端对应：

- `TeamPacketCreator.PartyCreated` 取 `AreaDoor`：`mdo.getTo()` = `LinkDoor`（对 AreaDoor 即 TownDoor）地图 id、`mdo.getFrom()` = 区域地图 id、`mdo.getPosition()` = 区域侧门坐标，三字段都正确。
- `AddPartyStatus` 之前写的是 `TownDoor.getPosition()`（城镇侧 `pt=6[slot]` 坐标），与其自身写的 `townMapId/areaMapId` 所在侧不一致；本次改为与 `PartyCreated` 相同，取 `AreaDoor` 的 `getTo()/getFrom()/getPosition()`。

关于该坐标**何时真正生效**：

- `USE_DOOR`（0x85）本身不带坐标（`int 门主人/门对象 id + byte backwarp`），它只是“请求使用门”的信号，落点由服务端随后的 `SET_FIELD` 决定。
- 门记录的 `X/Y` 只在 `SET_FIELD.spawnPoint` 高位为 1（`0x80 + slot`，按传送点编号切图、**包内不带位置覆盖**）时才被 `CUserLocal::Init` 实际采用；此时城镇侧用 `pt=6[slot]`，区域侧用记录的 `X/Y`。老式实现 `changeMap(to, portal.getId())`（`DoorObject.warp` 中已注释掉的写法）走的正是这条路。
- 当前服务端所有门传送都是 `changeMap(LinkDoor.MapModel, LinkDoor.getPosition())` → `getWarpToMap(to, 0x80, pos)`：低 7 位固定为 0（进入 `slot` 0 的门分支），同时 `writeBool(true)+X/Y` 让 `CUserLocal::Init` 在 `0x949635` 用包内坐标覆盖门记录解析结果。因此正常玩法下该 `X/Y` 实际**观察不到**；`TownDoor` 坐标在此路径下也不会造成落点错误。
- 保留正确语义（区域侧坐标）是为了让门记录与其 `areaMapId` 属于同一张地图：只要以后改用 `spawnPoint = 0x80 + slot` 的按 portal 编号传送，区域侧就会直接落到这个坐标。`PartyCreated` 本来就是这么填的，`AddPartyStatus` 只是与之一致。

---

## 4. 与服务端代码的对应

| 客户端行为 | 服务端代码 |
|------------|-----------|
| `PARTY_OPERATION 0x08` 创建队伍，携带自己当前的门 | `TeamPacketCreator.PartyCreated`：`byte(8) + int teamId + int town + int area + short X + short Y` |
| `PARTY_OPERATION 0x07` 队伍状态更新，整块 `PARTYDATA`（含每槽位门记录） | `TeamPacketCreator.UpdateParty(SILENT_UPDATE) → AddPartyStatus`；`AddPartyStatus` 写 6 组门字段（有门 4 int，无门 `NONE,NONE,0,0`） |
| `PARTY_OPERATION 0x25` 单槽位门坐标变化 | `TeamPacketCreator.partyPortal(slot, townId, areaId, pos)`：`byte 0x25 + byte slot + int town + int area + writePos(short x,y)` |
| 玩家进/出门所在区域地图或城镇地图时同步该队员门图层 | `DoorObject.sendSpawnData/sendDestroyData`：当 `from.getId() == chr.getMapId()` 且是本队成员时发 `partyPortal(slot, town, area, pos)` / `partyPortal(slot, NONE, NONE, (0,0))`，随后发 `spawnPortal`/`spawnDoor` 或 `removeDoor` |
| 区域地图门视觉创建/移除 | `PacketCreator.spawnDoor(OID, pos, launched)` (0x113)、`removeDoor(OID, false)` (0x114，`byte 0 + int OID`) |
| 城镇门视觉由 `TOWNPORTAL`/`PARTYDATA` 驱动，移除用哨兵 `999999999` | `PacketCreator.removeDoor(OID, true)` 发 `0x43 + int NONE + int NONE`；`spawnPortal` 发 `0x43 + int town + int area + writePos` |
| 管理人员（非本地图队友）缓存的门数据过期 | `Door.Destroy()` 在 `Owner.MapModel` 的 loop 内调用 `Owner.silentPartyUpdate()` → `TeamManager.ChannelNotify`（向各队友 actor `Post`）→ 对频道内各队友发 subtype 7 `SILENT_UPDATE`，`AddPartyStatus` 读到该玩家已无门/已不在 `PlayerStorage`，写 `NONE,NONE,0,0` |
| 换频道/离开世界时清理时空门 | `ChannelClient.LeaveWorld`：先从 `Players` 摘除角色，再 `CancelBuff(BuffStat.MysticDoor)`（排在 `SaveBuff` 之前），`EffectBuff.OnUnmounted` → `Door.attemptRemoveDoor` → `InvokeRemoveDoorCommand`；`Door.Destroy()` 按 `Player.Door` 是否仍是当前门决定是否取消 buff，避免延迟销毁的旧门误取消新门 buff |

### 为什么关闭门必须 `silentPartyUpdate`

- `RemoveMapObject` 的 `sendDestroyData` 只会遍历**当前在区域地图 / 城镇地图里**的玩家；`partyPortal(0x25)` 也只发给 `from` 地图里的队友。
- 其他地图（甚至别的频道后重新回来）的队友客户端本地 `PARTYDATA` 仍保留该队员的 `{town, area, x, y}`。一旦之后收到任意 `PARTY_OPERATION` 或城镇 `0x43` 包触发 `OnTownPortalChanged`，或进入城镇时 `CUserLocal::Init`/按上键走 `sub_A3F9DC` 判定，旧的 `PARTYDATA` 会被当成仍有效的门。
- 因此 `Destroy` 后发一次 subtype 7 全量 `PARTYDATA`（门字段变为 `NONE/NONE/0/0`）是协议层需要的行为，而不是多余的广播。
- 玩家离开频道时，`LeaveWorld` 第 289 行先 `Players.RemovePlayer`，之后销毁门时旧代码 `getCharacterActor(ownerId)` 已经是 null，无法通知队伍；`Door` 保存 `Player Owner` 后可以直接调用 `Owner.silentPartyUpdate()`（该方法内部按 `Owner.Party` 取队伍并通过 `Owner.Client.CurrentServer` 的 `TeamManager.ChannelNotify` 发给仍在频道里的队友）。

---

## 5. 客户端已验证 / 仍待确认

**已验证（反编译 + 反汇编）**

- opcode 分派：`CWvsContext::OnPacket` 62→`OnPartyResult`、67→`OnTownPortal`；`CField::OnPacket` 0x113/0x114→`CTownPortalPool`。
- `PARTYDATA` 大小 0x12A、字段偏移、`PARTYDATA::Decode` 为整块 `DecodeBuffer(0x12A)`。
- subtype 8 / 7,22 / 12 / 15 / 0x25 的解码顺序与门字段写入位置；所有分支末尾调用 `OnTownPortalChanged`。
- `CField::OnTownPortalChanged` 逐槽位条件（memberId、memberMapId != 999999999、doorTown == 当前地图）与 `MDOOR/FRAME`、`DrawTextA` 行为；`GetTownPortalPos` 使用 `CField+0x178`（`pt=6` 落点）或随机普通 portal。
- `sub_A3F9DC` 在 `CUserLocal::Init` 与 `HandleUpKeyDown/sub_5375ED` 中的用法。
- `CTownPortalPool::OnTownPortalCreated/Removed` 的解码顺序与按 `Decode4` 的 id 查池（对应服务端 DoorObject OID）。
- 服务端 `MapId.NONE = 999999999` 与客户端哨兵一致，`removeDoor(town=true)` 不写 X/Y 时客户端会跳过读取。

**未确认 / 未在本次处理**

- `CField+0x154` 的具体字段语义（`CUserLocal::Init` 与 `HandleUpKeyDown` 用它二选一：走城镇 `pt=6` 时空门落点/`PARTYDATA` 槽位路径，还是走区域地图 `CTownPortalPool` 路径）。
- `PARTYDATA` 中 `memberMapId` 服务端当前写 `?? 0` 而客户端按 `999999999` 判定无效；本次未改动（不影响门字段清理结论）。

**关于 `DoorHandler` 与 id 的历史**

- 旧实现（`0a707f7d9` 之前）`DoorObject` 发 `spawnDoor(Owner.Id, ...)`、`removeDoor(Owner.Id, ...)`，`DoorHandler` 按 `Owner.Id` 遍历地图里的 `DoorObject` 匹配；当时城镇侧与区域侧都靠 owner id 匹配。
- `0a707f7d9` 把发包改成 `getObjectId()`，同时把 `DoorHandler` 改成 `getMapObject(doorOId)`，但保留了“两处都当 OID”的假设。区域侧 USE_DOOR 回传的确实是 OID，能匹配；**城镇侧 USE_DOOR 回传的是 `PARTYDATA.memberId[slot]`（owner id）**，按 OID 查地图对象永远查不到，会走 `BlockMapMessage(6)`。
- 本次修复：`DoorHandler` 读取第二个字节 `backwarp`，`backwarp == 1`（城镇侧）按 `DoorObject.OwnerId` 查找，`backwarp == 0`（区域侧）仍按 `getObjectId()` 查找。

---

## 6. 本次代码改动

- `ChannelClient.LeaveWorld`：在 `SaveBuff(chr)` 之前 `CancelBuff(BuffStat.MysticDoor)`，离开频道不保留时空门 buff。
- `Door`：`ownerId` 改为从 `Player Owner` 读取，`Owner` 在构造时注入；`Destroy()` 在 `Owner.MapModel` 的 loop 内检查 `Player.Door` 是否为当前门（是则清空并取消 `MysticDoor` buff）并调用 `Owner.silentPartyUpdate()`；区域门与城镇门分别通过 `IMap.IsOnCommandLoop` 判断：当前地图 loop 内直接 `RemoveMapObject`，否则向各自地图 `Post` 移除。
- `InvokeRemoveDoorCommand`：只负责延迟/转发调用 `Door.Destroy()`；是否取消 buff 由 `Destroy` 按当前门判断，避免 3 秒延迟销毁的旧门误取消新门 buff。
- `DoorObject`：`OwnerId` 读取 `Door.Owner.Id`。
- `TeamPacketCreator` / `Door` 注释补充：说明 `AddPartyStatus` 下发的 16 字节门记录是客户端绘制队伍成员时空门所需，以及关闭门必须刷新队伍状态的原因。
- 删除已无调用方的跨频道门清理链路：`RequestRemoveDoorCommand`、`IChannelServerTransport.SendRemoveDoor` 实现、`BuffHandlers.RemoveDoor` / `PlayerFieldHandlers.RemoveDoor`、`ChannelSendCode.RemoveDoor` / `ChannelRecvCode.OnDoorRemoved` 及 `Door.proto`。`Door` 直接保存在创建者 `Player.Door` 上（仅当前频道有效），移除统一在本地经 `InvokeRemoveDoorCommand` 完成，不再经过 master/其他频道。
- 未改动 `AddPartyStatus` 的门字段格式（与客户端 `PARTYDATA` / `partyPortal` 解码完全对应）。
- `DoorHandler`：根据 USE_DOOR 第二个字节区分城镇侧（按 `DoorObject.OwnerId`）与区域侧（按 `getObjectId()`）；`PacketCreator.spawnDoor` / `removeDoor` 参数名改为 `doorId` 并注明是 `DoorObject.getObjectId()`。
- `IMap` 增加 `IsOnCommandLoop`（`MapleMap` 转发 `CommandLoop.IsOnLoop`），供地图内实体判断是否需要向目标地图 loop 投递；`TeamManager.ChannelNotify` 改用 `Post`，避免从地图 loop 调用时触发跨所有者 `await Send` 校验。

### 6.1 重放时空门时城镇门位置仍为旧位置的修复

**客户端侧结论（第 3.1 节反编译）**：城镇侧时空门的绘制位置**只由队伍槽位决定**，与包顺序、`spawnPortal` 是否携带 portalid 都无关：

- `spawnPortal`（0x43）只把 `{townMapId, areaMapId, X, Y}` 写入 `CWvsContext+0x2EC0` 的 `TOWNPORTAL` 并调用 `OnTownPortalChanged(field, partyId != 0, PARTYDATA, TOWNPORTAL, 1)`，包内没有 portalid；`X/Y` 只在 `CField+0x154 == 0` 的 `CUserLocal::Init` 分支里当出生坐标用，**不参与绘制**。
- 有队伍时 `OnTownPortalChanged` 遍历 slot 0..5，绘制位置取 `GetTownPortalPos(field, slot)` = `CField+94[slot]`（地图 WZ `pt=6` 第 slot 个点）；无队伍时固定取 `GetTownPortalPos(field, 0)`（slot 0）。
- 槽位来源：`partyPortal`（subtype `0x25`）显式携带 `byte slot`，只更新 `PARTYDATA.door[slot]`；`AddPartyStatus`（subtype 7 等）整块下发 6 个槽位。服务端 `Door.Slot` 保存该门对应的槽位（创建时取 `Player.getDoorSlot()`，队伍变化时由 `Door.Migrate(slot)` 更新），`DoorObject.sendSpawnData` / `sendDestroyData` 直接下发 `Door.Slot`；它与 `AddPartyStatus` 写成员槽位以及 `pt=6[slot]` 落点、`TownDoor` 坐标保持同步。
- 因此重放时如果服务端 `Door` 选到的 `MysticDoorPortal` 坐标不是 `pt=6[slot]`，客户端仍画在 `pt=6[slot]`，服务端记录的城镇门坐标（`TownDoor.getPosition()`，也是 `changeMap(to, pos)` 的落点）却来自另一个 portal，表现为「UI 位置不变 / 与旧门重合」。

**服务端根因**：`PortalFactory` 按地图模板顺序给 `pt=6` 分配 id（原实现与现在是 `0x80 + pt6下标`；`0a707f7d9` 曾一度改为 `0x81 + pt6下标`，已恢复），但 `MapleMap.GetEffectiveDoorPortal` 选的是「id 最小的空闲 portal」：

- 有队伍时（例如槽位 1）第一次施法会选到 `pt=6[0]`（0x80），与客户端绘制的 `pt=6[1]` 不一致；
- 如果旧门尚未移除（3 秒延迟销毁期间），第二次施法会选到下一个空闲 portal，可能恰好与槽位下标重合，也可能与槽位错开；
- 槽位 0 连续施法时，若旧门尚未释放，第二次施法选到 `pt=6[1]`，客户端仍按槽位 0 画在 `pt=6[0]`，即用户看到的「新门 UI 与旧门同一位置」，而服务端记录的城镇坐标在 `pt=6[1]`。

另外，`Door.TryCreateDoor` 中曾用 `await townMap.CommandLoop.Register(...)` 从区域地图 loop（L2）等待城镇地图 loop（L2）：`CommandLoop.WarnIfCrossOwnerAwait` 只允许祖先→后代（目标层级 > 当前层级）的 await，同辈地图会被拒绝抛 `InvalidOperationException`；因此也不能靠它把选门串行到城镇 loop。`TownPortal.DoorObject` 的占用标记和 `Door.Destroy` 里的同步释放同样需要跨地图读写，违背 Actor 原则，一并去掉。

**修复（本次）**：

- 选门改为按槽位对齐：`Player.getDoorSlot()` = 有队伍取 `Team.GetMemberSlot(Id)`（0..5），无队伍为 0；`MapleMap.GetDoorPortalBySlot(slot)` 直接取 `portals[0x80 + slot]`（`pt=6` 按模板顺序编号，已验证 Map.wz 中 `pt=6` 节点下标严格递增且每张城镇 6 个）。`Door.TryCreateDoor` 不再 `await townMap.CommandLoop.Register`，直接 `townMap.GetDoorPortalBySlot(chr.getDoorSlot())`，与客户端 `GetTownPortalPos(field, slot)` 使用同一落点。
- `MysticDoorPortal` 去掉 `DoorObject` 占用字段；`DoorObject` 构造不再写占用；`Door.Destroy` 去掉同步释放，`RemoveDoorObject` 去掉引用清理；`MapleMap` 删除 `GetEffectiveDoorPortal`，`IMap` 改为 `GetDoorPortalBySlot`。
- `Door.Spawn` 继续通过 `RunOnMap` 把城镇门/区域门分别投递到各自地图的 CommandLoop 执行 `AddMapObject`（`Door.Destroy` 同样通过 `RunOnMap` 投递移除），保证同一地图内的门对象增删都在该地图 loop 上串行。由于选门不再依赖「旧门是否已释放」，即使旧门延迟 3 秒移除、新门与旧门暂时同时存在（两个 DoorObject OID 不同，`RemoveMapObject` 按 OID 移除，不会误删新门），服务端记录的城镇坐标也始终是 `pt=6[slot]`。
- `DoorObject.sendSpawnData`：只有城镇侧（`InTown`）才发 `partyPortal` 与 `spawnPortal`；区域侧只发 `spawnDoor`。`sendDestroyData` 也只在城镇侧发 `partyPortal` 清槽。
- `StatEffect` 时空门分支：先计算 `doorPosition = getGroundBelow(位置)`，再用 `Footholds.FindBelowFoothold(pos)` 与 `Foothold.IsSlopeAt(pos.X)` 判断坡度（端点高度与坡面高度差 `> 42` 拒绝），恢复旧 `canDeployDoor` 的语义（原 `getPointBelow(pos).distance(doorPosition) <= 42` 在平地上也会命中，等于拒绝所有正常施法）；`TryCreateDoor` 改为同步返回，`CancelBuff` 仍放在新门创建成功后、赋值 `applyto.Door` 之前。
- `StatEffect` 的 `applyto.silentPartyUpdate()` 生成时调用已移除：`Door.Spawn` 的 `AddMapObject` 本身已向城镇地图内队友发 `partyPortal`、向区域地图内玩家发 `spawnDoor`，不在当前地图的队友进入城镇时 `sendObjectPlacement` 也会补发 `partyPortal`，后续任意 `PARTY_OPERATION` 的 `AddPartyStatus` 都从服务端 `Door` 实时读取最新门字段，因此生成时不需要额外全量广播。
- 关闭时 `Door.Destroy()` 的 `owner.silentPartyUpdate()` 必须保留：`sendDestroyData` 只发给门所在两张地图内的玩家，其他地图队友（以及已离开区域地图的施法者自己）本地 `PARTYDATA` 仍缓存旧门；与生成时不同，此时城镇门实体已经从地图移除，玩家之后进入城镇时 `sendObjectPlacement` 里没有对应 `DoorObject` 可发 `partyPortal`/`spawnPortal`，不会自动刷新，必须靠 subtype 7 全量 `PARTYDATA` 清掉旧门记录，否则后续收到 `0x43`/`0x25`/队伍包或按上键时会把旧门当仍存在。

### 6.1.1 `0x80` 的含义：`SET_FIELD.spawnPoint` 高位标记与 `pt=6` portal id

`CUserLocal::Init` (**0x949513**) 读取 `CharacterData+0xDD` 的 `spawnPoint` 字节（由 `SET_FIELD` 的 `writeByte(spawnPoint)` 写入）：

```
mov cl, [edi+0DDh]      ; spawnPoint
and cl, 7Fh             ; low7 = 槽位
shr eax, 7              ; highBit = spawnPoint >> 7
test eax, eax
jnz loc_9495AE          ; 高位非 0：跳过普通 portal，走时空门出生分支
```

- 普通出生点：`highBit == 0 && low7 < portalCount`，`0x949599` 取普通 portal 的 X/Y。
- 时空门分支（`loc_9495AE`）：`low7 < 6` 时调用 `sub_A3F9DC(ctx, slot)` 取 `PARTYDATA.door[slot]`（有队伍）或 `TOWNPORTAL`（无队伍）；`CField+0x154 != 0` 时用 `CField::GetTownPortalPos(field, slot)`（**0x5377FA**），否则用门记录里的 X/Y；槽位/记录无效时随机取普通 portal。
- 之后 `0x949635`：`cmp dword ptr [esi+18h], 0`（`CWvsContext+0x18` 为 `SET_FIELD` 的位置覆盖标志），非 0 则用包内 `X/Y` 覆盖上面的结果并清零标志。`PacketCreator.getWarpToMap(to, 0x80, pos, chr)` 正是写 `spawnPoint=0x80` + `writeBool(true)` + 两个 int，因此按坐标传送时最终落点由包内坐标决定，`0x80` 只负责让客户端走门分支而不报 portal 越界。

因此 `0x80` 是一个**位编码**：`bit7 = 1` 表示门出生分支，低 7 位为队伍槽位；`0x80 + slot`（0x80..0x85）正好同时是「以队伍槽位出生」的 spawnPoint 编码。`PortalFactory` 把 `pt=6` 的 id 从 `0x80` 开始分配、`MapleMap.GetDoorPortalBySlot(slot)` 取 `0x80 + slot`，与这套编码一致。客户端对 `pt=6` 根本不生成 portal 对象、也不会收到门 portal id（`spawnPortal` 无 portalid，`spawnDoor` 用 OID，城镇 `USE_DOOR` 发 memberId），`0x80` 在服务端只是内部 id / 历史 `changeMap(to, portalId)` 可直接当作 spawnPoint 字节使用的约定。`0a707f7d9` 把基址改成 `0x80 + 1` 并把「坐标传送都是 0x80」当成冲突，属于误解（两者不是同一个字段：前者是 `SET_FIELD` 的 spawnPoint 字节，后者仅是服务端 portal 字典的 key），现已恢复 `0x80` 基址并清理旧注释。

`MapleMap.getDoorPortal(int doorid)` 是旧调用入口，同样按 `0x80 + doorid` 查找（`doorid` 即槽位），fallback 到 `portals[0x80]`；当前无调用方。

`DoorObject.warp` 仍使用 `changeMap(LinkDoor.MapModel, LinkDoor.getPosition())` 按坐标传送（`SET_FIELD` 带 `bool true + X/Y` 时 `CUserLocal::Init` 直接用包内坐标），落点即 `TownDoor.getPosition()` = `pt=6[slot]`，与客户端绘制位置一致；不再依赖 `MysticDoorPortal` 的 id 传送到 `portal.getId()`。

### 6.2 队伍变化时的城镇门迁移

城镇侧门的绘制位置由客户端按队伍槽位（`PARTYDATA` 下标 / `pt=6[slot]`）决定，队伍变化会改变槽位（加入从 0 变为新下标；离开/被踢后后续成员下标前移；解散全部回到 0），因此服务端记录的门坐标必须同步迁移，否则客户端画在 `pt=6[新槽位]`，而 `AddPartyStatus` 下发的坐标 / `changeMap` 落点仍是旧槽位。

- `Door` 增加 `Slot` 记录城镇门当前槽位；`Door.Migrate(slot)` 在槽位变化时取 `GetDoorPortalBySlot(slot)` 并调用 `TownDoor.Relocate(portal)` 更新 `TownPortal` 与坐标（区域侧 `AreaDoor` 位置与 OID 不变）；`DoorObject.TownPortal` 改为可更新属性。
- `InvokeTeamUpdateCommand`（频道 loop L1，可等待城镇地图 L2 loop）在发送 `UpdateParty` **之前**：
  1. `MigratePartyDoors`：JOIN/LEAVE/EXPEL 按新 `res.Team.Members` 下标迁移本频道队员的门（离队/被踢者迁移到 0），DISBAND 全部迁移到 0；`MigrateDoor` 通过 `townMap.Send` 在城镇地图 loop 上执行迁移；
  2. `ClearOldTownDoors`：只对**当前位于某个门所在城镇地图内**的相关玩家（`res.Team.Members` 在线队员 + `targetPlayer`）清空客户端旧门——发 `removeDoor(0, true)` 清 `TOWNPORTAL`（0x43 `NONE,NONE`），并对 slot 0..5 逐个发 `partyPortal(slot, NONE, NONE, (0,0))` 清 `PARTYDATA` 6 个门槽位及其图层（`forceRemove=1`）。`UpdateParty` 的 `PARTYDATA` 刷新 `forceRemove=0`，不会移除当前地图里已存在的旧槽位画布，所以必须先清；不在门所在城镇地图的玩家没有该地图的门图层，`UpdateParty` 会覆盖其 `PARTYDATA`，进入城镇时现存 `DoorObject` 的 `sendObjectPlacement` → `sendSpawnData` 也会再次下发，无需提前清理。
- 随后发送的 `UpdateParty`（`AddPartyStatus` 读取迁移后的 `TownDoor.getPosition()`）按新槽位重新填充 `PARTYDATA` 并绘制；LEAVE/EXPEL/DISBAND 后再向离开者/全体成员发 `spawnPortal`（`RestoreTownPortal`），让客户端无队伍分支的 `TOWNPORTAL` 指向当前门，在 slot 0 重绘。
- 迁移必须在 `UpdateParty` / `RestoreTownPortal` 之前完成：这两者只负责把服务端当前 `Door` 状态序列化下发，不会修改 `Door.Slot` / `TownDoor` 落点；若不迁移，客户端按新槽位绘制，`AddPartyStatus` 坐标与 `changeMap` 落点仍停留在旧槽位。
