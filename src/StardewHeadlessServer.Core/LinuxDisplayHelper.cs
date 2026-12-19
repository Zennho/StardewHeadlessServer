using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 托管的无头显示会话（退出时幂等终止内置拉起的 Xvfb 子进程）。
/// </summary>
public sealed class HeadlessDisplaySession : IDisposable
{
    private Process? _xvfbProcess;
    private int _disposed;

    /// <summary>内置 Xvfb 使用的显示编号（未启动 Xvfb 时为 null）。</summary>
    public int? DisplayNumber { get; }

    /// <summary>是否因缺少 Xvfb 回退到了 SDL offscreen 驱动。</summary>
    public bool UsedOffscreenFallback { get; }

    internal HeadlessDisplaySession(Process? xvfbProcess, int? displayNumber, bool usedOffscreenFallback)
    {
        _xvfbProcess = xvfbProcess;
        DisplayNumber = displayNumber;
        UsedOffscreenFallback = usedOffscreenFallback;
    }

    /// <summary>幂等终止内置托管的 Xvfb 子进程。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        var proc = Interlocked.Exchange(ref _xvfbProcess, null);
        if (proc == null)
        {
            return;
        }
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
        }
        catch
        {
            // 忽略进程已退出或权限告警
        }
        finally
        {
            proc.Dispose();
        }
    }
}

/// <summary>
/// Linux 无桌面环境自动显示托管辅助（自动拉起 Xvfb + Mesa 软件渲染，缺失时回退 offscreen 并提供安装提示）。
/// </summary>
public static class LinuxDisplayHelper
{
    /// <summary>
    /// 在无桌面 Linux 环境下确保存在可供 MonoGame/SDL 初始化隐藏 OpenGL 上下文的显示环境。
    /// </summary>
    public static HeadlessDisplaySession EnsureLinuxDisplay(Action<string> logInfo, Action<string> logWarn)
    {
        if (!OperatingSystem.IsLinux())
        {
            return new HeadlessDisplaySession(null, null, usedOffscreenFallback: false);
        }

        var display = Environment.GetEnvironmentVariable("DISPLAY");
        var wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var videoDriver = Environment.GetEnvironmentVariable("SDL_VIDEODRIVER");
        if (!string.IsNullOrEmpty(display)
            || !string.IsNullOrEmpty(wayland)
            || !string.IsNullOrEmpty(videoDriver))
        {
            return new HeadlessDisplaySession(null, null, usedOffscreenFallback: false);
        }

        // 确保无 GPU 的 Linux VPS 使用 Mesa 软件 OpenGL
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE")))
        {
            Environment.SetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE", "1");
        }

        var xvfbPath = FindXvfbExecutable();
        if (xvfbPath != null)
        {
            var displayNum = FindFreeDisplayNumber(99, 199);
            var proc = TryStartXvfb(xvfbPath, displayNum, logWarn);
            if (proc != null)
            {
                Environment.SetEnvironmentVariable("DISPLAY", $":{displayNum}");
                logInfo($"检测到 Linux 无桌面环境，已自动启动内置托管 Xvfb (DISPLAY=:{displayNum}, LIBGL_ALWAYS_SOFTWARE=1)。");
                return new HeadlessDisplaySession(proc, displayNum, usedOffscreenFallback: false);
            }
        }

        // 未安装 Xvfb 或启动失败：自动回退尝试 SDL offscreen 驱动
        Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", "offscreen");
        logWarn("检测到 Linux 无桌面环境且未找到可用 Xvfb，已回退尝试 SDL_VIDEODRIVER=offscreen。若缺少 EGL/Mesa 驱动导致初始化失败，请安装 xvfb 与 Mesa。");
        return new HeadlessDisplaySession(null, null, usedOffscreenFallback: true);
    }

    /// <summary>
    /// 在指定范围内查找未被锁文件或 UNIX 套接字占用的 X11 显示编号。
    /// </summary>
    public static int FindFreeDisplayNumber(int start = 99, int end = 199, string tmpDir = "/tmp")
    {
        var unixDir = Path.Combine(tmpDir, ".X11-unix");
        for (int n = start; n <= end; n++)
        {
            var lockFile = Path.Combine(tmpDir, $".X{n}-lock");
            var socketFile = Path.Combine(unixDir, $"X{n}");
            if (!File.Exists(lockFile) && !File.Exists(socketFile))
            {
                return n;
            }
        }
        return start;
    }

    /// <summary>
    /// 返回常见 Linux 发行版的图形依赖一键安装指引。
    /// </summary>
    public static string FormatLinuxGraphicsHelpMessage() =>
        """
        请先安装无头虚拟显示与软件 OpenGL 依赖（安装后可直接运行 ./stardew-headless，无需手动套 xvfb-run）:
          Ubuntu / Debian:      sudo apt-get update && sudo apt-get install -y xvfb libgl1-mesa-dri libgl1
          CentOS / Rocky / Fedora: sudo dnf install -y xorg-x11-server-Xvfb mesa-dri-drivers mesa-libGL
          Arch Linux:           sudo pacman -S xorg-server-xvfb mesa
        或者直接使用仓库提供的 Docker Compose 一键部署（已内置 Xvfb + Mesa + SteamCMD）。
        """;

    private static string? FindXvfbExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, "Xvfb");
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
        }

        string[] fixedPaths = { "/usr/bin/Xvfb", "/usr/local/bin/Xvfb" };
        foreach (var path in fixedPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }
        return null;
    }

    private static Process? TryStartXvfb(string xvfbPath, int displayNum, Action<string> logWarn)
    {
        var psi = new ProcessStartInfo(xvfbPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add($":{displayNum}");
        psi.ArgumentList.Add("-screen");
        psi.ArgumentList.Add("0");
        psi.ArgumentList.Add("1280x720x24");
        psi.ArgumentList.Add("-nolisten");
        psi.ArgumentList.Add("tcp");

        Process? proc = null;
        try
        {
            proc = Process.Start(psi);
            if (proc == null)
            {
                logWarn($"无法启动 Xvfb 进程: {xvfbPath}");
                return null;
            }
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            var socketFile = $"/tmp/.X11-unix/X{displayNum}";
            for (int i = 0; i < 100; i++)
            {
                if (File.Exists(socketFile))
                {
                    return proc;
                }
                if (proc.HasExited)
                {
                    logWarn($"Xvfb 提前退出（退出码={proc.ExitCode}）。");
                    proc.Dispose();
                    return null;
                }
                Thread.Sleep(50);
            }

            logWarn($"等待 Xvfb 套接字 {socketFile} 就绪超时（5s），将终止子进程并尝试回退。");
            SafeKillAndDispose(proc);
            return null;
        }
        catch (Exception ex)
        {
            logWarn($"启动内置 Xvfb 失败: {ex.Message}");
            if (proc != null)
            {
                SafeKillAndDispose(proc);
            }
            return null;
        }
    }

    private static void SafeKillAndDispose(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
        }
        catch
        {
            // 忽略清理告警
        }
        finally
        {
            proc.Dispose();
        }
    }
}
