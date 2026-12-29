<div align="center">

<p><img src="docs/assets/social-preview.png" alt="StardewHeadlessServer Banner" width="100%" /></p>

# 🌾 StardewHeadlessServer

**《星露谷物语》1.6.15 纯 C# 跨平台独立无头专用服务器**

*纯无头 · 零图形依赖 · 单文件直启 · 原版 / SMAPI 双模式 · 内置 SteamCMD & Docker 部署*

[![Release](https://img.shields.io/github/v/release/Zennho/StardewHeadlessServer?style=flat-square&color=2ea44f&label=Release)](https://github.com/Zennho/StardewHeadlessServer/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg?style=flat-square)](LICENSE)
[![.NET 6.0](https://img.shields.io/badge/.NET-6.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Stardew Valley](https://img.shields.io/badge/Stardew%20Valley-1.6.15-f4a261?style=flat-square)](https://www.stardewvalley.net/)
[![Platforms](https://img.shields.io/badge/Platform-Linux%20%7C%20macOS%20%7C%20Windows-informational?style=flat-square)](https://github.com/Zennho/StardewHeadlessServer/releases)
[![Docker](https://img.shields.io/badge/Docker-linux%2Famd64-2496ED?style=flat-square&logo=docker&logoColor=white)](Dockerfile)
[![Pure Headless](https://img.shields.io/badge/HeadlessNullGL-Zero%20GUI%20Deps-success?style=flat-square)](#核心特点)

**简体中文** · [English](README.en.md)

[免费试玩](#免费试玩服务器) · [核心特点](#核心特点) · [方案对比](#方案对比) · [架构总览](#双模式架构总览) · [快速开始](#快速开始) · [玩家连服](#玩家如何连接服务器) · [SMAPI / Mod](#smapi-与-mod-支持可选双模式) · [配置说明](#serverjson-配置环境变量与-cli-参数) · [指令大全](#游戏内--指令与终端控制台) · [FAQ](#常见问题faq) · [开源协议](#开源协议)

</div>

---

**StardewHeadlessServer** 是基于正版 `.NET 6.0` 程序集的纯 C# 独立无头宿主，直接驱动《星露谷物语》`1.6.15` 原版游戏引擎，让你可以在 Linux VPS、NAS、Docker 容器或个人电脑上长期无人值守地运行多人联机农场。

> **免责声明**：本仓库不包含任何正版游戏的 `.dll`、`.dylib`、`.so`、`.xnb` 资产或反编译源码。请确保你已合法购买正版《星露谷物语》。

---

## 免费试玩服务器

项目已开放一台公开免费试玩服务器，欢迎直接进服体验无头专用服务器联机效果：

- **服务器地址**：`124.220.14.71`（默认端口 UDP `24642`，输入 `124.220.14.71` 或 `124.220.14.71:24642` 均可）
- **游戏版本**：正版《星露谷物语》`1.6.15`
- **加入方式**：启动游戏 → **合作（Co-op）** → **加入局域网游戏（Join LAN Game）** → 输入 `124.220.14.71` 即可连接

> [!NOTE]
> 试玩服务器仅用于公开体验与功能测试，存档可能会不定期维护或重置。更多连接说明见 [玩家如何连接服务器](#玩家如何连接服务器)。

---

## 核心特点

- 🎮 **100% 原版完整玩法**：直接复用正版 `1.6.15` 托管引擎与原生 XML 存档格式，完整保留农耕、NPC 日程与商店、联机小屋与建筑、矿洞战斗、钓鱼采集、社区中心献祭、节日与多人互斥锁机制。
- 🧠 **彻底脱离图形界面（`HeadlessNullGL`）**：全平台（Linux / macOS / Windows）均统一内置纯 C# 内存 OpenGL 实现，强制启用无头虚拟驱动，**无需安装任何图形界面、窗口服务或显示系统依赖，开箱即用无需任何图形配置**；完整维护内存纹理（含未压缩像素与 DXT 压缩块、`Texture2D.SetData/GetData`）、VBO/IBO 与 Shader/FBO 状态。
- 📦 **纯 C# 跨平台单文件直启**：发布为 `linux-x64` / `osx-x64` / `win-x64` 单一独立可执行文件，**零 C/C++ 启动器、零 Shell 脚本依赖**。配置统一归口 `server.json`（首次运行自动生成模板，支持注释与尾随逗号），优先级严格遵循 `server.json < 环境变量 < CLI 参数`。
- 🧩 **原版 & SMAPI 托管双模式**：
  - 默认 **原版模式**（`mods.enabled: false`）：基于 `Mono.Cecil` 执行零磁盘修改的内存 IL 织入，开销最低、兼容性稳固；
  - 可选 **SMAPI 托管模式**（`mods.enabled: true` / `--mods`）：自动下载并静默安装 SMAPI（支持离线包与自定义镜像），通过 `DOTNET_STARTUP_HOOKS` + 内置桥接 Mod 保持零弹窗与 `NullSDKHelper`；SteamCMD 更新游戏后自动同步 `StardewModdingAPI.deps.json`；支持 `modFarmId` 扩展/Mod 农场，人数与联机小屋上限自动放宽至 `64`。
- 🚀 **内置 SteamCMD & 极简 Docker 部署**：无需桌面版 Steam 客户端，支持 `--install-game` / `--update-game` / `steamCmd.autoUpdateOnStart`，密码与 Steam Guard 验证码仅在内存读取或交互输入，绝不落盘；提供极简 `linux/amd64` 容器镜像与 `docker-compose.yml`，`exec` 托管 PID 1 实现优雅存盘停服。
- 🔄 **同机双开隔离**：注入 `NullSDKHelper`，与本机 Steam 客户端完全隔离，可直接双开连入 `127.0.0.1` 联调或游玩。
- 🛡️ **生产级运维治理**：
  - **独立存档与自动备份**：隔离存储至 `<saveDir>/Saves`，支持每日自动 ZIP 压缩备份与轮转清理（`<saveDir>/backups`）；
  - **跨平台滚动文件日志**：默认统一写入 `<saveDir>/logs/latest.log`（UTF-8 无 BOM + 跨进程安全锁），支持按天 + 按体积分卷归档为 `yyyy-MM-dd-N.log.gz`、同日重启续写与按份数自动清理（原版与 SMAPI 模式合并保存于同一每日日志文件）；
  - **启动后台自动检查更新**：默认后台非阻塞检查 GitHub Releases（REST API 主通道 + `/releases/latest` HTTP 302 抗限流兜底 + SemVer 2.0.0），发现新版本时在终端、日志文件及管理员 `!status` 中提示，绝不阻塞或中断开服；
  - **权限与防卡死**：持久化管理员（`admins.json`）、白名单（`whitelist.json`）、封禁/解封、`!sleep` 无痛全员过夜、`!buildcabin` / `!upgradehouse`，以及 `NamingMenu`、`QuestionEvent`、卡死事件自动兜底；
  - **多语言自适应聊天回复**：自动跟随每个玩家客户端的 `LanguageCode` 下发中文/英文文案与匹配字体（彻底修复中文被英文点阵字体渲染成 `※` 方框的问题），统一「标题 + `- ` 条目」区块排版并显示本地化地点名。

---

## 方案对比

| 对比维度 | StardewHeadlessServer | 传统桌面 / VNC / Xvfb 挂机 |
| --- | --- | --- |
| 图形依赖 | **完全零依赖**（纯 C# `HeadlessNullGL`） | 需完整桌面环境或 `Xvfb` + Mesa/X11 |
| 音频依赖 | 静音 `DummyAudioEngine` + `dummy` 驱动 | 需 ALSA/PulseAudio 或虚拟声卡 |
| 部署形态 | **单文件二进制** / 极简 Docker 镜像 | 需手工配置运行脚本与显示会话 |
| 同机双开测试 | 原生支持（`NullSDKHelper` 隔离） | 容易与 Steam 会话冲突 |
| Mod / SMAPI | 原版 / SMAPI 一键双模式 + 自动装 SMAPI | 需手动安装配置与维护窗口 |
| 运维能力 | 滚动日志、自动 ZIP 备份、白名单、更新检测、`!sleep`、优雅停服 | 依赖第三方插件或手工操作 |

---

## 双模式架构总览

```mermaid
flowchart LR
    CLI["单文件入口 stardew-headless"] --> CFG["配置合并 (JSON < Env < CLI)"]
    CFG --> LOG["统一滚动日志 (latest.log / yyyy-MM-dd-N.log.gz)"]
    CFG --> UPD["后台更新检查 (API + 302 兜底)"]
    CFG --> PREP["SteamCMD / SMAPI 自动准备"]
    PREP -->|"mods.enabled = false"| VANILLA["原版无头模式 (Mono.Cecil 内存 IL 织入)"]
    PREP -->|"mods.enabled = true"| SMAPI["SMAPI 托管模式 (DOTNET_STARTUP_HOOKS + 桥接 Mod)"]
    VANILLA --> GL["HeadlessNullGL (零依赖内存 OpenGL)"]
    SMAPI --> GL2["StartupHook + HeadlessNullGL + Harmony"]
    GL --> NET["原版 Lidgren UDP 服务器 (默认端口 24642)"]
    GL2 --> NET
    SMAPI --> LOG
```

---

## 快速开始

### 方式 A：下载预编译单文件直启（推荐）

前往 [GitHub Releases](https://github.com/Zennho/StardewHeadlessServer/releases) 下载对应平台发行包并解压：

- `stardew-headless-*-linux-x64.tar.gz` — Linux (`x64`)
- `stardew-headless-*-osx-x64.tar.gz` — macOS (`x64`)
- `stardew-headless-*-win-x64.zip` — Windows (`x64`)
- `stardew-headless-*-docker.tar.gz` — Docker Compose 部署套件

```bash
# 1. 查看当前版本与检查是否有更新（可选）
./stardew-headless --version
./stardew-headless --check-update

# 2. 生成默认 server.json（可选，直接启动时若不存在也会自动生成）
./stardew-headless --init-config

# 3. 若本机未安装游戏，可通过内置 SteamCMD 一次交互登录拉取正版文件至 ./game
./stardew-headless --install-game --steam-user "你的Steam用户名"

# 4. 启动服务器（自动探测 ./game 或本机 Steam 库）
./stardew-headless
```

> 也可指定自定义配置文件：`./stardew-headless /path/to/my-server.json` 或 `./stardew-headless -c /path/to/my-server.json`。  
> Windows 下直接双击 `stardew-headless.exe` 或在终端执行 `.\stardew-headless.exe`。

### 方式 B：Docker Compose 一键部署（Linux VPS 推荐）

使用仓库提供的 [`Dockerfile`](Dockerfile)（`linux/amd64`，零图形依赖 + 预装 32 位 `SteamCMD`）与 [`docker-compose.yml`](docker-compose.yml)，所有配置、存档、备份、日志、游戏文件与 Steam 会话均持久化在 `./data`：

```bash
# 1. 首次交互登录并拉取正版游戏到 ./data/game（凭证持久缓存在 ./data/steam-home）
docker compose run --rm stardew-server --install-game

# 2. （可选）安装 SMAPI 并将服务端 Mod 放入 ./data/mods，同时在 docker-compose.yml 设 MODS_ENABLED: "true"
docker compose run --rm stardew-server --install-smapi

# 3. 后台启动服务器（UDP 24642）
docker compose up -d

# 4. 接入控制台输入管理指令（Ctrl+P 再 Ctrl+Q 脱离，不停止容器）
docker attach stardew-headless

# 5. 优雅存盘停服（SIGTERM 直达 PID 1，标准退出码 0）
docker compose stop
```

> 本地开发验证时，先发布 `dist/linux-x64/stardew-headless`，再将 `docker-compose.yml` 中的 `target` 改为 `from-local`（或执行 `docker build --platform linux/amd64 --target from-local -t stardew-headless:local .`）。

### 方式 C：从源码编译与运行测试

> MSBuild 会自动探测本机正版游戏目录；若安装在非默认路径，请通过 `-p:StardewGameDir="<游戏目录>"` 或环境变量 `STARDEW_GAME_DIR` 指定。

```bash
# macOS (osx-x64)
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r osx-x64 -o dist/osx-x64

# Linux (linux-x64)
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r linux-x64 -o dist/linux-x64

# Windows (win-x64)
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r win-x64 -o dist/win-x64

# 运行单元测试
dotnet test tests/StardewHeadlessServer.Tests/StardewHeadlessServer.Tests.csproj -c Release
```

每个输出目录仅包含单个独立可执行文件，发布后 MSBuild 目标 `VerifyNoGameAssetsPublished` 会自动校验零正版游戏与 SMAPI/Harmony DLL 泄漏。

---

## 玩家如何连接服务器

1. 启动正版《星露谷物语》客户端（`1.6.15`；若服务器启用了内容类 Mod，需保持双端 Mod 版本一致）。
2. 进入主菜单 → **合作（Co-op）** → **加入局域网游戏（Join LAN Game）**。
3. 输入服务器地址：`服务器公网IP:24642`（若使用默认端口 `24642` 可直接填 IP；同机双开测试填写 `127.0.0.1`）。
4. 选择或创建联机农夫角色即可进服。

> [!IMPORTANT]
> 云服务器安全组、路由器端口转发及本机防火墙必须放行 **UDP** 协议的 `24642` 端口（或你自定义的 `port`），**不是 TCP**。

---

## 核心进阶功能

### 内置无桌面游戏拉取/更新（默认 `DepotDownloader` + 兼容 `SteamCMD`）

无需安装桌面 Steam 客户端，程序默认优先使用原生 64 位 [`DepotDownloader`](https://github.com/SteamRE/DepotDownloader) 引导与拉取（AppID `413150`），彻底规避旧版 `SteamCMD` 对含 `!`、`$`、`%`、`"`、`'`、`;`、`+`、空格等特殊字符密码的解析失败问题；同时保留 `SteamCMD` 作为兼容备选：

```bash
# 仅拉取/校验游戏文件到 ./game 后退出（支持特殊字符密码、手机 App 一键批准；直接回车用户名可切换扫码）
./stardew-headless --install-game --steam-user "你的Steam登录账户名"

# 或直接使用手机 Steam App 扫码登录（无需输入账号密码）
./stardew-headless --install-game --steam-qr

# 若偏好手动输入 5 位 Steam 令牌动态码，可跳过手机推送批准
./stardew-headless --install-game --steam-user "你的Steam登录账户名" --steam-no-mobile

# 启动前强制检查并更新游戏文件（SMAPI 模式下更新后会自动同步 StardewModdingAPI.deps.json）
./stardew-headless --update-game
```

> **安全与输入法说明**：Steam 密码与验证码仅支持交互输入或通过内存环境变量 `STEAM_PASSWORD` / `STEAM_GUARD_CODE` 传入，绝不写入配置文件或日志文件。输入密码时请确认本地输入法为**英文半角**（Steam 密码不支持中文全角符号如 `！`）；Docker 凭证持久缓存在 `./data/steam-home/.local/share/IsolatedStorage`。

### SMAPI 与 Mod 支持（可选双模式）

默认 `mods.enabled: false`（纯原版模式）。开启 `mods.enabled: true` 或传入 `--mods` 后切换为 SMAPI 托管模式：

```bash
# 1. 自动下载并静默安装 SMAPI（可用 --smapi-zip 指定本地离线安装包）
./stardew-headless --install-smapi

# 2. 将服务端兼容 Mod 解压到 ./mods

# 3. 以 SMAPI 模式启动
./stardew-headless --mods
```

- 支持离线安装包 `mods.smapiZipPath` 与自定义下载镜像 `mods.smapiDownloadUrl`。
- 支持 1.6 扩展及 Mod 自定义农场：`modFarmId`（例如 `"MeadowlandsFarm"` 或 SVE 农场 ID）。
- SMAPI 模式下 `maxPlayers` 与 `startingCabins` 校验自动放宽至 `64`。
- **Mod 选型建议**：内容/机制类 Mod（如 Content Patcher、SpaceCore、SVE）需双端版本一致；纯客户端 UI/视觉 Mod（如 UI Info Suite 2、Lookup Anything）请勿放入服务端 `mods/`。大型整合包建议预留 2~4 GB 内存。

### 滚动文件日志持久化与终端高对比度配色

默认将运行日志统一写入 `<saveDir>/logs/`（UTF-8 无 BOM + 跨进程文件锁，Minecraft 风格 `latest.log` + 每日归档）：
- 无论是原版模式，还是 SMAPI 模式的父进程编排器与子进程桥接 Mod，均统一实时写入同一个 `latest.log`（不再拆分 `server` 与 `smapi` 日志文件）；
- 跨天、超体积或重启检测到旧日期日志时，自动归档并 GZip 压缩为 `yyyy-MM-dd-N.log.gz`（设为 `compress: false` 可保存为明文 `.log`），并按份数自动清理旧归档（兼容清理旧版 `server-*` / `smapi-*` 历史归档）；
- 内置终端高对比度按级别着色（`auto` / `dark` / `light` / `none`），同时非破坏性地将高对比度 `ConsoleColorScheme` / `ConsoleColorSchemes` 同步至 `smapi-internal/config.user.json`（保留你的其它自定义项）；
- 可通过 `logging.enabled: false`、`LOG_TO_FILE=false` 或 `--no-log-file` 关闭文件日志，或通过 `logging.colorMode` / `LOG_COLOR` / `--log-color` / `--no-log-color` 调整着色模式。

### 启动自动检查更新

正常启动（非 `--install-game` / `--install-smapi`）时默认在**后台非阻塞**检测 GitHub Releases 新版本（REST API 主通道 + `/releases/latest` 302 重定向抗限流兜底），发现新版本时在终端、日志文件及管理员 `!status` 中提示；网络异常、超时或限流不会影响开服。可使用 `--check-update` 立即检查，或通过 `--no-update-check` / `UPDATE_CHECK_ENABLED=false` 关闭。

---

## `server.json` 配置、环境变量与 CLI 参数

完整参考模板见 [`server.example.json`](server.example.json)（支持 JSON 注释与尾随逗号），配置优先级：`server.json` < **环境变量** < **CLI 参数**。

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
  "admins": { "ids": [], "names": [] },
  "whitelist": { "enabled": null, "ids": [], "names": [] },
  "steamCmd": {
    "enabled": false,
    "autoUpdateOnStart": false,
    "autoBootstrap": true,
    "backend": "auto",
    "depotDownloaderPath": "",
    "depotDownloaderVersion": "DepotDownloader_3.4.0",
    "depotDownloaderDownloadUrl": "",
    "useQrLogin": false,
    "noMobileConfirmation": false,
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
    "maxFiles": 30,
    "compress": true,
    "colorMode": "auto"
  },
  "updateCheck": {
    "enabled": true,
    "repository": "Zennho/StardewHeadlessServer",
    "timeoutSeconds": 5,
    "includePrerelease": false
  },
  "verbose": false
}
```

<details>
<summary><b>展开查看全部 `server.json` 字段说明</b></summary>

| 字段 | 默认值 | 说明 |
| --- | --- | --- |
| `gameDir` | `""`（自动探测） | 正版游戏目录（留空依次读取 `./game`、`STARDEW_GAME_DIR`、Steam `libraryfolders.vdf` 与平台默认路径） |
| `port` | `24642` | Lidgren UDP 监听端口（`1..65535`） |
| `farmName` | `"Stardew"` | 农场名称（匹配既有存档最新目录，否则创世） |
| `hostName` | `"ServerHost"` | 隐藏虚拟专用主机角色名 |
| `farmType` | `0` | 农场类型（`0`=标准, `1`=河边, `2`=森林, `3`=山顶, `4`=荒野, `5`=四角, `6`=海滩） |
| `modFarmId` | `null` | 1.6 扩展或 Mod 自定义农场 ID（如 `"MeadowlandsFarm"`），优先级高于 `farmType` |
| `startingCabins` | `3` | 起始/最少联机小屋数量（原版 `1..7`，SMAPI 模式 `1..64`） |
| `cabinsSeparate` | `false` | 是否将联机小屋分散放置 |
| `saveDir` | `"./saves"` | 独立存档与配置根目录（相对路径基于配置文件目录解析） |
| `saveName` | `null` | 指定要加载的存档目录名（精确或前缀匹配） |
| `maxPlayers` | `8` | 最大在线玩家数（原版 `2..16`，SMAPI 模式 `2..64`） |
| `maxBackups` | `28` | 每日自动存档 ZIP 备份保留份数（`0..365`，`0` 关闭自动备份） |
| `admins.ids` / `admins.names` | `[]` | 预设管理员 64 位 ID / 角色名（角色名首次进服自动绑定 ID 到 `admins.json`） |
| `whitelist.enabled` | `null` | `true`/`false` 强制开关白名单，`null` 沿用 `whitelist.json`（默认关闭） |
| `whitelist.ids` / `whitelist.names` | `[]` | 预设白名单玩家 ID / 角色名（首次进服自动绑定 ID 到 `whitelist.json`） |
| `steamCmd.enabled` | `false` | 缺失游戏目录时是否自动调用下载后端拉取 |
| `steamCmd.autoUpdateOnStart` | `false` | 启用自动拉取时是否在每次启动检查游戏更新 |
| `steamCmd.autoBootstrap` | `true` | 本机缺失下载工具时是否自动从官方地址下载 |
| `steamCmd.backend` | `"auto"` | 下载后端（`auto` 优先 `DepotDownloader` / `depotdownloader` / `steamcmd`） |
| `steamCmd.depotDownloaderPath` | `""` | 显式指定 `DepotDownloader` 可执行文件路径或命令名 |
| `steamCmd.depotDownloaderVersion` | `"DepotDownloader_3.4.0"` | 自动引导 `DepotDownloader` 的版本标签（也可填 `"latest"`） |
| `steamCmd.depotDownloaderDownloadUrl` | `""` | 自定义 `DepotDownloader` 下载镜像或直链 |
| `steamCmd.useQrLogin` | `false` | 是否使用手机 Steam App 扫码登录（仅 `DepotDownloader` 支持） |
| `steamCmd.noMobileConfirmation` | `false` | 是否跳过手机推送批准，改用 5 位令牌动态码 |
| `steamCmd.executablePath` | `""` | 显式指定 `steamcmd` 可执行文件路径或命令名 |
| `steamCmd.toolDir` / `installDir` | `"./steamcmd"` / `"./game"` | 自动引导 `steamcmd` 与游戏安装目录 |
| `steamCmd.appId` | `413150` | Steam AppID（正版《星露谷物语》为 `413150`） |
| `steamCmd.username` | `""` | Steam 用户名（也可使用 `STEAM_USERNAME`） |
| `steamCmd.validate` | `true` | 拉取/更新时是否执行完整性校验 |
| `steamCmd.platform` | `"auto"` | 目标平台（`auto` / `linux` / `windows` / `macos` / `native`） |
| `mods.enabled` | `false` | 是否启用 SMAPI 托管模式 |
| `mods.modsDir` | `"./mods"` | 第三方 Mod 存放目录 |
| `mods.autoInstallSmapi` | `true` | 缺失 SMAPI 时是否自动下载并静默安装 |
| `mods.smapiVersion` | `"latest"` | SMAPI 版本（`"latest"` 或指定版本号如 `"4.5.2"`） |
| `mods.smapiZipPath` | `""` | 本地离线 SMAPI installer ZIP（或 `install.dat`）路径 |
| `mods.smapiDownloadUrl` | `""` | 自定义 SMAPI 下载镜像或直链 |
| `mods.skipDraw` | `true` | 是否跳过绘制（`BeginDraw() => false`） |
| `mods.installConsoleCommandsMod` | `true` | 安装 SMAPI 时是否自动补充 `ConsoleCommands` Mod 至 `modsDir` |
| `mods.allowMenus` | `[]` | 允许在虚拟主机上保留、不被自动关闭的 Mod 菜单类型名 |
| `mods.extraSmapiArgs` | `[]` | 透传给 `StardewModdingAPI` 的额外命令行参数 |
| `logging.enabled` | `true` | 是否启用持久化滚动文件日志 |
| `logging.dir` | `""`（`<saveDir>/logs`） | 日志文件目录（相对路径基于配置文件目录解析） |
| `logging.maxFileSizeMb` | `20` | 单个日志文件最大 MB（`0..1024`，`0` 仅按天滚动） |
| `logging.maxFiles` | `30` | 保留的历史归档日志文件上限（`0..365`，`0` 不自动清理） |
| `logging.compress` | `true` | 是否将历史归档日志压缩为 `.log.gz` |
| `logging.colorMode` | `"auto"` | 终端日志着色模式（`auto` / `dark` / `light` / `none`，并同步至 SMAPI 配色） |
| `updateCheck.enabled` | `true` | 启动时是否后台非阻塞检查更新 |
| `updateCheck.repository` | `"Zennho/StardewHeadlessServer"` | GitHub 仓库（`owner/repo`） |
| `updateCheck.timeoutSeconds` | `5` | 检查更新 HTTP 超时秒数（`1..60`） |
| `updateCheck.includePrerelease` | `false` | 是否纳入预发布版本 |
| `verbose` | `false` | 是否输出详细调试日志 |

</details>

<details>
<summary><b>展开查看常用环境变量与 CLI 参数</b></summary>

| 类别 | 环境变量 | 对应说明 |
| --- | --- | --- |
| 游戏目录 | `STARDEW_GAME_DIR` | 正版游戏程序集目录 |
| Steam 下载后端 | `STEAMCMD_ENABLED` / `STEAMCMD_AUTO_UPDATE` / `STEAMCMD_BACKEND` / `DEPOTDOWNLOADER_PATH` / `DEPOTDOWNLOADER_VERSION` / `DEPOTDOWNLOADER_DOWNLOAD_URL` / `STEAMCMD_PATH` / `STEAMCMD_DIR` / `STEAM_INSTALL_DIR` | 自动拉取开关、后端选择、路径与安装目录 |
| Steam 凭证与验证 | `STEAM_USERNAME` / `STEAM_PASSWORD` / `STEAM_GUARD_CODE` / `STEAM_QR` / `STEAM_NO_MOBILE` | 登录账户名、仅内存读取的密码（支持特殊字符）、扫码与 5 位令牌动态码开关 |
| 下载加速 | `GITHUB_MIRROR` | GitHub 加速镜像前缀（如 `https://gh-proxy.org/`，设为 `off` 禁用内置备用镜像回退） |
| SMAPI / Mod | `MODS_ENABLED` / `MODS_DIR` / `SMAPI_AUTO_INSTALL` / `SMAPI_VERSION` / `SMAPI_ZIP_PATH` / `SMAPI_DOWNLOAD_URL` / `MODS_SKIP_DRAW` | SMAPI 模式与安装选项 |
| 日志持久化 | `LOG_TO_FILE` / `LOG_DIR` / `LOG_MAX_SIZE_MB` / `LOG_MAX_FILES` / `LOG_COMPRESS` / `LOG_COLOR` | 文件日志开关、目录、单文件上限、保留份数、归档压缩与终端着色模式 |
| 更新检查 | `UPDATE_CHECK_ENABLED` / `UPDATE_CHECK_REPO` / `UPDATE_CHECK_TIMEOUT_SECONDS` / `UPDATE_CHECK_PRERELEASE` | 后台检查开关、仓库、超时与预发布 |

执行 `./stardew-headless --help` 查看完整 CLI 覆盖参数（如 `--port`、`--mods`、`--log-dir`、`--no-log-file`、`--check-update`、`--no-update-check`、`--version` 等）。

</details>

<details>
<summary><b>展开查看项目目录结构</b></summary>

```text
StardewHeadlessServer.slnx
LICENSE                                 # MIT 开源协议
README.md / README.en.md                # 简体中文 / English 文档
server.example.json                     # 参考配置模板
Dockerfile                              # linux/amd64 极简容器镜像（零图形依赖 + SteamCMD）
docker-compose.yml                      # Docker Compose 一键部署编排
docker/entrypoint.sh                    # 容器入口脚本（PID 1 优雅停服）
src/
├── Directory.Build.props               # 统一管理自身程序集版本号（排除 *Ref 存根）
├── StardewGameReferences.props         # 编译期引用正版游戏程序集（绝不分发）
├── StardewHeadlessServer.Core/         # 纯逻辑核心（配置、日志、更新检查、SteamCMD/SMAPI 安装、备份、权限、聊天排版）
├── StardewHeadlessServer.Runtime/      # 共享无头运行时（补丁回调、状态机控制器、存档与指令执行）
├── StardewHeadlessServer.SmapiToolkitRef/ # SMAPI Toolkit 编译期存根（不分发）
├── StardewHeadlessServer.SmapiRef/     # SMAPI 公开 API 编译期存根（不分发）
├── StardewHeadlessServer.StartupHook/  # DOTNET_STARTUP_HOOKS 早期无头钩子（HeadlessNullGL + NullSDKHelper）
├── StardewHeadlessServer.Mod/          # 内置 SMAPI 桥接 Mod（Harmony 补丁、事件与控制台融合）
└── StardewHeadlessServer/              # 纯 C# 单文件入口、Mono.Cecil 内存 IL 织入与 SMAPI 编排器
tests/StardewHeadlessServer.Tests/      # xUnit 单元测试（51 项）
docs/                                   # 1.6.15 协议与架构逆向文档
```

</details>

---

## 游戏内 `!` 指令与终端控制台

> 游戏聊天框内请使用 **`!`** 前缀（原版客户端会本地拦截 `/` 前缀）；服务器终端控制台直接输入命令名即可。

### 聊天回复样式（多语言自适应）

```text
曼波一号 [私聊]：在线玩家 1/4
- 曼波一号 | 管理员 | 农舍
```

- **跟随客户端语言**：记录玩家聊天消息（msg `10`）中的 `LanguageCode`，回复沿用同一语言与字体（避免中文在英文点阵字体下渲染成 `※` 方框）。
- **干净排版**：统一「首行标题 + `- ` 条目」区块与本地化地点名，单块最多 6 条明细（超出自动折叠），终端仍输出单行纯文本日志便于检索。

### 公开指令（所有玩家可用）

| 指令 | 说明 |
| --- | --- |
| `!whoami` | 查看角色名、64 位 `UniqueMultiplayerID`、管理员身份、位置与金币 |
| `!who` | 查看在线真人玩家、身份与所在地点 |
| `!time` | 查看当前日期、时间、在线人数与暂停状态 |
| `!status` | 查看运行时长、模式、日期/天气、在线人数、小屋、主屋等级、备份/白名单/封禁数（管理员有新版本时额外显示更新提示） |
| `!mods` | 查看服务端已加载的 SMAPI Mod 清单 |
| `!help` | 查看指令清单 |

### 管理员指令（仅 `admins.json` 与终端控制台可用）

| 指令 | 说明 |
| --- | --- |
| `!pause` / `!resume` | 手动暂停或恢复游戏时钟 |
| `!settime <600..2600>` | 跳转时间（10 分钟步进，`HHMM` 格式） |
| `!sleep` | 立即触发全员安全回床过夜（单人/多人均生效，免扣晕倒诊费） |
| `!save` | 主线程立即执行原版 XML 存盘 |
| `!backup` / `!backups` | 立即存盘并生成 ZIP 备份到 `backups/`，或查看最新备份 |
| `!buildcabin [1..16]` | 在农场安全空地立即新建联机小屋（原版上限 7 间，SMAPI 模式上限 64 间） |
| `!upgradehouse [1..3]` | 升级虚拟主机主农舍（`1`=厨房、`2`=二楼、`3`=地窖） |
| `!money <amount>` | 设置农场资金 |
| `!kick <id\|name>` / `!ban <id\|name>` | 踢出或封禁在线玩家 |
| `!bans` / `!unban <userId\|name\|all>` | 查看封禁列表或解除封禁 |
| `!whitelist <status\|on\|off\|list\|add\|remove\|addname\|removename>` | 热开关与管理白名单 |
| `!admin <list\|add\|remove\|addname\|removename>` | 在线管理管理员权限 |
| `!stop` / `stop` | 存盘并优雅停服 |

---

## 退出码速查表

| 退出码 | 含义 |
| :---: | --- |
| `0` | 正常退出，或 `--help` / `--version` / `--init-config` / `--install-game` / `--install-smapi` / `--check-update` 成功 |
| `1` | 原版或 SMAPI 模式启动/运行期间发生致命异常 |
| `2` | `server.json`、环境变量或 CLI 参数校验失败 |
| `3` | 未找到正版游戏程序集目录（缺少 `Stardew Valley.dll`） |
| `4` | SteamCMD 拉取或更新失败 |
| `5` | 无头内存图形后端（`HeadlessNullGL`）初始化失败（如缺少游戏自带 SDL2 原生库） |
| `6` | SMAPI 安装或完整性校验失败 |
| `7` | `--check-update` 检查更新失败 |

---

## 常见问题（FAQ）

<details>
<summary><b>为什么必须使用 <code>!</code> 前缀而不是 <code>/</code>？</b></summary>
原版客户端会在本地直接拦截并吞掉所有 <code>/</code> 开头的聊天指令，因此服务器统一使用 <code>!</code> 作为聊天指令前缀（同时也兼容少数不会被客户端拦截的已知 <code>/</code> 动词）。
</details>

<details>
<summary><b>如何让自己成为服务器第一个管理员？</b></summary>
在 <code>server.json</code> 的 <code>admins.names</code> 中填写你的角色名后重启；或者直接进服输入 <code>!whoami</code> 查看自己的 64 位 ID，再在终端控制台执行 <code>admin add &lt;你的ID&gt;</code>。
</details>

<details>
<summary><b>服务器没人在线时会继续推进游戏时间吗？</b></summary>
不会。原版专用服务器机制在 0 人在线时会自动暂停时钟，玩家进服后恢复；管理员也可随时使用 <code>!pause</code> / <code>!resume</code> 手动控制。
</details>

<details>
<summary><b>为什么朋友连不上我的公网服务器？</b></summary>
请确认云服务器安全组与系统防火墙放行的是 <b>UDP</b> 端口（默认 <code>24642/udp</code>），且客户端与服务端均为《星露谷物语》<code>1.6.15</code>（启用内容 Mod 时需确保双端版本一致）。
</details>

---

## 合规说明与技术文档

- 本仓库**不包含**任何正版游戏的 `.dll`、`.dylib`、`.so`、`.xnb` 资产或反编译源码。
- 发布构建仅在编译期以 `<Private>false</Private>` 与 `<ExcludeFromSingleFile>true</ExcludeFromSingleFile>` 引用正版程序集，运行期从玩家本机游戏目录动态加载，并通过 MSBuild `VerifyNoGameAssetsPublished` 强校验零资产泄漏。
- 仅使用官方直连 IP/LAN 协议（`Lidgren.Network`）与 `NullSDKHelper`，不涉及任何 DRM 或正版校验绕过。

逆向与协议参考文档：
- [`docs/01-architecture-overview.md`](docs/01-architecture-overview.md) — 整体架构与传输成帧
- [`docs/02-protocol-messages.md`](docs/02-protocol-messages.md) — 消息协议、握手时序与聊天渲染要点
- [`docs/03-netcode-serialization.md`](docs/03-netcode-serialization.md) — Netcode 序列化机制
- [`docs/04-headless-server-blueprint.md`](docs/04-headless-server-blueprint.md) — 无头服务器实现蓝图

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。  
Stardew Valley 是 ConcernedApe 的商标；本项目为社区开源工具，与 ConcernedApe 及 Chucklefish 无官方隶属关系。

<div align="center">

**简体中文** · [English](README.en.md)

</div>
