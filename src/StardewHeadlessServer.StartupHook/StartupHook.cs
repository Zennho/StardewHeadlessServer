using System;
using System.Reflection;
using StardewHeadlessServer.Core;

/// <summary>
/// .NET 6 DOTNET_STARTUP_HOOKS 入口（必须位于全局命名空间，严禁添加 namespace）。
/// 在 SMAPI Program.Main() 之前完成无头视频/音频变量设置、HeadlessNullGL 后端注入及预置 NullSDKHelper。
/// </summary>
internal static class StartupHook
{
    private static readonly object Sync = new();
    private static bool _windowShowPatched;
    private static bool _nullSdkInjected;

    /// <summary>CLR 启动钩子标准入口。</summary>
    public static void Initialize()
    {
        try
        {
            Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", "dummy");
            Environment.SetEnvironmentVariable("SDL_AUDIODRIVER", "dummy");
            if (OperatingSystem.IsMacOS())
            {
                Environment.SetEnvironmentVariable("SDL_HINT_MAC_BACKGROUND_APP", "1");
            }

            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                TryPatchAssembly(asm);
            }
        }
        catch (Exception ex)
        {
            ConsoleLogFormatter.WriteLine("WARN", $"[StartupHook] 初始化告警: {ex.Message}", GetLogColorMode(), useErrorStream: true);
        }
    }

    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        TryPatchAssembly(args.LoadedAssembly);
    }

    private static void TryPatchAssembly(Assembly? assembly)
    {
        if (assembly == null)
        {
            return;
        }
        var asmName = assembly.GetName().Name;
        if (string.IsNullOrEmpty(asmName))
        {
            return;
        }

        if (!_windowShowPatched && string.Equals(asmName, "MonoGame.Framework", StringComparison.OrdinalIgnoreCase))
        {
            lock (Sync)
            {
                if (!_windowShowPatched)
                {
                    _windowShowPatched = HeadlessNullGl.Install(
                        assembly,
                        msg => ConsoleLogFormatter.WriteLine("INFO", $"[StartupHook] {msg}", GetLogColorMode()),
                        msg => ConsoleLogFormatter.WriteLine("WARN", $"[StartupHook] {msg}", GetLogColorMode(), useErrorStream: true));
                }
            }
        }
        else if (!_nullSdkInjected && string.Equals(asmName, "Stardew Valley", StringComparison.OrdinalIgnoreCase))
        {
            lock (Sync)
            {
                if (!_nullSdkInjected)
                {
                    _nullSdkInjected = TryInstallNullSdkHelper(assembly);
                }
            }
        }
    }

    private static bool TryInstallNullSdkHelper(Assembly gameAsm)
    {
        try
        {
            var programType = gameAsm.GetType("StardewValley.Program");
            var sdkField = programType?.GetField("_sdk", BindingFlags.NonPublic | BindingFlags.Static);
            var nullSdkType = gameAsm.GetType("StardewValley.SDKs.NullSDKHelper");
            if (sdkField == null || nullSdkType == null)
            {
                return false;
            }
            var current = sdkField.GetValue(null);
            if (current != null && current.GetType() == nullSdkType)
            {
                return true;
            }
            var nullSdk = Activator.CreateInstance(nullSdkType);
            if (nullSdk == null)
            {
                return false;
            }
            sdkField.SetValue(null, nullSdk);
            ConsoleLogFormatter.WriteLine("INFO", "[StartupHook] 已预置 NullSDKHelper（与 Steam 客户端完全隔离，支持同机双开直连）。", GetLogColorMode());
            return true;
        }
        catch (Exception ex)
        {
            ConsoleLogFormatter.WriteLine("WARN", $"[StartupHook] 注入 NullSDKHelper 告警: {ex.Message}", GetLogColorMode(), useErrorStream: true);
            return false;
        }
    }

    private static string GetLogColorMode() =>
        Environment.GetEnvironmentVariable("STARDEW_HEADLESS_LOG_COLOR")
        ?? Environment.GetEnvironmentVariable("LOG_COLOR")
        ?? "auto";
}
