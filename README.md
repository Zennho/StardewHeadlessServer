# StardewHeadlessServer — 《星露谷物语》1.6.15 纯 C# 跨平台独立无头服务器

本项目是基于正版 `.NET 6.0` 程序集的纯 C# 独立无头宿主，完整复用《星露谷物语》`1.6.15` 原版游戏引擎，提供 **100% 原版完整玩法**（农耕、NPC 日程与商店、建筑与联机小屋、矿洞战斗、钓鱼采集、社区中心献祭、节日、互斥锁与原版 XML 存档）。

启动入口为 **纯 C# 跨平台单文件自包含二进制（零 C/C++ 启动器、零 Shell 脚本依赖）**，支持 **macOS (`osx-x64`) / Linux (`linux-x64`) / Windows (`win-x64`)**，所有运行参数通过 **`server.json` 配置文件**管理：

- **单二进制直启**：双击或直接运行 `stardew-headless`（Windows 为 `stardew-headless.exe`），自动读取同目录 `server.json`；若不存在会自动生成默认模板。
- **零弹窗、零 GPU 渲染、零音频/图形系统库依赖**：启动最早期设置 `SDL_AUDIODRIVER=dummy`（macOS 同步设置 `SDL_HINT_MAC_BACKGROUND_APP=1`），禁用 `Sdl+Window.Show` 并覆写 `BeginDraw() => false`。Linux 下默认启用纯 C# 内存 OpenGL 后端（`HeadlessNullGL` + `SDL_VIDEODRIVER=dummy`），无需安装 `Xvfb`、Mesa、EGL 或任何 X11 库（同时支持通过 `graphicsBackend` 切回 `offscreen`/`xvfb`/`native`）。
- **与 Steam 客户端完全隔离**：注入 `NullSDKHelper`，可与 Steam 正版客户端同机双开直连 `127.0.0.1`。
- **跨平台自动探测游戏目录**：支持 `server.json` 的 `gameDir` 字段、环境变量 `STARDEW_GAME_DIR`、Steam `libraryfolders.vdf` 解析及 macOS/Linux/Windows 默认路径。
- **独立存档目录隔离与长期运维**：XML 存档位于 `<saveDir>/Saves`，支持每日自动 ZIP 备份与轮转清理（`<saveDir>/backups`）、管理员（`admins.json`）、白名单（`whitelist.json`）、封禁/解封、主农舍升级及 `NamingMenu`/`QuestionEvent` 防卡死兜底。

> 协议与架构逆向文档位于 [`docs/`](docs/)。

## 目录结构

```text
StardewHeadlessServer.slnx
server.example.json                     # 参考配置模板
Dockerfile                              # linux/amd64 极简无头容器（默认 NullGL，零 Xvfb/Mesa/X11 + 预装 SteamCMD）
docker-compose.yml                      # Docker Compose 一键部署编排
docker/
└── entrypoint.sh                       # 容器入口（持久化 Steam 会话并 exec 托管 PID 1，无需启动 Xvfb）
src/
├── StardewGameReferences.props         # 公共正版游戏程序集编译期引用配置
├── StardewHeadlessServer.Core/         # 纯逻辑核心（配置、SteamCMD/SMAPI 安装器、管理员/白名单、备份、指令解析）
├── StardewHeadlessServer.Runtime/      # 共享无头运行时（补丁回调、状态机控制器、存档与指令执行）
├── StardewHeadlessServer.SmapiToolkitRef/ # SMAPI Toolkit 接口编译期存根（不分发）
├── StardewHeadlessServer.SmapiRef/     # SMAPI 公开 API 编译期存根（不分发）
├── StardewHeadlessServer.StartupHook/  # DOTNET_STARTUP_HOOKS 早期无头钩子（零弹窗 + NullSDKHelper）
├── StardewHeadlessServer.Mod/          # 内置 SMAPI 桥接 Mod（Harmony 补丁、事件与控制台融合）
└── StardewHeadlessServer/              # 纯 C# 单文件入口、原版内存 IL 织入与 SMAPI 子进程编排器
tests/
└── StardewHeadlessServer.Tests/        # xUnit 单元测试
docs/                                   # 1.6.15 协议与架构逆向文档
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

> **Linux 无桌面服务器提示**：默认 `graphicsBackend: "auto"` 在 Linux 下自动启用零依赖纯 C# 内存 OpenGL 后端（`HeadlessNullGL` + `SDL_VIDEODRIVER=dummy`），**无需安装 `xvfb`、`libgl1`、`libegl1` 或任何 X11 包**即可直接运行 `./stardew-headless`（完整支持原版与 SMAPI 模式及 `Texture2D.GetData` 像素读写）。若遇到极少数依赖 GPU 光栅化 `RenderTarget2D` 回读的冷门 Mod，可通过 `--graphics-backend offscreen` 或 `--graphics-backend xvfb` 切回真实软件 OpenGL（需自行安装 Mesa/Xvfb）。也推荐直接使用下文 **Docker 一键部署**。

## 无 Steam 客户端部署（内置 SteamCMD 自动拉取/更新）

无需在服务器上安装桌面版 Steam 客户端，程序内置跨平台 `SteamCMD` 引导与拉取功能（AppID `413150`；因正版游戏版权要求，首次初始化仍需使用已购正版的 Steam 账号登录一次，之后凭证会由 `SteamCMD` 缓存复用）：

```bash
# 1. 仅拉取/校验正版游戏文件到 ./game 后退出（首次交互终端输入密码与 Steam Guard 验证码）
./stardew-headless --install-game --steam-user "你的Steam用户名"

# 2. 启动服务器（自动优先使用 ./game 中的正版文件）
./stardew-headless

# 3. 后续游戏更新时，可在启动前强制校验更新
./stardew-headless --update-game
```

也可以直接在 `server.json` 中启用 `steamCmd` 自动管理：

- `steamCmd.enabled`：设为 `true` 时，若检测不到游戏目录将自动拉取；
- `steamCmd.autoUpdateOnStart`：设为 `true` 时每次启动自动检查更新；
- `steamCmd.autoBootstrap`：本机未安装 `steamcmd` 时自动从 Valve 官方地址下载解压至 `toolDir`（默认 `./steamcmd`）；
- `steamCmd.installDir`：游戏拉取目录（默认 `./game`）；
- `steamCmd.username`：正版 Steam 用户名（也可通过 `STEAM_USERNAME` 传入；**密码与一次性验证码仅可通过环境变量 `STEAM_PASSWORD` / `STEAM_GUARD_CODE` 或终端交互传入，绝不写入配置文件或日志**）。

## SMAPI 与 Mod 支持（可选双模式）

默认情况下 `mods.enabled: false`，保持纯原版内存织入无头模式（零回归、最低内存占用）。开启 `mods.enabled: true`（或传入 `--mods`）后，程序自动切换为 **SMAPI 编排模式**：通过 `.NET 6` 原生 `DOTNET_STARTUP_HOOKS` 保留早期零弹窗与 `NullSDKHelper` 同机双开隔离，并自动释放内置桥接 Mod，将全部服主指令无缝注册到 SMAPI 控制台。

### 快速启用步骤

```bash
# 1. 自动下载并静默安装 SMAPI（也可通过 --smapi-zip 指定本地离线安装包）
./stardew-headless --install-smapi

# 2. 将服务端兼容 Mod 解压到 ./mods（纯 UI/视觉客户端 Mod 勿放入服务端）

# 3. 启用 SMAPI 模式启动（或将 server.json 的 mods.enabled 设为 true）
./stardew-headless --mods
```

- **离线/镜像支持**：支持 `mods.smapiZipPath`（本地 ZIP 或 `install.dat`）和 `mods.smapiDownloadUrl`（自定义镜像 URL）。
- **SteamCMD 联动**：使用 `--update-game` 更新正版游戏后，会自动同步修复 `StardewModdingAPI.deps.json`。
- **1.6 扩展与 Mod 农场**：通过 `modFarmId`（如 `"MeadowlandsFarm"` 或 SVE 自定义农场 ID）创建对应农场。
- **扩容 Mod 兼容**：SMAPI 模式下 `maxPlayers` 与 `startingCabins` 校验自动放宽至 `64`。
- **运维提示**：内容类 Mod（Content Patcher、SpaceCore、SVE 等）需双端版本一致；纯客户端 UI Mod（UI Info Suite 2、Lookup Anything 等）请勿放入服务端 `mods/`。大型整合包建议预留 2~4 GB 内存。

## Docker 一键部署（Linux VPS 推荐）

仓库提供开箱即用的 [`Dockerfile`](Dockerfile)（`linux/amd64`，默认启用零依赖 `NullGL` 后端，不含 Xvfb/Mesa/X11，仅含精简运行库与 32 位 `SteamCMD`）与 [`docker-compose.yml`](docker-compose.yml)，所有配置、存档、备份、游戏文件与 Steam 会话均持久化在 `./data` 卷中：

```bash
# 1. 首次交互登录并拉取正版游戏到 ./data/game（凭证缓存于 ./data/steam-home）
docker compose run --rm stardew-server --install-game

# 2. （可选）安装 SMAPI 并将服务端 Mod 放入 ./data/mods，同时在 docker-compose.yml 设 MODS_ENABLED: "true"
docker compose run --rm stardew-server --install-smapi

# 3. 后台启动服务器（UDP 24642）
docker compose up -d

# 4. 接入控制台输入命令（Ctrl+P 再 Ctrl+Q 脱离，不停止容器）
docker attach stardew-headless

# 5. 优雅存盘停服（SIGTERM 直达 PID 1，标准退出码 0）
docker compose stop
```

> 本地开发验证时，先发布 `dist/linux-x64/stardew-headless`，再将 `docker-compose.yml` 中的 `target` 改为 `from-local`（或直接运行 `docker build --platform linux/amd64 --target from-local -t stardew-headless:local .`）。

## `server.json` 配置文件说明

参考模板见 [`server.example.json`](server.example.json)（支持 JSON 注释与尾随逗号）：

```json
{
  "gameDir": "",
  "port": 24642,
  "farmName": "Stardew",
  "hostName": "ServerHost",
  "farmType": 0,
  "modFarmId": null,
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
  "steamCmd": {
    "enabled": false,
    "autoUpdateOnStart": false,
    "autoBootstrap": true,
    "executablePath": "",
    "toolDir": "./steamcmd",
    "installDir": "./game",
    "appId": 413150,
    "username": "",
    "validate": true,
    "platform": "auto"
  },
  "mods": {
    "enabled": false,
    "modsDir": "./mods",
    "autoInstallSmapi": true,
    "smapiVersion": "latest",
    "smapiZipPath": "",
    "smapiDownloadUrl": "",
    "skipDraw": true,
    "installConsoleCommandsMod": true,
    "allowMenus": [],
    "extraSmapiArgs": []
  },
  "logging": {
    "enabled": true,
    "dir": "",
    "maxFileSizeMb": 20,
    "maxFiles": 30
  },
  "updateCheck": {
    "enabled": true,
    "repository": "Zennho/StardewHeadlessServer",
    "timeoutSeconds": 5,
    "includePrerelease": false
  },
  "graphicsBackend": "auto",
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
| `modFarmId` | `null` | 可选：1.6 扩展或 Mod 自定义农场 ID（如 `"MeadowlandsFarm"`），优先级高于 `farmType` |
| `startingCabins` | `3` | 起始/最少联机小屋数量（原版 `1..7`，SMAPI 模式 `1..64`） |
| `cabinsSeparate` | `false` | 是否将联机小屋分散放置 |
| `saveDir` | `"./saves"` | 独立存档与配置根目录（相对路径基于配置文件所在目录解析） |
| `saveName` | `null` | 可选：指定要加载的存档目录名（精确或前缀匹配） |
| `maxPlayers` | `8` | 最大在线玩家数（原版 `2..16`，SMAPI 模式 `2..64`） |
| `maxBackups` | `28` | 每日自动存档 ZIP 备份保留份数（`0..365`，`0` 关闭自动备份） |
| `admins.ids` / `admins.names` | `[]` | 预设管理员 64 位 ID / 角色名（角色名首次进服自动绑定 ID 到 `admins.json`） |
| `whitelist.enabled` | `null` | `true`/`false` 强制开关白名单，`null` 沿用 `whitelist.json`（默认关闭） |
| `whitelist.ids` / `whitelist.names` | `[]` | 预设白名单玩家 ID / 角色名（首次进服自动绑定 ID 到 `whitelist.json`） |
| `steamCmd.enabled` | `false` | 缺失游戏目录时是否自动调用 SteamCMD 拉取 |
| `steamCmd.autoUpdateOnStart` | `false` | 启用 SteamCMD 时是否在每次启动检查游戏更新 |
| `steamCmd.autoBootstrap` | `true` | 本机缺失 `steamcmd` 时是否自动从 Valve 官方地址下载 |
| `steamCmd.executablePath` | `""` | 可选：显式指定 `steamcmd` 可执行文件路径或命令名 |
| `steamCmd.toolDir` / `installDir` | `"./steamcmd"` / `"./game"` | 自动引导 `steamcmd` 与游戏安装目录（相对配置文件解析） |
| `steamCmd.appId` | `413150` | Steam AppID（正版《星露谷物语》为 `413150`） |
| `steamCmd.username` | `""` | Steam 用户名（也可使用 `STEAM_USERNAME`） |
| `steamCmd.validate` | `true` | 拉取/更新时是否执行完整性校验 |
| `steamCmd.platform` | `"auto"` | 目标平台（`auto` / `linux` / `windows` / `macos` / `native`） |
| `mods.enabled` | `false` | 是否启用 SMAPI 托管模式（默认关闭，纯原版无头直启） |
| `mods.modsDir` | `"./mods"` | 第三方 Mod 存放目录（相对配置文件解析） |
| `mods.autoInstallSmapi` | `true` | 缺失 SMAPI 时是否自动下载并静默安装 |
| `mods.smapiVersion` | `"latest"` | SMAPI 版本（`"latest"` 或指定版本号如 `"4.5.2"`） |
| `mods.smapiZipPath` | `""` | 可选：本地离线 SMAPI installer ZIP（或 `install.dat`）路径 |
| `mods.smapiDownloadUrl` | `""` | 可选：自定义 SMAPI 安装包下载镜像或直链 |
| `mods.skipDraw` | `true` | 是否跳过绘制（`BeginDraw() => false`），遇依赖 `Rendered` 事件的 Mod 可设为 `false` |
| `mods.installConsoleCommandsMod` | `true` | 安装 SMAPI 时是否自动补充 `ConsoleCommands` Mod 至 `modsDir` |
| `mods.allowMenus` | `[]` | 允许在虚拟主机上保留、不被自动关闭的 Mod 菜单类型名 |
| `mods.extraSmapiArgs` | `[]` | 透传给 `StardewModdingAPI` 的额外命令行参数 |
| `logging.enabled` | `true` | 是否启用持久化滚动文件日志（UTF-8 无 BOM，实时刷盘） |
| `logging.dir` | `""`（默认 `<saveDir>/logs`） | 日志文件目录（相对路径基于配置文件所在目录解析）；支持 `LOG_DIR` 与 `--log-dir` |
| `logging.maxFileSizeMb` | `20` | 单个日志文件最大体积（MB，`0..1024`，`0` 表示仅按天滚动）；支持 `LOG_MAX_SIZE_MB` |
| `logging.maxFiles` | `30` | 保留的历史日志文件上限（`0..365`，`0` 表示不自动清理）；支持 `LOG_MAX_FILES` |
| `updateCheck.enabled` | `true` | 启动时是否在后台非阻塞检查 GitHub Releases 新版本（可用 `--no-update-check` 或 `UPDATE_CHECK_ENABLED=false` 关闭） |
| `updateCheck.repository` | `"Zennho/StardewHeadlessServer"` | 检查更新的 GitHub 仓库（`owner/repo`）；支持 `UPDATE_CHECK_REPO` |
| `updateCheck.timeoutSeconds` | `5` | 更新检查 HTTP 超时秒数（`1..60`）；支持 `UPDATE_CHECK_TIMEOUT_SECONDS` |
| `updateCheck.includePrerelease` | `false` | 是否将预发布版本纳入检查；支持 `UPDATE_CHECK_PRERELEASE` |
| `graphicsBackend` | `"auto"` | 图形后端：`auto`（Linux 默认 `nullgl`，macOS/Windows 默认 `native`）、`nullgl`（纯 C# 内存 OpenGL，零图形库依赖）、`offscreen`、`xvfb`、`native`；支持 `GRAPHICS_BACKEND` 与 `--graphics-backend` |
| `verbose` | `false` | 是否输出详细调试日志 |

> **日志持久化说明**：默认将日志写入 `<saveDir>/logs/`。原版模式及 SMAPI 父进程编排器写入 `server-yyyyMMdd.log`，SMAPI 子进程桥接 Mod 写入 `smapi-yyyyMMdd.log`（前缀隔离，避免跨进程写入冲突）。支持按天滚动、超体积自动分卷（`.1.log`、`.2.log`...）、同日重启续写与按份数自动清理旧日志；也可通过 `LOG_TO_FILE=false` 或 `--no-log-file` 关闭。

> **自动检查更新说明**：正常启动时默认在后台非阻塞请求 GitHub Releases API（匿名限流或失败时自动回退 `/releases/latest` 302 重定向检测），发现新版本时会在终端、日志文件及管理员 `!status` 中提示；也可执行 `./stardew-headless --check-update` 立即检查更新，或执行 `./stardew-headless --version` 查看当前版本号。网络失败不会阻塞或中断开服。

> 仍保留可选 CLI 覆盖参数（如 `--port`、`--game-dir`、`--save-dir`、`--admin`、`--admin-name`、`--whitelist`、`--verbose` 等），优先级高于 `server.json`，便于临时调试；运行 `./stardew-headless --help` 查看完整清单。

## 游戏内 `!` 指令与终端控制台

> 原版客户端会在本地拦截所有 `/` 开头的输入，因此在游戏聊天框内请使用 **`!`** 前缀（终端控制台可直接输入命令名，无需前缀）。

### 聊天回复样式

游戏内回复统一为「首行标题 + `- ` 条目」的多行区块，字段用 ` | ` 分隔，例如：

```text
曼波一号 [私聊]：在线玩家 1/4
- 曼波一号 | 管理员 | 农舍
```

- **跟随客户端语言**：回复沿用该玩家最近一次聊天消息里的 `LanguageCode`（msg 10），中文客户端显示中文、其余显示英文。原版聊天字体由该字段决定（`ChatBox.messageFont(language)`），若服务端固定用英文语言下发中文文本，客户端点阵字体缺字形就会渲染成 `※` 方框——这是旧版日志“乱码”的根因。
- **地点用显示名**：只显示本地化地点名（农舍/农场/矿洞 45 层），不再回显 `FarmHouse49ded7f-…` 这类实例唯一名。
- **控量**：单个区块最多 6 条明细，其余折叠为“另有 N 人/个”；整块作为一条聊天消息发送（原版聊天框最多保留 10 条）。
- **终端不受影响**：同一指令在服务器终端仍输出单行纯文本日志，便于 grep/检索。

### 公开指令（所有玩家可用）
- `!whoami` — 查看角色名、真实 64 位 `UniqueMultiplayerID`、管理员状态、位置与金币
- `!who` — 查看在线真人玩家、身份（管理员/成员）与所在地点
- `!time` — 查看当前日期、时间、在线人数与暂停状态
- `!status` — 查看服务器运行时间、模式（Vanilla/SMAPI）、日期/天气、在线人数、小屋数、主农舍等级、备份数、白名单与封禁数
- `!mods` — 查看服务端已加载的 SMAPI Mod 清单（原版模式下提示未启用）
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
