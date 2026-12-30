# CalcDamage::PDamage / MDamage 中 BERSERK_FURY（Power Explosion）的取值分析

> IDA 数据库: Angel.idb（模块 `Angel.exe`，base 0x400000，v83 客户端）

## 1. 结论

- `Beginner.POWER_EXPLOSION`（1011，含 Noblesse/Legend/Evan 的 10001011 / 20001011 / 20011011）对应的状态是
  `BuffStat.BERSERK_FURY`（掩码 bit 59），客户端从**本地 GiveBuff 包的 value（Decode2）**读取。
- 客户端 `CalcDamage::PDamage`（物理伤害）把该值当作**伤害倍率的百分比**使用：

  ```
  最终伤害 = 伤害 * value * 0.01
  ```

  因此 +100% 增伤（总倍率 200%）必须传 **200**。
- 客户端 `CalcDamage::MDamage`（魔法伤害）**不读取数值大小**，只判断该值是否非零：非零则伤害直接翻倍。
  传 200 同样满足。
- WZ 中 0001011 / 10001011 / 20001011 的 `<int name="x" value="-3"/>` **不是**要传给客户端的 value：
  - 传 `-3`：`damage * (-3) * 0.01` 为负，最后被钳制到最小 1，物理攻击每段伤害恒为 1；
  - 原代码传 `1`：`damage * 1 * 0.01`，物理伤害只剩 1%（小于等于 100 时被钳到 1），同样是错的（魔法伤害碰巧翻倍）。
- 该结论仅在 `Angel.exe` 上经 IDA 验证；WZ 的 `x=-3` 在官方服务端如何被使用无法从客户端得到证实（见第 5 节）。

## 2. BERSERK_FURY 在包与 SecondaryStat 中的位置（IDA 已验证）

### 2.1 掩码与状态值

| 项 | 地址 | 说明 |
|----|------|------|
| 掩码生成 `sub_791124` | 0x791124 | `sub_873B8C(_, 59)` → bit 59，存入 `dword_BEFC30` |
| 本地解码 `sub_781D0E`（DecodeForLocal）中该分支 | 0x7852ba | `UINT128 & dword_BEFC30` 命中后：Decode2 → value，Decode4 → 来源技能 ID，Decode4 → 时间偏移（0x7852dc / 0x7852ed / 0x785300） |
| value 写入函数 `sub_78761C` | 0x78761C | 写入 `SecondaryStat + 0x800`（`_ZtlSecureTear` 的 key 在 `+0x7F8`） |
| 技能 ID 写入函数 `sub_78763A` | 0x78763A | 写入 `SecondaryStat + 0x80C` |
| 时间写入函数 `sub_787658` | 0x787658 | 写入 `SecondaryStat + 0x818` |
| 下一个状态 DIVINE_BODY 的 value 函数 `sub_787676` | 0x787676 | 写入 `SecondaryStat + 0x824`，与上一组相差 0x24，验证了 BERSERK_FURY 确实是 `+0x800` |

远程包 `sub_788156`（EncodeForRemote）只在掩码里置 bit 59（0x78879d 检查 `dword_BEFC30`），
不写数值；只有本地包（自己用的 buff）携带 Decode2 的 value，所以该值影响的是**本机玩家**的伤害计算。

### 2.2 客户端读取该值的全部位置

对 `.text` 扫描立即数 `+0x7F8` / `+0x800` 以及对 `_ZtlSecureFuse<long>` 的调用，排除
`SecondaryStat::Clear`（0x77d5c0）、解码/编码（0x78761C / 0x781D0E / 0x788156）、
buff 图标创建（`sub_93E344`，只查是否存在），真正消费数值的只有两处：

| 函数 | 函数范围 | 读取片段地址 |
|------|---------|-------------|
| `?PDamage@CalcDamage@@...` | 0x78df87 ~ 0x790610 | 0x79053b ~ 0x790574 |
| `?MDamage@CalcDamage@@...` | 0x791617 ~ 0x791fbc | 0x791f26 ~ 0x791f55 |

## 3. PDamage（物理）的反汇编

`SecondaryStat*` 放在 `ebx`（`[ebp+arg_8]`）。每段伤害在 `[ebp+var_20]` 中累乘各种倍率，0x79053b 处：

```asm
0x79053b  push    dword ptr [ebx+800h]    ; secure value
0x790541  lea     edi, [ebx+800h]
0x790547  add     ebx, 7F8h               ; secure key 地址
0x79054d  push    ebx
0x79054e  call    _ZtlSecureFuse<long>    ; eax = 明文 value
0x790553  test    eax, eax
0x790557  jz      0x790575                ; 0 则跳过
0x790559  push    dword ptr [edi]         ; 再取一次明文 value
0x79055b  push    ebx
0x79055c  call    _ZtlSecureFuse<long>
0x790561  mov     [ebp+var_C+4], eax
0x790564  fild    dword ptr [ebp+var_C+4]
0x790569  fmul    [ebp+var_20]            ; damage *= value
0x79056c  fmul    dbl_AF14F0              ; * 0.01（dbl_AF14F0 = 0.01）
0x790572  fstp    [ebp+var_20]
```

随后 0x790575 ~ 0x79059e：`max(var_20, 1.0)`，再 `min(..., 199999.0)`（`dbl_AFE8A0 = 199999.0`），
`__ftol` 后写入每段伤害输出数组。也就是说 `var_20` 就是最终的每段伤害值，钳制区间是经典的 [1, 199999]。

百分比约定可由同函数中 Wind Walk 分支佐证（0x790315 ~ 0x790373）：
读取 `SecondaryStat + 0xA54/0xA5C`（WIND_WALK，`sub_787B44` 写入 `+0xA5C`）非零时，
取技能 13101006 的等级数据 `+0xD0`（对应 WZ `damage`，1 级为 103）并同样 `* 0.01` 乘到 `var_20`。

## 4. MDamage（魔法）的反汇编

```asm
0x791f26  push    dword ptr [ebx+800h]
0x791f32  add     ebx, 7F8h
0x791f38  push    ebx
0x791f45  call    _ZtlSecureFuse<long>
0x791f4a  test    eax, eax
0x791f4e  jz      0x791F58
0x791f50  fld     [ebp+var_C]
0x791f53  fadd    st, st                    ; * 2
0x791f55  fstp    [ebp+var_C]
```

只看非零、忽略具体数值，结果为固定 ×2（+100%）。同样在 0x791f7a ~ 0x791f9e 被钳制到 [1, 199999]。

## 5. 客户端验证 vs 未证实

- **已证实（客户端）**：
  - BERSERK_FURY 的包布局：掩码 bit 59；本地包 value 为 Decode2；远程包只置位不写值。
  - 存储位置 `SecondaryStat + 0x800`（secure key `+0x7F8`）。
  - PDamage 中 `damage *= value * 0.01`，负值/过小值最终被钳为 1。
  - MDamage 中非零即 ×2。
- **未证实**：
  - WZ `x=-3` 的来源与官方服务端语义；客户端二进制中未发现读取该 skill 的 `x` 参与 BERSERK_FURY 计算的路径
    （PDamage/MDamage 只读 SecondaryStat 的值）。
  - 其他未调用 `CalcDamage` 的辅助界面是否展示该值（扫描未发现更多数值消费者）。
  - 服务端是否另有客户端不参与的真实伤害校验逻辑，不在本次客户端分析范围内。

## 6. 对应服务端代码与修改

- `src/Application.Core/Server/StatEffect.cs`（`Beginner/Noblesse/Legend/Evan.POWER_EXPLOSION` 分支）：
  `statups[BuffStat.BERSERK_FURY]` 由 `1` 改为 `200`，并注释说明客户端按 `value * 0.01` 计算。
- 未按 WZ 的 `x=-3` 传值。
- 相关文档：[CWvsContext_OnTemporaryStatSet_分析.md](CWvsContext_OnTemporaryStatSet_分析.md)（bit 59 掩码与本地解码顺序）、[SecondaryStat_BuffValue传值审计.md](SecondaryStat_BuffValue传值审计.md)（其余 Buff 传值审计）。
