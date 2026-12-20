using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using StardewHeadlessServer.Core;

namespace StardewHeadlessServer;

/// <summary>
/// 纯 C# 跨平台单文件启动入口。
/// 本类严禁直接引用任何游戏/MonoGame/Harmony 类型，确保在注册动态解析器前不会触发缺失程序集异常。
/// </summary>
public static class Bootstrap
{
    private static string _gameDir = string.Empty;
    private static string _exeDir = string.Empty;
    private static bool _resolverInstalled;

    /// <summary>
    /// 可执行文件唯一入口（macOS / Linux / Windows 通用）。
    /// </summary>
    public static int Main(string[] args)
    {
        // 必须在任何 SDL / MonoGame 类型加载前设置无头音频与后台运行环境变量
        Environment.SetEnvironmentVariable("SDL_AUDIODRIVER", "dummy");
        if (OperatingSystem.IsMacOS())
        {
            Environment.SetEnvironmentVariable("SDL_HINT_MAC_BACKGROUND_APP", "1");
        }

        _exeDir = ResolveExecutableDirectory();

        ServerConfig cfg;
        try
        {
            cfg = ServerConfig.LoadFromConfigAndArgs(args, _exeDir);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"配置错误: {ex.Message}");
            Console.Error.WriteLine("使用 --help 查看用法，或运行 --init-config 生成默认 server.json。");
            return 2;
        }

        if (cfg.ShowHelp)
        {
            Console.WriteLine(ServerConfig.FormatUsage());
            return 0;
        }

        if (cfg.ShowVersion)
        {
            Console.WriteLine($"StardewHeadlessServer v{UpdateChecker.GetCurrentVersion()}");
            return 0;
        }

        if (cfg.InitConfigOnly)
        {
            if (cfg.ConfigAutoCreated)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [INFO] 已自动生成默认配置文件: {cfg.ConfigPath}");
            }
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [INFO] 配置文件已就绪，请按需编辑后直接运行本程序启动。");
            return 0;
        }

        FileLogWriter? fileLogger = null;
        if (cfg.Logging.Enabled)
        {
            try
            {
                fileLogger = new FileLogWriter(
                    cfg.ResolveLogDirectory(),
                    "server",
                    cfg.Logging.MaxFileSizeMb,
                    cfg.Logging.MaxFiles);
                AppDomain.CurrentDomain.ProcessExit += (_, _) => fileLogger.Dispose();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] [WARN] 初始化文件日志失败（将仅输出到终端）: {ex.Message}");
                fileLogger = null;
            }
        }

        void LogInfo(string msg)
        {
            fileLogger?.Write("INFO", msg);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [INFO] {msg}");
        }

        void LogWarn(string msg)
        {
            fileLogger?.Write("WARN", msg);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [WARN] {msg}");
        }

        void LogError(string msg)
        {
            fileLogger?.Write("ERROR", msg);
            Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] [ERROR] {msg}");
        }

        CancellationTokenSource? updateCts = null;
        try
        {
            var currentVersion = UpdateChecker.GetCurrentVersion();
            if (cfg.ConfigAutoCreated)
            {
                LogInfo($"已自动生成默认配置文件: {cfg.ConfigPath}");
            }
            if (fileLogger != null)
            {
                LogInfo($"文件日志已启用: dir={fileLogger.LogDirectory}, prefix={fileLogger.FilePrefix}, maxFileSizeMb={cfg.Logging.MaxFileSizeMb}, maxFiles={cfg.Logging.MaxFiles}");
            }
            LogInfo($"StardewHeadlessServer v{currentVersion} 启动中...");

            if (cfg.CheckUpdateOnly)
            {
                var checkResult = UpdateChecker.CheckForUpdatesAsync(cfg.UpdateCheck).GetAwaiter().GetResult();
                var lines = UpdateChecker.FormatLogLines(checkResult, verboseOrExplicit: true);
                foreach (var line in lines)
                {
                    if (checkResult.Status == UpdateCheckStatus.Failed)
                    {
                        LogWarn(line);
                    }
                    else
                    {
                        LogInfo(line);
                    }
                }
                return checkResult.Status == UpdateCheckStatus.Failed ? 7 : 0;
            }

            bool gameReady = !string.IsNullOrWhiteSpace(cfg.GameDir)
                && Directory.Exists(cfg.GameDir)
                && File.Exists(Path.Combine(cfg.GameDir, "Stardew Valley.dll"));

            bool gameUpdatedBySteamCmd = false;
            if (cfg.InstallGameOnly
                || cfg.ForceUpdateGame
                || (cfg.SteamCmd.Enabled && (!gameReady || cfg.SteamCmd.AutoUpdateOnStart)))
            {
                try
                {
                    cfg.GameDir = SteamCmdInstaller.InstallOrUpdateGame(
                        cfg.SteamCmd,
                        LogInfo,
                        LogWarn);
                    gameReady = true;
                    gameUpdatedBySteamCmd = true;
                }
                catch (Exception ex)
                {
                    LogError($"SteamCMD 拉取/更新失败: {ex.Message}");
                    return 4;
                }

                if (cfg.InstallGameOnly && !cfg.InstallSmapiOnly)
                {
                    LogInfo("游戏文件已安装就绪，后续可直接运行本程序启动服务器。");
                    return 0;
                }
            }

            if (!gameReady)
            {
                LogError($"未找到正版游戏程序集目录: {cfg.GameDir}");
                Console.Error.WriteLine($"请在配置文件 {cfg.ConfigPath} 中:");
                Console.Error.WriteLine("  1) 在 \"gameDir\" 字段填写正版《星露谷物语》安装目录，例如:");
                Console.Error.WriteLine("     macOS:   \"~/Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/MacOS\"");
                Console.Error.WriteLine("     Linux:   \"~/.local/share/Steam/steamapps/common/Stardew Valley\"");
                Console.Error.WriteLine("     Windows: \"C:\\\\Program Files (x86)\\\\Steam\\\\steamapps\\\\common\\\\Stardew Valley\"");
                Console.Error.WriteLine("  2) 或者将 \"steamCmd.enabled\" 设为 true（并配置 steamCmd.username），或直接运行 --install-game 自动通过 SteamCMD 拉取。");
                Console.Error.WriteLine("也可通过环境变量 STARDEW_GAME_DIR 或参数 --game-dir 临时指定。");
                return 3;
            }

            _gameDir = Path.GetFullPath(cfg.GameDir);

            // SMAPI 自动安装/校验（含 SteamCMD 更新后自动同步 StardewModdingAPI.deps.json）
            if (cfg.InstallSmapiOnly || cfg.Mods.Enabled)
            {
                try
                {
                    SmapiInstaller.InstallOrVerifySmapi(
                        cfg.Mods,
                        _gameDir,
                        LogInfo,
                        LogWarn,
                        forceReinstall: false);
                    if (gameUpdatedBySteamCmd)
                    {
                        SmapiInstaller.EnsureDepsJsonSynced(
                            _gameDir,
                            LogInfo);
                    }
                }
                catch (Exception ex)
                {
                    LogError($"SMAPI 安装/校验失败: {ex.Message}");
                    return 6;
                }

                if (cfg.InstallSmapiOnly)
                {
                    LogInfo($"SMAPI 已就绪，将 Mod 放入 {Path.GetFullPath(cfg.Mods.ModsDir)} 后启用 mods.enabled=true 即可启动。");
                    return 0;
                }
            }

            // 后台非阻塞检查新版本（原版与 SMAPI 模式均由父进程统一发起一次，避免双重请求）
            Task<UpdateCheckResult?>? updateCheckTask = null;
            if (cfg.UpdateCheck.Enabled)
            {
                updateCts = new CancellationTokenSource();
                var token = updateCts.Token;
                updateCheckTask = Task.Run(async () =>
                {
                    var result = await UpdateChecker.CheckForUpdatesAsync(cfg.UpdateCheck, token).ConfigureAwait(false);
                    if (result.Status == UpdateCheckStatus.UpdateAvailable)
                    {
                        foreach (var line in UpdateChecker.FormatLogLines(result, verboseOrExplicit: true))
                        {
                            LogInfo(line);
                        }
                    }
                    else if (result.Status == UpdateCheckStatus.Failed)
                    {
                        foreach (var line in UpdateChecker.FormatLogLines(result, verboseOrExplicit: true))
                        {
                            LogWarn(line);
                        }
                    }
                    else if (cfg.Verbose)
                    {
                        foreach (var line in UpdateChecker.FormatLogLines(result, verboseOrExplicit: true))
                        {
                            LogInfo(line);
                        }
                    }
                    return (UpdateCheckResult?)result;
                });
            }

            var displaySession = LinuxDisplayHelper.PrepareGraphicsEnvironment(
                cfg.GraphicsBackend,
                LogInfo,
                LogWarn);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => displaySession.Dispose();

            if (cfg.Mods.Enabled)
            {
                try
                {
                    return SmapiProcessSupervisor.Run(cfg, _gameDir, displaySession.EffectiveBackend, displaySession.Dispose, fileLogger);
                }
                catch (Exception ex)
                {
                    LogError($"SMAPI 模式启动/运行失败: {ex}");
                    return 1;
                }
                finally
                {
                    displaySession.Dispose();
                }
            }

            if (OperatingSystem.IsWindows())
            {
                TrySetWindowsDllDirectory(_gameDir);
            }

            InstallDynamicResolvers(LogInfo);
            try
            {
                return HostEntry.RunGameHost(cfg, _gameDir, displaySession.EffectiveBackend, displaySession.Dispose, fileLogger, updateCheckTask);
            }
            catch (Exception ex)
            {
                LogError($"服务器启动/运行发生致命异常: {ex}");
                return 1;
            }
            finally
            {
                displaySession.Dispose();
            }
        }
        finally
        {
            updateCts?.Cancel();
            updateCts?.Dispose();
            fileLogger?.Dispose();
        }
    }

    private static string ResolveExecutableDirectory()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var dir = Path.GetDirectoryName(processPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return Path.GetFullPath(dir);
            }
        }
        return Path.GetFullPath(AppContext.BaseDirectory);
    }

    private static void InstallDynamicResolvers(Action<string>? logInfo = null)
    {
        if (_resolverInstalled)
        {
            return;
        }
        _resolverInstalled = true;

        // 托管程序集动态解析：优先返回自身、内存织入 Stardew Valley.dll，其余从游戏目录按需加载
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            if (string.IsNullOrEmpty(name.Name))
            {
                return null;
            }
            var selfAsm = typeof(Bootstrap).Assembly;
            if (string.Equals(name.Name, selfAsm.GetName().Name, StringComparison.OrdinalIgnoreCase))
            {
                return selfAsm;
            }
            if (string.Equals(name.Name, "Stardew Valley", StringComparison.OrdinalIgnoreCase))
            {
                return GameAssemblyPatcher.LoadPatchedStardewAssembly(_gameDir, logInfo);
            }
            var candidate = Path.Combine(_gameDir, name.Name + ".dll");
            if (!File.Exists(candidate))
            {
                return null;
            }
            try
            {
                return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
            }
            catch (BadImageFormatException)
            {
                return null;
            }
        };

        // 原生动态库跨平台解析（覆盖 macOS .dylib / Linux .so / Windows .dll）
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, libraryName) =>
        {
            if (string.IsNullOrWhiteSpace(libraryName))
            {
                return IntPtr.Zero;
            }
            foreach (var candidatePath in EnumerateNativeLibraryCandidates(libraryName))
            {
                if (File.Exists(candidatePath) && NativeLibrary.TryLoad(candidatePath, out var handle))
                {
                    return handle;
                }
            }
            return IntPtr.Zero;
        };
    }

    private static IEnumerable<string> EnumerateNativeLibraryCandidates(string libraryName)
    {
        var searchDirs = new List<string> { _gameDir };
        var lib64 = Path.Combine(_gameDir, "lib64");
        if (Directory.Exists(lib64))
        {
            searchDirs.Add(lib64);
        }
        var rid = RuntimeInformation.RuntimeIdentifier;
        if (!string.IsNullOrEmpty(rid))
        {
            var ridNative = Path.Combine(_gameDir, "runtimes", rid, "native");
            if (Directory.Exists(ridNative))
            {
                searchDirs.Add(ridNative);
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            var frameworks = Path.GetFullPath(Path.Combine(_gameDir, "..", "Frameworks"));
            if (Directory.Exists(frameworks))
            {
                searchDirs.Add(frameworks);
            }
        }

        var fileNames = BuildPlatformLibraryFileNames(libraryName);
        foreach (var dir in searchDirs)
        {
            foreach (var fileName in fileNames)
            {
                yield return Path.Combine(dir, fileName);
            }
        }
    }

    private static List<string> BuildPlatformLibraryFileNames(string libraryName)
    {
        var names = new List<string> { libraryName };
        var bare = libraryName;
        if (bare.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || bare.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase)
            || bare.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
        {
            bare = Path.GetFileNameWithoutExtension(bare);
        }
        var withLib = bare.StartsWith("lib", StringComparison.OrdinalIgnoreCase) ? bare : "lib" + bare;
        var withoutLib = bare.StartsWith("lib", StringComparison.OrdinalIgnoreCase) ? bare[3..] : bare;

        void Add(string s)
        {
            if (!names.Contains(s, StringComparer.Ordinal))
            {
                names.Add(s);
            }
        }

        if (OperatingSystem.IsMacOS())
        {
            Add(bare + ".dylib");
            Add(withLib + ".dylib");
            Add(withoutLib + ".dylib");
            if (withoutLib.Equals("SDL2", StringComparison.OrdinalIgnoreCase))
            {
                Add("libSDL2-2.0.0.dylib");
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            Add(bare + ".so");
            Add(withLib + ".so");
            Add(withoutLib + ".so");
            Add(withLib + ".so.0");
            Add(withLib + ".so.1");
            if (withoutLib.Equals("SDL2", StringComparison.OrdinalIgnoreCase))
            {
                Add("libSDL2-2.0.so.0");
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            Add(bare + ".dll");
            Add(withLib + ".dll");
            Add(withoutLib + ".dll");
        }
        return names;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TrySetWindowsDllDirectory(string dir)
    {
        try
        {
            SetDllDirectory(dir);
        }
        catch
        {
            // 非关键兜底调用失败时继续依赖 ResolvingUnmanagedDll
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);
}

/// <summary>
/// 与引导入口隔离的游戏宿主启动器（仅在动态解析器安装后才会被 JIT 编译与加载）。
/// </summary>
internal static class HostEntry
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int RunGameHost(
        ServerConfig cfg,
        string gameDir,
        string effectiveBackend,
        Action? onExitCleanup = null,
        FileLogWriter? fileLogger = null,
        Task<UpdateCheckResult?>? updateCheckTask = null)
    {
        ServerRuntimeState.Config = cfg;
        ServerRuntimeState.FileLogger = fileLogger;
        updateCheckTask?.ContinueWith(t =>
        {
            if (t.Status == TaskStatus.RanToCompletion && t.Result != null)
            {
                ServerRuntimeState.LatestUpdateResult = t.Result;
            }
        }, TaskScheduler.Default);
        ServerRuntimeState.CleanupOnExit = () =>
        {
            try
            {
                onExitCleanup?.Invoke();
            }
            finally
            {
                fileLogger?.Dispose();
            }
        };
        ServerRuntimeState.Admins = AdminStore.LoadAndMerge(cfg.SaveDir, cfg.AdminIds, cfg.AdminNames);
        ServerRuntimeState.Whitelist = WhitelistStore.LoadAndMerge(
            cfg.SaveDir,
            cfg.WhitelistEnabled,
            cfg.WhitelistIds,
            cfg.WhitelistNames);

        Environment.CurrentDirectory = gameDir;
        Directory.CreateDirectory(ServerRuntimeState.GetSavesDirectory());

        // 注册 Ctrl+C 优雅退出
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            ServerRuntimeState.LogInfo("收到 Ctrl+C，请求保存并优雅停服...");
            ServerRuntimeState.ShutdownRequested = true;
        };

        using var sigInt = TryRegisterPosixSignal(PosixSignal.SIGINT, "SIGINT");
        using var sigTerm = TryRegisterPosixSignal(PosixSignal.SIGTERM, "SIGTERM");

        ServerRuntimeState.LogInfo($"已加载配置文件: {cfg.ConfigPath}");
        // 必须在任何游戏类型静态初始化前先绑定 HeadlessHooks 回调
        HeadlessPatches.ApplyAll();
        ConfigureTitleContainer(gameDir);
        if (string.Equals(effectiveBackend, "nullgl", StringComparison.OrdinalIgnoreCase))
        {
            if (!HeadlessNullGl.Install(
                    typeof(Microsoft.Xna.Framework.Game).Assembly,
                    ServerRuntimeState.LogInfo,
                    ServerRuntimeState.LogWarn))
            {
                throw new InvalidOperationException("HeadlessNullGL 后端安装失败。");
            }
        }
        else
        {
            SuppressSdlWindowShow();
        }
        InstallNullSdkHelper();
        StartConsoleReaderThread();

        ServerRuntimeState.LogInfo(
            $"正在启动 StardewHeadlessServer (GameDir={gameDir}, SaveDir={Path.GetFullPath(cfg.SaveDir)})...");
        using var runner = new HeadlessGameRunner();
        StardewValley.GameRunner.instance = runner;
        try
        {
            runner.Run();
            return 0;
        }
        catch (Microsoft.Xna.Framework.Graphics.NoSuitableGraphicsDeviceException ex)
        {
            ServerRuntimeState.LogError($"图形上下文初始化失败: {ex.Message}");
            if (ex.InnerException != null)
            {
                ServerRuntimeState.LogError($"内部原因: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}");
            }
            if (OperatingSystem.IsLinux())
            {
                Console.Error.WriteLine(LinuxDisplayHelper.FormatLinuxGraphicsHelpMessage());
            }
            try
            {
                onExitCleanup?.Invoke();
            }
            catch
            {
                // 忽略清理告警
            }
            return 5;
        }
    }

    private static PosixSignalRegistration? TryRegisterPosixSignal(PosixSignal signal, string label)
    {
        try
        {
            return PosixSignalRegistration.Create(signal, ctx =>
            {
                ctx.Cancel = true;
                ServerRuntimeState.LogInfo($"收到 {label}，请求保存并优雅停服...");
                ServerRuntimeState.ShutdownRequested = true;
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static void ConfigureTitleContainer(string gameDir)
    {
        try
        {
            // macOS Steam 版资源位于 ../Resources/Content；Linux/Windows 位于 gameDir/Content
            var macResourcesDir = Path.GetFullPath(Path.Combine(gameDir, "..", "Resources"));
            var targetLocation = Directory.Exists(Path.Combine(macResourcesDir, "Content"))
                ? macResourcesDir
                : gameDir;

            var tcType = typeof(Microsoft.Xna.Framework.TitleContainer);
            var prop = tcType.GetProperty("Location", BindingFlags.Public | BindingFlags.Static);
            if (prop != null && prop.CanWrite)
            {
                prop.SetValue(null, targetLocation);
            }
            else
            {
                var field = tcType.GetField("<Location>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static);
                field?.SetValue(null, targetLocation);
            }
            ServerRuntimeState.LogInfo($"TitleContainer.Location = {targetLocation}");
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"设置 TitleContainer.Location 失败: {ex.Message}");
        }
    }

    private static void SuppressSdlWindowShow()
    {
        try
        {
            var mgAsm = typeof(Microsoft.Xna.Framework.Game).Assembly;
            var windowType = mgAsm.GetType("Sdl+Window");
            var showField = windowType?.GetField("Show", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (showField == null)
            {
                ServerRuntimeState.LogWarn("未找到 MonoGame Sdl+Window.Show 字段，窗口可能短暂可见。");
                return;
            }
            var noopMethod = typeof(HostEntry).GetMethod(nameof(NoopShowWindow), BindingFlags.NonPublic | BindingFlags.Static)!;
            var noopDelegate = Delegate.CreateDelegate(showField.FieldType, noopMethod);
            showField.SetValue(null, noopDelegate);
            ServerRuntimeState.LogInfo("已禁用 Sdl+Window.Show（窗口保持永久隐藏）。");
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"禁用 Sdl+Window.Show 失败: {ex.Message}");
        }
    }

    private static void NoopShowWindow(IntPtr _window)
    {
    }

    private static void InstallNullSdkHelper()
    {
        try
        {
            var sdkField = typeof(StardewValley.Program).GetField("_sdk", BindingFlags.NonPublic | BindingFlags.Static);
            if (sdkField == null)
            {
                ServerRuntimeState.LogWarn("未找到 Program._sdk 字段，无法替换为 NullSDKHelper。");
                return;
            }
            var nullSdk = new StardewValley.SDKs.NullSDKHelper();
            sdkField.SetValue(null, nullSdk);
            ServerRuntimeState.LogInfo("已注入 NullSDKHelper（与 Steam 客户端完全隔离，支持同机双开直连）。");
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"注入 NullSDKHelper 失败: {ex.Message}");
        }
    }

    private static void StartConsoleReaderThread()
    {
        var thread = new Thread(() =>
        {
            try
            {
                while (!ServerRuntimeState.ShutdownRequested)
                {
                    var line = Console.ReadLine();
                    if (line == null)
                    {
                        break;
                    }
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        ServerRuntimeState.PendingConsoleCommands.Enqueue(line);
                    }
                }
            }
            catch
            {
                // 忽略后台非交互标准输入关闭异常
            }
        })
        {
            IsBackground = true,
            Name = "StardewHeadlessConsole"
        };
        thread.Start();
    }
}
