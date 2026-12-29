<div align="center">

<p><img src="docs/assets/social-preview.png" alt="StardewHeadlessServer Banner" width="100%" /></p>

# 🌾 StardewHeadlessServer

**Pure C# Cross-Platform Headless Dedicated Server for Stardew Valley 1.6.15**

*Pure Headless · Zero GUI Dependencies · Single-File Binary · Vanilla & SMAPI Dual-Mode · Built-in SteamCMD & Docker*

[![Release](https://img.shields.io/github/v/release/Zennho/StardewHeadlessServer?style=flat-square&color=2ea44f&label=Release)](https://github.com/Zennho/StardewHeadlessServer/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg?style=flat-square)](LICENSE)
[![.NET 6.0](https://img.shields.io/badge/.NET-6.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Stardew Valley](https://img.shields.io/badge/Stardew%20Valley-1.6.15-f4a261?style=flat-square)](https://www.stardewvalley.net/)
[![Platforms](https://img.shields.io/badge/Platform-Linux%20%7C%20macOS%20%7C%20Windows-informational?style=flat-square)](https://github.com/Zennho/StardewHeadlessServer/releases)
[![Docker](https://img.shields.io/badge/Docker-linux%2Famd64-2496ED?style=flat-square&logo=docker&logoColor=white)](Dockerfile)
[![Pure Headless](https://img.shields.io/badge/HeadlessNullGL-Zero%20GUI%20Deps-success?style=flat-square)](#key-features)

[简体中文](README.md) · **English**

[Demo Server](#free-demo-server) · [Features](#key-features) · [Comparison](#comparison) · [Architecture](#dual-mode-architecture) · [Quick Start](#quick-start) · [Connecting](#how-to-connect) · [SMAPI / Mods](#smapi--mod-support-optional-dual-mode) · [Configuration](#configuration-environment-variables--cli) · [Commands](#in-game--commands--console) · [FAQ](#faq) · [License](#license)

</div>

---

**StardewHeadlessServer** is a pure C# headless dedicated host built on top of the official `.NET 6.0` Stardew Valley `1.6.15` assemblies. It lets you run an unattended multiplayer farm 24/7 on a Linux VPS, NAS, Docker container, or desktop machine.

> **Disclaimer**: This repository does **not** contain any copyrighted game `.dll`, `.dylib`, `.so`, `.xnb` assets, or decompiled source code. You must own a legitimate copy of Stardew Valley.

---

## Free Demo Server

A public free trial server is live for anyone who wants to try headless dedicated multiplayer hosting right away:

- **Server Address**: `124.220.14.71` (default UDP port `24642`; enter either `124.220.14.71` or `124.220.14.71:24642`)
- **Game Version**: Official Stardew Valley `1.6.15`
- **How to Join**: Launch the game → **Co-op** → **Join LAN Game** → enter `124.220.14.71`

> [!NOTE]
> This public server is intended for trial and testing; saves may be maintained or reset periodically. See [How to Connect](#how-to-connect) for more details.

---

## Key Features

- 🎮 **100% Authentic Vanilla Gameplay**: Directly hosts the official `1.6.15` game engine and native XML save format — farming, NPC schedules & shops, cabins & buildings, mines, fishing, Community Center, festivals, and multiplayer mutexes all work identically to vanilla.
- 🧠 **Pure Headless — Zero GUI Dependencies (`HeadlessNullGL`)**: All platforms (Linux / macOS / Windows) unconditionally use the built-in pure C# in-memory OpenGL backend with headless virtual drivers — **no GUI, window server, or display system packages required, and no graphics configuration needed**. Supports in-memory textures (uncompressed & DXT compressed, `Texture2D.SetData/GetData`), VBO/IBO buffers, and shader/FBO state.
- 📦 **Pure C# Cross-Platform Single-File Binary**: Distributed as a single self-contained executable for `linux-x64`, `osx-x64`, and `win-x64` — **no C/C++ launcher and no shell wrapper scripts**. Configured via `server.json` (auto-generated on first launch, supports comments and trailing commas) with strict precedence: `server.json < Environment Variables < CLI Flags`.
- 🧩 **Vanilla & SMAPI Dual-Mode**:
  - **Vanilla mode** (default, `mods.enabled: false`): zero-disk-modification in-memory IL weaving via `Mono.Cecil` for minimal overhead and maximum stability.
  - **SMAPI mode** (`mods.enabled: true` / `--mods`): automatically downloads and silently installs SMAPI (supports offline zip and custom mirror URLs), preserves headless startup and `NullSDKHelper` via `DOTNET_STARTUP_HOOKS` plus a built-in bridge mod, auto-syncs `StardewModdingAPI.deps.json` after SteamCMD updates, supports 1.6/mod custom farms via `modFarmId`, and relaxes `maxPlayers` / `startingCabins` validation up to `64`.
- 🚀 **Built-in SteamCMD & Minimal Docker Suite**: No desktop Steam client needed. Supports `--install-game`, `--update-game`, and `steamCmd.autoUpdateOnStart`; Steam passwords and Guard codes are read only from memory/interactive input and never written to disk or logs. Includes a minimal `linux/amd64` `Dockerfile` and `docker-compose.yml` with `exec` PID 1 handling for graceful save-on-stop.
- 🔄 **Same-Machine Isolation**: Injects `NullSDKHelper` so the server never collides with a running Steam client — launch both locally and connect directly to `127.0.0.1`.
- 🛡️ **Production-Ready Operations**:
  - **Isolated Saves & Rotating ZIP Backups**: Saves live in `<saveDir>/Saves` with automatic daily ZIP backups and retention pruning in `<saveDir>/backups`;
  - **Rolling File Logging**: Persistent UTF-8 (no BOM) logs in `<saveDir>/logs/latest.log` with cross-process locking, daily/size-based GZip archiving (`yyyy-MM-dd-N.log.gz`), restart resume, and retention pruning — unified into a single daily log file across both vanilla and SMAPI modes;
  - **Non-Blocking Startup Update Check**: Checks GitHub Releases asynchronously on startup (REST API primary + `/releases/latest` HTTP 302 rate-limit fallback + SemVer 2.0.0). Prints updates to console, log file, and admin `!status` without ever blocking or aborting startup;
  - **Access Control & Anti-Softlock Guards**: Persistent admins (`admins.json`), whitelist (`whitelist.json`), kick/ban/unban, painless `!sleep` overnight advance, `!buildcabin` / `!upgradehouse`, and automatic handling of `NamingMenu`, `QuestionEvent`, and stuck host events;
  - **Per-Client Localized Chat Replies**: Tracks each player's `LanguageCode` from chat messages so Chinese clients receive Chinese with the proper bitmap font (no `※` missing-glyph boxes) and other clients receive English, formatted as compact multi-line blocks with localized location names.

---

## Comparison

| Dimension | StardewHeadlessServer | Desktop / VNC / Xvfb Hosting |
| --- | --- | --- |
| Graphics Dependencies | **None** (`HeadlessNullGL`) | Full desktop or `Xvfb` + Mesa/X11 |
| Audio Dependencies | Silent `DummyAudioEngine` + `dummy` driver | Requires ALSA/PulseAudio or virtual sink |
| Deployment | **Single binary** / minimal Docker image | Manual scripts & display session setup |
| Local Dual-Client Testing | Native (`NullSDKHelper` isolation) | Often conflicts with Steam session |
| Mod / SMAPI Support | Dual-mode + auto-installer + deps sync | Manual setup & window management |
| Operations | Rolling logs, auto ZIP backups, whitelist, update check, `!sleep`, graceful stop | Requires extra plugins or manual work |

---

## Dual-Mode Architecture

```mermaid
flowchart LR
    CLI["Single Binary stardew-headless"] --> CFG["Config Merge (JSON < Env < CLI)"]
    CFG --> LOG["Unified Rolling Log (latest.log / yyyy-MM-dd-N.log.gz)"]
    CFG --> UPD["Background Update Check (API + 302 Fallback)"]
    CFG --> PREP["SteamCMD / SMAPI Auto-Setup"]
    PREP -->|"mods.enabled = false"| VANILLA["Vanilla Mode (Mono.Cecil In-Memory IL Weaving)"]
    PREP -->|"mods.enabled = true"| SMAPI["SMAPI Mode (DOTNET_STARTUP_HOOKS + Bridge Mod)"]
    VANILLA --> GL["HeadlessNullGL (Zero-Dependency In-Memory OpenGL)"]
    SMAPI --> GL2["StartupHook + HeadlessNullGL + Harmony"]
    GL --> NET["Vanilla Lidgren UDP Server (Default Port 24642)"]
    GL2 --> NET
    SMAPI --> LOG
```

---

## Quick Start

### Option A: Prebuilt Single-File Binary (Recommended)

Download the archive for your platform from [GitHub Releases](https://github.com/Zennho/StardewHeadlessServer/releases) and extract it:

- `stardew-headless-*-linux-x64.tar.gz` — Linux (`x64`)
- `stardew-headless-*-osx-x64.tar.gz` — macOS (`x64`)
- `stardew-headless-*-win-x64.zip` — Windows (`x64`)
- `stardew-headless-*-docker.tar.gz` — Docker Compose deployment suite

```bash
# 1. Print current version or check for updates (optional)
./stardew-headless --version
./stardew-headless --check-update

# 2. Generate default server.json (optional; auto-created on first run)
./stardew-headless --init-config

# 3. If the game is not installed locally, fetch it into ./game via built-in SteamCMD
./stardew-headless --install-game --steam-user "your_steam_username"

# 4. Start the server (auto-detects ./game or local Steam libraries)
./stardew-headless
```

> Pass a custom config path via `./stardew-headless /path/to/my-server.json` or `./stardew-headless -c /path/to/my-server.json`.  
> On Windows, double-click `stardew-headless.exe` or run `.\stardew-headless.exe`.

### Option B: Docker Compose (Recommended for Linux VPS)

Uses [`Dockerfile`](Dockerfile) (`linux/amd64`, zero GUI deps + preinstalled 32-bit `SteamCMD`) and [`docker-compose.yml`](docker-compose.yml). All configs, saves, backups, logs, game files, and Steam credentials persist under `./data`:

```bash
# 1. First-time interactive login & download of Stardew Valley to ./data/game
docker compose run --rm stardew-server --install-game

# 2. (Optional) Install SMAPI, place server-compatible mods in ./data/mods, and set MODS_ENABLED: "true"
docker compose run --rm stardew-server --install-smapi

# 3. Start the server in the background (UDP 24642)
docker compose up -d

# 4. Attach to the console for commands (detach with Ctrl+P then Ctrl+Q)
docker attach stardew-headless

# 5. Gracefully save and stop (SIGTERM reaches PID 1, exit code 0)
docker compose stop
```

> For local image builds, publish `dist/linux-x64/stardew-headless` first and switch `target` in `docker-compose.yml` to `from-local` (or run `docker build --platform linux/amd64 --target from-local -t stardew-headless:local .`).

### Option C: Build from Source & Run Tests

> MSBuild automatically detects a local Stardew Valley installation. For non-default locations, pass `-p:StardewGameDir="<game_dir>"` or set `STARDEW_GAME_DIR`.

```bash
# macOS (osx-x64)
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r osx-x64 -o dist/osx-x64

# Linux (linux-x64)
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r linux-x64 -o dist/linux-x64

# Windows (win-x64)
dotnet publish src/StardewHeadlessServer/StardewHeadlessServer.csproj -c Release -r win-x64 -o dist/win-x64

# Run unit tests
dotnet test tests/StardewHeadlessServer.Tests/StardewHeadlessServer.Tests.csproj -c Release
```

Each output directory contains a single self-contained binary. The `VerifyNoGameAssetsPublished` MSBuild target guarantees no game, SMAPI, or Harmony DLLs are leaked into published outputs.

---

## How to Connect

1. Launch Stardew Valley `1.6.15` (if content mods are enabled on the server, both sides must match versions).
2. Go to **Co-op** → **Join LAN Game**.
3. Enter `YOUR_SERVER_IP:24642` (you can omit `:24642` when using the default port; use `127.0.0.1` for local dual-client testing).
4. Pick or create a farmhand and join.

> [!IMPORTANT]
> Open **UDP** port `24642` (or your configured `port`) in your cloud security group, router, and firewall — **not TCP**.

---

## Advanced Features

### Built-in Steam Auto-Installer (Default `DepotDownloader` + `SteamCMD` Fallback)

No desktop Steam client required (official AppID `413150`). By default the server prefers the native 64-bit [`DepotDownloader`](https://github.com/SteamRE/DepotDownloader) backend so passwords containing special characters (`!`, `$`, `%`, `"`, `'`, `;`, `+`, spaces, etc.) work reliably, while retaining `SteamCMD` as a compatibility fallback:

```bash
# Download/validate game files into ./game and exit (supports special-char passwords & mobile app approval; press Enter for QR login)
./stardew-headless --install-game --steam-user "your_steam_account_name"

# Or sign in directly by scanning a QR code with the Steam Mobile App
./stardew-headless --install-game --steam-qr

# Prefer entering a 5-digit Steam Guard code instead of mobile push approval
./stardew-headless --install-game --steam-user "your_steam_account_name" --steam-no-mobile

# Force game update before startup (auto-syncs StardewModdingAPI.deps.json in SMAPI mode)
./stardew-headless --update-game
```

> **Security**: Steam passwords and Steam Guard codes are only accepted interactively or via in-memory environment variables (`STEAM_PASSWORD` / `STEAM_GUARD_CODE`) and are never written to config files or logs. Make sure your keyboard layout is ASCII/English when typing passwords (Steam does not support full-width characters such as `！`). Docker login tokens persist under `./data/steam-home/.local/share/IsolatedStorage`.

### SMAPI & Mod Support (Optional Dual-Mode)

Vanilla mode is enabled by default (`mods.enabled: false`). Enable `mods.enabled: true` or pass `--mods` to run under SMAPI:

```bash
# 1. Download and silently install SMAPI (or pass --smapi-zip for an offline installer)
./stardew-headless --install-smapi

# 2. Extract server-compatible mods into ./mods

# 3. Start in SMAPI mode
./stardew-headless --mods
```

- Supports offline installers (`mods.smapiZipPath`) and custom download mirrors (`mods.smapiDownloadUrl`).
- Supports 1.6 and custom mod farms via `modFarmId` (e.g., `"MeadowlandsFarm"` or SVE farm IDs).
- Relaxes `maxPlayers` and `startingCabins` validation up to `64` in SMAPI mode.
- **Mod Guidance**: Content/gameplay mods (Content Patcher, SpaceCore, SVE) must match between server and clients. Avoid placing client-only UI/visual mods (UI Info Suite 2, Lookup Anything, etc.) in the server's `mods/` folder. Allocate 2–4 GB RAM for large modpacks.

### Persistent Rolling File Logging & High-Contrast Console Colors

Logs are unified into `<saveDir>/logs/` by default (UTF-8 no BOM, cross-process file lock, Minecraft-style `latest.log` + daily archive):
- Both vanilla mode and SMAPI mode (parent supervisor + SMAPI child bridge mod) write into the same `latest.log` (no longer split into separate `server` and `smapi` files);
- On midnight rollover, size limit, or startup with a previous day's log, archives and GZip-compresses into `yyyy-MM-dd-N.log.gz` (set `compress: false` for plain `.log`), and prunes old archives automatically (including legacy `server-*` / `smapi-*` archives);
- High-contrast ANSI console coloring by log level (`auto` / `dark` / `light` / `none`), automatically synced non-destructively to `ConsoleColorScheme` / `ConsoleColorSchemes` in `smapi-internal/config.user.json`;
- Disable file logging with `logging.enabled: false`, `LOG_TO_FILE=false`, or `--no-log-file`, and customize colors via `logging.colorMode`, `LOG_COLOR`, `--log-color`, or `--no-log-color`.

### Automatic Startup Update Check

On normal startup (excluding `--install-game` / `--install-smapi`), the server performs a single non-blocking check against GitHub Releases (REST API primary + `/releases/latest` HTTP 302 fallback against rate limits). Available updates appear in the console, log file, and admin `!status` without ever delaying or crashing startup. Use `--check-update` to check immediately or `--no-update-check` / `UPDATE_CHECK_ENABLED=false` to disable.

---

## Configuration, Environment Variables & CLI

See [`server.example.json`](server.example.json) for the reference template (JSON comments and trailing commas are supported). Precedence: `server.json` < **Environment Variables** < **CLI Flags**.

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
<summary><b>Expand full `server.json` field reference</b></summary>

| Key | Default | Description |
| --- | --- | --- |
| `gameDir` | `""` (auto-detect) | Game assembly directory (checks `./game`, `STARDEW_GAME_DIR`, Steam `libraryfolders.vdf`, and OS defaults) |
| `port` | `24642` | Lidgren UDP port (`1..65535`) |
| `farmName` | `"Stardew"` | Farm name (loads latest matching save or creates a new farm) |
| `hostName` | `"ServerHost"` | Hidden virtual dedicated host name |
| `farmType` | `0` | Farm type (`0`=Standard, `1`=Riverland, `2`=Forest, `3`=Hill-top, `4`=Wilderness, `5`=Four Corners, `6`=Beach) |
| `modFarmId` | `null` | 1.6 or custom mod farm ID (e.g., `"MeadowlandsFarm"`); overrides `farmType` |
| `startingCabins` | `3` | Initial/minimum cabin count (vanilla `1..7`, SMAPI `1..64`) |
| `cabinsSeparate` | `false` | Place cabins separately across the farm |
| `saveDir` | `"./saves"` | Isolated saves and metadata root (relative paths resolve against config directory) |
| `saveName` | `null` | Optional save folder name (exact or prefix match) |
| `maxPlayers` | `8` | Max online players (vanilla `2..16`, SMAPI `2..64`) |
| `maxBackups` | `28` | Daily ZIP backup retention count (`0..365`, `0` disables auto-backup) |
| `admins.ids` / `admins.names` | `[]` | Preset admin 64-bit IDs / farmer names (names auto-bind IDs to `admins.json` on join) |
| `whitelist.enabled` | `null` | `true`/`false` to override, `null` to reuse `whitelist.json` (defaults off) |
| `whitelist.ids` / `whitelist.names` | `[]` | Preset whitelist player IDs / farmer names |
| `steamCmd.enabled` | `false` | Automatically run Steam downloader if game files are missing |
| `steamCmd.autoUpdateOnStart` | `false` | Check for game updates on every start when enabled |
| `steamCmd.autoBootstrap` | `true` | Download the backend tool automatically if not found locally |
| `steamCmd.backend` | `"auto"` | Backend (`auto` prefers `DepotDownloader` / `depotdownloader` / `steamcmd`) |
| `steamCmd.depotDownloaderPath` | `""` | Explicit path or command name for `DepotDownloader` |
| `steamCmd.depotDownloaderVersion` | `"DepotDownloader_3.4.0"` | Release tag for auto-bootstrapping `DepotDownloader` (or `"latest"`) |
| `steamCmd.depotDownloaderDownloadUrl` | `""` | Custom mirror or direct URL for `DepotDownloader` archive |
| `steamCmd.useQrLogin` | `false` | Use Steam Mobile App QR login (`DepotDownloader` only) |
| `steamCmd.noMobileConfirmation` | `false` | Prefer entering a 5-digit Steam Guard code over mobile push approval |
| `steamCmd.executablePath` | `""` | Explicit path or command name for `steamcmd` |
| `steamCmd.toolDir` / `installDir` | `"./steamcmd"` / `"./game"` | Tool download and game install directories |
| `steamCmd.appId` | `413150` | Steam AppID (`413150` for Stardew Valley) |
| `steamCmd.username` | `""` | Steam username (or set `STEAM_USERNAME`) |
| `steamCmd.validate` | `true` | Run file integrity validation during install/update |
| `steamCmd.platform` | `"auto"` | Target platform (`auto` / `linux` / `windows` / `macos` / `native`) |
| `mods.enabled` | `false` | Enable SMAPI managed mode |
| `mods.modsDir` | `"./mods"` | Third-party mod directory |
| `mods.autoInstallSmapi` | `true` | Automatically download and install SMAPI if missing |
| `mods.smapiVersion` | `"latest"` | SMAPI version (`"latest"` or pinned e.g. `"4.5.2"`) |
| `mods.smapiZipPath` | `""` | Offline SMAPI installer ZIP (or `install.dat`) path |
| `mods.smapiDownloadUrl` | `""` | Custom SMAPI mirror or direct download URL |
| `mods.skipDraw` | `true` | Skip drawing (`BeginDraw() => false`) |
| `mods.installConsoleCommandsMod` | `true` | Install bundled `ConsoleCommands` mod into `modsDir` |
| `mods.allowMenus` | `[]` | Mod menu type names allowed to remain open on the virtual host |
| `mods.extraSmapiArgs` | `[]` | Extra CLI arguments forwarded to `StardewModdingAPI` |
| `logging.enabled` | `true` | Enable persistent rolling file logging |
| `logging.dir` | `""` (`<saveDir>/logs`) | Log output directory |
| `logging.maxFileSizeMb` | `20` | Max size per log file in MB (`0..1024`, `0` = daily only) |
| `logging.maxFiles` | `30` | Max retained archived log files (`0..365`, `0` = unlimited) |
| `logging.compress` | `true` | GZip-compress archived logs into `.log.gz` |
| `logging.colorMode` | `"auto"` | Terminal color mode (`auto` / `dark` / `light` / `none`; synced to SMAPI) |
| `updateCheck.enabled` | `true` | Enable background update check on startup |
| `updateCheck.repository` | `"Zennho/StardewHeadlessServer"` | GitHub repository (`owner/repo`) |
| `updateCheck.timeoutSeconds` | `5` | HTTP timeout in seconds (`1..60`) |
| `updateCheck.includePrerelease` | `false` | Include pre-release versions |
| `verbose` | `false` | Enable verbose debug logging |

</details>

<details>
<summary><b>Expand environment variables & CLI overview</b></summary>

| Area | Environment Variables | Notes |
| --- | --- | --- |
| Game Directory | `STARDEW_GAME_DIR` | Game assembly directory |
| Steam Downloader | `STEAMCMD_ENABLED`, `STEAMCMD_AUTO_UPDATE`, `STEAMCMD_BACKEND`, `DEPOTDOWNLOADER_PATH`, `DEPOTDOWNLOADER_VERSION`, `DEPOTDOWNLOADER_DOWNLOAD_URL`, `STEAMCMD_PATH`, `STEAMCMD_DIR`, `STEAM_INSTALL_DIR` | Backend selection, behavior & paths |
| Steam Credentials | `STEAM_USERNAME`, `STEAM_PASSWORD`, `STEAM_GUARD_CODE`, `STEAM_QR`, `STEAM_NO_MOBILE` | Account name, in-memory special-char-safe password, QR & 2FA code options |
| Download Mirror | `GITHUB_MIRROR` | GitHub mirror prefix (e.g. `https://gh-proxy.org/`; set `off` to disable built-in fallback mirror) |
| SMAPI / Mods | `MODS_ENABLED`, `MODS_DIR`, `SMAPI_AUTO_INSTALL`, `SMAPI_VERSION`, `SMAPI_ZIP_PATH`, `SMAPI_DOWNLOAD_URL`, `MODS_SKIP_DRAW` | SMAPI mode and installer settings |
| File Logging | `LOG_TO_FILE`, `LOG_DIR`, `LOG_MAX_SIZE_MB`, `LOG_MAX_FILES`, `LOG_COMPRESS`, `LOG_COLOR` | Rolling log toggle, path, size, retention, gzip compression & terminal colors |
| Update Check | `UPDATE_CHECK_ENABLED`, `UPDATE_CHECK_REPO`, `UPDATE_CHECK_TIMEOUT_SECONDS`, `UPDATE_CHECK_PRERELEASE` | Update checker toggle, repo, timeout & prerelease |

Run `./stardew-headless --help` for the complete list of CLI override flags (`--port`, `--mods`, `--log-dir`, `--no-log-file`, `--check-update`, `--no-update-check`, `--version`, etc.).

</details>

<details>
<summary><b>Expand project layout</b></summary>

```text
StardewHeadlessServer.slnx
LICENSE                                 # MIT License
README.md / README.en.md                # Simplified Chinese / English documentation
server.example.json                     # Reference config template
Dockerfile                              # Minimal linux/amd64 image (Zero GUI deps + SteamCMD)
docker-compose.yml                      # Docker Compose orchestration
docker/entrypoint.sh                    # Container entrypoint (PID 1 graceful stop)
src/
├── Directory.Build.props               # Unified server version (excludes *Ref stubs)
├── StardewGameReferences.props         # Compile-time game assembly references (never shipped)
├── StardewHeadlessServer.Core/         # Pure logic (config, logs, update check, installers, backups, chat)
├── StardewHeadlessServer.Runtime/      # Shared runtime (patch handlers, session controller, commands)
├── StardewHeadlessServer.SmapiToolkitRef/ # Compile-time SMAPI Toolkit stubs (never shipped)
├── StardewHeadlessServer.SmapiRef/     # Compile-time SMAPI API stubs (never shipped)
├── StardewHeadlessServer.StartupHook/  # DOTNET_STARTUP_HOOKS early hook (HeadlessNullGL + NullSDKHelper)
├── StardewHeadlessServer.Mod/          # Built-in SMAPI bridge mod (Harmony, events, console)
└── StardewHeadlessServer/              # Single-file entry, Mono.Cecil IL weaver & SMAPI supervisor
tests/StardewHeadlessServer.Tests/      # xUnit unit tests (51 tests)
docs/                                   # 1.6.15 protocol & architecture notes
```

</details>

---

## In-Game `!` Commands & Console

> Use the **`!`** prefix in game chat (the vanilla client intercepts `/` locally). In the server terminal console, omit the prefix.

### Multi-Language Chat Reply Style

```text
Alice [Whisper]: Online 1/4
- Alice | admin | Farmhouse
```

Replies automatically match each recipient's client `LanguageCode` (msg `10`) for both copy and bitmap font selection, use localized location display names, and fold lists beyond 6 items per block. Terminal logs remain concise single lines for easy grepping.

### Public Commands

| Command | Description |
| --- | --- |
| `!whoami` | Show name, 64-bit `UniqueMultiplayerID`, role, location, and gold |
| `!who` | List online players, roles, and locations |
| `!time` | Show in-game date, clock, online count, and pause state |
| `!status` | Show uptime, mode, date/weather, players, cabins, house level, backups, whitelist & bans (admins also see update notice) |
| `!mods` | List loaded SMAPI mods |
| `!help` | Show available commands |

### Admin Commands (`admins.json` & Console)

| Command | Description |
| --- | --- |
| `!pause` / `!resume` | Manually pause or resume the world clock |
| `!settime <600..2600>` | Set time of day (`HHMM`, 10-minute increments) |
| `!sleep` | Warp awake players safely to their beds and advance to the next day (no pass-out fee) |
| `!save` | Synchronously save the world XML on the main thread |
| `!backup` / `!backups` | Create a ZIP archive in `backups/` or list recent backups |
| `!buildcabin [1..16]` | Immediately build cabins on free farm tiles (cap: 7 vanilla / 64 SMAPI) |
| `!upgradehouse [1..3]` | Upgrade host FarmHouse (`1`=kitchen, `2`=nursery, `3`=cellar) |
| `!money <amount>` | Set farm funds |
| `!kick <id\|name>` / `!ban <id\|name>` | Kick or ban an online player |
| `!bans` / `!unban <userId\|name\|all>` | List or remove bans |
| `!whitelist <status\|on\|off\|list\|add\|remove\|addname\|removename>` | Manage whitelist live |
| `!admin <list\|add\|remove\|addname\|removename>` | Manage admins live |
| `!stop` / `stop` | Save world and shut down gracefully |

---

## Exit Codes

| Code | Meaning |
| :---: | --- |
| `0` | Normal exit, or `--help` / `--version` / `--init-config` / `--install-game` / `--install-smapi` / `--check-update` succeeded |
| `1` | Fatal runtime error in vanilla or SMAPI mode |
| `2` | Invalid configuration file, environment variable, or CLI flag |
| `3` | Game directory not found (missing `Stardew Valley.dll`) |
| `4` | SteamCMD download/update failure |
| `5` | Headless in-memory graphics backend (`HeadlessNullGL`) initialization failed (e.g. missing bundled SDL2 native library) |
| `6` | SMAPI installation or verification failed |
| `7` | `--check-update` failed |

---

## FAQ

<details>
<summary><b>Why use <code>!</code> instead of <code>/</code> in chat?</b></summary>
The vanilla Stardew Valley client intercepts and consumes lines starting with <code>/</code> locally, so the server uses <code>!</code> as the primary command prefix (known non-conflicting <code>/</code> verbs are still accepted as a fallback).
</details>

<details>
<summary><b>How do I grant myself admin permissions for the first time?</b></summary>
Add your farmer name under <code>admins.names</code> in <code>server.json</code> and restart, or join the server, run <code>!whoami</code> to get your 64-bit ID, and execute <code>admin add &lt;ID&gt;</code> in the server console.
</details>

<details>
<summary><b>Does time pass when nobody is online?</b></summary>
No. Dedicated server logic automatically pauses the clock when zero real players are connected and resumes when someone joins. Admins can also toggle pause manually with <code>!pause</code> / <code>!resume</code>.
</details>

<details>
<summary><b>Why can't friends connect to my public IP?</b></summary>
Ensure <b>UDP</b> port <code>24642</code> (not TCP) is allowed in both your cloud security group and local firewall, and verify that server and clients share Stardew Valley <code>1.6.15</code> (plus matching content mods if enabled).
</details>

---

## Compliance & Technical Docs

- This repository contains **no** copyrighted game `.dll`, `.dylib`, `.so`, `.xnb` assets, or decompiled source code.
- Release builds reference official assemblies only at compile time (`<Private>false</Private>`, `<ExcludeFromSingleFile>true</ExcludeFromSingleFile>`) and dynamically load them from your local game installation at runtime.
- Uses only the official IP/LAN protocol (`Lidgren.Network`) and `NullSDKHelper`; no DRM bypass is performed.

Protocol and architecture notes (Chinese):
- [`docs/01-architecture-overview.md`](docs/01-architecture-overview.md)
- [`docs/02-protocol-messages.md`](docs/02-protocol-messages.md)
- [`docs/03-netcode-serialization.md`](docs/03-netcode-serialization.md)
- [`docs/04-headless-server-blueprint.md`](docs/04-headless-server-blueprint.md)

---

## License

This project is licensed under the [MIT License](LICENSE).  
Stardew Valley is a trademark of ConcernedApe. This project is an independent open-source tool and is not affiliated with ConcernedApe or Chucklefish.

<div align="center">

[简体中文](README.md) · **English**

</div>
