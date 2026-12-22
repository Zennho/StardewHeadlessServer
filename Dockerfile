# 全局构建参数：可选 GitHub 加速前缀（例如 https://gh-proxy.org/），留空则直连 GitHub
ARG GITHUB_MIRROR=""

# 多阶段构建：固定 linux/amd64（兼容《星露谷物语》Linux 版与 32 位 SteamCMD）
FROM --platform=linux/amd64 ubuntu:24.04 AS runtime-base

ENV DEBIAN_FRONTEND=noninteractive \
    LANG=en_US.UTF-8 \
    LC_ALL=en_US.UTF-8

# 安装精简运行依赖、UTF-8 locale、64 位 DepotDownloader 依赖与 32 位 SteamCMD 兼容支持（完全无头运行）
RUN dpkg --add-architecture i386 \
    && apt-get update \
    && apt-get install -y --no-install-recommends \
        ca-certificates \
        curl \
        locales \
        tar \
        unzip \
        libfontconfig1 \
        libicu74 \
        zlib1g \
        libstdc++6 \
        libgcc-s1 \
        libc6:i386 \
        lib32gcc-s1 \
        lib32stdc++6 \
    && sed -i 's/# en_US.UTF-8 UTF-8/en_US.UTF-8 UTF-8/' /etc/locale.gen \
    && locale-gen en_US.UTF-8 \
    && rm -rf /var/lib/apt/lists/*

# 预装原生 64 位 DepotDownloader（默认后端：完整支持含 !/$ /% 等特殊字符密码、手机批准与扫码登录）
ARG GITHUB_MIRROR
ARG DEPOTDOWNLOADER_VERSION=DepotDownloader_3.4.0
ARG DEPOTDOWNLOADER_DOWNLOAD_URL=""
RUN set -eu \
    && mkdir -p /opt/depotdownloader /app \
    && MIRROR_PREFIX="" \
    && if [ -n "${GITHUB_MIRROR}" ]; then MIRROR_PREFIX="${GITHUB_MIRROR%/}/"; fi \
    && DD_URL="${DEPOTDOWNLOADER_DOWNLOAD_URL:-${MIRROR_PREFIX}https://github.com/SteamRE/DepotDownloader/releases/download/${DEPOTDOWNLOADER_VERSION}/DepotDownloader-linux-x64.zip}" \
    && echo "Downloading DepotDownloader from: ${DD_URL}" \
    && (curl -fsSL --http1.1 --retry 5 --retry-delay 3 --retry-all-errors --connect-timeout 20 --speed-time 30 --speed-limit 1024 -C - "${DD_URL}" -o /tmp/depotdownloader.zip \
        || (rm -f /tmp/depotdownloader.zip && curl -fsSL --http1.1 --retry 5 --retry-delay 3 --retry-all-errors --connect-timeout 20 --speed-time 30 --speed-limit 1024 "${DD_URL}" -o /tmp/depotdownloader.zip)) \
    && unzip -q /tmp/depotdownloader.zip -d /opt/depotdownloader \
    && chmod +x /opt/depotdownloader/DepotDownloader \
    && rm -f /tmp/depotdownloader.zip \
    && /opt/depotdownloader/DepotDownloader --version

# 预装 Valve 官方 SteamCMD 作为兼容备选（不含任何正版游戏资产；不在构建期预热自更新，仅切回 steamcmd 时按需更新）
RUN set -eu \
    && mkdir -p /opt/steamcmd \
    && (curl -fsSL --http1.1 --retry 5 --retry-delay 3 --retry-all-errors --connect-timeout 20 --speed-time 30 --speed-limit 1024 -C - "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz" -o /tmp/steamcmd_linux.tar.gz \
        || (rm -f /tmp/steamcmd_linux.tar.gz && curl -fsSL --http1.1 --retry 5 --retry-delay 3 --retry-all-errors --connect-timeout 20 --speed-time 30 --speed-limit 1024 "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz" -o /tmp/steamcmd_linux.tar.gz)) \
    && tar -xzf /tmp/steamcmd_linux.tar.gz -C /opt/steamcmd \
    && rm -f /tmp/steamcmd_linux.tar.gz

COPY docker/entrypoint.sh /app/entrypoint.sh
RUN chmod +x /app/entrypoint.sh

ENV STEAMCMD_ENABLED=true \
    STEAMCMD_BACKEND=auto \
    GITHUB_MIRROR="${GITHUB_MIRROR}" \
    DEPOTDOWNLOADER_PATH=/opt/depotdownloader/DepotDownloader \
    STEAMCMD_PATH=/opt/steamcmd/steamcmd.sh \
    STEAMCMD_DIR=/data/steamcmd \
    STEAM_INSTALL_DIR=/data/game \
    MODS_DIR=/data/mods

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
ARG GITHUB_MIRROR
ARG GITHUB_REPO=Zennho/StardewHeadlessServer
ARG RELEASE_VERSION=v1.7.0
ARG RELEASE_DOWNLOAD_URL=""
RUN set -eu \
    && MIRROR_PREFIX="" \
    && if [ -n "${GITHUB_MIRROR}" ]; then MIRROR_PREFIX="${GITHUB_MIRROR%/}/"; fi \
    && REL_URL="${RELEASE_DOWNLOAD_URL:-${MIRROR_PREFIX}https://github.com/${GITHUB_REPO}/releases/download/${RELEASE_VERSION}/stardew-headless-${RELEASE_VERSION}-linux-x64.tar.gz}" \
    && echo "Downloading StardewHeadlessServer from: ${REL_URL}" \
    && (curl -fsSL --http1.1 --retry 5 --retry-delay 3 --retry-all-errors --connect-timeout 20 --speed-time 30 --speed-limit 1024 -C - "${REL_URL}" -o /tmp/stardew-headless.tar.gz \
        || (rm -f /tmp/stardew-headless.tar.gz && curl -fsSL --http1.1 --retry 5 --retry-delay 3 --retry-all-errors --connect-timeout 20 --speed-time 30 --speed-limit 1024 "${REL_URL}" -o /tmp/stardew-headless.tar.gz)) \
    && tar -xzf /tmp/stardew-headless.tar.gz -C /tmp \
    && mv "/tmp/stardew-headless-${RELEASE_VERSION}-linux-x64/stardew-headless" /app/stardew-headless \
    && chmod +x /app/stardew-headless \
    && rm -rf "/tmp/stardew-headless-${RELEASE_VERSION}-linux-x64" /tmp/stardew-headless.tar.gz
