# 03 — `Netcode` 状态同步与二进制序列化引擎规范

《星露谷物语》的多人状态（农夫、地图、队伍、世界全局状态）全部构建在内置的 `Netcode` 响应式状态树之上。任何独立服务器实现若要与原版客户端互通，必须严格遵守本篇定义的字节级序列化规则、字段注册顺序与向量时钟冲突裁决逻辑。

---

## 1. `NetClock` 与 `NetVersion`（向量时钟与冲突裁决）

### 1.1 `NetClock` 结构
- `netVersion`：当前节点已知的向量时钟（`NetVersion`）。
- `LocalId`：当前 peer 在向量中的下标（主机通常为 `0`，连接包下发分配的新下标）。
- `InterpolationTicks`：接收端应用远端更新时的插值延迟 tick 数（默认在线 `15`，本地分屏 `4`，世界状态强制 `0`）。
- `blanks`：已断开 peer ID 的复用位表（`RemovePeer(id)` 仅标记复用，不收缩向量也不清零旧计数）。

### 1.2 `NetVersion` 线缆编码（`1 + 4 × N` 字节）

| 偏移 | 类型 | 含义 |
| --- | --- | --- |
| `0` | `uint8` (`byte`) | 向量长度 `N`（最多 255 个槽位） |
| `1 .. 4N` | `uint32[N]` (LE) | 按索引 `0 .. N-1` 顺序存放各 peer 的单调递增 tick 值 |

### 1.3 比较与冲突裁决规则
所有比较均对 `i = 0 .. max(len(a), len(b)) - 1` 执行，越界槽位视作 `0`：
- **`Merge(other)`**：逐槽位取 `max(this[i], other[i])`。
- **`IsPriorityOver(other)`**：从 `i = 0`（主机优先）向高索引做字典序比较；首个不等槽位 `a[i] > b[i]` 返回 `true`，`a[i] < b[i]` 返回 `false`；**完全相等时返回 `true`**（语义为字典序 `>=`）。
- **`IsSimultaneousWith(other)`**：所有槽位均相等。
- **`IsPrecededBy(other)`**：所有槽位均满足 `a[i] >= b[i]`。
- **`IsFollowedBy(other)`**：所有槽位均严格满足 `a[i] < b[i]`。
- **`IsIndependent(other)`**：以上三者均为 `false`（注：因 `IsFollowedBy` 为严格 `<`，部分槽位相等、部分槽位 `<` 的情况也会被归类为 `IsIndependent`）。

---

## 2. `BinaryReaderWriterExtensions` 公共编解码原语

| 方法 | 精确线缆布局 |
| --- | --- |
| `WriteSkippable` / `ReadSkippable` | `[uint32 payloadLen (4B LE)][byte[payloadLen]]`；读取结束校验未越界并强制 seek 到块尾 |
| `Write7BitEncoded` / `Read7BitEncoded` | 无符号 LEB128 变长 `uint32`（每字节低 7 位有效，MSB `0x80` 继续） |
| `WriteBitArray` / `ReadBitArray` | `[7-bit uint: bitCount][byte[(bitCount + 7) / 8]]`（LSB-first，索引 `i` 对应字节 `i/8` 的 bit `i%8`） |
| `WriteGuid` / `ReadGuid` | 固定 `16 B`（.NET `Guid.ToByteArray()` 混合端序） |
| `WriteVector2` / `ReadVector2` | `float X (4B LE) + float Y (4B LE)` = `8 B` |
| `WritePoint` / `ReadPoint` | `int32 X (4B LE) + int32 Y (4B LE)` = `8 B` |
| `WriteRectangle` / `ReadRectangle` | `int32 X, Y, Width, Height` = `16 B` |
| `WriteColor` / `ReadColor` | `uint32 PackedValue (4B LE)`（小端字节序内存为 R, G, B, A） |
| `WriteEnum` / `ReadEnum<T>` | `int16 (2B LE)` |
| `.NET string` | `7-bit uint byteLen + UTF-8 bytes`（`BinaryWriter` 原生行为） |

---

## 3. `NetFields` 注册顺序与 Delta / Full 编码

> **关键约束**：`NetFields` 在线缆上**不传输任何字段名或字段 ID**。服务端与客户端的每个对象（如 `Farmer` 共 **158** 个顶级项、`GameLocation` 共 **44** 个、`NetWorldState` 共 **56** 个、`FarmerTeam` 共 **77** 个）必须以 **100% 相同的数量和顺序**调用 `AddField`。任意偏差都会导致位图校验异常或流错位。

### 3.1 Delta 编码（`Write` / `Read`）
```text
[BitArray: dirtyFlags]             // 7-bit count + ceil(count/8) bytes, LSB-first
for i in 0 .. count-1:
    if dirtyFlags[i]:
        fields[i].Write(writer)    // 仅写出脏字段
```
读取时严格校验 `fields.Count == dirtyFlags.Length`，不匹配直接抛 `InvalidOperationException`。

### 3.2 Full 编码（`WriteFull` / `ReadFull`）
```text
for i in 0 .. count-1:
    fields[i].WriteFull(writer)    // 无长度前缀、无位图，按注册顺序全部写出
```

### 3.3 脏传播与聚合
- 每个 `AbstractNetSerializable` 维护 `dirtyTick`（未脏时为 `uint.MaxValue`）和 `DeltaAggregateTicks`（用于节流，如 `NetPosition` 会设置为 `(ushort)(InterpolationTicks * 0.8f)`）。
- 子节点变脏时向上传播 `min(dirtyTick)` 并记录 `ChangeVersion = Root.Clock.netVersion`；`MarkClean()` 向下传播恢复 `uint.MaxValue` 并调用 `CleanImpl()`。

---

## 4. 基础网络字段类型（15 种）

> **重要规律**：除 `NetIntDelta` 外，其余 **14 种**基础类型的 Delta 与 Full 线缆格式完全相同。即使接收端因 `version.IsPriorityOver(ChangeVersion)` 为 `false` 丢弃新值，依然必须完整消费对应字节并执行 `ChangeVersion.Merge(version)`。

| 类型 | Delta 线缆格式 | Full 线缆格式 | 版本裁决 | 特殊行为 / 插值公式 |
| --- | --- | --- | :---: | --- |
| `NetInt` | `int32` (4B) | 同 Delta | 是 | 线性插值：`start + (int)((end - start) * factor)` |
| `NetIntDelta` | `int32` (4B)：`targetValue - networkValue` | `int32` (4B)：`targetValue` | **否** | 默认无插值；接收 Delta 时直接累加到 `networkValue` 与 `targetValue` 并按 `Minimum`/`Maximum` 钳制 |
| `NetString` | `[bool nonNull (1B)]` + (若 true) `[string]` | 同 Delta | 是 | 读取后先过 `FilterStringEvent` 再裁决版本 |
| `NetEnum<T>` | `int16` (2B) | 同 Delta | 是 | 无插值，不支持快捷写入 |
| `NetNullableEnum<T>` | `[bool hasValue (1B)]` + (若 true) `[int16]` | 同 Delta | 是 | 无插值 |
| `NetVector2` | `float X (4B) + float Y (4B)` = 8B | 同 Delta | 是 | 距离 `>= 320f` 直接瞬移；支持曼哈顿折线插值（`AxisAlignedMovement`）与速度外推（`ExtrapolationSpeed`） |
| `NetColor` | `uint32 PackedValue` (4B) | 同 Delta | 是 | 无插值 |
| `NetPoint` | `int32 X (4B) + int32 Y (4B)` = 8B | 同 Delta | 是 | X/Y 各自整数线性插值 |
| `NetRectangle` | `int32 X, Y, Width, Height` = 16B | 同 Delta | 是 | 无插值 |
| `NetGuid` | `Guid` (16B) | 同 Delta | 是 | 无插值 |
| `NetBool` | `bool` (1B) | 同 Delta | 是 | 无插值 |
| `NetByte` | `byte` (1B) | 同 Delta | 是 | 无插值 |
| `NetDouble` | `double` (8B) | 同 Delta | 是 | 双精度线性插值 |
| `NetFloat` | `float` (4B) | 同 Delta | 是 | 单精度线性插值 |
| `NetLong` | `int64` (8B) | 同 Delta | 是 | 插值经 **`float` 中转**（大数值存在精度损失） |

**插值与事件触发**：大多数基础字段默认 `InterpolationWait = true, InterpolationEnabled = false`；在等待期间保留旧值并先触发 `fieldChangeEvent`，插值完成时才将 `value` 切换到 `targetValue` 并触发 `fieldChangeVisibleEvent`。

---

## 5. 多态引用编码（`NetRef` / `NetRefBase` / `NetRefTypes`）

### 5.1 类型名编码（`NetRefTypes`）
- **无哈希、无数字 ID 表、无缩写**：直接以 `BinaryWriter.Write(string)` 写出 **`type.FullName`**（UTF-8）。
- `null` 值写出空字符串 `""`（单字节 `0x00`）。
- 泛型类型采用递归编码：先写开放泛型定义 `FullName`，再按泛型参数顺序递归调用 `WriteType`。

### 5.2 `baseValue` 两种序列化分支
- **`Serializer == null`（常规对象）**：使用 `NetRefTypes` 写入类型名字符串（或 `""`）。
- **`Serializer != null`（如 `NetFarmerRoot`）**：使用 `[int32 xmlByteLen (4B)][byte[xmlByteLen] XML 字节流]`。

### 5.3 `RefDeltaType` 操作码与布局

- **Delta 格式**：
  - `deltaType == 1`（`Reassigned` — 替换为新对象或 `null`）：
    ```text
    [byte: 1]
    [Skippable:
      [NetVersion: reassigned]
      [baseValue (类型名字符串 或 XML 字节块)]
      [若非 null: targetValue.NetFields.WriteFull()]
    ]
    ```
    冲突处理：若 `other.IsIndependent(reassigned)` 则触发 `OnConflictResolve` 并按 `IsPriorityOver` 裁决；否则仅当 `other.IsPriorityOver(reassigned)` 时应用。
  - `deltaType == 0`（`ChildDelta` — 对象子字段增量）：
    ```text
    [byte: 0]
    [Skippable:
      [若非 null: targetValue.NetFields.Write()]
    ]
    ```
    仅在 `version.IsPrecededBy(reassigned)` 时应用，否则由 `ReadSkippable` 直接跳过。
- **Full 格式**（无 `deltaType` 字节、无 `Skippable` 包装）：
  ```text
  [NetVersion: reassigned]
  [baseValue]
  [若非 null: targetValue.NetFields.WriteFull()]
  ```

---

## 6. 容器类型编码

| 容器 | 操作码 | Delta 格式 | Full 格式 |
| --- | --- | --- | --- |
| `NetArray<T, TField>` | 无 | `[BitArray: dirty][脏元素依次 Write()]` | `[int32 count][所有元素依次 WriteFull()]` |
| `NetList<T, TField>` / `NetObjectList<T>` | 无 | `[NetInt count (4B 总是写出)][NetRef<NetArray> Delta]` | `[int32 count][NetRef<NetArray> Full]` |
| `NetObjectShrinkList<T>` | 无 | 直接委托内部 `NetArray` Delta（删除仅置槽位 `null`） | 委托内部 `NetArray` Full |
| `NetDictionary` / `NetFieldDictionary` / `NetGuidDictionary` | `byte`：`0`=Add, `1`=Remove | **两段**：<br>1. `[7-bit changeCount]` × (Add: `[0][Key][NetVersion][Field.WriteFull]`；Remove: `[1][Key][NetVersion]`)<br>2. `[7-bit updateCount]` × `[Key][NetVersion][Skippable: Field.Write()]` | `[int32 count]` × `[Key][NetVersion][Field.WriteFull]` |
| `NetCollection<T>` | 同 `NetDictionary` | 底层包裹 `NetGuidDictionary`（键为 16B `Guid`） | 同上 |
| `NetHashSet<T>` | `bool`：`0`=Add, `1`=Remove | `[7-bit changeCount]` × `[bool isRemoval][value]`（无版本、无 Skippable） | `[int32 count]` × `[value]` |

- `NetDictionary` 与 `NetHashSet` 在 `CleanImpl()` 清空待发送变更集（而非 `Write()` 返回时），接收端默认按 `InterpolationTicks` 延迟后应用。
- `NetDictionary` 读取 `updates` 段时，严格校验 `Key` 匹配且 `reassigned` 完全相等，否则通过 `Skippable` 跳过该块。

---

## 7. 事件类型编码

| 类型 | Delta 格式 | Full 格式 | 备注 |
| --- | --- | --- | --- |
| `NetEvent0` | `int32 Counter` (4B) | `int32 Counter` (4B) | 不是队列，仅是单调计数；同 tick 多次 `Fire()` 会合并 |
| `NetEvent1<T>` | `[7-bit count]` × `[uint32 relTs (相对首事件)][T.Write()]` | **0 字节（空）** | `Write` 结束立即清空队列 |
| `NetEvent1Field<T, TField>` | `[7-bit count]` × `[uint32 relTs][TField.WriteFull()]` | **0 字节（空）** | 同上 |
| `NetEventBinary` | `[7-bit count]` × `[uint32 relTs][int32 len][byte[len]]` | **0 字节（空）** | 同上 |

---

## 8. 顶层根对象包裹格式（`NetRoot<T>` 与 `NetFarmerRoot`）

### 8.1 `NetRoot<T>` 的三种线缆形态

1. **常规 Delta 包（`Write` / `Read`）**：
   ```text
   [NetVersion: Clock.netVersion]
   [NetRefBase.WriteDelta]   // 1B deltaType + Skippable 载荷
   ```
   `Write` 末尾自动 `MarkClean()`；`Read` 结束后 `Clock.netVersion.Merge(incomingVersion)`。
2. **Full 包（`WriteFull` / `ReadFull`，如 `writeObjectFullBytes`）**：
   - **无**外层 `Clock.netVersion` 前缀，直接输出 `NetRefBase.WriteFull`（`[reassigned][baseValue][WriteValueFull]`）。
3. **连接初始化包（`CreateConnectionPacket` / `ReadConnectionPacket`）**：
   ```text
   [byte: assignedLocalId (1B)]
   [NetVersion: Clock.netVersion]
   [NetRefBase.WriteFull]
   ```

### 8.2 `NetFarmerRoot`
- 线缆包裹与 `NetRoot<Farmer>` 相同，唯一关键区别是构造函数绑定了 `SaveSerializer.GetSerializer(typeof(Farmer))`，导致其 `baseValue` 走 **XML 分支**（`[int32 xmlByteLen][XML bytes]`），而非字符串类型名。

---

## 9. 游戏专用复合字段

| 字段类 | 嵌套 `NetFields` 注册顺序 | 编码细节 |
| --- | --- | --- |
| `NetPosition` | `0`: `NetVector2 Field` (插值+外推)<br>`1`: `NetEvent1Field<bool, NetBool> pauseEvent`<br>`2`: `NetBool moving` | `UpdateExtrapolation` 将 `DeltaAggregateTicks` 设为 `(ushort)(InterpolationTicks * 0.8f)`；主机暂停或收到暂停事件时取消插值 |
| `NetLocationRef` | `0`: `NetString locationName`<br>`1`: `NetBool isStructure` | `null` 编码为 `("", false)`；仅在本地缓存 `GameLocation` 引用 |
| `NetFarmerRef` | `0`: `NetBool defined`<br>`1`: `NetLong uid` | `null` 编码为 `(false, 0L)` |
| `NetCharacterRef` | `0`: `NetNPCRef.NetFields` (`NetGuid guid`)<br>`1`: `NetFarmerRef.NetFields` (`defined`, `uid`) | **双层嵌套位图**：外层 2-bit；内层各自分别 1-bit / 2-bit。Full 固定 `16 + 1 + 8 = 25 B` |
| `NetDirection` | 单字段（等同 `NetInt`） | `int32` (4B)；插值中若 `Position` 正在移动，自动依据位移矢量推算朝向（`0`=上, `1`=右, `2`=下, `3`=左） |
