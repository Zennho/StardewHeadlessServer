using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace StardewHeadlessServer.Core;

/// <summary>
/// Steam 游戏拉取与更新配置（对应 server.json 中的 steamCmd 节点）。
/// 默认优先使用原生 64 位 DepotDownloader 后端以完整支持含特殊字符密码与手机 Steam Guard，
/// 同时保留 Valve SteamCMD 作为兼容备选。
/// </summary>
public sealed class SteamCmdConfig
{
    /// <summary>是否启用 Steam 自动拉取/校验游戏文件。</summary>
    public bool Enabled { get; set; }

    /// <summary>启用 Steam 自动拉取时是否在每次启动都检查游戏更新。</summary>
    public bool AutoUpdateOnStart { get; set; }

    /// <summary>未找到本机下载后端工具时是否自动从官方地址下载安装。</summary>
    public bool AutoBootstrap { get; set; } = true;

    /// <summary>下载后端（auto / depotdownloader / steamcmd）；auto 模式优先使用 DepotDownloader。</summary>
    public string Backend { get; set; } = "auto";

    /// <summary>可选：显式指定 DepotDownloader 可执行文件路径或命令名。</summary>
    public string DepotDownloaderPath { get; set; } = string.Empty;

    /// <summary>自动引导 DepotDownloader 时的发行版标签（默认 DepotDownloader_3.4.0，也可填 latest）。</summary>
    public string DepotDownloaderVersion { get; set; } = SteamCmdInstaller.DefaultDepotDownloaderVersion;

    /// <summary>可选：自定义 DepotDownloader 下载镜像或压缩包直链。</summary>
    public string DepotDownloaderDownloadUrl { get; set; } = string.Empty;

    /// <summary>可选：使用手机 Steam App 扫码登录（仅 DepotDownloader 后端支持）。</summary>
    public bool UseQrLogin { get; set; }

    /// <summary>可选：跳过手机 Steam App 推送批准，优先手动输入 5 位 Steam Guard 动态码。</summary>
    public bool NoMobileConfirmation { get; set; }

    /// <summary>可选：显式指定 steamcmd 可执行文件路径或命令名。</summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>自动下载 steamcmd / DepotDownloader 时的存放目录。</summary>
    public string ToolDir { get; set; } = "./steamcmd";

    /// <summary>游戏文件拉取目标目录。</summary>
    public string InstallDir { get; set; } = "./game";

    /// <summary>Steam AppID（《星露谷物语》正版为 413150）。</summary>
    public int AppId { get; set; } = SteamCmdInstaller.StardewValleyAppId;

    /// <summary>已购买正版游戏的 Steam 账号登录名（也可通过环境变量 STEAM_USERNAME 传入）。</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>拉取/更新时是否执行 validate 文件完整性校验。</summary>
    public bool Validate { get; set; } = true;

    /// <summary>目标平台（auto / linux / windows / macos / native）。</summary>
    public string Platform { get; set; } = "auto";
}

/// <summary>
/// 跨平台 Steam 游戏文件自动安装、引导与更新器（不存储任何账号密码或令牌）。
/// 默认优先调用原生 64 位 DepotDownloader 以彻底规避 SteamCMD 对特殊字符密码的解析缺陷，
/// 并支持手机 App 一键批准、5 位令牌动态码与扫码登录；同时保留 SteamCMD 兼容路径。
/// </summary>
public static class SteamCmdInstaller
{
    /// <summary>《星露谷物语》Steam 官方 AppID。</summary>
    public const int StardewValleyAppId = 413150;

    /// <summary>默认自动引导的 DepotDownloader 发行版标签。</summary>
    public const string DefaultDepotDownloaderVersion = "DepotDownloader_3.4.0";

    private const string DepotDownloaderLatestUrl = "https://github.com/SteamRE/DepotDownloader/releases/latest";
    private const string DepotDownloaderReleaseBaseUrl = "https://github.com/SteamRE/DepotDownloader/releases/download";
    private const string LinuxInstallerUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz";
    private const string MacOsInstallerUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_osx.tar.gz";
    private const string WindowsInstallerUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    private static readonly char[] SteamCmdSensitivePunctuation = { '!', '$', '%', '"', '\'', ';', '+', '\\' };

    /// <summary>
    /// 归一化下载后端名称（仅支持 auto / depotdownloader / steamcmd）。
    /// </summary>
    public static string NormalizeBackend(string? backend)
    {
        var normalized = (backend ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "" or "auto" => "auto",
            "depotdownloader" or "depot" => "depotdownloader",
            "steamcmd" => "steamcmd",
            _ => throw new ArgumentException(
                $"配置项 steamCmd.backend 无效: '{backend}'（仅支持 auto / depotdownloader / steamcmd）。")
        };
    }

    /// <summary>
    /// 判断文本是否包含非 ASCII 字符（例如误用中文输入法打出的全角感叹号“！”）。
    /// </summary>
    public static bool HasNonAsciiChars(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        foreach (var ch in text)
        {
            if (ch > 127)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 判断密码是否包含 SteamCMD 控制台词法解析器易出错的字符（特殊标点、空白或非 ASCII）。
    /// </summary>
    public static bool HasSteamCmdSensitiveChars(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return false;
        }
        foreach (var ch in password)
        {
            if (ch > 127 || char.IsWhiteSpace(ch) || Array.IndexOf(SteamCmdSensitivePunctuation, ch) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 解析目标平台参数为 SteamCMD 的 @sSteamCmdForcePlatformType 取值；返回 null 表示不强制指定。
    /// </summary>
    public static string? ResolvePlatformType(string platform)
    {
        var normalized = (platform ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized) || normalized == "auto")
        {
            if (OperatingSystem.IsLinux()) return "linux";
            if (OperatingSystem.IsWindows()) return "windows";
            if (OperatingSystem.IsMacOS()) return "macos";
            return null;
        }
        return normalized switch
        {
            "native" => null,
            "linux" or "windows" or "macos" => normalized,
            _ => throw new ArgumentException(
                $"配置项 steamCmd.platform 无效: '{platform}'（仅支持 auto / linux / windows / macos / native）。")
        };
    }

    /// <summary>
    /// 构造 DepotDownloader 参数列表（通过 ProcessStartInfo.ArgumentList 原样传递 UTF-8 密码，避免任何 Shell 或词法二次解析）。
    /// </summary>
    public static IReadOnlyList<string> BuildDepotDownloaderArguments(
        SteamCmdConfig cfg,
        string installDir,
        string? username,
        string? password,
        bool useQr)
    {
        if (cfg.AppId <= 0)
        {
            throw new ArgumentException($"配置项 steamCmd.appId 必须为正整数（当前: {cfg.AppId}）。");
        }

        var args = new List<string>
        {
            "-app",
            cfg.AppId.ToString()
        };

        var platformType = ResolvePlatformType(cfg.Platform);
        if (!string.IsNullOrEmpty(platformType))
        {
            args.Add("-os");
            args.Add(platformType);
            args.Add("-osarch");
            args.Add("64");
        }

        args.Add("-dir");
        args.Add(Path.GetFullPath(installDir));

        if (useQr)
        {
            // DepotDownloader 严禁同时传入 -qr 与 -username/-password
            args.Add("-qr");
            args.Add("-remember-password");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                throw new ArgumentException("未使用扫码登录时，DepotDownloader 需要提供有效的 Steam 账户名称。");
            }
            args.Add("-username");
            args.Add(username);
            if (!string.IsNullOrEmpty(password))
            {
                // 直接经 ArgumentList 原始传递，严禁添加任何引号或转义符
                args.Add("-password");
                args.Add(password);
            }
            args.Add("-remember-password");
        }

        if (cfg.NoMobileConfirmation)
        {
            args.Add("-no-mobile");
        }

        if (cfg.Validate)
        {
            args.Add("-validate");
        }

        return args;
    }

    /// <summary>
    /// 构造 SteamCMD 参数列表（使用 ProcessStartInfo.ArgumentList 安全传递，避免 shell 注入）。
    /// 若提供了 Steam Guard 验证码，使用前置 +set_steam_guard_code 而不再拼在 +login 末尾。
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(
        SteamCmdConfig cfg,
        string installDir,
        string username,
        string? password,
        string? guardCode)
    {
        var args = new List<string>();
        var platformType = ResolvePlatformType(cfg.Platform);
        if (!string.IsNullOrEmpty(platformType))
        {
            args.Add("+@sSteamCmdForcePlatformType");
            args.Add(platformType);
        }

        args.Add("+force_install_dir");
        args.Add(Path.GetFullPath(installDir));

        if (!string.IsNullOrEmpty(guardCode))
        {
            args.Add("+set_steam_guard_code");
            args.Add(guardCode);
        }

        args.Add("+login");
        args.Add(username);
        if (!string.IsNullOrEmpty(password))
        {
            args.Add(password);
        }

        args.Add("+app_update");
        args.Add(cfg.AppId.ToString());
        if (cfg.Validate)
        {
            args.Add("validate");
        }

        args.Add("+quit");
        return args;
    }

    /// <summary>
    /// 生成脱敏后的下载命令日志字符串（隐藏密码与 Steam Guard 验证码，覆盖 SteamCMD 与 DepotDownloader 参数）。
    /// </summary>
    public static string FormatSafeCommandForLog(string executable, IReadOnlyList<string> args)
    {
        var masked = new List<string>(args.Count);
        bool afterLoginUser = false;
        bool maskNextSingle = false;
        for (int i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (maskNextSingle)
            {
                masked.Add("***");
                maskNextSingle = false;
                continue;
            }

            if (afterLoginUser)
            {
                if (token.StartsWith("+", StringComparison.Ordinal))
                {
                    afterLoginUser = false;
                }
                else
                {
                    masked.Add("***");
                    continue;
                }
            }

            if (string.Equals(token, "+set_steam_guard_code", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "-password", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "-pass", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "-branchpassword", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "-betapassword", StringComparison.OrdinalIgnoreCase))
            {
                masked.Add(token);
                maskNextSingle = true;
                continue;
            }

            if (string.Equals(token, "+login", StringComparison.OrdinalIgnoreCase))
            {
                masked.Add(token);
                if (i + 1 < args.Count)
                {
                    masked.Add(QuoteIfNeeded(args[++i]));
                    afterLoginUser = true;
                }
                continue;
            }

            masked.Add(QuoteIfNeeded(token));
        }

        return $"{QuoteIfNeeded(executable)} {string.Join(' ', masked)}";
    }

    /// <summary>
    /// 按显式路径 -> PATH -> 平台常见目录 -> ToolDir 顺序探测本机 DepotDownloader 可执行文件。
    /// </summary>
    public static string? FindExistingDepotDownloader(SteamCmdConfig cfg)
    {
        // 1. 显式配置路径或命令名
        if (!string.IsNullOrWhiteSpace(cfg.DepotDownloaderPath))
        {
            var explicitPath = cfg.DepotDownloaderPath.Trim();
            if (File.Exists(explicitPath))
            {
                return Path.GetFullPath(explicitPath);
            }
            var inPath = FindInPath(explicitPath);
            if (inPath != null)
            {
                return inPath;
            }
        }

        // 2. PATH 环境变量
        string[] candidateNames = OperatingSystem.IsWindows()
            ? new[] { "DepotDownloader.exe", "depotdownloader.exe" }
            : new[] { "DepotDownloader", "depotdownloader" };
        foreach (var name in candidateNames)
        {
            var found = FindInPath(name);
            if (found != null)
            {
                return found;
            }
        }

        // 3. 平台常见安装路径
        var commonPaths = new List<string>();
        if (OperatingSystem.IsLinux())
        {
            commonPaths.Add("/opt/depotdownloader/DepotDownloader");
            commonPaths.Add("/usr/local/bin/DepotDownloader");
            commonPaths.Add("/usr/bin/DepotDownloader");
        }
        else if (OperatingSystem.IsMacOS())
        {
            commonPaths.Add("/opt/homebrew/bin/DepotDownloader");
            commonPaths.Add("/usr/local/bin/DepotDownloader");
        }
        else if (OperatingSystem.IsWindows())
        {
            commonPaths.Add(@"C:\depotdownloader\DepotDownloader.exe");
        }

        // 4. 自动引导目录 ToolDir
        if (!string.IsNullOrWhiteSpace(cfg.ToolDir))
        {
            var toolDir = Path.GetFullPath(cfg.ToolDir);
            var exeName = OperatingSystem.IsWindows() ? "DepotDownloader.exe" : "DepotDownloader";
            commonPaths.Add(Path.Combine(toolDir, "depotdownloader", exeName));
            commonPaths.Add(Path.Combine(toolDir, exeName));
        }

        foreach (var candidate in commonPaths)
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    /// <summary>
    /// 确保本机存在可用的 DepotDownloader；缺失且允许 AutoBootstrap 时自动从 GitHub Releases 或自定义镜像下载解压。
    /// </summary>
    public static string EnsureDepotDownloaderAvailable(SteamCmdConfig cfg, Action<string> logInfo)
    {
        var existing = FindExistingDepotDownloader(cfg);
        if (existing != null)
        {
            return existing;
        }

        if (!cfg.AutoBootstrap)
        {
            throw new InvalidOperationException(
                "未找到 DepotDownloader，且 steamCmd.autoBootstrap 已关闭。请先安装 DepotDownloader（或在 server.json 的 steamCmd.depotDownloaderPath 中指定路径）。");
        }

        var assetName = ResolveDepotDownloaderAssetName();
        var toolDir = Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.ToolDir) ? "./steamcmd" : cfg.ToolDir);
        var ddDir = Path.Combine(toolDir, "depotdownloader");
        Directory.CreateDirectory(ddDir);

        string url;
        if (!string.IsNullOrWhiteSpace(cfg.DepotDownloaderDownloadUrl))
        {
            url = cfg.DepotDownloaderDownloadUrl.Trim();
        }
        else
        {
            var version = (cfg.DepotDownloaderVersion ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(version) || string.Equals(version, "latest", StringComparison.OrdinalIgnoreCase))
            {
                version = ResolveLatestDepotDownloaderTag() ?? DefaultDepotDownloaderVersion;
            }
            url = $"{DepotDownloaderReleaseBaseUrl}/{version}/{assetName}";
        }

        var archivePath = Path.Combine(ddDir, assetName);
        var hasExplicitUrl = !string.IsNullOrWhiteSpace(cfg.DepotDownloaderDownloadUrl);
        logInfo($"[STEAM] 未检测到 DepotDownloader，准备下载至: {ddDir}");

        try
        {
            DownloadHelper.DownloadFileWithFallback(
                url,
                archivePath,
                logInfo,
                msg => logInfo($"[WARN] {msg}"),
                logTag: "STEAM",
                explicitMirror: hasExplicitUrl ? "off" : DownloadHelper.GetConfiguredGitHubMirror(),
                includeBuiltInFallback: !hasExplicitUrl);

            ZipFile.ExtractToDirectory(archivePath, ddDir, overwriteFiles: true);
            if (!OperatingSystem.IsWindows())
            {
                var binPath = Path.Combine(ddDir, "DepotDownloader");
                if (File.Exists(binPath))
                {
                    TryChmodExecutable(binPath);
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(archivePath))
                {
                    File.Delete(archivePath);
                }
            }
            catch
            {
                // 忽略临时安装包清理失败
            }
        }

        var exe = FindExistingDepotDownloader(cfg);
        if (exe == null)
        {
            var fallbackBin = Path.Combine(ddDir, OperatingSystem.IsWindows() ? "DepotDownloader.exe" : "DepotDownloader");
            if (File.Exists(fallbackBin))
            {
                exe = Path.GetFullPath(fallbackBin);
            }
        }
        if (exe == null)
        {
            throw new InvalidOperationException($"已下载解压 DepotDownloader 至 {ddDir}，但未找到可执行文件。");
        }

        logInfo($"[STEAM] DepotDownloader 自动引导完成: {exe}");
        return exe;
    }

    private static string ResolveDepotDownloaderAssetName()
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsLinux())
        {
            return arch switch
            {
                Architecture.Arm64 => "DepotDownloader-linux-arm64.zip",
                Architecture.Arm => "DepotDownloader-linux-arm.zip",
                _ => "DepotDownloader-linux-x64.zip"
            };
        }
        if (OperatingSystem.IsMacOS())
        {
            return arch == Architecture.Arm64
                ? "DepotDownloader-macos-arm64.zip"
                : "DepotDownloader-macos-x64.zip";
        }
        if (OperatingSystem.IsWindows())
        {
            return arch == Architecture.Arm64
                ? "DepotDownloader-windows-arm64.zip"
                : "DepotDownloader-windows-x64.zip";
        }
        throw new PlatformNotSupportedException("当前操作系统暂不支持自动下载 DepotDownloader，请手动安装后配置 steamCmd.depotDownloaderPath。");
    }

    private static string? ResolveLatestDepotDownloaderTag()
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            using var request = new HttpRequestMessage(HttpMethod.Get, DepotDownloaderLatestUrl)
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.UserAgent.ParseAdd("StardewHeadlessServer");
            using var response = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            var location = response.Headers.Location?.ToString();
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
            var queryIdx = tag.IndexOfAny(new[] { '?', '#' });
            if (queryIdx >= 0)
            {
                tag = tag[..queryIdx];
            }
            return string.IsNullOrWhiteSpace(tag) ? null : tag;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 按显式路径 -> PATH -> 平台常见目录 -> ToolDir 顺序探测本机 steamcmd 可执行文件。
    /// </summary>
    public static string? FindExistingSteamCmd(SteamCmdConfig cfg)
    {
        // 1. 显式配置路径或命令名
        if (!string.IsNullOrWhiteSpace(cfg.ExecutablePath))
        {
            var explicitPath = cfg.ExecutablePath.Trim();
            if (File.Exists(explicitPath))
            {
                return Path.GetFullPath(explicitPath);
            }
            var inPath = FindInPath(explicitPath);
            if (inPath != null)
            {
                return inPath;
            }
        }

        // 2. PATH 环境变量
        string[] candidateNames = OperatingSystem.IsWindows()
            ? new[] { "steamcmd.exe", "steamcmd" }
            : new[] { "steamcmd", "steamcmd.sh" };
        foreach (var name in candidateNames)
        {
            var found = FindInPath(name);
            if (found != null)
            {
                return found;
            }
        }

        // 3. 平台常见安装路径
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var commonPaths = new List<string>();
        if (OperatingSystem.IsLinux())
        {
            commonPaths.Add("/opt/steamcmd/steamcmd.sh");
            commonPaths.Add("/usr/games/steamcmd");
            commonPaths.Add("/usr/bin/steamcmd");
            if (!string.IsNullOrWhiteSpace(home))
            {
                commonPaths.Add(Path.Combine(home, "steamcmd", "steamcmd.sh"));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            commonPaths.Add("/opt/homebrew/bin/steamcmd");
            commonPaths.Add("/usr/local/bin/steamcmd");
            if (!string.IsNullOrWhiteSpace(home))
            {
                commonPaths.Add(Path.Combine(home, "steamcmd", "steamcmd.sh"));
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            commonPaths.Add(@"C:\steamcmd\steamcmd.exe");
        }

        // 4. 自动引导目录 ToolDir
        if (!string.IsNullOrWhiteSpace(cfg.ToolDir))
        {
            var toolDir = Path.GetFullPath(cfg.ToolDir);
            commonPaths.Add(OperatingSystem.IsWindows()
                ? Path.Combine(toolDir, "steamcmd.exe")
                : Path.Combine(toolDir, "steamcmd.sh"));
        }

        foreach (var candidate in commonPaths)
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    /// <summary>
    /// 确保本机存在可用的 steamcmd；缺失且允许 AutoBootstrap 时自动从 Valve 官方地址下载解压。
    /// </summary>
    public static string EnsureSteamCmdAvailable(SteamCmdConfig cfg, Action<string> logInfo)
    {
        var existing = FindExistingSteamCmd(cfg);
        if (existing != null)
        {
            return existing;
        }

        if (!cfg.AutoBootstrap)
        {
            throw new InvalidOperationException(
                "未找到 steamcmd，且 steamCmd.autoBootstrap 已关闭。请先安装 SteamCMD（或在 server.json 的 steamCmd.executablePath 中指定路径）。");
        }

        var toolDir = Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.ToolDir) ? "./steamcmd" : cfg.ToolDir);
        Directory.CreateDirectory(toolDir);

        string url;
        string archiveName;
        if (OperatingSystem.IsLinux())
        {
            url = LinuxInstallerUrl;
            archiveName = "steamcmd_linux.tar.gz";
        }
        else if (OperatingSystem.IsMacOS())
        {
            url = MacOsInstallerUrl;
            archiveName = "steamcmd_osx.tar.gz";
        }
        else if (OperatingSystem.IsWindows())
        {
            url = WindowsInstallerUrl;
            archiveName = "steamcmd.zip";
        }
        else
        {
            throw new PlatformNotSupportedException("当前操作系统暂不支持自动下载 SteamCMD，请手动安装后配置 steamCmd.executablePath。");
        }

        var archivePath = Path.Combine(toolDir, archiveName);
        logInfo($"[STEAMCMD] 未检测到 steamcmd，准备从 Valve 官方地址下载: {url}");

        try
        {
            DownloadHelper.DownloadFileWithFallback(
                url,
                archivePath,
                logInfo,
                msg => logInfo($"[WARN] {msg}"),
                logTag: "STEAMCMD",
                explicitMirror: "off",
                includeBuiltInFallback: false);

            if (OperatingSystem.IsWindows())
            {
                ZipFile.ExtractToDirectory(archivePath, toolDir, overwriteFiles: true);
            }
            else
            {
                var tarPsi = new ProcessStartInfo("tar")
                {
                    UseShellExecute = false
                };
                tarPsi.ArgumentList.Add("-xzf");
                tarPsi.ArgumentList.Add(archivePath);
                tarPsi.ArgumentList.Add("-C");
                tarPsi.ArgumentList.Add(toolDir);
                using var tarProc = Process.Start(tarPsi)
                    ?? throw new InvalidOperationException("无法启动 tar 解压 SteamCMD 安装包。");
                tarProc.WaitForExit();
                if (tarProc.ExitCode != 0)
                {
                    throw new InvalidOperationException($"解压 SteamCMD 安装包失败（tar 退出码={tarProc.ExitCode}）。");
                }

                var scriptPath = Path.Combine(toolDir, "steamcmd.sh");
                if (File.Exists(scriptPath))
                {
                    TryChmodExecutable(scriptPath);
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(archivePath))
                {
                    File.Delete(archivePath);
                }
            }
            catch
            {
                // 忽略临时安装包清理失败
            }
        }

        var exe = FindExistingSteamCmd(cfg)
            ?? throw new InvalidOperationException($"已下载解压 SteamCMD 至 {toolDir}，但未找到可执行文件。");
        logInfo($"[STEAMCMD] 自动引导完成: {exe}");
        return exe;
    }

    /// <summary>
    /// 调用 DepotDownloader（默认优先）或 SteamCMD 拉取/更新正版《星露谷物语》游戏文件，返回归一化后的程序集目录。
    /// </summary>
    public static string InstallOrUpdateGame(SteamCmdConfig cfg, Action<string> logInfo, Action<string> logWarn)
    {
        if (cfg.AppId <= 0)
        {
            throw new ArgumentException($"配置项 steamCmd.appId 必须为正整数（当前: {cfg.AppId}）。");
        }
        _ = ResolvePlatformType(cfg.Platform);
        var backend = NormalizeBackend(cfg.Backend);
        if (cfg.UseQrLogin && backend == "steamcmd")
        {
            throw new ArgumentException("QR 手机扫码登录（--steam-qr / STEAM_QR）仅支持 DepotDownloader 后端，请勿同时指定 steamcmd 后端。");
        }

        var username = Environment.GetEnvironmentVariable("STEAM_USERNAME");
        if (string.IsNullOrWhiteSpace(username))
        {
            username = cfg.Username;
        }
        username = username?.Trim() ?? string.Empty;

        // 密码与 Steam Guard 验证码仅在内存中读取，绝不写入配置文件或日志
        var password = Environment.GetEnvironmentVariable("STEAM_PASSWORD");
        var guardCode = Environment.GetEnvironmentVariable("STEAM_GUARD_CODE");

        if (!string.IsNullOrEmpty(password) && HasNonAsciiChars(password))
        {
            logWarn("[STEAM] 检测到 STEAM_PASSWORD 包含非 ASCII 字符（例如中文全角符号“！”）。Steam 账号密码仅支持英文半角 ASCII 字符，请确认是否误用了中文输入法。");
        }

        var installDir = Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.InstallDir) ? "./game" : cfg.InstallDir);
        Directory.CreateDirectory(installDir);

        // 后端选择：auto 模式优先尝试原生 64 位 DepotDownloader，避免旧版 SteamCMD 对特殊字符密码的解析缺陷
        string? depotDownloaderExe = null;
        bool useDepotDownloader;
        if (backend == "depotdownloader" || cfg.UseQrLogin)
        {
            depotDownloaderExe = EnsureDepotDownloaderAvailable(cfg, logInfo);
            useDepotDownloader = true;
        }
        else if (backend == "steamcmd")
        {
            useDepotDownloader = false;
        }
        else
        {
            try
            {
                depotDownloaderExe = EnsureDepotDownloaderAvailable(cfg, logInfo);
                useDepotDownloader = true;
            }
            catch (Exception ex)
            {
                if (FindExistingSteamCmd(cfg) != null)
                {
                    logWarn($"[STEAM] DepotDownloader 暂不可用（{ex.Message}），已自动回退到 SteamCMD 兼容后端；若密码包含 !、$、% 等特殊字符可能出现解析失败。");
                    useDepotDownloader = false;
                }
                else
                {
                    throw;
                }
            }
        }

        if (useDepotDownloader)
        {
            return InstallOrUpdateViaDepotDownloader(
                cfg,
                depotDownloaderExe!,
                installDir,
                username,
                password,
                guardCode,
                logInfo);
        }

        return InstallOrUpdateViaSteamCmd(
            cfg,
            installDir,
            username,
            password,
            guardCode,
            logInfo,
            logWarn);
    }

    private static string InstallOrUpdateViaDepotDownloader(
        SteamCmdConfig cfg,
        string exe,
        string installDir,
        string username,
        string? password,
        string? guardCode,
        Action<string> logInfo)
    {
        bool useQr = cfg.UseQrLogin;
        if (!useQr && string.IsNullOrEmpty(username))
        {
            if (!Console.IsInputRedirected)
            {
                Console.Write("请输入已购买《星露谷物语》正版的 Steam 账户名称（直接回车改用手机 Steam App 扫码登录）: ");
                username = Console.ReadLine()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(username))
                {
                    useQr = true;
                }
            }
        }

        if (!useQr && string.IsNullOrEmpty(username))
        {
            throw new InvalidOperationException(
                "未提供 Steam 账户名称。请在交互终端运行 --install-game（可输入账号密码或直接回车扫码），或传入 --steam-qr / STEAM_USERNAME。");
        }

        if (!string.IsNullOrEmpty(guardCode))
        {
            logInfo("[STEAM] DepotDownloader 默认支持手机 Steam App 一键批准登录；如需手动输入 5 位 Steam Guard 动态码，请添加 --steam-no-mobile 或设置 STEAM_NO_MOBILE=true。");
        }

        if (useQr)
        {
            logInfo("[STEAM] 即将显示登录二维码，请打开手机 Steam App 扫描并确认登录（凭证将持久缓存在当前用户数据目录）。");
        }
        else if (string.IsNullOrEmpty(password))
        {
            logInfo("[STEAM] 提示：稍后输入密码时支持 !、$、% 等全部可打印 ASCII 特殊字符（以 * 掩码显示，支持退格修改）；注意请使用英文半角输入法。");
            logInfo(cfg.NoMobileConfirmation
                ? "[STEAM] 已开启 --steam-no-mobile：验证时请查看手机 Steam App -> Steam 令牌 -> 显示 5 位动态码并输入。"
                : "[STEAM] 验证时可直接打开手机 Steam App 点击「批准」，或按提示输入 5 位动态码（凭证将持久缓存，后续无需重复验证）。");
        }

        var args = BuildDepotDownloaderArguments(cfg, installDir, username, password, useQr);
        logInfo($"[STEAM] 使用 DepotDownloader 后端拉取/更新 AppID={cfg.AppId} 至 {installDir}");
        logInfo($"[STEAM] 执行: {FormatSafeCommandForLog(exe, args)}");

        int exitCode = RunSteamCmdOnce(exe, args);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(
                $"DepotDownloader 执行失败（退出码={exitCode}）。请核对：1) 填写的是真实 Steam 登录账户名称（不是昵称或好友码）；2) 输入法为英文半角；3) 也可以改用 --steam-qr 通过手机 Steam App 扫码登录。");
        }

        var normalized = ServerConfig.NormalizeGameDir(installDir);
        var dllPath = Path.Combine(normalized, "Stardew Valley.dll");
        if (!File.Exists(dllPath))
        {
            throw new InvalidOperationException(
                $"DepotDownloader 已退出（码 0），但未在 {normalized} 中检测到 Stardew Valley.dll，请确认该 Steam 账号拥有正版《星露谷物语》且目标平台正确。");
        }

        logInfo($"[STEAM] 游戏文件已就绪: {normalized}");
        return normalized;
    }

    private static string InstallOrUpdateViaSteamCmd(
        SteamCmdConfig cfg,
        string installDir,
        string username,
        string? password,
        string? guardCode,
        Action<string> logInfo,
        Action<string> logWarn)
    {
        if (string.IsNullOrEmpty(username))
        {
            if (!Console.IsInputRedirected)
            {
                Console.Write("请输入已购买《星露谷物语》正版的 Steam 账户名称: ");
                username = Console.ReadLine()?.Trim() ?? string.Empty;
            }
        }

        if (string.IsNullOrEmpty(username))
        {
            throw new InvalidOperationException(
                "未提供 Steam 账号用户名。请在 server.json 的 steamCmd.username 中填写，或通过 STEAM_USERNAME 环境变量 / --steam-user 参数传入。");
        }

        if (!string.IsNullOrEmpty(password) && HasSteamCmdSensitiveChars(password))
        {
            logWarn("[STEAMCMD] 检测到密码包含 SteamCMD 易解析失败的特殊字符或非 ASCII 字符，建议改用默认 DepotDownloader 后端（--steam-backend depotdownloader）或 --steam-qr 扫码登录。");
        }

        var exe = EnsureSteamCmdAvailable(cfg, logInfo);
        var args = BuildArguments(cfg, installDir, username, password, guardCode);
        logInfo($"[STEAMCMD] 准备拉取/更新 AppID={cfg.AppId} 至 {installDir}");
        logInfo($"[STEAMCMD] 执行: {FormatSafeCommandForLog(exe, args)}");

        int exitCode = RunSteamCmdOnce(exe, args);
        // SteamCMD 首次自更新完成后常返回退出码 7；若本次传入了一次性验证码则不盲目重试以免触发限流
        if (exitCode == 7 && string.IsNullOrEmpty(guardCode))
        {
            logWarn("[STEAMCMD] 检测到自更新退出码 7，正在自动重试一次...");
            exitCode = RunSteamCmdOnce(exe, args);
        }

        var normalized = ServerConfig.NormalizeGameDir(installDir);
        if (exitCode != 0)
        {
            if (exitCode == 5)
            {
                throw new InvalidOperationException(
                    "SteamCMD 登录失败（退出码=5，Invalid Password）。请确认填写的是 Steam 登录账户名称（非昵称/好友码）；若密码含 !、$、% 等特殊字符，SteamCMD 可能无法正确解析，请改用默认 DepotDownloader 后端（--steam-backend depotdownloader）或 --steam-qr 手机扫码登录。");
            }
            throw new InvalidOperationException(
                $"SteamCMD 执行失败（退出码={exitCode}）。如首次登录需要密码或 Steam Guard 验证码，请在交互终端运行 --install-game 完成一次授权（凭证将由 SteamCMD 自行缓存）。");
        }

        var dllPath = Path.Combine(normalized, "Stardew Valley.dll");
        if (!File.Exists(dllPath))
        {
            throw new InvalidOperationException(
                $"SteamCMD 已退出（码 0），但未在 {normalized} 中检测到 Stardew Valley.dll，请确认该 Steam 账号拥有正版《星露谷物语》且目标平台正确。");
        }

        logInfo($"[STEAMCMD] 游戏文件已就绪: {normalized}");
        return normalized;
    }

    private static int RunSteamCmdOnce(string executable, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动 SteamCMD 进程: {executable}");
        proc.WaitForExit();
        return proc.ExitCode;
    }

    private static string? FindInPath(string fileName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            catch
            {
                // 忽略无效 PATH 条目
            }
        }
        return null;
    }

    private static void TryChmodExecutable(string path)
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
        catch
        {
            // 忽略非关键权限调整异常
        }
    }

    private static string QuoteIfNeeded(string s) =>
        s.Contains(' ') ? $"\"{s}\"" : s;
}
