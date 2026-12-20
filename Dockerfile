# 多阶段构建：固定 linux/amd64（兼容《星露谷物语》Linux 版与 32 位 SteamCMD）
FROM --platform=linux/amd64 ubuntu:24.04 AS runtime-base

ENV DEBIAN_FRONTEND=noninteractive \
    LANG=C.UTF-8 \
    LC_ALL=C.UTF-8

# 安装 Xvfb、软件 OpenGL、SDL2 与 32 位 SteamCMD 运行依赖
RUN dpkg --add-architecture i386 \
    && apt-get update \
    && apt-get install -y --no-install-recommends \
        ca-certificates \
        curl \
        tar \
        unzip \
        xvfb \
        xauth \
        libgl1 \
        libgl1-mesa-dri \
        libegl1 \
        libx11-6 \
        libxcursor1 \
        libxext6 \
        libxi6 \
        libxrandr2 \
        libxss1 \
        libxxf86vm1 \
        libasound2t64 \
        libpulse0 \
        libsdl2-2.0-0 \
        libfontconfig1 \
        libicu74 \
        zlib1g \
        libstdc++6 \
        libgcc-s1 \
        libc6:i386 \
        lib32gcc-s1 \
        lib32stdc++6 \
    && rm -rf /var/lib/apt/lists/*

# 预装并预热 Valve 官方 SteamCMD（不含任何正版游戏资产）
RUN mkdir -p /opt/steamcmd /app \
    && curl -fsSL "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz" \
        | tar -xzf - -C /opt/steamcmd \
    && /opt/steamcmd/steamcmd.sh +quit || true

COPY docker/entrypoint.sh /app/entrypoint.sh
RUN chmod +x /app/entrypoint.sh

ENV STEAMCMD_ENABLED=true \
    STEAMCMD_PATH=/opt/steamcmd/steamcmd.sh \
    STEAMCMD_DIR=/data/steamcmd \
    STEAM_INSTALL_DIR=/data/game \
    MODS_DIR=/data/mods \
    LIBGL_ALWAYS_SOFTWARE=1 \
    SDL_AUDIODRIVER=dummy

EXPOSE 24642/udp
VOLUME ["/data"]
WORKDIR /data

ENTRYPOINT ["/app/entrypoint.sh"]

# 目标 1：直接使用本地发布的 dist/linux-x64/stardew-headless（开发验证用）
FROM runtime-base AS from-local
COPY dist/linux-x64/stardew-headless /app/stardew-headless
RUN chmod +x /app/stardew-headless

# 目标 2（默认）：从 GitHub Releases 下载指定版本单文件二进制
FROM runtime-base AS from-release
ARG GITHUB_REPO=Zennho/StardewHeadlessServer
ARG RELEASE_VERSION=v1.2.0
RUN curl -fsSL "https://github.com/${GITHUB_REPO}/releases/download/${RELEASE_VERSION}/stardew-headless-${RELEASE_VERSION}-linux-x64.tar.gz" \
        | tar -xzf - -C /tmp \
    && mv "/tmp/stardew-headless-${RELEASE_VERSION}-linux-x64/stardew-headless" /app/stardew-headless \
    && chmod +x /app/stardew-headless \
    && rm -rf "/tmp/stardew-headless-${RELEASE_VERSION}-linux-x64"
