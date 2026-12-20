# 02 — 游戏层消息协议、握手时序与协作子协议

## 1. 消息帧线缆布局

每条业务消息（若 `>= 1024 B` 则在最外层包裹 9 字节 LZ4 压缩头，详见 [01-architecture-overview.md](01-architecture-overview.md)）在解压后的二进制布局严格为：

| 顺序 | 字段 | 类型 | 长度 | 编码说明 |
| --- | --- | --- | --- | --- |
| 1 | `messageType` | `byte` (`uint8`) | `1 B` | 消息 ID（`0`–`33`；`127` 仅用于外层压缩识别） |
| 2 | `farmerID` | `int64` | `8 B` | 小端序，发送者 `UniqueMultiplayerID` |
| 3 | `payloadLength` | `uint32` | `4 B` | 小端序，`WriteSkippable` 自动回填的载荷字节数 |
| 4 | `payload` | `byte[payloadLength]` | 可变 | 由 `OutgoingMessage.Write` 顺序写入，接收端 `ReadSkippableBytes` 一次性切出 |

> **关键字节序与基础类型规则**（基于 .NET `BinaryWriter` 与 `Netcode.BinaryReaderWriterExtensions`）：
> - 所有整数/浮点均为小端序（Little-Endian）。
> - `bool` 编码为 `1 B`（`0` 或 `1`）。
> - `string` 编码为无符号 LEB128 字节长度 + UTF-8 字节序列。
> - `string[]` 编码为 **`1 B` (`byte`) 元素个数**（最大截断至 255 项）+ 逐项 `string`。
> - `Vector2` 编码为 `float X (4B) + float Y (4B)`。
> - `Guid` 编码为 .NET `Guid.ToByteArray()`（16 B 混合端序：前 4B LE、中 2B LE、次 2B LE、后 8B BE）。
> - 枚举（`IConvertible` 值类型）调用 `WriteEnum`，固定编码为 **`int16`（2 B 小端序）**。
> - `byte[]` 原样写入，**无**额外长度前缀。

---

## 2. 完整 `Multiplayer` 消息类型表（ID `0`–`33` 与 `127`）

服务端 `GameServer.processIncomingMessage` 依据 `isClientBroadcastType(id)` 决定是否在本地处理后原样向除发送者外的其他所有客户端转发。自动广播集合为：**`{0, 2, 4, 6, 7, 12, 13, 14, 15, 19, 20, 21, 22, 24, 26}`**。

| ID (Dec/Hex) | 名称 | 方向 | 自动广播 | Payload 精确字段顺序与类型 | 核心处理逻辑 |
| :---: | --- | :---: | :---: | --- | --- |
| `0` / `0x00` | `farmerDelta` | 双向 | 是 | `int64 farmerId`, `byte[] delta` (`NetFarmerRoot.Write`) | 若目标 `farmerRoot` 存在则执行 `readObjectDelta` |
| `1` / `0x01` | `serverIntroduction` | S→C | 否 | `byte[] serverHostFull`, `byte[] teamRootFull`, `byte[] netWorldStateFull` | 客户端初始化主机与本地农夫、`teamRoot`、`netWorldState`（插值 tick 置 0），执行 `WriteToGame1(true)` 与 `setUpGame()` |
| `2` / `0x02` | `playerIntroduction` | 双向（**不对称**） | 是 | **C→S（选角/建角）**：`byte[] farmerFull`（无 username）<br>**S→C**：`string userName`, `byte[] farmerFull` | 未绑定 peer 时服务端触发 `checkFarmhandRequest`；已绑定后 `GameServer` 先读弃一个 `string` 再交 `Multiplayer` 处理。客户端先存 `userNames` 再 `addPlayer` |
| `3` / `0x03` | `locationIntroduction` | S→C | 否 | `bool forceCurrent`, `byte[] locationRootFull` | 反序列化 `GameLocation`；常驻地点替换 `Game1.locations` 旧实例；若 `forceCurrent` 或存在 `locationRequest` 则切图并触发入图事件 |
| `4` / `0x04` | `forceEvent` | 双向 | 是 | `string eventId`, `bool useLocalFarmer`, `bool notifyWhenDone`, `int32 tileX`, `int32 tileY`, `byte isStructure`, `string locationName` | 构造远程强推事件任务入 `Game1.remoteEventQueue` 并触发传送播放事件 |
| `5` / `0x05` | `warpFarmer` | C→S | 否 | `int16 x`, `int16 y`, `string name`, `byte flags`（bit0=`STRUCTURE`, bit1=`FORCED`, bit2=`NEEDS_INFO`, bit3..6=`FACE_UP/RIGHT/DOWN/LEFT`） | 若置 `NEEDS_INFO`（`0x04`），服务端加载地点、执行 `hostSetup()` 并下发 msg `3`；随后投递 `DedicatedServer.HandleFarmerWarp` |
| `6` / `0x06` | `locationDelta` | 双向 | 是 | `bool isStructure`, `string locNameOrUniqueName`, `byte[] delta` | 对已激活地点执行 `readObjectDelta(location.Root)`。服务端仅向常驻地点的全员或该地点内玩家广播 |
| `7` / `0x07` | `locationSprites` | 双向 | 是 | `bool isStructure`, `string locName`, `int32 count`, `TemporaryAnimatedSprite[count]` | 反序列化临时精灵并给 `ticksBeforeAnimationStart` 加上插值 tick 后加入地点 |
| `8` / `0x08` | `characterWarp` | C→S（双端均实现读取） | 否 | `bool srcIsStruct`, `string srcLocName`, `Guid npcGuid`, `bool dstIsStruct`, `string dstLocName`, `Vector2 pos` | 按 GUID 定位 NPC 并执行 `Game1.warpCharacter` |
| `9` / `0x09` | `availableFarmhands` | S→C | 否 | `int32 year`, `int32 seasonIndex`, `int32 dayOfMonth`, `byte count`, `NetRef<Farmer>.WriteFull[count]`（带 XML Serializer） | 客户端置 `hasHandshaked = true` 并填充农夫列表；非菜单态自动选首个空位，无空位则断线报 `ServerFull` |
| `10` / `0x0A` | `chatMessage` | 双向 | 否（定向转发） | `int64 recipientID`（`0`=`AllPlayers`）, `int16 LanguageCode`, `string message` | 服务端若目标为 `0` 或主机 ID 则本地显示，并按 `recipientID` 定向转发；客户端用 `LanguageCode` 选取 `ChatBox.messageFont(language)` 渲染（跨语言回包必须回传收件人语言，否则中文缺字形显示为方框） |
| `11` / `0x0B` | `connectionMessage` | S→C | 否 | `string translationKey` | 仅客户端 `Client.cs` 拦截，加载本地化文本存入 `connectionMessage`（如等待主机加载/空闲提示） |
| `12` / `0x0C` | `worldDelta` | 双向 | 是 | `byte[] delta` (`NetWorldState.Write`) | 强制 `InterpolationTicks = 0` 执行增量同步与 `WriteToGame1()`；若 `timeOfDay` 变更则触发十分钟时钟更新 |
| `13` / `0x0D` | `teamDelta` | 双向 | 是 | `byte[] delta` (`FarmerTeam.Write`) | 对 `Game1.player.teamRoot` 执行 `readObjectDelta` |
| `14` / `0x0E` | `newDaySync` | 双向 | 是 | `byte subType`：<br>• `0 (Var)`：`string varName`, `NetRoot<T>.WriteFull`<br>• `1 (Barrier)`：`string barrierName` | 若客户端尚未初始化 `newDaySync` 且来源为主机则自动进入 `NewDay(0f)`；随后交 `NewDaySynchronizer` 处理 |
| `15` / `0x0F` | `chatInfoMessage` | 双向 | 是 | `string messageKey`, `string[] args`（`byte len` + strings） | 替换 `aOrAn:` 前缀与 `TokenParser` 后写入聊天框系统消息 |
| `16` / `0x10` | `userNameUpdate` | S→C | 否 | `int64 farmerId`, `string userName` | 仅客户端拦截（校验来源为主机），更新 `userNames` 字典 |
| `17` / `0x11` | `farmerGainExperience` | S→C | 否 | `int32 which`, `int32 howMuch` | 校验来源为主机，调用 `gainExperience` |
| `18` / `0x12` | `serverToClientsMessage` | S→C | 否 | `string message`（`"festivalEvent"` / `"endFest"` / `"trainApproach"`） | 强制推进/结束节日，或触发火车接近提示 |
| `19` / `0x13` | `disconnecting` | 双向 | 是 | （空 payload） | 触发 `playerDisconnected`：卸坐骑、保存农夫、聊天提示、加入 `disconnectingFarmers` 等待从 `otherFarmers` 与 `NetRoot` 清理 |
| `20` / `0x14` | `sharedAchievement` | 双向 | 是 | `int32 achievementId` | 触发共享成就（不二次广播） |
| `21` / `0x15` | `globalMessage` | 双向 | 是 | `string translationKey`, `bool onlyShowIfEmpty`, `string locationNameOrEmpty`, `int32 subCount`, `string[subCount]` | 满足条件时解析占位符并弹出全局 HUD 提示 |
| `22` / `0x16` | `partyWideMail` | 双向 | 是 | `string mailKey`, `int32 queue`（`0`=`MailForTomorrow`, `1`=`SeenMail`）, `bool noLetter` | 主机拼接特殊标记写入 `team.broadcastedMail` |
| `23` / `0x17` | `forceKick` | S→C | 否 | （空 payload） | 非服务端收到后以 `DisconnectType.Kicked` 退回主菜单 |
| `24` / `0x18` | `removeLocationFromLookup` | 双向 | 是 | `string locationNameOrUniqueName` | 从地点索引缓存移除目标地点 |
| `25` / `0x19` | `farmerKilledMonster` | S→C | 否 | `string monsterName` | 校验来源为主机，累加击杀统计 |
| `26` / `0x1A` | `requestGrandpaReevaluation` | 双向 | 是 | （空 payload） | 请求农场重评爷爷神龛 |
| `27` / `0x1B` | `digBuriedNut` | C→S | 否 | `string locationName`, `int32 x`, `int32 y` | 仅主机校验未挖出后记录并掉落金核桃 `(O)73` |
| `28` / `0x1C` | `requestPassout` | C→S | 否 | `int64 farmerId` | 仅服务端计算晕倒目标床位并回发 msg `29` |
| `29` / `0x1D` | `passout` | S→C | 否 | `string bedLocationName`, `int32 bedX`, `int32 bedY`, `bool hasBed` | 校验来源为主机，执行晕倒传送结算 |
| `30` / `0x1E` | `startNewDaySync` | S→C | 否 | （空 payload） | 置 `Game1.newDaySync.ServerReady = true` |
| `31` / `0x1F` | `readySync` | 双向 | 否 | `string checkId`, `byte ReadyCheckMessageType`, + 子参数 | 转发 `ReadySynchronizer.ProcessMessage`（见第 4.1 节） |
| `32` / `0x20` | `chestHitSync` | 双向 | 否 | `byte ChestHitMessageType`, + 子参数 | 转发 `ChestHitSynchronizer.ProcessMessage`（见第 4.4 节） |
| `33` / `0x21` | `dedicatedServerSync` | C→S | 否 | `byte DedicatedServerMessageType`：<br>• `0 (EventDone)`：`string locName`, `byte isStruct`, `string eventId`<br>• `1 (HostAction)`：`string action` + 参数 | 转发 `DedicatedServer.ProcessMessage` |
| `127` / `0x7F` | `compressed` | — | — | 见 [01-architecture-overview.md](01-architecture-overview.md) 第 4 节 | 正常应在传输成帧层解压；抵达分发层仅打警告日志 |

> **聊天渲染要点（msg `10`）**：客户端按 `recipientID` 分派两种格式——`0`（`Multiplayer.AllPlayers`）走 `Strings\UI:Chat_ChatMessageFormat`（白色，可用 `[red]` / `[blue]` 等颜色标签，但一条消息只应用首个颜色）；定向到具体玩家则走 `Chat_PrivateMessageFormat`（深青色，颜色标签会被忽略）。消息里的 `\n` 会被 `Game1.parseText` 改写为本机换行后再按 `Environment.NewLine` 拆分，因此可以安全地用换行发送多行区块；`LanguageCode` 只影响字体选择，不影响本地化格式串的读取。

### 2.1 `warpFarmer`（msg `5`）标志位常量
- `0x01`：`WARP_FLAG_STRUCTURE`（目标为建筑内部结构）
- `0x02`：`WARP_FLAG_FORCED`（强推远程事件传送）
- `0x04`：`WARP_FLAG_NEEDS_INFO`（请求服务端回发 msg `3` 地点全量）
- `0x08` / `0x10` / `0x20` / `0x40`：`FACE_UP (0)` / `FACE_RIGHT (1)` / `FACE_DOWN (2)` / `FACE_LEFT (3)`

### 2.2 `DisconnectType` 枚举与踢出机制
- 枚举值：`None=0`, `ClosedGame=1`, `ExitedToMainMenu=2`, `ExitedToMainMenu_FromFarmhandSelect=3`, `HostLeft=4`, `ServerOfflineMode=5`, `ServerFull=6`, `Kicked=7`, `AcceptedOtherInvite=8`, `ClientTimeout=9`, `LidgrenTimeout=10`, `GalaxyTimeout=11`, `Timeout_FarmhandSelection=12`, `LidgrenDisconnect_Unknown=13`。
- 服务端踢人调用 `connection.Disconnect("KICKED")`（`Multiplayer.kicked`）；客户端识别到断线原因字符串等于 `"KICKED"` 时映射为 `DisconnectType.Kicked`。

---

## 3. 连接握手、进服与持续同步完整时序

```mermaid
sequenceDiagram
    participant C as 客户端 (LidgrenClient)
    participant S as 服务端 (LidgrenServer + GameServer)

    Note over C,S: 阶段 1：UDP 服务发现与协议版本校验
    C->>S: Discovery (NetMessageType=136)
    S-->>C: DiscoveryResponse (137): protocolVersion("1.6.15"), "StardewValley"
    C->>C: 校验版本相等（不等则终止）

    Note over C,S: 阶段 2：Lidgren 建连与可用性等待
    C->>S: Connect (131)
    S-->>C: ConnectResponse (132) / Approve()
    C->>S: ConnectionEstablished (133)
    opt 若主机加载中 (gameMode==6) 或不可用 (!isGameAvailable)
        S-->>C: msg 11 connectionMessage ("Client_WaitForHostLoad / Availability")
    end

    Note over C,S: 阶段 3：获取可用农夫列表
    S-->>C: msg 9 availableFarmhands (年/季/日 + count + Farmer XML Full[])
    C->>C: hasHandshaked = true（取消 45s 连接超时）

    Note over C,S: 阶段 4：提交选角/建角（不对称格式）
    C->>S: msg 2 playerIntroduction (无 username，仅 farmerFull)
    alt 校验失败（已占用/未授权/无小屋/不可用）
        S-->>C: 重新下发 msg 9 availableFarmhands
    else 校验通过
        S->>S: 绑定 peers[farmerId] = conn，加入 otherFarmers
        S-->>C: broadcast msg 2 给其他在线玩家（含 username + farmerFull）
        S-->>C: msg 3 locationIntroduction (forceCurrent=false, 所有常驻地点)
        S-->>C: msg 3 locationIntroduction (forceCurrent=true, 断开地/睡眠地)
        S-->>C: msg 1 serverIntroduction (serverHost + teamRoot + netWorldState)
        S-->>C: 为每个其他在线玩家补发 msg 2（含 username + farmerFull）
        C->>C: setUpGame() 进入游玩态 (gameMode=3)
    end

    Note over C,S: 阶段 5：持续双向 Delta 同步（默认每 3 tick 广播）
    loop 每个游戏 Tick / 广播周期
        C->>S: msg 0/6/10/12/13/31/32/33...
        S-->>C: msg 0 (farmerDelta) / 6 (locationDelta) / 12 (worldDelta) / 13 (teamDelta)
    end

    Note over C,S: 阶段 6：优雅断线与清理
    C->>S: 最新 farmerDelta + msg 19 disconnecting + Lidgren Disconnect
    S->>S: 存档农夫、移除 peer、向其余客户端广播 msg 19
```

### 3.1 同步周期参数
- `defaultInterpolationTicks`：在线多人 `15` tick（本地分屏 `4` tick；`newDaySync` 激活期间强制 `0`）。
- `farmerDeltaBroadcastPeriod` / `locationDeltaBroadcastPeriod` / `worldStateDeltaBroadcastPeriod`：均为 **`3` tick**（在 `UpdateLate` 中按 `Game1.ticks % 3 == 0` 触发，除非 `forceSync` 或 `!allowSyncDelay()`）。

---

## 4. 核心协作子协议规范

### 4.1 `ReadySynchronizer`（消息 `31` / `0x1F`，两阶段提交）
帧头：`string checkId`, `byte ReadyCheckMessageType`, 后跟子类型参数：

| 子类型 | 值 | 方向 | 额外 Payload | 语义 |
| --- | :---: | :---: | --- | --- |
| `Ready` | `0` | C→S | 无 | 非锁定态置玩家 `Ready (1)` |
| `Cancel` | `1` | C→S | 无 | 非锁定态置玩家 `NotReady (0)` |
| `Lock` | `2` | S→C | `int32 lockId` | 客户端若仍 `Ready` 则转 `Locked (2)` 回 `AcceptLock`，否则回 `RejectLock` |
| `Release` | `3` | S→C | `int32 lockId` | 锁校验失败或需求变动，客户端由 `Locked` 退回 `Ready` |
| `AcceptLock` | `4` | C→S | `int32 lockId` | 确认锁定（校验 `lockId == ActiveLockId`） |
| `RejectLock` | `5` | C→S | `int32 lockId` | 拒绝锁定并退回 `NotReady` |
| `UpdateAmounts` | `6` | S→C | `int32 numReady`, `int32 numRequired` | 广播当前就绪人数（若专用服主机参与会对客户端减 1 隐藏） |
| `RequireFarmers` | `7` | C→S | `int32 count`（`-1`=全员）, `int64[count]`（仅 `count>0`） | 更新必须参与确认的农夫集合 |
| `Finish` | `8` | S→C | 无 | 所有必需在线玩家达 `Locked`，同步完成 |

**常见 `checkId`**：`"sleep"`（睡觉）、`"festivalStart"`（入场）、`"MainEvent_<id>"`（节日主事件）、`"festivalEnd"`（散场）、`"ready_for_save"`（过夜存档前）、`"wakeup"`（新一天起床前）。

### 4.2 `NetMutex`（内嵌 `NetFields`，随宿主 Delta 同步）
- 构成：`NetLong owner`（初值 `-1L` = `NoOwner`，`InterpolationWait = false`）+ `NetEvent1Field<long, NetLong> lockRequest`（`InterpolationWait = false`）。
- 流程：申请方若见 `owner == -1` 则 `lockRequest.Fire(selfId)`；主机收到请求仅在 `owner == -1 || owner == playerId` 时授予所有权并 `MarkDirty()`；所有节点观察 `owner` 变化回调 `onLockAcquired` / `onLockFailed`。
- 防死锁：主机每帧检查，若持有者已离线或正在强推远程事件（`locationBeforeForcedEvent.Value != null`），强制释放为 `-1L`。

### 4.3 `NetWitnessedLock`（内嵌 `NetFields`）
- 构成：`NetBool requested`（无插值无等待）+ `NetFarmerCollection witnesses`。
- 语义：仅主机可发起请求，将 `requested` 置 `true`；所有在线端看到后将自己加入 `witnesses`；主机确认全员均已见证后执行回调并复位（用于确认全员已同步到关键变更）。

### 4.4 `ChestHitSynchronizer`（消息 `32` / `0x20`）
首字节为 `ChestHitMessageType`：
- **`Sync (0)`（C→S）**：`bool isStructure`, `string locName`, `int32 chestX`, `int32 chestY`, `Vector2 toolPos`, `int32 standingX`, `int32 standingY`, `int32 direction`, `bool holdDownClick`, `bool toolCanHit`, `bool recentlyHit`。主机入队并按序调用箱子击退逻辑。
- **`Move (1)`（S→C）**：`string locName`, `int32 srcX`, `int32 srcY`, `int32 dstX`, `int32 dstY`。客户端迁移本地 `SavedTimers` 坐标哈希（`((ulong)(uint)x << 32) | (uint)y`）。
- **`Delete (2)`（S→C）**：`string locName`, `int32 tileX`, `int32 tileY`。清除对应缓存计时器。

### 4.5 `NetEvents`（随 `FarmerTeam` 的 `NetEvent1<T>` 同步）
- **`BasePlayerActionRequest`**：`byte Target (0=Current, 1=Host, 2=All)`, `bool hasOnlyPlayerId`,（若 true）`int64 onlyPlayerId`。
- **`SetSimpleFlagRequest`**：继承上者 + `string FlagId`, `bool FlagState`, `byte FlagType`（`0=ActionApplied`, `1=CookingRecipeKnown`, `2=CraftingRecipeKnown`, `3=DialogueAnswerSelected`, `4=EventSeen`, `5=HasQuest`, `6=SongHeard`）。
- **`SetMailRequest`**：继承上者 + `string FlagId`, `bool FlagState`, `byte MailType`（`0=Now`, `1=Tomorrow`, `2=Received`, `3=All`）。
- **`NutDropRequest`**：`string Key`, `string LocationName`（空转 `"null"`）, `int32 TileX`, `int32 TileY`, `int32 Limit`, `int32 RewardAmount`。主机校验 `limitedNutDrops[Key] < Limit` 后生成或直接加金核桃。

### 4.6 时间同步与 `NewDaySynchronizer` 过夜状态机
- **日常时间同步**：主机修改 `netWorldState` 后随 msg `12 (worldDelta)` 每 3 tick 下发；客户端置 `InterpolationTicks = 0` 立即应用，若 `timeOfDay` 变更且非过夜同步中，触发 `performTenMinuteClockUpdate()`。
- **过夜同步（协同使用 msg `30`, `31`, `14`）**：
  1. 主机置 `ServerReady = true` 并广播 msg `30 (startNewDaySync)`。
  2. 后台 `_newDayAfterFade()` 线程通过 msg `14` 同步变量（`seed`, `weddingsToday`, `additional_shipped_items`, `farmEvent`）并依次经过 20 余个命名屏障（`start` → `date` → `sleep` → `dishOfTheDay` → `handleMiniShippingBins` → `player.dayupdate` → `player.divorce` → `player.finishDivorce` → `updateFarmLayout` → `player.wallets` → `clearShipping` → `sendFarmhands` → `saveFarmhands` → `specialOrders` → `processOrders` → `questOfTheDay` → `updateWeather` → `buildingUpgrades` → `removeItemsFromWorld` → `mail` → `checkcompletion`）。
  3. 存档前通过 msg `31` 执行 `"ready_for_save"` 协同。
  4. 存盘完成后通过 msg `14` 写入变量 `"saved"` (`NetBool`)。
  5. 起床前通过 msg `31` 执行 `"wakeup"` 协同，并写入变量 `"finished"` (`NetBool`)，销毁 `newDaySync` 进入新的一天。

---

## 5. 逆向发现的协议边界与原版已知缺陷

1. **`playerIntroduction`（msg `2`）上下行不对称**：C→S 不含 `userName`，S→C 在 `farmerFull` 前多一个 `string userName`；无头服务器必须分别处理。
2. **`Multiplayer.broadcastUserName` 条件反转**：原版源码中 `if (Game1.server != null) return;` 导致服务端调用时直接返回，实际不会主动发送 msg `16`。
3. **`ClientReadyCheck.SetLocalReady` 本地计数异常**：无论传入 `true` 或 `false`，客户端本地都会先执行 `NumberReady++`，依赖服务端下发 `UpdateAmounts` 修正。
4. **`isStructure` 类型混用**：msg `3, 6, 7, 8, 32` 使用 `bool`，msg `4, 33` 使用 `byte`；虽然线缆上均为 `1 B`（`0`/`1`），文档与代码实现需保持语义清晰。
5. **`string[]` 长度截断**：`OutgoingMessage.Write` 将数组长度强转为 `byte`，单次最多传输 255 项。
6. **`playerLimit` 实际默认值**：字段声明为 `4`，但 `Multiplayer()` 构造函数覆盖为 `8`，故 Lidgren `MaximumConnections` 默认为 `16`。
