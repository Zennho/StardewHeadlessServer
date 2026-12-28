using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using StardewHeadlessServer.Core;

namespace StardewHeadlessServer;

/// <summary>
/// SMAPI 子进程编排器：
/// 负责按哈希释放内嵌的 StartupHook 与内置桥接 Mod，并以继承 TTY 的方式拉起原生 StardewModdingAPI，
/// 通过信号文件实现 SIGINT/SIGTERM 的优雅存盘退出。
/// </summary>
public static class SmapiProcessSupervisor
{
    private const string ResourcePrefix = "SmapiBridge.";
    private const string BridgeModFolderName = "_StardewHeadlessServer";
    private const int GracefulShutdownTimeoutMs = 45_000;

    private static readonly string[] BridgeModFiles =
    {
        "StardewHeadlessServer.Mod.dll",
        "StardewHeadlessServer.Core.dll",
        "StardewHeadlessServer.Runtime.dll",
        "manifest.json"
    };

    private const string StartupHookFileName = "StardewHeadlessServer.StartupHook.dll";

    /// <summary>
    /// 释放内嵌桥接资产并托管运行 SMAPI 子进程，返回子进程退出码。
    /// </summary>
    public static int Run(
        ServerConfig cfg,
        string gameDir,
        FileLogWriter? fileLogger = null)
    {
        var fullSaveDir = Path.GetFullPath(cfg.SaveDir);
        var fullModsDir = Path.GetFullPath(cfg.Mods.ModsDir);
        var runtimeDir = Path.Combine(fullSaveDir, ".runtime");
        var bridgeDir = Path.Combine(fullModsDir, BridgeModFolderName);
        var signalPath = Path.Combine(runtimeDir, "shutdown.signal");
        var effectiveConfigPath = Path.Combine(runtimeDir, "effective-config.json");
        var startupHookPath = Path.Combine(runtimeDir, StartupHookFileName);

        Directory.CreateDirectory(fullSaveDir);
        Directory.CreateDirectory(Path.Combine(fullSaveDir, "Saves"));
        Directory.CreateDirectory(fullModsDir);
        Directory.CreateDirectory(runtimeDir);
        Directory.CreateDirectory(bridgeDir);

        // 清理上次可能遗留的停服信号文件
        TryDeleteFile(signalPath);

        // 按内容哈希按需释放 StartupHook 与内置桥接 Mod
        ExtractEmbeddedFileIfChanged(StartupHookFileName, startupHookPath);
        foreach (var fileName in BridgeModFiles)
        {
            ExtractEmbeddedFileIfChanged(fileName, Path.Combine(bridgeDir, fileName));
        }

        // 将最终合并后的有效配置快照写入磁盘（含 CLI 与环境变量覆盖，不含任何密码）
        cfg.WriteSnapshotToFile(effectiveConfigPath);

        // 同步高对比度控制台配色方案到 smapi-internal/config.user.json（保留用户其它自定义项）
        SmapiInstaller.EnsureConsoleColorScheme(
            gameDir,
            cfg.Logging.ColorMode,
            msg =>
            {
                fileLogger?.Write("INFO", msg);
                ConsoleLogFormatter.WriteLine("INFO", msg, cfg.Logging.ColorMode);
            },
            msg =>
            {
                fileLogger?.Write("WARN", msg);
                ConsoleLogFormatter.WriteLine("WARN", msg, cfg.Logging.ColorMode, useErrorStream: true);
            });

        var smapiExe = SmapiInstaller.GetSmapiExecutablePath(gameDir);
        if (!File.Exists(smapiExe))
        {
            throw new FileNotFoundException($"未找到 SMAPI 可执行文件: {smapiExe}", smapiExe);
        }

        var psi = new ProcessStartInfo(smapiExe)
        {
            WorkingDirectory = gameDir,
            UseShellExecute = false
            // 故意不重定向 stdin/stdout/stderr，以完整保留 SMAPI 彩色日志、TTY 与 docker attach 体验
        };
        psi.ArgumentList.Add("--mods-path");
        psi.ArgumentList.Add(fullModsDir);
        foreach (var extraArg in cfg.Mods.ExtraSmapiArgs)
        {
            psi.ArgumentList.Add(extraArg);
        }

        psi.Environment["DOTNET_STARTUP_HOOKS"] = startupHookPath;
        psi.Environment["SMAPI_MODS_PATH"] = fullModsDir;
        psi.Environment["STARDEW_HEADLESS_CONFIG"] = cfg.ConfigPath;
        psi.Environment["STARDEW_HEADLESS_RUNTIME_CONFIG"] = effectiveConfigPath;
        psi.Environment["STARDEW_HEADLESS_SHUTDOWN_SIGNAL"] = signalPath;
        psi.Environment["STARDEW_HEADLESS_LOG_COLOR"] = cfg.Logging.ColorMode;
        psi.Environment["SDL_VIDEODRIVER"] = "dummy";
        psi.Environment["SDL_AUDIODRIVER"] = "dummy";
        if (OperatingSystem.IsMacOS())
        {
            psi.Environment["SDL_HINT_MAC_BACKGROUND_APP"] = "1";
        }
        if (!OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")))
        {
            // Linux 与 macOS（.NET 6）的 SpecialFolder.ApplicationData 均读取 XDG_CONFIG_HOME；提前建好可避免目录缺失时返回空串并隔离 SMAPI 日志
            var xdgConfig = Path.Combine(fullSaveDir, ".config");
            Directory.CreateDirectory(Path.Combine(xdgConfig, "StardewValley", "ErrorLogs"));
            psi.Environment["XDG_CONFIG_HOME"] = xdgConfig;
        }

        var startMsg = $"[SUPERVISOR] 启动 SMAPI 模式: exe={smapiExe}, modsDir={fullModsDir}, saveDir={fullSaveDir}";
        fileLogger?.Write("INFO", startMsg);
        ConsoleLogFormatter.WriteLine("INFO", startMsg, cfg.Logging.ColorMode);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动 SMAPI 子进程: {smapiExe}");

        int shutdownSent = 0;
        void RequestChildGracefulShutdown(string reason)
        {
            if (Interlocked.Exchange(ref shutdownSent, 1) != 0)
            {
                return;
            }
            var shutdownMsg = $"[SUPERVISOR] 收到 {reason}，正在通知 SMAPI 桥接 Mod 优雅存盘退出...";
            fileLogger?.Write("INFO", shutdownMsg);
            ConsoleLogFormatter.WriteLine("INFO", shutdownMsg, cfg.Logging.ColorMode);
            try
            {
                Directory.CreateDirectory(runtimeDir);
                File.WriteAllText(signalPath, DateTime.UtcNow.ToString("O"));
            }
            catch (Exception ex)
            {
                var warnMsg = $"[SUPERVISOR] 写入停服信号失败: {ex.Message}";
                fileLogger?.Write("WARN", warnMsg);
                ConsoleLogFormatter.WriteLine("WARN", warnMsg, cfg.Logging.ColorMode, useErrorStream: true);
            }
        }

        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            RequestChildGracefulShutdown("Ctrl+C");
        };
        Console.CancelKeyPress += cancelHandler;

        using var sigInt = TryRegisterPosixSignal(PosixSignal.SIGINT, "SIGINT", RequestChildGracefulShutdown);
        using var sigTerm = TryRegisterPosixSignal(PosixSignal.SIGTERM, "SIGTERM", RequestChildGracefulShutdown);

        try
        {
            while (!proc.HasExited)
            {
                if (Volatile.Read(ref shutdownSent) != 0)
                {
                    if (!proc.WaitForExit(GracefulShutdownTimeoutMs))
                    {
                        var timeoutMsg = $"[SUPERVISOR] 等待子进程优雅退出超时（{GracefulShutdownTimeoutMs / 1000}s），执行强制终止。";
                        fileLogger?.Write("WARN", timeoutMsg);
                        ConsoleLogFormatter.WriteLine("WARN", timeoutMsg, cfg.Logging.ColorMode, useErrorStream: true);
                        try
                        {
                            proc.Kill(entireProcessTree: true);
                            proc.WaitForExit(5000);
                        }
                        catch
                        {
                            // 忽略强杀竞态异常
                        }
                    }
                    break;
                }
                proc.WaitForExit(200);
            }
            return proc.ExitCode;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            TryDeleteFile(signalPath);
        }
    }

    private static void ExtractEmbeddedFileIfChanged(string fileName, string targetPath)
    {
        var selfAsm = typeof(SmapiProcessSupervisor).Assembly;
        var resourceName = ResourcePrefix + fileName;
        using var stream = selfAsm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"单文件二进制中缺少内嵌资源: {resourceName}（请重新执行完整构建）。");

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();

        if (File.Exists(targetPath))
        {
            try
            {
                var existing = File.ReadAllBytes(targetPath);
                if (Sha256Equals(existing, bytes))
                {
                    return;
                }
            }
            catch
            {
                // 读取旧文件失败时覆盖写入
            }
        }

        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }
        var tmp = targetPath + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, targetPath, overwrite: true);
    }

    private static bool Sha256Equals(byte[] a, byte[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        var hashA = SHA256.HashData(a);
        var hashB = SHA256.HashData(b);
        return hashA.AsSpan().SequenceEqual(hashB);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 忽略清理失败
        }
    }

    private static PosixSignalRegistration? TryRegisterPosixSignal(
        PosixSignal signal,
        string label,
        Action<string> onSignal)
    {
        try
        {
            return PosixSignalRegistration.Create(signal, ctx =>
            {
                ctx.Cancel = true;
                onSignal(label);
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }
}
