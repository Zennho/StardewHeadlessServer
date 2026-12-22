#!/usr/bin/env bash
set -euo pipefail

# 将 Steam / DepotDownloader 登录缓存与配置统一持久化在 /data 下
export HOME="/data/steam-home"
export XDG_DATA_HOME="/data/steam-home/.local/share"
export XDG_CONFIG_HOME="/data/steam-home/.config"
mkdir -p /data /data/saves /data/game /data/mods /data/steamcmd /data/steam-home /data/steam-home/.local/share /data/steam-home/.config

# 替换 PID 1，确保 docker stop 发送的 SIGTERM 直达服务器以优雅存盘退出
exec /app/stardew-headless --config /data/server.json "$@"
