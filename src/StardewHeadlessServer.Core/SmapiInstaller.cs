using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 跨平台 SMAPI 自动下载、静默解压 install.dat 与依赖清单同步工具。
/// </summary>
public static class SmapiInstaller
{
    /// <summary>在线版本探测全部失败时的 SMAPI 兜底版本号。</summary>
    public const string DefaultSmapiFallbackVersion = "4.5.2";

    private const string LatestReleaseApiUrl = "https://api.github.com/repos/Pathoschild/SMAPI/releases/latest";
    private const string LatestReleasePageUrl = "https://github.com/Pathoschild/SMAPI/releases/latest";
    private const string UserAgentHeader = "StardewHeadlessServer";

    /// <summary>
    /// 返回当前平台（或指定平台）下游戏目录内的 SMAPI 可执行文件路径。
    /// </summary>
    public static string GetSmapiExecutablePath(string gameDir, string? platformOverride = null)
    {
        var platform = NormalizePlatform(platformOverride);
        var fileName = platform == "windows" ? "StardewModdingAPI.exe" : "StardewModdingAPI";
        return Path.Combine(Path.GetFullPath(gameDir), fileName);
    }

    /// <summary>
    /// 检查指定游戏目录是否已完成 SMAPI 核心文件安装。
    /// </summary>
    public static bool IsSmapiInstalled(string gameDir, string? platformOverride = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
        {
            return false;
        }
        var fullDir = Path.GetFullPath(gameDir);
        var exePath = GetSmapiExecutablePath(fullDir, platformOverride);
        return File.Exists(Path.Combine(fullDir, "StardewModdingAPI.dll"))
            && File.Exists(Path.Combine(fullDir, "smapi-internal", "0Harmony.dll"))
            && File.Exists(Path.Combine(fullDir, "StardewModdingAPI.deps.json"))
            && File.Exists(Path.Combine(fullDir, "StardewModdingAPI.runtimeconfig.json"))
            && File.Exists(exePath);
    }

    /// <summary>
    /// 将 Stardew Valley.deps.json 同步复制为 StardewModdingAPI.deps.json。
    /// SteamCMD 更新正版游戏后调用本方法可自动修复 SMAPI 依赖清单。
    /// </summary>
    public static bool EnsureDepsJsonSynced(string gameDir, Action<string> logInfo)
    {
        var fullDir = Path.GetFullPath(gameDir);
        var src = Path.Combine(fullDir, "Stardew Valley.deps.json");
        var dst = Path.Combine(fullDir, "StardewModdingAPI.deps.json");
        if (!File.Exists(src))
        {
            throw new FileNotFoundException($"未找到原版依赖清单文件: {src}", src);
        }

        bool needsCopy = !File.Exists(dst);
        if (!needsCopy)
        {
            var srcBytes = File.ReadAllBytes(src);
            var dstBytes = File.ReadAllBytes(dst);
            needsCopy = !srcBytes.AsSpan().SequenceEqual(dstBytes);
        }

        if (needsCopy)
        {
            var tmp = dst + ".tmp";
            File.Copy(src, tmp, overwrite: true);
            File.Move(tmp, dst, overwrite: true);
            logInfo($"[SMAPI] 已同步依赖清单: {dst}");
            return true;
        }

        return false;
    }

    /// <summary>
    /// 在 SMAPI 官方安装包 ZIP 中按目标平台大小写不敏感查找 install.dat 条目。
    /// </summary>
    public static ZipArchiveEntry? FindInstallDatEntry(ZipArchive installerZip, string platform)
    {
        var normalizedPlatform = NormalizePlatform(platform);
        var candidates = normalizedPlatform switch
        {
            "linux" => new[] { "internal/linux/install.dat", "internal/unix/install.dat" },
            "macos" => new[] { "internal/macos/install.dat", "internal/unix/install.dat" },
            "windows" => new[] { "internal/windows/install.dat" },
            _ => new[] { $"internal/{normalizedPlatform}/install.dat" }
        };

        foreach (var suffix in candidates)
        {
            var entry = installerZip.Entries.FirstOrDefault(e =>
            {
                var path = NormalizeEntryPath(e.FullName);
                return path.Equals(suffix, StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase);
            });
            if (entry != null)
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// 从本地 SMAPI installer ZIP（或直接传入的 install.dat）静默安装到指定游戏目录。
    /// </summary>
    public static void InstallFromZip(
        string zipPath,
        string gameDir,
        string? modsDir,
        bool installConsoleCommandsMod,
        Action<string> logInfo,
        Action<string> logWarn,
        string? platformOverride = null)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            throw new FileNotFoundException($"未找到 SMAPI 安装包文件: {zipPath}", zipPath);
        }

        var fullGameDir = Path.GetFullPath(gameDir);
        if (!Directory.Exists(fullGameDir) || !File.Exists(Path.Combine(fullGameDir, "Stardew Valley.dll")))
        {
            throw new InvalidOperationException($"目标游戏目录无效（缺少 Stardew Valley.dll）: {fullGameDir}");
        }

        var platform = NormalizePlatform(platformOverride);
        logInfo($"[SMAPI] 正在从安装包静默安装（platform={platform}）: {zipPath}");

        using var outerStream = File.OpenRead(zipPath);
        using var outerZip = new ZipArchive(outerStream, ZipArchiveMode.Read);

        // 兼容直接传入 install.dat 与完整官方 installer.zip
        var installDatEntry = FindInstallDatEntry(outerZip, platform);
        if (installDatEntry != null)
        {
            using var datStream = installDatEntry.Open();
            using var datBuffer = new MemoryStream();
            datStream.CopyTo(datBuffer);
            datBuffer.Position = 0;
            using var payloadZip = new ZipArchive(datBuffer, ZipArchiveMode.Read);
            ExtractPayload(payloadZip, fullGameDir, modsDir, installConsoleCommandsMod, logInfo);
        }
        else if (outerZip.Entries.Any(e => NormalizeEntryPath(e.FullName).StartsWith("smapi-internal/", StringComparison.OrdinalIgnoreCase)))
        {
            ExtractPayload(outerZip, fullGameDir, modsDir, installConsoleCommandsMod, logInfo);
        }
        else
        {
            throw new InvalidDataException($"安装包中未找到平台 '{platform}' 对应的 install.dat 条目: {zipPath}");
        }

        EnsureDepsJsonSynced(fullGameDir, logInfo);

        if (platform != "windows" && !OperatingSystem.IsWindows())
        {
            var exePath = GetSmapiExecutablePath(fullGameDir, platform);
            if (File.Exists(exePath))
            {
                TryChmodExecutable(exePath, logWarn);
            }
        }

        if (!IsSmapiInstalled(fullGameDir, platform))
        {
            throw new InvalidOperationException(
                $"SMAPI 解压已完成，但完整性校验未通过（目录: {fullGameDir}，平台: {platform}）。");
        }

        logInfo($"[SMAPI] 安装与校验完成: {fullGameDir}");
    }

    /// <summary>
    /// 解析 SMAPI 安装包下载 URL（支持自定义镜像 URL、指定版本号与 GitHub Releases latest）。
    /// </summary>
    public static string ResolveDownloadUrl(ModsConfig cfg, Action<string> logInfo) =>
        ResolveDownloadUrl(cfg, logInfo, logWarn: null, customHandler: null);

    /// <summary>
    /// 解析 SMAPI 安装包下载 URL（三层防卡死策略：GitHub API -> 302 重定向 -> 内置稳定版本兜底）。
    /// </summary>
    public static string ResolveDownloadUrl(
        ModsConfig cfg,
        Action<string> logInfo,
        Action<string>? logWarn,
        HttpMessageHandler? customHandler = null)
    {
        if (!string.IsNullOrWhiteSpace(cfg.SmapiDownloadUrl))
        {
            return cfg.SmapiDownloadUrl.Trim();
        }

        var version = string.IsNullOrWhiteSpace(cfg.SmapiVersion) ? "latest" : cfg.SmapiVersion.Trim();
        if (!version.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            var cleanVer = version.TrimStart('v', 'V');
            return $"https://github.com/Pathoschild/SMAPI/releases/download/{cleanVer}/SMAPI-{cleanVer}-installer.zip";
        }

        logInfo("[SMAPI] 正在查询 GitHub Releases 最新版本...");

        HttpMessageHandler handler = customHandler ?? new HttpClientHandler { AllowAutoRedirect = false };
        bool disposeHandler = customHandler == null;
        try
        {
            using var http = new HttpClient(handler, disposeHandler) { Timeout = TimeSpan.FromSeconds(10) };

            // 1. 主通道：GitHub REST API（HTTP/1.1 + 10 秒超时）
            try
            {
                using var apiReq = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl)
                {
                    Version = HttpVersion.Version11,
                    VersionPolicy = HttpVersionPolicy.RequestVersionExact
                };
                apiReq.Headers.UserAgent.ParseAdd(UserAgentHeader);
                using var response = http.SendAsync(apiReq, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                response.EnsureSuccessStatusCode();
                var json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                        var url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(name)
                            && !string.IsNullOrWhiteSpace(url)
                            && name.EndsWith("-installer.zip", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("double-zipped", StringComparison.OrdinalIgnoreCase))
                        {
                            logInfo($"[SMAPI] 匹配到最新发布包: {name}");
                            return url;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logWarn?.Invoke($"[SMAPI] GitHub API 查询失败（{ex.Message}），正在尝试 302 重定向探测最新版本...");
            }

            // 2. 兜底通道：/releases/latest 302 重定向（按 GITHUB_MIRROR 配置依次尝试）
            var redirectCandidates = DownloadHelper.BuildCandidateUrls(
                LatestReleasePageUrl,
                DownloadHelper.GetConfiguredGitHubMirror(),
                includeBuiltInFallback: true);
            foreach (var pageUrl in redirectCandidates)
            {
                try
                {
                    using var redirectReq = new HttpRequestMessage(HttpMethod.Get, pageUrl)
                    {
                        Version = HttpVersion.Version11,
                        VersionPolicy = HttpVersionPolicy.RequestVersionExact
                    };
                    redirectReq.Headers.UserAgent.ParseAdd(UserAgentHeader);
                    using var redirectResp = http.SendAsync(redirectReq, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                    var location = redirectResp.Headers.Location?.ToString();
                    var tag = ExtractReleaseTagFromLocation(location);
                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        var cleanTag = tag.TrimStart('v', 'V');
                        logInfo($"[SMAPI] 通过重定向探测到最新版本: {cleanTag}");
                        return $"https://github.com/Pathoschild/SMAPI/releases/download/{cleanTag}/SMAPI-{cleanTag}-installer.zip";
                    }
                }
                catch (Exception ex)
                {
                    logWarn?.Invoke($"[SMAPI] 重定向探测失败 ({pageUrl}): {ex.Message}");
                }
            }
        }
        finally
        {
            // HttpClient(handler, disposeHandler) 会按标志释放 handler
        }

        // 3. 终极兜底：回退内置稳定版本，绝不卡死在查询阶段
        logWarn?.Invoke($"[SMAPI] 无法在线查询 SMAPI 最新版本，自动回退至内置稳定版本 {DefaultSmapiFallbackVersion}。");
        return $"https://github.com/Pathoschild/SMAPI/releases/download/{DefaultSmapiFallbackVersion}/SMAPI-{DefaultSmapiFallbackVersion}-installer.zip";
    }

    private static string? ExtractReleaseTagFromLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }
        const string marker = "/releases/tag/";
        var idx = location.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }
        var tag = location[(idx + marker.Length)..].Trim().Trim('/');
        var cut = tag.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0)
        {
            tag = tag[..cut];
        }
        return string.IsNullOrWhiteSpace(tag) ? null : tag;
    }

    /// <summary>
    /// 安装或校验游戏目录中的 SMAPI（已安装且非强制重装时仅同步 deps.json）。
    /// </summary>
    public static void InstallOrVerifySmapi(
        ModsConfig cfg,
        string gameDir,
        Action<string> logInfo,
        Action<string> logWarn,
        bool forceReinstall = false)
    {
        var fullGameDir = Path.GetFullPath(gameDir);
        var modsDir = string.IsNullOrWhiteSpace(cfg.ModsDir) ? null : Path.GetFullPath(cfg.ModsDir);

        if (!forceReinstall && IsSmapiInstalled(fullGameDir))
        {
            EnsureDepsJsonSynced(fullGameDir, logInfo);
            return;
        }

        if (!string.IsNullOrWhiteSpace(cfg.SmapiZipPath))
        {
            InstallFromZip(
                cfg.SmapiZipPath,
                fullGameDir,
                modsDir,
                cfg.InstallConsoleCommandsMod,
                logInfo,
                logWarn);
            return;
        }

        if (!cfg.AutoInstallSmapi && !forceReinstall)
        {
            throw new InvalidOperationException(
                $"未在 {fullGameDir} 检测到 SMAPI，且 mods.autoInstallSmapi 已关闭。请运行 --install-smapi 或配置 mods.smapiZipPath。");
        }

        var hasExplicitDownloadUrl = !string.IsNullOrWhiteSpace(cfg.SmapiDownloadUrl);
        var url = ResolveDownloadUrl(cfg, logInfo, logWarn);
        var tempZip = Path.Combine(Path.GetTempPath(), $"smapi-installer-{Guid.NewGuid():N}.zip");
        try
        {
            try
            {
                DownloadHelper.DownloadFileWithFallback(
                    url,
                    tempZip,
                    logInfo,
                    logWarn,
                    logTag: "SMAPI",
                    explicitMirror: hasExplicitDownloadUrl ? "off" : DownloadHelper.GetConfiguredGitHubMirror(),
                    includeBuiltInFallback: !hasExplicitDownloadUrl);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"SMAPI 安装包下载失败: {ex.Message} 可设置环境变量 GITHUB_MIRROR、SMAPI_DOWNLOAD_URL，或使用 --smapi-zip 指定本地离线安装包。",
                    ex);
            }

            InstallFromZip(
                tempZip,
                fullGameDir,
                modsDir,
                cfg.InstallConsoleCommandsMod,
                logInfo,
                logWarn);
        }
        finally
        {
            try
            {
                if (File.Exists(tempZip))
                {
                    File.Delete(tempZip);
                }
            }
            catch
            {
                // 忽略临时下载包清理失败
            }
        }
    }

    private static void ExtractPayload(
        ZipArchive payloadZip,
        string fullGameDir,
        string? modsDir,
        bool installConsoleCommandsMod,
        Action<string> logInfo)
    {
        bool shouldInstallConsoleCommands = false;
        string? consoleCommandsTargetDir = null;
        if (installConsoleCommandsMod && !string.IsNullOrWhiteSpace(modsDir))
        {
            consoleCommandsTargetDir = Path.Combine(Path.GetFullPath(modsDir), "ConsoleCommands");
            shouldInstallConsoleCommands = !Directory.Exists(consoleCommandsTargetDir);
        }

        int extractedGameFiles = 0;
        int extractedConsoleModFiles = 0;

        foreach (var entry in payloadZip.Entries)
        {
            var relPath = NormalizeEntryPath(entry.FullName);
            if (string.IsNullOrEmpty(relPath) || relPath.EndsWith("/", StringComparison.Ordinal))
            {
                continue;
            }

            // 1. SMAPI 核心目录与可执行文件
            if (relPath.StartsWith("smapi-internal/", StringComparison.OrdinalIgnoreCase)
                || IsTopLevelSmapiFile(relPath))
            {
                ExtractEntrySafe(entry, fullGameDir, relPath, overwrite: true);
                extractedGameFiles++;
                continue;
            }

            // 2. steam_appid.txt 仅在目标缺失时写入，避免覆盖既有文件
            if (relPath.Equals("steam_appid.txt", StringComparison.OrdinalIgnoreCase))
            {
                var target = Path.Combine(fullGameDir, "steam_appid.txt");
                if (!File.Exists(target))
                {
                    ExtractEntrySafe(entry, fullGameDir, relPath, overwrite: false);
                    extractedGameFiles++;
                }
                continue;
            }

            // 3. 保留原版 unix-launcher.sh 不被覆盖，并跳过 SaveBackup（避免与内置 BackupManager 重复备份）
            if (relPath.Equals("unix-launcher.sh", StringComparison.OrdinalIgnoreCase)
                || relPath.StartsWith("Mods/SaveBackup/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 4. 可选补充 ConsoleCommands 控制台命令 Mod 到用户 modsDir
            if (shouldInstallConsoleCommands
                && consoleCommandsTargetDir != null
                && relPath.StartsWith("Mods/ConsoleCommands/", StringComparison.OrdinalIgnoreCase))
            {
                var subRel = relPath["Mods/ConsoleCommands/".Length..];
                if (!string.IsNullOrEmpty(subRel))
                {
                    ExtractEntrySafe(entry, consoleCommandsTargetDir, subRel, overwrite: true);
                    extractedConsoleModFiles++;
                }
            }
        }

        logInfo($"[SMAPI] 已解压核心文件 {extractedGameFiles} 个" +
            (extractedConsoleModFiles > 0 ? $"，并补充 ConsoleCommands Mod 文件 {extractedConsoleModFiles} 个。" : "。"));
    }

    /// <summary>
    /// 将高对比度控制台配色非破坏性地同步写入 smapi-internal/config.user.json（保留用户其它自定义项）。
    /// 使用 SMAPI 4.x 原生 ConsoleColorScheme / ConsoleColorSchemes 字段，避免 AutoDetect 在 Linux/macOS 下
    /// 误判为 LightBackground 或使用低对比度 DarkGray 导致终端文字过浅、难以辨识的问题。
    /// </summary>
    public static bool EnsureConsoleColorScheme(
        string gameDir,
        string? colorMode,
        Action<string> logInfo,
        Action<string> logWarn,
        Func<string, string?>? getEnv = null,
        bool? isRedirected = null,
        ConsoleColor? backgroundColor = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir))
        {
            return false;
        }

        var internalDir = Path.Combine(Path.GetFullPath(gameDir), "smapi-internal");
        if (!Directory.Exists(internalDir))
        {
            return false;
        }

        var normalized = ConsoleLogFormatter.NormalizeColorMode(colorMode);
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        string useScheme;
        if (normalized == "none")
        {
            useScheme = "None";
        }
        else if (normalized == "dark")
        {
            useScheme = "DarkBackground";
        }
        else if (normalized == "light")
        {
            useScheme = "LightBackground";
        }
        else
        {
            // SMAPI 的 AutoDetect 在 Linux（BackgroundColor=-1）与 macOS 上均会落入 LightBackground（Black/DarkGray），
            // 因此显式同步已解析的具体配色方案，保证与本程序终端着色一致且高对比可读。
            var resolved = ConsoleLogFormatter.ResolveEffectiveMode(
                "auto",
                isErrorStream: false,
                getEnv: env,
                isRedirected: isRedirected,
                backgroundColor: backgroundColor);
            useScheme = resolved switch
            {
                ConsoleLogFormatter.ResolvedColorMode.None => "None",
                ConsoleLogFormatter.ResolvedColorMode.Light => "LightBackground",
                _ => "DarkBackground"
            };
        }

        var userConfigPath = Path.Combine(internalDir, "config.user.json");
        try
        {
            JsonObject root;
            string? existingRaw = null;
            if (File.Exists(userConfigPath))
            {
                existingRaw = File.ReadAllText(userConfigPath);
                root = JsonNode.Parse(
                    existingRaw,
                    documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    }) as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            // 清理旧版本误写的无效 ConsoleColors 节点，改写为 SMAPI 真正识别的 ConsoleColorScheme / ConsoleColorSchemes
            root.Remove("ConsoleColors");
            root["ConsoleColorScheme"] = useScheme;

            var schemes = root["ConsoleColorSchemes"] as JsonObject ?? new JsonObject();
            schemes["DarkBackground"] = new JsonObject
            {
                ["Trace"] = "Gray",
                ["Debug"] = "Cyan",
                ["Info"] = "White",
                ["Warn"] = "Yellow",
                ["Error"] = "Red",
                ["Alert"] = "Magenta",
                ["Success"] = "Green"
            };
            schemes["LightBackground"] = new JsonObject
            {
                ["Trace"] = "DarkCyan",
                ["Debug"] = "DarkBlue",
                ["Info"] = "Black",
                ["Warn"] = "DarkYellow",
                ["Error"] = "DarkRed",
                ["Alert"] = "DarkMagenta",
                ["Success"] = "DarkGreen"
            };
            root["ConsoleColorSchemes"] = schemes;

            var serialized = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;
            if (existingRaw != null && string.Equals(existingRaw, serialized, StringComparison.Ordinal))
            {
                return false;
            }

            var tmp = userConfigPath + ".tmp";
            File.WriteAllText(tmp, serialized);
            File.Move(tmp, userConfigPath, overwrite: true);
            logInfo($"[SMAPI] 已同步高对比度控制台配色方案: ConsoleColorScheme={useScheme} ({userConfigPath})");
            return true;
        }
        catch (Exception ex)
        {
            logWarn($"[SMAPI] 同步控制台配色方案失败（将继续使用 SMAPI 默认配色）: {ex.Message}");
            return false;
        }
    }

    private static bool IsTopLevelSmapiFile(string relPath)
    {
        if (relPath.Contains('/'))
        {
            return false;
        }
        return relPath.StartsWith("StardewModdingAPI", StringComparison.OrdinalIgnoreCase);
    }

    private static void ExtractEntrySafe(ZipArchiveEntry entry, string targetRoot, string relativePath, bool overwrite)
    {
        var fullRoot = Path.GetFullPath(targetRoot);
        var destinationPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        if (!destinationPath.StartsWith(rootWithSep, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"检测到不安全的 ZIP 路径穿越条目: {entry.FullName}");
        }

        if (!overwrite && File.Exists(destinationPath))
        {
            return;
        }

        var parentDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        using var input = entry.Open();
        using var output = File.Create(destinationPath);
        input.CopyTo(output);
    }

    private static string NormalizeEntryPath(string raw) =>
        raw.Replace('\\', '/').TrimStart('/');

    private static string NormalizePlatform(string? platformOverride)
    {
        if (!string.IsNullOrWhiteSpace(platformOverride))
        {
            var p = platformOverride.Trim().ToLowerInvariant();
            return p switch
            {
                "linux" or "macos" or "windows" => p,
                "osx" or "darwin" => "macos",
                "win" => "windows",
                _ => throw new ArgumentException($"不支持的 SMAPI 平台标识: '{platformOverride}'（仅支持 linux / macos / windows）。")
            };
        }
        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "macos";
        return "linux";
    }

    private static void TryChmodExecutable(string path, Action<string> logWarn)
    {
        try
        {
            var psi = new ProcessStartInfo("chmod")
            {
                UseShellExecute = false
            };
            psi.ArgumentList.Add("+x");
            psi.ArgumentList.Add(path);
            using var proc = Process.Start(psi);
            proc?.WaitForExit();
        }
        catch (Exception ex)
        {
            logWarn($"[SMAPI] 设置可执行权限失败 ({path}): {ex.Message}");
        }
    }
}
