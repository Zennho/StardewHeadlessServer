using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;

namespace StardewHeadlessServer.Core;

/// <summary>
/// SteamCMD 自动拉取与更新配置（对应 server.json 中的 steamCmd 节点）。
/// </summary>
public sealed class SteamCmdConfig
{
    /// <summary>是否启用 SteamCMD 自动拉取/校验游戏文件。</summary>
    public bool Enabled { get; set; }

    /// <summary>启用 SteamCMD 时是否在每次启动都检查游戏更新。</summary>
    public bool AutoUpdateOnStart { get; set; }

    /// <summary>未找到本机 steamcmd 时是否自动从 Valve 官方地址下载安装。</summary>
    public bool AutoBootstrap { get; set; } = true;

    /// <summary>可选：显式指定 steamcmd 可执行文件路径或命令名。</summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>自动下载 steamcmd 时的存放目录。</summary>
    public string ToolDir { get; set; } = "./steamcmd";

    /// <summary>游戏文件拉取目标目录。</summary>
    public string InstallDir { get; set; } = "./game";

    /// <summary>Steam AppID（《星露谷物语》正版为 413150）。</summary>
    public int AppId { get; set; } = SteamCmdInstaller.StardewValleyAppId;

    /// <summary>已购买正版游戏的 Steam 账号用户名（也可通过环境变量 STEAM_USERNAME 传入）。</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>拉取/更新时是否执行 validate 文件完整性校验。</summary>
    public bool Validate { get; set; } = true;

    /// <summary>目标平台（auto / linux / windows / macos / native）。</summary>
    public string Platform { get; set; } = "auto";
}

/// <summary>
/// 跨平台 SteamCMD 自动安装、引导与游戏文件拉取/更新器（不存储任何账号密码或令牌）。
/// </summary>
public static class SteamCmdInstaller
{
    /// <summary>《星露谷物语》Steam 官方 AppID。</summary>
    public const int StardewValleyAppId = 413150;

    private const string LinuxInstallerUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz";
    private const string MacOsInstallerUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_osx.tar.gz";
    private const string WindowsInstallerUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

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
    /// 构造 SteamCMD 参数列表（使用 ProcessStartInfo.ArgumentList 安全传递，避免 shell 注入）。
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

        args.Add("+login");
        args.Add(username);
        if (!string.IsNullOrEmpty(password))
        {
            args.Add(password);
            if (!string.IsNullOrEmpty(guardCode))
            {
                args.Add(guardCode);
            }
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
    /// 生成脱敏后的 SteamCMD 日志命令字符串（保留 +login 用户名，隐藏密码与 Steam Guard 验证码）。
    /// </summary>
    public static string FormatSafeCommandForLog(string executable, IReadOnlyList<string> args)
    {
        var masked = new List<string>(args.Count);
        bool afterLoginUser = false;
        for (int i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (afterLoginUser)
            {
                if (token.StartsWith("+", StringComparison.Ordinal))
                {
                    afterLoginUser = false;
                    masked.Add(QuoteIfNeeded(token));
                }
                else
                {
                    masked.Add("***");
                }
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
        logInfo($"[STEAMCMD] 未检测到 steamcmd，正在从 Valve 官方地址下载: {url}");

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            using var response = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            using (var fs = File.Create(archivePath))
            {
                response.Content.CopyToAsync(fs).GetAwaiter().GetResult();
            }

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
    /// 调用 SteamCMD 拉取或更新正版《星露谷物语》游戏文件，返回归一化后的程序集目录。
    /// </summary>
    public static string InstallOrUpdateGame(SteamCmdConfig cfg, Action<string> logInfo, Action<string> logWarn)
    {
        if (cfg.AppId <= 0)
        {
            throw new ArgumentException($"配置项 steamCmd.appId 必须为正整数（当前: {cfg.AppId}）。");
        }
        _ = ResolvePlatformType(cfg.Platform);

        var username = Environment.GetEnvironmentVariable("STEAM_USERNAME");
        if (string.IsNullOrWhiteSpace(username))
        {
            username = cfg.Username;
        }
        username = username?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(username))
        {
            if (!Console.IsInputRedirected)
            {
                Console.Write("请输入已购买《星露谷物语》正版的 Steam 用户名: ");
                username = Console.ReadLine()?.Trim() ?? string.Empty;
            }
        }

        if (string.IsNullOrEmpty(username))
        {
            throw new InvalidOperationException(
                "未提供 Steam 账号用户名。请在 server.json 的 steamCmd.username 中填写，或通过 STEAM_USERNAME 环境变量 / --steam-user 参数传入。");
        }

        // 密码与 Steam Guard 验证码仅在内存中读取，绝不写入配置文件或日志
        var password = Environment.GetEnvironmentVariable("STEAM_PASSWORD");
        var guardCode = Environment.GetEnvironmentVariable("STEAM_GUARD_CODE");

        var installDir = Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.InstallDir) ? "./game" : cfg.InstallDir);
        Directory.CreateDirectory(installDir);

        var exe = EnsureSteamCmdAvailable(cfg, logInfo);
        var args = BuildArguments(cfg, installDir, username, password, guardCode);
        logInfo($"[STEAMCMD] 准备拉取/更新 AppID={cfg.AppId} 至 {installDir}");
        logInfo($"[STEAMCMD] 执行: {FormatSafeCommandForLog(exe, args)}");

        int exitCode = RunSteamCmdOnce(exe, args);
        // SteamCMD 首次自更新完成后常返回退出码 7，自动重试一次即可继续执行 app_update
        if (exitCode == 7)
        {
            logWarn("[STEAMCMD] 检测到自更新退出码 7，正在自动重试一次...");
            exitCode = RunSteamCmdOnce(exe, args);
        }

        var normalized = ServerConfig.NormalizeGameDir(installDir);
        if (exitCode != 0)
        {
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
