#!/usr/bin/env bash
set -euo pipefail

# 将 Steam 登录缓存与配置统一持久化在 /data 下
export HOME="/data/steam-home"
mkdir -p /data /data/saves /data/game /data/mods /data/steamcmd /data/steam-home

# 清理可能残留的 X11 锁并启动虚拟显示 Xvfb（供 MonoGame/SDL 创建隐藏 OpenGL 上下文）
rm -f /tmp/.X99-lock
Xvfb :99 -screen 0 1280x720x24 -nolisten tcp >/dev/null 2>&1 &
for _ in $(seq 1 50); do
  if [ -S /tmp/.X11-unix/X99 ]; then
    break
  fi
  sleep 0.1
done

export DISPLAY=":99"
export LIBGL_ALWAYS_SOFTWARE="${LIBGL_ALWAYS_SOFTWARE:-1}"
export SDL_AUDIODRIVER="dummy"

# 替换 PID 1，确保 docker stop 发送的 SIGTERM 直达服务器以优雅存盘退出
exec /app/stardew-headless --config /data/server.json "$@"
