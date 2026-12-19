# StardewHeadlessServer — 《星露谷物语》1.6.15 纯 C# 跨平台独立无头服务器

本项目采用 **路线 B（基于正版 `.NET 6.0` 程序集的纯 C# 独立无头宿主）**，完整复用《星露谷物语》`1.6.15` 原版游戏引擎，提供 **100% 原版完整玩法**（农耕、NPC 日程与商店、建筑与联机小屋、矿洞战斗、钓鱼采集、社区中心献祭、节日、互斥锁与原版 XML 存档）。

启动入口为 **纯 C# 跨平台单文件自包含二进制（零 C/C++ 启动器、零 Shell 脚本依赖）**，支持 **macOS (`osx-x64`) / Linux (`linux-x64`) / Windows (`win-x64`)**，所有运行参数通过 **`server.json` 配置文件**管理：

- **单二进制直启**：双击或直接运行 `stardew-headless`（Windows 为 `stardew-headless.exe`），自动读取同目录 `server.json`；若不存在会自动生成默认模板。
- **零弹窗、零 GPU 渲染、零音频设备占用**：启动最早期设置 `SDL_AUDIODRIVER=dummy`（macOS 同步设置 `SDL_HINT_MAC_BACKGROUND_APP=1`），禁用 `Sdl+Window.Show` 并覆写 `BeginDraw() => false`。
- **与 Steam 客户端完全隔离**：注入 `NullSDKHelper`，可与 Steam 正版客户端同机双开直连 `127.0.0.1`。
- **跨平台自动探测游戏目录**：支持 `server.json` 的 `gameDir` 字段、环境变量 `STARDEW_GAME_DIR`、Steam `libraryfolders.vdf` 解析及 macOS/Linux/Windows 默认路径。
- **独立存档目录隔离与长期运维**：XML 存档位于 `<saveDir>/Saves`，支持每日自动 ZIP 备份与轮转清理（`<saveDir>/backups`）、管理员（`admins.json`）、白名单（`whitelist.json`）、封禁/解封、主农舍升级及 `NamingMenu`/`QuestionEvent` 防卡死兜底。

> 说明：早先探索的纯 Rust Clean-Room 协议栈原型（路线 A）与协议逆向工具保留在 [`legacy-rust/`](legacy-rust/) 目录，协议文档保留在 [`docs/`](docs/)。

## 目录结构

```text
StardewHeadlessServer.slnx
server.example.json                     # 参考配置模板
src/
├── StardewHeadlessServer.Core/         # 纯逻辑核心（server.json 配置加载、管理员/白名单、备份、指令解析）
└── StardewHeadlessServer/              # 纯 C# 单文件入口、动态程序集/原生库解析、内存 IL 织入与 DedicatedServer 托管
tests/
└── StardewHeadlessServer.Tests/        # xUnit 单元测试
docs/                                   # 1.6.15 协议与架构逆向文档
legacy-rust/                            # 归档的路线 A Rust 原型与离线抓包/解码工具
```

## 快速构建与发布（三平台单文件）

> 项目通过 MSBuild 自动探测本机正版游戏目录；若安装在非默认位置，可通过 `-p:StardewGameDir="<游戏目录>"` 或环境变量 `STARDEW_GAME_DIR` 指定。

### macOS (`osx-x64`)

```bash
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r osx-x64 -o dist/osx-x64
```

### Linux (`linux-x64`)

```bash
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r linux-x64 -o dist/linux-x64
```

### Windows (`win-x64`)

```bash
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r win-x64 -o dist/win-x64
```

每个输出目录下仅包含单个独立可执行文件（`stardew-headless` 或 `stardew-headless.exe`），MSBuild `VerifyNoGameAssetsPublished` 目标会在发布后自动校验零正版游戏 DLL 泄漏。

### 运行单元测试

```bash
dotnet test tests/StardewHeadlessServer.Tests/StardewHeadlessServer.Tests.csproj
```

## 直接启动（无需任何脚本）

```bash
# 1. 可选：仅生成默认 server.json 后退出，便于提前修改
./stardew-headless --init-config

# 2. 直接启动（自动读取可执行文件同目录下的 server.json；不存在时会自动生成）
./stardew-headless

# 3. 也可以指定其他配置文件
./stardew-headless /path/to/my-server.json
# 或
./stardew-headless -c /path/to/my-server.json
```

Windows 下直接双击 `stardew-headless.exe` 或在终端执行 `.\stardew-headless.exe` 即可。

> **Linux 无桌面服务器提示**：若 `DISPLAY` 与 `WAYLAND_DISPLAY` 均为空且 MonoGame/SDL 初始化 OpenGL 上下文失败，可使用 `xvfb-run -a ./stardew-headless` 或配合 `LIBGL_ALWAYS_SOFTWARE=1` 启动。

## `server.json` 配置文件说明

参考模板见 [`server.example.json`](server.example.json)（支持 JSON 注释与尾随逗号）：

```json
{
  "gameDir": "",
  "port": 24642,
  "farmName": "Stardew",
  "hostName": "ServerHost",
  "farmType": 0,
  "startingCabins": 3,
  "cabinsSeparate": false,
  "saveDir": "./saves",
  "saveName": null,
  "maxPlayers": 8,
  "maxBackups": 28,
  "admins": {
    "ids": [],
    "names": ["你的角色名"]
  },
  "whitelist": {
    "enabled": null,
    "ids": [],
    "names": []
  },
  "verbose": false
}
```

| 字段 | 默认值 | 说明 |
| --- | --- | --- |
| `gameDir` | `""`（自动探测） | 正版游戏目录（留空则依次读取 `STARDEW_GAME_DIR`、Steam `libraryfolders.vdf` 与平台默认路径） |
| `port` | `24642` | Lidgren UDP 监听端口（`1..65535`） |
| `farmName` | `"Stardew"` | 农场名称（自动匹配该农场最新存档，否则创世） |
| `hostName` | `"ServerHost"` | 隐藏虚拟主机名称 |
| `farmType` | `0` | 农场类型（`0`=标准, `1`=河边, `2`=森林, `3`=山顶, `4`=荒野, `5`=四角, `6`=海滩） |
| `startingCabins` | `3` | 起始/最少联机小屋数量（`1..7`，读旧档不足时自动补建） |
| `cabinsSeparate` | `false` | 是否将联机小屋分散放置 |
| `saveDir` | `"./saves"` | 独立存档与配置根目录（相对路径基于配置文件所在目录解析） |
| `saveName` | `null` | 可选：指定要加载的存档目录名（精确或前缀匹配） |
| `maxPlayers` | `8` | 最大在线玩家数（`2..16`） |
| `maxBackups` | `28` | 每日自动存档 ZIP 备份保留份数（`0..365`，`0` 关闭自动备份） |
| `admins.ids` / `admins.names` | `[]` | 预设管理员 64 位 ID / 角色名（角色名首次进服自动绑定 ID 到 `admins.json`） |
| `whitelist.enabled` | `null` | `true`/`false` 强制开关白名单，`null` 沿用 `whitelist.json`（默认关闭） |
| `whitelist.ids` / `whitelist.names` | `[]` | 预设白名单玩家 ID / 角色名（首次进服自动绑定 ID 到 `whitelist.json`） |
| `verbose` | `false` | 是否输出详细调试日志 |

> 仍保留可选 CLI 覆盖参数（如 `--port`、`--game-dir`、`--save-dir`、`--admin`、`--admin-name`、`--whitelist`、`--verbose` 等），优先级高于 `server.json`，便于临时调试；运行 `./stardew-headless --help` 查看完整清单。

## 游戏内 `!` 指令与终端控制台

> 原版客户端会在本地拦截所有 `/` 开头的输入，因此在游戏聊天框内请使用 **`!`** 前缀（终端控制台可直接输入命令名，无需前缀）。

### 公开指令（所有玩家可用）
- `!whoami` — 查看角色名、真实 64 位 `UniqueMultiplayerID`、管理员状态、位置与金币
- `!who` — 查看在线真人玩家、`ID`、`[ADMIN]` 标记与所在地图
- `!time` — 查看当前日期、时间、在线人数与暂停状态
- `!status` — 查看服务器运行时间、日期/天气、在线人数、小屋数、主农舍等级、备份数、白名单与封禁数
- `!help` — 查看指令清单

### 管理员指令（仅 `admins.json` 中玩家及终端控制台可用）
- `!pause` / `!resume` — 手动暂停或恢复游戏时钟（并保护不被 `DedicatedServer.Tick` 覆盖）
- `!settime <600..2600>` — 跳转时间（10 分钟步进，`HHMM` 格式，如 `!settime 1200`）
- `!sleep` — **单人/多人均立即生效**：全员上床则虚拟主机立刻陪睡；否则先将室外玩家安全切入室内并直接传送回各自小屋床位过夜（免扣诊费与晕倒账单信）
- `!save` — 立即在主线程同步执行原版 XML 存盘
- `!backup` / `!backups` — 立即存盘并打包一份 ZIP 备份到 `backups/`，或列出最新备份
- `!buildcabin [1..4]` — 在农场安全空地立即新建联机小屋（上限 7 间）
- `!upgradehouse [1..3]` — 升级虚拟主机主农舍（`1`=厨房、`2`=二楼、`3`=地窖）
- `!money <amount>` — 设置农场资金
- `!kick <id|name>` / `!ban <id|name>` / `!bans` / `!unban <userId|name|all>` — 踢出、封禁、查看封禁列表与解封
- `!whitelist <status|on|off|list|add <id>|remove <id>|addname <name>|removename <name>>` — 热开关与管理白名单（持久化至 `whitelist.json`）
- `!admin <list|add <id>|remove <id>|addname <name>|removename <name>>` — 在线管理管理员白名单并原子持久化至 `admins.json`
- `!stop` / `stop` — 保存进度并优雅停服

## 合规说明

- 本仓库**不包含**任何正版游戏的 `.dll`、`.dylib`、`.so`、`.xnb` 资产或反编译源码。
- 发布构建仅在编译期以 `<Private>false</Private>` 与 `<ExcludeFromSingleFile>true</ExcludeFromSingleFile>` 引用正版托管程序集，运行期从玩家本机游戏目录按需动态加载托管与原生库，并通过 MSBuild 自动校验零游戏程序集泄漏。
- 仅使用官方直连 IP/LAN 协议（`Lidgren.Network`）与 `NullSDKHelper`，不涉及任何 Steam/GOG 正版校验或 DRM 绕过。
