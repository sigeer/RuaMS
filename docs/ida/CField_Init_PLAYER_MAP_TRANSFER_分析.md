# CField::Init 与客户端 `0xCF`（`PLAYER_MAP_TRANSFER`）发包时机分析

> IDB：`D:\walker\code\`Angel\`Angel.idb`（输入文件 `C:\Users\Admin\Desktop\v83 Server\`Angel.exe`，IDA Pro 8.3，模块 `` `Angel.exe ``，ImageBase `0x400000`，v83）
> 服务端：`src/Application.Shared/Net/RecvOpcode.cs:211`（`PLAYER_MAP_TRANSFER = 0xCF`）、
> `src/Application.Core/Channel/Net/ChannelPacketProcessor.cs:196`、
> `src/Application.Core/Channel/Net/Handlers/PlayerMapTransitionHandler.cs`、
> `src/Application.Core/Game/Players/Map.cs:189-230`、
> `src/Application.Core/Game/Players/World.cs:8`
> 相关文档：`docs/ida/portal_pt_类型_客户端行为_分析.md`（§4.3 末尾提到 `0xCF` 是服务端→客户端的 `OnTeleport`，方向相反，不是本文这个包）

---

## 1. 结论速览

客户端**只有一处**发送 `0xCF`：

- 发包函数 `sub_529489`（**0x529489**）：
  ```c
  COutPacket::COutPacket(207);          // 0xCF
  CClientSocket::SendPacket(dword_BE7914, pkt);
  ```
  **裸包，opcode 后没有任何 payload**。
- 唯一调用者：`CField::Init`（**0x529269**，vtable `off_AF44B8` 槽 `+4`）在 **0x529453** 调用它。

**发送时机 / 条件：**

1. 客户端收到服务端下发的 `SET_FIELD`（`0x7D`）后，`CStage::OnSetField`（**0x776020**）按 WZ `fieldType` 用 `CField::FieldFactory`（**0x527913**）新建一个 `CField`（或 `CField_*` 子类），再调用 `set_stage`（**0x777347**）；
2. `set_stage` 把新 field 设为当前 `dword_BEDED4`（`get_field()` 返回的全局），并在 **0x7774b3** 通过虚表槽 `+4` 调用该 field 的 `Init`（即 `CField::Init` 或其子类重写；子类重写都会调回基类 `CField::Init`）；
3. `CField::Init` 在**初始化接近尾声**时判断 `TSingleton<CUserLocal>::ms_pInstance != null`，为真就调用 `sub_529489` 发出 `0xCF`。

因此：**每当客户端完成一次地图（Field）初始化，就发一个空的 `0xCF`**。具体包括初次进入游戏的首张地图、任何 portal / 传送 / 死亡复活 / 脚本传送 / 跨频道迁移等只要服务端用 `SET_FIELD` 切换地图的路径；**不是**客户端主动点换图请求时立刻发，而是等服务端回 `SET_FIELD`、新地图初始化完毕后才发。

不会发送的情况：登录界面（`CLogin`）、商城（`COnSetCashShop` 的 `CCashShop`）、ITC/MTS（`COnSetITC` 的 `CITC`）、以及 `set_stage(null / CInterStage)` 这类清理/过渡 stage——它们都不经过 `CField::Init`。

---

## 2. 发包函数与 opcode 定位

### 2.1 取号方法

沿用 `RecvOpcode未定义数据包_客户端发包定位.md` §2 的方法：

- 扫 `??0COutPacket@@QAE@J@Z`（`0x6ec9ce`）、`?Init@COutPacket@@QAEXJ@Z`（`0x6ecaa9`）、
  `?Init@COutPacket@@QAEXJHH@Z`（`0x6ecacb`）三个构造/Init 的 417 个 xref 所属函数，
  在调用前 15 条指令内找立即数 `0xCF`；
- 全客户端**仅命中一处**：`0x529496: push 0CFh`，位于 `sub_529489`，对应 `0x52949e` 的 `COutPacket::COutPacket(207)`。

### 2.2 `sub_529489`（0x529489）反编译

```c
int sub_529489()
{
  char pkt[4];  // COutPacket
  ...
  COutPacket::COutPacket(207);                   // 0x52949e
  v3 = 0;
  CClientSocket::SendPacket(dword_BE7914, pkt);  // 0x5294b1
  ...
  ZArray<unsigned char>::RemoveAll(&pkt[4]);
  return ...;
}
```

- 发送 socket 是全局 `dword_BE7914`（与其它 `CClientSocket::SendPacket` 调用点一致）。
- 发送后没有 `Encode1/Encode2/Encode4/EncodeStr/EncodeBuffer`，**payload 长度为 0**。
- 反汇编 `0x529489`–`0x5294c2` 也确认：构造后只有 `and [ebp-4], 0`、`push`、`call SendPacket`、释放缓冲区，没有任何 `Encode*` 调用。
- 该函数无参、不读全局条件，不接收调用方传进来的字段。

---

## 3. 调用者：`CField::Init`（0x529269）

### 3.1 调用点

`sub_529489` 只有一个 xref（`0x529453`），位于 `CField::Init` 尾部：

```c
  CField::UpdateQuestLayer(this);            // 0x52943d
  sub_537FDA(this);                          // 0x529444（建地图特效层：Canvas + IWzGr2DLayer，资源 SP_3655 Effect/MapEffImg/ViewRange）
  if ( TSingleton<CUserLocal>::ms_pInstance ) // 0x529449–0x529451
    sub_529489();                             // 0x529453  <-- 发 0xCF
  ... 清理局部变量 ...
```

`CField::Init` 的虚表（`off_AF44B8`）开头：

| 槽偏移 | 函数 |
|---|---|
| `+0x00` | `?Update@CField@@UAEXXZ`（0x531b8d） |
| `+0x04` | `?Init@CField@@UAEXPAX@Z`（0x529269） |
| `+0x08` | `?Close@CField@@UAEXXZ`（0x5294ce） |
| `+0x0C` | `?LoadMap@CMapLoadable@@UAEXXZ`（0x639b3d） |
| `+0x10` | `?LoadMap@CField@@UAEXK@Z`（0x529bb4） |

所以 `set_stage` 里的 `(*(*dword_BEDED4 + 4))(dword_BEDED4, arg)` 调到的就是 `Init`。

### 3.2 `CField::Init` 里发 `0xCF` 前后的顺序

从 `0x529269` 反编译按执行顺序摘出与判定相关的部分：

1. `CMapLoadable::Init(a2)`（初始化物理/地形基准）；
2. 记录 field 参数：`this[308] = *(a2+8)`（fieldType 之类）、地图 id / 副本信息等；
3. 调虚函数 `(*(*this+16))(this, mapId)`（地图专属初始化）；
4. `CWvsContext::OnEnterField(...)`；
5. `CUserPool::CreateLocalUser(...)`（`0x5293be`，新建本地玩家 `CUserLocal`）；
6. `dword_BED760 = 0;`、`CWvsContext::ValidateStat(...)`、`CField::ApplyUserLook(this, ...)`；
7. 如果有 fade 条件，创建 `CUIFadeYesNo`；
8. `CField::UpdateQuestLayer(this)`（0x52943d）；
9. `sub_537FDA(this)`（0x529444，创建地图特效/ViewRange 画布层）；
10. **`if (CUserLocal::ms_pInstance) sub_529489();`（0x529449–0x529453）**；
11. 释放临时对象、返回。

### 3.3 `ms_pInstance` 守卫实际上为何恒成立

- `CUserLocal` 构造函数 `??0CUserLocal@@QAE@K@Z`（0x948ba2 起）在 **0x948bd7** 写入：
  `mov ?ms_pInstance@?$TSingleton@VCUserLocal@@@@1PAVCUserLocal@@A, ecx`
- 同一个 `CField::Init` 在第 5 步就调用了 `CUserPool::CreateLocalUser`（`0x971658`），其内部：
  ```c
  v6 = ZAllocEx<ZAllocAnonSelector>::Alloc(12928);
  if (v6) v7 = CUserLocal::CUserLocal(v6, v5, *a3);   // 0x9716ae -> 0x948bd7 写 ms_pInstance
  sub_9732FE(v7);
  result = CUserLocal::Init(this[2]);
  ```
- 即：在走到第 10 步判断前，本次 `Init` 已经创建并登记了新的 `CUserLocal`，`ms_pInstance` 非空，因此**正常地图初始化几乎总是会发出 `0xCF`**。守卫只是防御 `Init` 被极端路径提前调用时本地玩家尚未建立的空指针。

### 3.4 子类重写

指向 `CField::Init` 的 15 个代码 xref 全是各 `CField_*` 子类的 `Init` 重写（例如 `CField_Battlefield::Init` 0x545b13、`CField_Coconut::Init` 0x548b77、`CField_GuildBoss::Init` 0x5587b3、`CField_LimitedView::Init` 0x55b752、`CField_Massacre::Init` 0x55f33f、`CField_PartyRaid::Init` 0x56bd3c、`CField_PartyRaidBoss::Init` 0x56c9b7、`CField_PartyRaidResult::Init` 0x56d9e9，以及 `sub_54DB7A`、`sub_55091B`、`sub_554005`、`sub_5614D6`、`sub_564A6B`、`sub_569119`、`sub_574906` 等未命名子类），它们都会调用基类 `CField::Init`。

因此**所有 fieldType 的地图**（普通地图与活动/副本子类）都会在基类 `Init` 里发 `0xCF`，与具体地图类型无关。

---

## 4. 完整触发链：从服务端 `SET_FIELD` 到发出 `0xCF`

### 4.1 `CStage::OnSetField`（0x776020）

`0x776020` 反编译关键路径：

1. `CInPacket::Decode4` 读地图 id（记入 `CWvsContext + 8280`，与旧地图不同则置 `+3083=1`）；
2. 继续解 `Decode1/Decode1/Decode2/...`（生成点等字段）；
3. 根据 `Decode1` 标志 `v102` 决定是否 `Decode4×3` 更新随机种子、`CharacterData::Decode`；否则走另一分支从 `CWvsContext::GetCharacterData` 取当前角色并解坐标/朝向等；
4. 准备 `Init` 参数 `v90` 等（含角色数据引用、fieldType/种子、时间等）；
5. **0x7762e1 调 `CField::FieldFactory(mapId)`**：
   - `FieldFactory`（0x527913）读 WZ `fieldType`（StringPool `SP_1728_FIELDTYPE`），按 `fieldType` 构造对应 `CField_*` 或基类 `CField`；
   - 返回值 `ZRef<CField>` 的第 2 个字是 `CField*`，在 `0x7762ed` 取出；
6. **0x7762f9 调 `set_stage(newField, &initParam)`**；
7. 该调用返回后，`OnSetField` 还有后续逻辑（例如 `0x7763ce` 条件满足时发 `0x80` 的 `Encode1(17)+Encode1(12)` 包），**这些都在 `0xCF` 之后**。

### 4.2 `set_stage`（0x777347）里的虚调用

```
0x7774a3  call sub_7775C6            ; 把旧 stage/field 存进 dword_BEDED0，并改写 dword_BEDED4 = 新 field*
0x7774a8  mov  ecx, dword_BEDED4     ; CField*
0x7774ae  push [ebp+arg_4]           ; Init 参数 (v90)
0x7774b1  mov  eax, [ecx]            ; vtable
0x7774b3  call dword ptr [eax+4]     ; -> CField::Init / 子类重写 -> 基类 Init -> sub_529489
```

- `dword_BEDED4` 就是 `?get_field@@YAPAVCField@@XZ`（0x437a0c）返回的当前 field 全局；`sub_7775C6(&dword_BEDED0, a1)` 写的是 `dword_BEDED0+4 = dword_BEDED4`。
- `set_stage` 开头还会先释放旧 `dword_BEDED4`（调旧对象虚析构），所以旧图关闭后再 `Init` 新图。

### 4.3 其它调用 `set_stage` 的路径均不触发 `0xCF`

`set_stage` 的全部 xref 中，只有 `0x7762f9`（`OnSetField` 第二个 set_stage）传入的是 `CField*`：

| 调用点 | 传入对象 | 是否 `CField::Init` |
|---|---|---|
| `CStage::OnSetField` 0x776298 | `CInterStage` 或 `null`（清理旧舞台） | 否 |
| **`CStage::OnSetField` 0x7762f9** | **新建的 `CField`（FieldFactory 返回值）** | **是 → 发 `0xCF`** |
| `CStage::OnSetCashShop` 0x776ae1 / 0x776b23 | `CInterStage` / `CCashShop` | 否 |
| `CStage::OnSetITC` 0x77755c / 0x77758d | `CInterStage` / `CITC` | 否 |
| `CClientSocket::OnMigrateCommand` 0x496771 | `CInterStage`（迁移前清场） | 否 |
| `CCashShop::SendTransferFieldPacket` 0x47c15b | `CInterStage` | 否 |
| `CITC::SendTransferFieldPacket` 0x59ef7e | `CInterStage` | 否 |
| `CLogo::LogoEnd` 0x62eee5 | `CLogo` | 否 |
| `CWvsContext::ReturnToTitle` 0xa246ab | `CLogin` | 否 |
| `CWvsContext::UI_Menu` 0xa06802 | `CInterStage` / `null` | 否 |
| `CWvsApp::CleanUp` 0x9f69d8 | 旧 stage 清理（`dword_BEDED4` 非空时） | 否（此时 dword_BEDED4 是 CField，但这里的清理逻辑需另验；不影响发包结论，因为发包只在 Init） |

所以：**只要是 `SET_FIELD` 驱动的普通地图切换**（包括服务端在登录/换频道/进图时发的 `SET_FIELD`）→ `OnSetField` → `FieldFactory` → `set_stage` → `CField::Init` → `0xCF`；
而进入商城/ITC、回登录、切频道前的 `OnMigrateCommand` 清场等都不经过 `CField::Init`，不会发 `0xCF`。

---

## 5. 包结构（C→S）

| 顺序 | 编码 | 值 | 说明 |
|---|---|---|---|
| 1 | `Encode2`（opcode header，由 `SendPacket` 前加） | `0x00CF` | 小端 `CF 00` |
| — | 无 | — | payload 空（`COutPacket` 构造后无任何 `Encode*`） |

`CClientSocket::ProcessPacket` 收包分发里 `0xCF` 属于到 `CWvsContext::OnPacket` 的区间；本包是**反向**客户端发出的同号包，服务端 `RecvOpcode.PLAYER_MAP_TRANSFER = 0xCF`。

---

## 6. 与服务端的对应关系

- 服务端 `RecvOpcode.PLAYER_MAP_TRANSFER = 0xCF`（`RecvOpcode.cs:211`），注册在 `ChannelPacketProcessor.cs:196` → `PlayerMapTransitionHandler`。
- `PlayerMapTransitionHandler.HandlePacket` **不读任何 payload**，只调用 `chr.setMapTransitionComplete()`（`Map.cs:227`），把 `mapTransitioning` 置回 `false`；这也是与客户端空包完全对得上的。
- 服务端 `mapTransitioning` 的语义（`World.cs` / `Map.cs`）：
  - 角色创建时初始为 `true`（`World.cs:8`）；
  - `changeMapInternal` 先检查 `if (mapTransitioning) return;`，并把 `mapTransitioning` 置为 `true` 后才发 `getWarpToMap`（`SET_FIELD`）；
  - 只有在收到 `0xCF` 后才置 `false`；
  - 期间 `ChangeMapHandler`、`ChangeMapSpecialHandler`、`DoorHandler`、`MoveLifeHandler`、`NPCAnimationHandler` 等都会因为 `isChangingMaps()` 拒绝处理并返回 `enableActions`。
- 因此客户端发 `0xCF` 的时机（**`CField::Init` 末尾**）正好就是服务端等待的“客户端已加载完新地图”的确认：
  - 客户端不是收到 `SET_FIELD` 立刻发，而是在新建 field、初始化本地玩家、地图图层、任务层、特效层之后、`CField::Init` 返回前发；
  - 同一帧内 `OnSetField` 后续的包（例如 `0x80`）会在 `0xCF` **之后**发出，因此服务端收到 `0xCF` 时至少地图初始化已完成；
  - 客户端主动发 `0x26`/`0x64`/`0x65` 请求换图时**不会**发 `0xCF`，必须等服务端回 `SET_FIELD`。

---

## 7. 客户端已验证 / 仍待确认

**已验证（反编译 + 反汇编双确认）**

- `0xCF` 唯一发送点：`sub_529489`，`0x529496 push 0CFh` → `COutPacket(207)` → `SendPacket(dword_BE7914, pkt)`，无 payload。
- 唯一调用者：`CField::Init` 在 `0x529453` 调用；前一条为 `test/jz` 的 `TSingleton<CUserLocal>::ms_pInstance` 判空。
- `CField` 虚表 `off_AF44B8` 槽 `+4` = `CField::Init`（0x529269），`set_stage` 在 `0x7774b3` 通过 `[vtable+4]` 调用 `Init`。
- `CStage::OnSetField` 在 `0x7762e1` 调 `CField::FieldFactory`，在 `0x7762f9` 把新建 field 交给 `set_stage`；`set_stage` 通过 `sub_7775C6` 写入 `dword_BEDED4` 后再调 `Init`。
- `CUserLocal::CUserLocal` 在 `0x948bd7` 写 `ms_pInstance`；`CUserPool::CreateLocalUser` 在 `CField::Init` 第 5 步（`0x5293be`）被调用并构造 `CUserLocal`，因此第 10 步判空正常情况下必过。
- 其它 `set_stage` 调用点（商城/ITC/登录/迁移清场）传入的不是 `CField`，不会走 `CField::Init`。

**未完全确认**

- `CWvsApp::CleanUp`（`0x9f69d8`）中 `dword_BEDED4` 非空时调用 `set_stage` 的实参未逐条展开；不过即便它触发某个清理方法，`0xCF` 只存在于 `CField::Init` 且已扫描全部 `COutPacket` 构造点，确认没有第二条发送路径。
- 没有运行时抓包验证“进入商城/ITC 时客户端是否也会因内部重建 field 而发 `0xCF`”；本结论按 `OnSetCashShop` / `OnSetITC` 不经过 `CField::Init` 推导。
- `CField::Init` 第 10 步的判空条件在极端路径（例如 `CreateLocalUser` 失败/返回空）下是否会为假，仅从静态反编译看 `CreateLocalUser` 无条件构造 `CUserLocal`，未做运行时验证。

---

## 8. 本次改动

- 新增本文档 `docs/ida/CField_Init_PLAYER_MAP_TRANSFER_分析.md`（`docs/ida/` 按约定不加入 `RuaMS.slnx`）。
- 在 `docs/ida/portal_pt_类型_客户端行为_分析.md` §4.3 末尾补充交叉引用：同号 `0xCF` 在 C→S 方向是客户端 `CField::Init` 结束时的空确认包，与 S→C `Teleport` 方向不同。
- **未修改任何 `src/` 代码**：服务端 `PlayerMapTransitionHandler` 已按空包处理，与客户端行为一致。
