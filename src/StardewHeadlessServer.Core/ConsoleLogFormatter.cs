using System;
using System.IO;
using System.Runtime.InteropServices;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 跨平台高对比度终端日志着色器（零第三方依赖）。
/// 支持 auto / dark / light / none 四种模式，并避免在重定向输出或 NO_COLOR 环境下注入 ANSI 转义码。
/// </summary>
public static class ConsoleLogFormatter
{
    private const string AnsiReset = "\x1b[0m";
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    private static readonly object WriteSync = new();
    private static bool _windowsVtChecked;
    private static bool _windowsVtStdoutOk;
    private static bool _windowsVtStderrOk;

    /// <summary>终端日志实际生效的配色方案。</summary>
    public enum ResolvedColorMode
    {
        None,
        Dark,
        Light
    }

    /// <summary>校验配置项 colorMode 是否合法（大小写不敏感）。</summary>
    public static bool IsValidColorMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return false;
        }
        return mode.Trim().ToLowerInvariant() is "auto" or "dark" or "light" or "none" or "off" or "false";
    }

    /// <summary>将配置值归一化为 auto / dark / light / none。</summary>
    public static string NormalizeColorMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return "auto";
        }
        return mode.Trim().ToLowerInvariant() switch
        {
            "dark" => "dark",
            "light" => "light",
            "none" or "off" or "false" => "none",
            _ => "auto"
        };
    }

    /// <summary>
    /// 结合配置值、重定向状态与终端环境变量解析实际生效的配色模式。
    /// </summary>
    public static ResolvedColorMode ResolveEffectiveMode(
        string? configuredMode,
        bool isErrorStream = false,
        Func<string, string?>? getEnv = null,
        bool? isRedirected = null,
        ConsoleColor? backgroundColor = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var normalized = NormalizeColorMode(configuredMode);

        if (normalized == "none")
        {
            return ResolvedColorMode.None;
        }
        if (normalized == "dark")
        {
            return ResolvedColorMode.Dark;
        }
        if (normalized == "light")
        {
            return ResolvedColorMode.Light;
        }

        // auto 模式：遵循 NO_COLOR 标准
        if (!string.IsNullOrEmpty(env("NO_COLOR")))
        {
            return ResolvedColorMode.None;
        }

        var forceColor = env("FORCE_COLOR");
        bool forced = !string.IsNullOrWhiteSpace(forceColor)
            && !string.Equals(forceColor.Trim(), "0", StringComparison.Ordinal)
            && !string.Equals(forceColor.Trim(), "false", StringComparison.OrdinalIgnoreCase);

        bool redirected = isRedirected ?? (isErrorStream ? Console.IsErrorRedirected : Console.IsOutputRedirected);
        if (redirected && !forced)
        {
            return ResolvedColorMode.None;
        }

        // 识别常见终端公开的背景色提示（COLORFGBG 格式通常为 "fg;bg" 或 "fg;x;bg"）
        if (IsLightBackgroundFromColorFgBg(env("COLORFGBG")))
        {
            return ResolvedColorMode.Light;
        }

        // Windows 非重定向控制台下尝试读取实际控制台背景色（Linux/macOS 返回 -1 跳过）
        var effectiveBg = backgroundColor;
        if (effectiveBg == null && getEnv == null && isRedirected == null && OperatingSystem.IsWindows() && !redirected)
        {
            effectiveBg = TryGetConsoleBackgroundColor();
        }
        if (effectiveBg is ConsoleColor.White or ConsoleColor.Gray)
        {
            return ResolvedColorMode.Light;
        }

        return ResolvedColorMode.Dark;
    }

    /// <summary>
    /// 检测当前环境是否适合输出 256 色 ANSI 转义序列。
    /// </summary>
    public static bool Supports256Color(Func<string, string?>? getEnv = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var colorTerm = env("COLORTERM");
        if (!string.IsNullOrWhiteSpace(colorTerm)
            && (colorTerm.Contains("truecolor", StringComparison.OrdinalIgnoreCase)
                || colorTerm.Contains("24bit", StringComparison.OrdinalIgnoreCase)
                || colorTerm.Contains("256", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var term = env("TERM");
        if (!string.IsNullOrWhiteSpace(term) && term.Contains("256color", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Windows Terminal / VS Code / macOS Terminal 均支持 256 色
        return !string.IsNullOrEmpty(env("WT_SESSION"))
            || string.Equals(env("TERM_PROGRAM"), "vscode", StringComparison.OrdinalIgnoreCase)
            || string.Equals(env("TERM_PROGRAM"), "Apple_Terminal", StringComparison.OrdinalIgnoreCase)
            || string.Equals(env("TERM_PROGRAM"), "iTerm.app", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 格式化单行终端日志（当 mode 为 None 时返回纯文本）。
    /// </summary>
    public static string FormatLine(
        string timeText,
        string level,
        string message,
        ResolvedColorMode mode,
        bool use256Color = true)
    {
        var upperLevel = (level ?? "INFO").Trim().ToUpperInvariant();
        if (mode == ResolvedColorMode.None)
        {
            return $"[{timeText}] [{upperLevel}] {message}";
        }

        var (timeCode, levelCode, bodyCode) = GetAnsiPalette(upperLevel, mode, use256Color);
        var bodyPrefix = string.IsNullOrEmpty(bodyCode) ? AnsiReset : bodyCode;
        return $"{timeCode}[{timeText}]{AnsiReset} {levelCode}[{upperLevel}]{AnsiReset} {bodyPrefix}{message}{AnsiReset}";
    }

    /// <summary>
    /// 线程安全地向终端（stdout 或 stderr）输出带高对比度配色的单行日志。
    /// </summary>
    public static void WriteLine(string level, string message, string? colorMode = "auto", bool useErrorStream = false)
    {
        var timeText = DateTime.Now.ToString("HH:mm:ss");
        var upperLevel = (level ?? "INFO").Trim().ToUpperInvariant();
        var mode = ResolveEffectiveMode(colorMode, isErrorStream: useErrorStream);
        var target = useErrorStream ? Console.Error : Console.Out;

        lock (WriteSync)
        {
            if (mode == ResolvedColorMode.None)
            {
                target.WriteLine($"[{timeText}] [{upperLevel}] {message}");
                return;
            }

            if (OperatingSystem.IsWindows() && !EnsureWindowsVtEnabled(useErrorStream))
            {
                WriteWithConsoleColorLocked(target, timeText, upperLevel, message, mode);
                return;
            }

            target.WriteLine(FormatLine(timeText, upperLevel, message, mode, Supports256Color()));
        }
    }

    /// <summary>输出 ERROR 到 stderr，其它级别到 stdout。</summary>
    public static void WriteAutoStream(string level, string message, string? colorMode = "auto")
    {
        var isError = string.Equals(level?.Trim(), "ERROR", StringComparison.OrdinalIgnoreCase);
        WriteLine(level ?? "INFO", message, colorMode, useErrorStream: isError);
    }

    private static (string TimeCode, string LevelCode, string BodyCode) GetAnsiPalette(
        string upperLevel,
        ResolvedColorMode mode,
        bool use256Color)
    {
        if (mode == ResolvedColorMode.Light)
        {
            var warnCode = use256Color ? "\x1b[38;5;130m" : "\x1b[33m";
            var warnBold = use256Color ? "\x1b[1;38;5;130m" : "\x1b[1;33m";
            return upperLevel switch
            {
                "INFO" => ("\x1b[34m", "\x1b[1;32m", string.Empty),
                "WARN" => ("\x1b[34m", warnBold, warnCode),
                "ERROR" => ("\x1b[34m", "\x1b[1;31m", "\x1b[31m"),
                "ALERT" => ("\x1b[34m", "\x1b[1;35m", "\x1b[35m"),
                "DEBUG" or "TRACE" => ("\x1b[34m", "\x1b[1;34m", string.Empty),
                _ => ("\x1b[34m", "\x1b[1;36m", string.Empty)
            };
        }

        // Dark 背景高对比度配色：避免使用过暗的 90m（DarkGray），正文保留终端默认高对比前景色
        return upperLevel switch
        {
            "INFO" => ("\x1b[36m", "\x1b[1;92m", string.Empty),
            "WARN" => ("\x1b[36m", "\x1b[1;93m", "\x1b[93m"),
            "ERROR" => ("\x1b[36m", "\x1b[1;91m", "\x1b[91m"),
            "ALERT" => ("\x1b[36m", "\x1b[1;95m", "\x1b[95m"),
            "DEBUG" or "TRACE" => ("\x1b[36m", "\x1b[1;94m", string.Empty),
            _ => ("\x1b[36m", "\x1b[1;96m", string.Empty)
        };
    }

    private static void WriteWithConsoleColorLocked(
        TextWriter target,
        string timeText,
        string upperLevel,
        string message,
        ResolvedColorMode mode)
    {
        var original = Console.ForegroundColor;
        try
        {
            var timeColor = mode == ResolvedColorMode.Light ? ConsoleColor.DarkBlue : ConsoleColor.Cyan;
            var (levelColor, bodyColor) = (mode, upperLevel) switch
            {
                (ResolvedColorMode.Light, "INFO") => (ConsoleColor.DarkGreen, original),
                (ResolvedColorMode.Light, "WARN") => (ConsoleColor.DarkYellow, ConsoleColor.DarkYellow),
                (ResolvedColorMode.Light, "ERROR") => (ConsoleColor.DarkRed, ConsoleColor.DarkRed),
                (ResolvedColorMode.Light, "ALERT") => (ConsoleColor.DarkMagenta, ConsoleColor.DarkMagenta),
                (ResolvedColorMode.Light, "DEBUG" or "TRACE") => (ConsoleColor.DarkBlue, original),
                (ResolvedColorMode.Light, _) => (ConsoleColor.DarkCyan, original),
                (_, "INFO") => (ConsoleColor.Green, original),
                (_, "WARN") => (ConsoleColor.Yellow, ConsoleColor.Yellow),
                (_, "ERROR") => (ConsoleColor.Red, ConsoleColor.Red),
                (_, "ALERT") => (ConsoleColor.Magenta, ConsoleColor.Magenta),
                (_, "DEBUG" or "TRACE") => (ConsoleColor.Cyan, original),
                _ => (ConsoleColor.Cyan, original)
            };

            Console.ForegroundColor = timeColor;
            target.Write($"[{timeText}] ");
            Console.ForegroundColor = levelColor;
            target.Write($"[{upperLevel}] ");
            Console.ForegroundColor = bodyColor;
            target.WriteLine(message);
        }
        finally
        {
            Console.ForegroundColor = original;
        }
    }

    private static ConsoleColor? TryGetConsoleBackgroundColor()
    {
        try
        {
            var bg = Console.BackgroundColor;
            return Enum.IsDefined(typeof(ConsoleColor), bg) ? bg : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsLightBackgroundFromColorFgBg(string? colorFgBg)
    {
        if (string.IsNullOrWhiteSpace(colorFgBg))
        {
            return false;
        }
        var parts = colorFgBg.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return false;
        }
        if (!int.TryParse(parts[^1], out var bg))
        {
            return false;
        }
        return bg is 7 or 15 or >= 231;
    }

    private static bool EnsureWindowsVtEnabled(bool useErrorStream)
    {
        if (!_windowsVtChecked)
        {
            _windowsVtStdoutOk = TryEnableWindowsVt(StdOutputHandle);
            _windowsVtStderrOk = TryEnableWindowsVt(StdErrorHandle);
            _windowsVtChecked = true;
        }
        return useErrorStream ? _windowsVtStderrOk : _windowsVtStdoutOk;
    }

    private static bool TryEnableWindowsVt(int handleId)
    {
        try
        {
            var handle = GetStdHandle(handleId);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                return false;
            }
            if (!GetConsoleMode(handle, out var mode))
            {
                return false;
            }
            if ((mode & EnableVirtualTerminalProcessing) != 0)
            {
                return true;
            }
            return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}
