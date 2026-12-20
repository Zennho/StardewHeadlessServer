#!/usr/bin/env bash
set -euo pipefail

# 将 Steam 登录缓存与配置统一持久化在 /data 下
export HOME="/data/steam-home"
mkdir -p /data /data/saves /data/game /data/mods /data/steamcmd /data/steam-home

# 替换 PID 1，确保 docker stop 发送的 SIGTERM 直达服务器以优雅存盘退出
exec /app/stardew-headless --config /data/server.json "$@"
