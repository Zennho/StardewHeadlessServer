# 04 — 独立无头服务器架构蓝图与开发路线图

本文基于对《星露谷物语》1.6.15 主循环、`GameRunner`、`Game1`、`GameLocation`、`Farmer`、`SaveGame` 及 `DedicatedServer` 的耦合分析，给出无头服务器（Headless Server）落地所需的技术路线对比、分阶段 MVP 计划与关键风险清单。

---

## 1. 主循环架构与核心耦合分析

### 1.1 真实继承与生命周期链路
- `Game1` **并未直接继承** MonoGame 的 `Game` 类，而是继承 `InstanceGame`。
- 真正继承 `Microsoft.Xna.Framework.Game` 的是 **`GameRunner`**，它持有 `List<Game1> gameInstances`，通过 `LocalMultiplayer` 动态生成的静态字段快照在多实例间切换上下文。
- `Program.Main(string[] args)` **完全忽略 `args`**，没有任何 server / headless / port / save 启动参数。

### 1.2 服务端每 Tick 最小仿真闭环

按原版 `GameRunner.Update` → `Game1._update` 精确顺序提炼的纯服务端核心流程：

```mermaid
flowchart LR
    A["1. GameStateQuery.Update()"] --> B["2. multiplayer.UpdateEarly()\n(receiveMessages + updateRoots + 清理断线)"]
    B --> C["3. dedicatedServer.Tick()\n(自动暂停 / 补血补体 / 传送事件 / 睡眠与节日)"]
    C --> D["4. player.team.Update()\n(NetMutex / ReadyCheck / 团队订单)"]
    D --> E["5. screenFade / delayedActions /\nactiveClickableMenu.update (含 SaveGameMenu)"]
    E --> F["6. UpdateGameClock()\n(10 分钟时钟步进)"]
    F --> G["7. UpdateCharacters()\n(主机 & 远端农夫 Tick)"]
    G --> H["8. UpdateLocations()\n(NPC / 怪物 / 动物 / 建筑 / 物体)"]
    H --> I["9. multiplayer.UpdateLate()\n(每 3 tick 广播 Delta + sendMessages)"]
```

> **特殊阻塞分支**：当 `SaveGame` 正在存盘（`IsSaving == true`）或 `_newDayTask` 正在后台执行过夜结算时，主循环提前 `return`，暂停常规世界更新。过夜结算期间的网络收发完全移交至 `"NewDay"` 后台线程内的 `NewDaySynchronizer.processMessages()` 循环驱动（周期：`UpdateLate` → `Sleep(16ms)` → `sdk.Update` → `UpdateEarly`）。

### 1.3 渲染 / 音频 / 资源 / UI 耦合点清单

| 依赖域 | 关键耦合点 | 是否影响仿真 | 无头化处理策略 |
| --- | --- | :---: | --- |
| **窗口与主循环** | `GameRunner : Game`, `Window`, `Exiting`（直接 `Process.Kill()`） | 否 | 编写独立 headless Tick 循环（固定 60Hz / 16.66ms 推进 `GameTime`），Mock `Window` |
| **图形与渲染** | `Game1._update()` 首行判空 `graphics.GraphicsDevice == null`；`LoadContent`/`ResetToolSpriteSheet`/`FarmerRenderer` 直接创建 `Texture2D` 或调用 `GetData`/`SetData` | 仅阻塞启动与部分初始化 | 跳过 `Draw()`；提供虚拟/占位 `GraphicsDevice` 或劫持贴图生成点 |
| **内容资源** | `LocalizedContentManager.GetContentRoot()` 反射读取 `TitleContainer.Location`；`DataLoader.*` 读取 18 组核心字典；`AddNPCs`/`AnimatedSprite` 读取纹理宽高 | **数据表必须保留**，纹理仅需占位尺寸 | 自定义 `HeadlessContentManager`：正常加载 `Data/*`、`Strings/*`、`Maps/*`，对 `Texture2D`/`SpriteFont` 返回带合法宽高的轻量占位 Stub |
| **地图 (`xTile`)** | `GameLocation.loadMap()` 调用 `map.LoadTileSheets(Game1.mapDisplayDevice)` | **几何与属性必须保留**（碰撞、传送、门、钓鱼、生成物） | 实现 `NullDisplayDevice : IDisplayDevice` 吞掉贴图加载与绘制，完整保留 `xTile.Map` 数据结构 |
| **音频** | `audioEngine`, `soundBank`, `NetAudio` | 否（仅需保留 `NetAudio.Update()` 清空网络事件） | **直接复用原版内置的 `DummyAudioEngine` 与 `DummySoundBank`** |
| **平台 SDK** | `Program.sdk` 默认 `SteamHelper` | 否（直连 IP/LAN 不需要） | 替换为 `NullSDKHelper`，仅启动 `LidgrenServer`（UDP `24642`） |
| **UI 菜单** | `SaveGameMenu.update()` 强依赖 `hasDrawn == true`（仅在 `draw()` 中置位） | **关键致命阻塞点** | 自动置位 `hasDrawn = true` 或直接驱动 `SaveGame.Save()` 协程与 `PollForEndOfNewDaySync()` |
| **存档读写** | `SaveGame.Load`/`Save` 使用 5 个 `XmlSerializer`；`getSaveEnumerator` 在后台线程读写世界状态 | 必须完整保留 | 确保主循环在存盘时进入冻结态，消除 `getLoadEnumerator` 中的纹理/UI 依赖 |

---

## 2. 技术路线对比

| 维度 | 路线 A：纯独立协议重写（Clean-Room） | 路线 B：.NET 无头宿主裁剪 / 托管代理 |
| --- | --- | --- |
| **推荐语言** | Rust / Go / 现代 C#（零游戏程序集引用） | C#（`.NET 6/8+`，引用正版安装目录的 `Stardew Valley.dll` 与 `GameData.dll`） |
| **核心思路** | 从 UDP/Lidgren → LZ4 → 消息帧 → `Netcode` → 世界仿真逐层自主实现 | 编写独立 CLI 宿主，替换 `GameRunner` / `ContentManager` / `IDisplayDevice` / `SDK`，直接驱动原生 `Game1` + `DedicatedServer` + `LidgrenServer` |
| **法律与分发洁净度** | **极高**（不分发、不引用游戏 DLL，完全自主可控） | 需由用户本机提供正版游戏文件与 `Content/` 资产（类似 SMAPI / 运行时补丁模式） |
| **协议兼容性** | 需手工维护 **158 + 44 + 56 + 77** 个精确顺序的 `NetFields` 与大量游戏机制逻辑 | **天然 100% 字节级兼容**，随游戏小版本更新维护成本极低 |
| **资源占用与性能** | 极低（可做到数十 MB 内存、高并发容器化部署、跨平台静态二进制） | 中等（仍需加载完整 .NET CLR、`Data/*` 与 `xTile` 地图数据，预计数百 MB 内存） |
| **开发周期** | 长（达到完整可玩通常需要数月级持续投入，尤其农作物/NPC/矿井/钓鱼/事件仿真） | 短（数天至数周即可跑通稳定可联机的全功能无头服） |
| **适用场景** | 协议研究、轻量级大厅/中继/机器人客户端、长期开源独立服务端引擎 | 快速落地真正能长期开荒游玩的 24/7 联机专属服务器 |

> **务实建议**：
> - 若核心目标是**尽早让原版玩家稳定联机开荒全部游戏内容**，**路线 B** 的 ROI 远高于路线 A；
> - 若核心目标是**完全独立跨平台、极低占用、自主可控或开发协议测试/中继/机器人工具**，**路线 A**（建议 Rust 或 Go）更合适；也可**先用路线 A 实现 M1 协议探测/压测客户端验证规范，再视需求推进完整服务端**。

---

## 3. 分阶段 MVP 开发路线图

无论选择哪条路线，均建议按以下可独立验证的里程碑推进：

### M1 — 传输层与大厅握手打通（最小连通原型）
- 实现或启动标准 `Lidgren` UDP 服务（端口 `24642`，`AppIdentifier="StardewValley"`，`MTU=1200`）。
- 正确响应 `DiscoveryRequest` → `DiscoveryResponse`（`"1.6.15"`, `"StardewValley"`）。
- 实现 9 字节 `LZ4NetCompression` 编解码（`0x7F` 头 + raw LZ4 block，阈值 `1024 B`）。
- 实现 `OutgoingMessage` / `IncomingMessage` 帧编解码。
- **验收标准**：原版 Steam 1.6.15 客户端输入 `127.0.0.1` 连接后，能通过版本校验、收到 `msg 11` 或 `msg 9 (availableFarmhands)` 并打开农夫选择界面（不报协议错误或超时）。

### M2 — 静态农场同步与基础多人互动
- 支持完整进服握手：`msg 2`（注意上下行不对称）→ `msg 3`（常驻地点 + 初始地点）→ `msg 1`（`serverHost` + `teamRoot` + `netWorldState`）。
- 建立每 3 tick 广播循环（`msg 0`, `msg 6`, `msg 12`, `msg 13`）。
- 打通 `msg 10`（聊天与私聊）、`msg 5`（传送响应）、`msg 19`（断线清理）。
- **验收标准**：2 名以上原版客户端可同时建角进入农场、互相看见彼此移动与朝向、收发聊天、正常退出并重连。

### M3 — 时间推进、并发互斥与存档持久化
- 驱动十分钟时钟更新与 `worldDelta` 同步。
- 实现箱子与资源交互互斥：`NetMutex`、`ChestHitSynchronizer`（`msg 32`）。
- 实现 `ReadySynchronizer`（`msg 31` 两阶段提交）、`NewDaySynchronizer`（`msg 30` + `msg 14` 全量屏障）以及 XML 存档加载/保存与优雅停服存盘。
- **验收标准**：玩家可完成种植/开箱/睡觉过夜结算、自动存档，重启无头服务器后世界与背包进度完整恢复。

### M4 — 完整世界机制与运维能力
- 补齐 NPC 日程、矿井/火山动态层、节日触发与 `DedicatedServer` 事件锁（`msg 33`）。
- 增加 CLI 参数解析（端口、存档名、人数上限、IP 白名单/封禁）、Docker 镜像与控制台管理命令（`/save`, `/kick`, `/ban`, `/status`, `/stop`）。

---

## 4. 核心风险与易踩坑点清单

1. **`NetFields` 顺序敏感性（路线 A 最大风险）**：`Farmer`（158 项）、`FarmerTeam`（77 项）、`NetWorldState`（56 项）、`GameLocation`（44 项）无任何字段名，差 1 个比特位就会全包反序列化崩溃。
2. **`playerIntroduction`（msg `2`）不对称**：C→S 不含 `userName`，S→C 含 `userName`。
3. **`SaveGameMenu.hasDrawn` 死锁（路线 B 最大坑）**：不执行 `Draw()` 会导致过夜存档永久卡死。
4. **`GameServer.UpdateLocalOnlyFlag()` 访问 `GameRunner.instance`**：脱离 `GameRunner` 后必须防空指针。
5. **`LocalizedContentManager.GetContentRoot()` 与纹理宽高假设**：需提供安全路径解析和合法尺寸占位 Stub，防止除零或反射异常。
6. **`NewDay` 后台线程并发**：过夜同步运行在独立线程并接管网络收发，任意未处理异常或未及时清理的断开玩家都会导致 `barrier` 永久挂起。
7. **`NetVersion.IsIndependent` 与 `NetLong` 插值精度**：严格按原版规则复现（含 `NetIntDelta` 不检查版本、事件 `WriteFull` 为空 0 字节等细节），避免与原版客户端产生状态分歧。
8. **`LZ4` 无负收益回退与 raw block 格式**：切勿误用带帧头的 LZ4 Frame 格式（如 `lz4f`），且接收端要能正确处理压缩后反而更大的载荷。
9. **原版 `Exiting` 行为**：原版关闭窗口直接 `Process.Kill()`，无头服务器必须拦截信号（`SIGINT`/`SIGTERM`）并执行安全存档后再退出。

---

## 5. 下一步决策项

在正式启动编码前，需要确认以下事项：
1. **技术路线选择**：倾向**路线 A**（纯独立 Clean-Room 重写）还是**路线 B**（基于 `.NET` 的无头宿主裁剪/运行正版逻辑）？
2. **目标编程语言**：若选路线 A，倾向 **Rust**（本机已安装 `cargo`/`rustc`）、**Go** 还是 **C#**（本机已安装 `.NET 11 SDK`）？
3. **M1 切入方式**：是否先开发一个最小可验证的 M1 原型（响应发现 + 握手 + 下发 `availableFarmhands` 并用本机正版 Steam 客户端实测连入）？
