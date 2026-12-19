# 01 — 多人联机总体架构、传输层与原生 DedicatedServer 剖析

## 1. 总体分层架构

《星露谷物语》1.6.15 的多人联机栈由应用仿真层、协议分发与状态同步层、压缩与消息成帧层、以及可插拔传输后端层组成。主机（`GameServer`）同时可挂载多个 `Server` 后端（LAN/IP 直连的 `LidgrenServer`，以及可选的平台通道 `SteamNetServer` / `GalaxyNetServer`）。

```mermaid
flowchart TB
    subgraph Sim["游戏仿真与状态层"]
        Game1["Game1 / GameRunner 主循环"]
        DS["DedicatedServer 状态机 (1.6 内置)"]
        World["NetWorldState / FarmerTeam / GameLocation / Farmer"]
        SubProto["ReadySynchronizer / ChestHit / NetMutex / NewDaySync"]
    end

    subgraph Proto["协议与同步层"]
        MP["Multiplayer 消息分发与 Delta 周期"]
        Netcode["Netcode 引擎 (NetRoot / NetFields / NetClock)"]
        GS["GameServer (IGameServer 聚合路由)"]
    end

    subgraph Frame["消息成帧与压缩层"]
        Msg["OutgoingMessage / IncomingMessage (type + farmerID + skippable)"]
        LZ4["INetCompression / LZ4NetCompression (阈值 1024B / 魔数 0x7F)"]
        Stream["NetBufferReadStream / NetBufferWriteStream"]
    end

    subgraph Transport["传输后端抽象 (Server / HookableServer)"]
        Lidgren["LidgrenServer (UDP 24642, ReliableOrdered)"]
        Steam["SteamNetServer (仅接口抽象，非本调研范围)"]
        Galaxy["GalaxyNetServer (仅接口抽象，非本调研范围)"]
    end

    Game1 --> MP
    Game1 --> DS
    Game1 --> World
    World --> Netcode
    SubProto --> MP
    MP --> GS
    GS --> Msg
    Msg --> LZ4
    LZ4 --> Stream
    Stream --> Lidgren
    GS --> Lidgren
    GS -. 可选平台通道 .-> Steam
    GS -. 可选平台通道 .-> Galaxy
```

---

## 2. 服务端接口与传输层抽象

### 2.1 `IGameServer` 与 `GameServer`
- `IGameServer`（继承 `IBandwidthMonitor`）定义主机逻辑契约：`startServer`、`stopServer`、`initializeHost`、`receiveMessages`、`sendMessage`、`sendMessages`、`sendServerIntroduction`、`sendAvailableFarmhands`、`checkFarmhandRequest`、`processIncomingMessage`、`kick`、`ban`、`playerDisconnected`、`isGameAvailable`、`whenGameAvailable`、`updateLobbyData`、`onConnect`、`onDisconnect` 等。
- `GameServer` 内部维护 `List<Server> servers`，构造时始终注册 `LidgrenServer`（经 `Game1.multiplayer.InitServer(...)` 包装）；若非本地分屏启动且 `Program.sdk.Networking` 非空，才会追加平台通道实现。
- **`isGameAvailable()` 可用性门控**：同时满足以下条件时才返回 `true`（否则拒绝或挂起 `availableFarmhands` 与 `checkFarmhandRequest`）：
  1. 非开场 `Intro` 小游戏且 `Game1.Date.DayOfMonth != 0`；
  2. 非节日（`!Game1.isFestival()`）；
  3. 当前无婚礼事件且 `Game1.weddingsToday.Count == 0`；
  4. `Game1.newDaySync` 未在运行（`!hasInstance() || hasFinished()`）；
  5. 农场拆除锁未锁定（`!Game1.player.team.demolishLock.IsLocked()`）；
  6. `Game1.gameMode != 6`（不在加载阶段）。
- **多后端边界**：`SteamNetServer` 与 `GalaxyNetServer` 均继承 `HookableServer`（进而继承 `Server`），仅重写以下统一接口方法，无头 IP/LAN 服务器完全不需要实现或依赖这两个类：
  - `connectionsCount`、`isConnectionActive`、`connected`
  - `initialize`、`stopServer`、`receiveMessages`、`sendMessage`
  - `getUserId`、`hasUserId`、`getUserName`、`getPingToClient`
  - `setPrivacy`、`setLobbyData`、`kick`、`playerDisconnected`
  - （仅 `SteamNetServer` 额外重写 `canOfferInvite` / `offerInvite`；仅 `GalaxyNetServer` 额外重写 `getInviteCode`）

### 2.2 `Server` 与 `HookableServer`
- `Server` 持有 `internal IGameServer gameServer` 和可选 `BandwidthLogger`，为抽象基类。
- `HookableServer`（以及客户端侧 `HookableClient`）增加消息处理钩子委托 `OnProcessingMessage(IncomingMessage, Action<OutgoingMessage> sendMessage, Action resume)`，默认行为直接调用 `resume()`，供上层模组或中间件拦截消息。

### 2.3 `LidgrenServer` 与 `LidgrenClient` 精确配置参数

底层使用标准 `Lidgren.Network.dll`（程序集版本 `2012.1.7.0`），星露谷未修改 Lidgren 的核心帧格式。以下为 `LidgrenServer.initialize()` 与 `LidgrenClient.connectImpl()` 相对于 `NetPeerConfiguration` 默认值的精确覆盖参数：

| 配置项 | `Lidgren.Network` 默认值 | 星露谷 1.6.15 实际设置 | 说明 |
| --- | --- | --- | --- |
| `AppIdentifier` | 必填参数 | `"StardewValley"` | UDP 握手时校验 |
| `Port`（服务端） | `0` | `24642`（`0x6042`） | 定义于 `LidgrenServer.defaultPort` |
| `ConnectionTimeout` | `25f` 秒 | `30f` 秒 | 传输层无响应超时 |
| `PingInterval` | `4f` 秒 | `5f` 秒 | 传输层内置心跳间隔（应用层无心跳包） |
| `MaximumTransmissionUnit` | `1408` 字节 | `1200` 字节（`0x04B0`） | 双方均覆盖为 1200 B |
| `MaximumConnections`（服务端） | `32` | `playerLimit * 2`（默认 `16`） | `Multiplayer()` 构造函数将 `playerLimit` 由字段初值 `4` 覆盖为 `8` |
| `EnableMessageType`（服务端） | 禁用 | `DiscoveryRequest`, `ConnectionApproval` | 允许局域网/直连发现与建连审批 |
| `EnableMessageType`（客户端） | 禁用 | `DiscoveryResponse`, `ConnectionLatencyUpdated` | 接收发现响应与 RTT 采样 |
| `NetDeliveryMethod` | — | `ReliableOrdered`（Channel `0`） | 所有业务消息均走 `UserReliableOrdered1 (67)` |
| `Client.connectionTimeout` | — | `45000` ms（`Client.cs`） | 应用层仅在 `hasHandshaked == false` 阶段生效 |

> **关键发现**：`LidgrenServer` 将 `connection.RemoteUniqueIdentifier` 格式化为 `"L_" + id` 作为内部 `connectionID`，并以客户端 IP 字符串（`RemoteEndPoint.Address.ToString()`）同时作为 `getUserId` 与 `getUserName` 的返回值。

---

## 3. `Lidgren.Network` 线缆包格式摘要

对于独立用 Rust / Go / 其他语言重写无头服务器（不引用 `Lidgren.Network.dll`）的实现，必须精确匹配以下 UDP 线缆格式：

### 3.1 通用 UDP 消息头（5 字节）

| 字节偏移 | 位宽 | 字段 | 端序 / 编码 |
| --- | --- | --- | --- |
| `0` | `8 bit` | `NetMessageType` | `uint8`（业务数据固定为 `67` = `UserReliableOrdered1`） |
| `1..2` | `16 bit` | `(sequenceNumber << 1) \| isFragmented` | 小端序；低位 bit0 指示是否分片，高 15 位为序号（模 `1024`） |
| `3..4` | `16 bit` | `payloadBitLength` | 小端序；含分片头时为分片头位长 + 本片载荷位长 |

### 3.2 分片头（仅当 `isFragmented == 1` 时紧跟 Byte 4 后）

连续 4 个无符号 LEB128 变长整数（每字节低 7 位数据，最高位 `0x80` 为继续标志）：
1. `group`（分片组 ID，`NetConstants.MaxFragmentationGroups = 65534`）
2. `totalBits`（重组后总位长）
3. `chunkByteSize`（单片最大字节数，按 MTU `1200` 自动计算）
4. `chunkNumber`（当前分片序号，从 `0` 开始）

### 3.3 常用 `NetMessageType` 枚举值

| 类别 | 名称 | 值 |
| --- | --- | --- |
| 业务传输 | `UserReliableOrdered1`（星露谷唯一业务通道） | `67` |
| 心跳 | `Ping` / `Pong` | `129` / `130` |
| 建连握手 | `Connect` / `ConnectResponse` / `ConnectionEstablished` | `131` / `132` / `133` |
| 可靠确认 | `Acknowledge` | `134` |
| 断连 | `Disconnect` | `135` |
| 服务发现 | `Discovery` / `DiscoveryResponse` | `136` / `137` |
| MTU 探测 | `ExpandMTURequest` / `ExpandMTUSuccess` | `140` / `141` |

### 3.4 发现响应（`DiscoveryResponse`）载荷格式
- `Discovery` 请求为空载荷的未连接消息（`NetMessageType = 136`）。
- `DiscoveryResponse`（`NetMessageType = 137`）载荷使用 `NetBuffer.Write(string)`（编码为 `LEB128(utf8Len) + UTF-8 bytes`，与 .NET `BinaryWriter.Write(string)` 完全一致）：
  1. `string`：`Multiplayer.protocolVersion`（本版本为 `"1.6.15"`）
  2. `string`：`"StardewValley"`（作为客户端展示用 `serverName`）

### 3.5 多消息打包机制
- 一个 Lidgren `NetIncomingMessage` 可连续存放多条经过成帧（及可选 LZ4 压缩）的游戏层消息。
- 接收端通过 `NetBufferReadStream` 循环解码，终止条件为剩余位数 `< 8`（即 `LengthBits - Position < 8`）。

---

## 4. 压缩层二进制帧格式（`LZ4NetCompression`）

游戏通过 `Program.netCompression`（默认实例 `LZ4NetCompression`，可通过调试命令切换为 `NullNetCompression`）调用原生 `liblwjgl_lz4` 执行标准 raw LZ4 block 压缩/解压（**非** LZ4 Frame 格式）。

### 4.1 压缩触发阈值（各传输后端差异）
- `LidgrenMessageUtils.WriteMessage`：`CompressAbove(data, 1024)` — **仅当原始字节数 `>= 1024` 时压缩**。
- `SteamSocketUtils`：同样使用阈值 `1024`。
- `GalaxySocket`：使用接口默认阈值 `256`。

### 4.2 压缩帧二进制布局

| 字节偏移 | 类型 | 长度 | 含义 |
| --- | --- | --- | --- |
| `0` | `byte` | `1 B` | 魔数标记，固定为 `127`（`0x7F`，对应 `Multiplayer.compressed`） |
| `1..4` | `int32` (LE) | `4 B` | `compressedLen`：压缩后 raw LZ4 block 字节数 |
| `5..8` | `int32` (LE) | `4 B` | `uncompressedLen`：解压后原始字节数 |
| `9 .. 9+compressedLen-1` | `byte[]` | `compressedLen B` | 标准 `LZ4_compress_default` 输出的裸数据块 |

### 4.3 行为细节与边界注意事项
- **无负收益回退**：`LZ4NetCompression.CompressAbove` 只要输入达到阈值就无条件加上 9 字节头输出，即使压缩后体积大于原数据也不会回退为未压缩帧。
- **首字节判定安全**：未压缩游戏消息的首字节为 `messageType`（`0`–`33`），不会与压缩魔数 `0x7F`（`127`）冲突。
- **流式解压行为**：`TryDecompressStream` 读取首字节判断是否为 `127`；若不是，将流 `Seek` 回原位并直接按未压缩帧解析；若是，则读取 `compressedLen`（4B）、跳过并读取 `uncompressedLen`（4B）以及 `compressedLen` 字节载荷后执行 `LZ4_decompress_safe`。
- **独立实现要点**：在 Rust/Go 等语言中只需使用标准 raw LZ4 block 解压/压缩库（如 `lz4_flex::block`、`pierrec/lz4` 的 `CompressBlock`/`UncompressBlock`），严格对齐上述 9 字节小端头即可完全互通。

---

## 5. 1.6 原生 `DedicatedServer` 机制剖析

《星露谷物语》1.6.15 在 `StardewValley.Network.Dedicated` 命名空间中已内置了一个原生“专用服控制器”（`DedicatedServer`），并在 `Game1` 中预留了 `HasDedicatedHost`、`IsDedicatedHost`、`dedicatedServer` 字段及 `Tick()` 调用点。

### 5.1 已有能力（原生已实现）
- **无玩家自动暂停**：检测到在线远端玩家 `onlineIds.Count == 0` 时自动置 `netWorldState.Value.IsPaused = true`；若处于节日中则触发结束节日流程。
- **主机虚拟角色保护**：每帧自动将主机农夫 `Stamina` 与 `health` 补满；`CanBeDamaged()` / `takeDamage()` 原生跳过 `IsDedicatedPlayer`；`hidden.Value` 设为隐藏。
- **跨端事件调度与锁 (`eventLocks`)**：
  - 接收客户端通过消息 `5 (warpFarmer)` 上报的传送请求，入队 `ConcurrentQueue<FarmerWarp>`。
  - 在 `Tick()` 中用 `FakeWarp = true` 探测目标地点事件前置条件，区分：
    - 含 `BroadcastEvent` 命令的广播事件：由假主机自身执行传送以向全员广播；
    - 普通单人事件：通过消息 `4 (forceEvent)` 强推给触发客户端执行，并用 `eventLocks` 防并发重入。
- **对话与剧情自动化**：自动点击推进 `DialogueBox`（默认选第 0 项），自动跳过可跳过事件。
- **就绪协同响应**：监听 `"sleep"`、`"festivalStart"`、`"MainEvent_<id>"`（秋季展览会额外等待 `"JudgeGrange"` 主机动作）、`"festivalEnd"`，当除主机外其余在线玩家全部就绪时（`numberReady >= numberRequired - 1`），自动让主机上床睡觉、传送入节日或触发节日主事件/结束。
- **专有子协议（消息 `33` / `dedicatedServerSync`）**：
  - `DedicatedServerMessageType.EventDone (0)`：客户端通知主机某个强推事件已结束，主机将 `eventId` 写入 `Game1.player.eventsSeen` 并释放对应 `eventLocks`。
  - `DedicatedServerMessageType.HostAction (1)`：客户端代主机执行特权选择（`"ChooseCave"`、`"NamePet"`、`"JudgeGrange"`）。
- **过夜 UI 跳过**：`Game1.showEndOfNightStuff()` 在 `IsDedicatedHost` 为真时跳过 `ShippingMenu` 与 `LevelUpMenu`，直接进入 `SaveGameMenu`。

### 5.2 局限性（为何仍需独立无头服务器工程）
- **不是独立无头程序**：`Program.Main(string[] args)` 完全忽略命令行参数，仍会启动完整的 MonoGame `GameRunner` 窗口、图形设备与渲染循环；官方并未随游戏发布独立的 headless 二进制。
- **无开启入口**：原生没有任何命令行选项或官方菜单将 `team.hasDedicatedHost.Value` 置为 `true`（该逻辑更像是为内部测试/社区模组预留的协议骨架）。
- **存在渲染阻塞点**：如 [04-headless-server-blueprint.md](04-headless-server-blueprint.md) 所述，`SaveGameMenu` 的存盘逻辑依赖 `hasDrawn == true`（只在 `draw()` 中置位），且 `Game1._update()` 开头强检查 `graphics.GraphicsDevice != null`，不改造宿主机无法在无 GPU/无窗口环境运行。
