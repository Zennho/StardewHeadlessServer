using System;
using System.Reflection;
using StardewHeadlessServer.Core;

/// <summary>
/// .NET 6 DOTNET_STARTUP_HOOKS 入口（必须位于全局命名空间，严禁添加 namespace）。
/// 在 SMAPI Program.Main() 之前完成无头音频变量设置、可选 HeadlessNullGL 后端注入、禁用 SDL 窗口显示及预置 NullSDKHelper。
/// </summary>
internal static class StartupHook
{
    private static readonly object Sync = new();
    private static bool _useNullGl;
    private static bool _windowShowPatched;
    private static bool _nullSdkInjected;

    /// <summary>CLR 启动钩子标准入口。</summary>
    public static void Initialize()
    {
        try
        {
            Environment.SetEnvironmentVariable("SDL_AUDIODRIVER", "dummy");
            if (OperatingSystem.IsMacOS())
            {
                Environment.SetEnvironmentVariable("SDL_HINT_MAC_BACKGROUND_APP", "1");
            }

            var graphicsBackend = Environment.GetEnvironmentVariable("STARDEW_HEADLESS_GRAPHICS_BACKEND");
            if (string.Equals(graphicsBackend, "nullgl", StringComparison.OrdinalIgnoreCase))
            {
                _useNullGl = true;
                Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", "dummy");
            }

            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                TryPatchAssembly(asm);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[StardewHeadless StartupHook] 初始化告警: {ex.Message}");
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
                    if (_useNullGl)
                    {
                        _windowShowPatched = HeadlessNullGl.Install(
                            assembly,
                            msg => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [INFO] [StartupHook] {msg}"),
                            msg => Console.Error.WriteLine($"[StardewHeadless StartupHook] {msg}"));
                    }
                    else
                    {
                        _windowShowPatched = TrySuppressSdlWindowShow(assembly);
                    }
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

    private static bool TrySuppressSdlWindowShow(Assembly monoGameAsm)
    {
        try
        {
            var windowType = monoGameAsm.GetType("Sdl+Window");
            var showField = windowType?.GetField("Show", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (showField == null)
            {
                return false;
            }
            var noopMethod = typeof(StartupHook).GetMethod(nameof(NoopShowWindow), BindingFlags.NonPublic | BindingFlags.Static);
            if (noopMethod == null)
            {
                return false;
            }
            var noopDelegate = Delegate.CreateDelegate(showField.FieldType, noopMethod);
            showField.SetValue(null, noopDelegate);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [INFO] [StartupHook] 已禁用 Sdl+Window.Show（窗口保持永久隐藏）。");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[StardewHeadless StartupHook] 禁用 Sdl+Window.Show 告警: {ex.Message}");
            return false;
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
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [INFO] [StartupHook] 已预置 NullSDKHelper（与 Steam 客户端完全隔离，支持同机双开直连）。");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[StardewHeadless StartupHook] 注入 NullSDKHelper 告警: {ex.Message}");
            return false;
        }
    }

    private static void NoopShowWindow(IntPtr _window)
    {
    }
}
