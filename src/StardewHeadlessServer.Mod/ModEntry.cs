using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewHeadlessServer.Core;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Network;
using StardewValley.Network.Dedicated;

namespace StardewHeadlessServer.Mod;

/// <summary>
/// 内置 SMAPI 无头服务器桥接 Mod：
/// 复用 Core 与 Runtime 层全部无头补丁回调、状态机与指令系统，并无缝融合 SMAPI 事件与控制台。
/// </summary>
public sealed class ModEntry : StardewModdingAPI.Mod
{
    private HeadlessSessionController _controller = null!;
    private bool _gameLaunched;
    private int _ticksAfterLaunch;

    /// <summary>SMAPI Mod 入口。</summary>
    public override void Entry(IModHelper helper)
    {
        var cfg = LoadEffectiveConfig();
        ServerRuntimeState.Config = cfg;
        ServerRuntimeState.IsSmapiMode = true;
        ServerRuntimeState.ShutdownSignalPath = Environment.GetEnvironmentVariable("STARDEW_HEADLESS_SHUTDOWN_SIGNAL");
        if (cfg.Logging.Enabled)
        {
            try
            {
                var fileLogger = new FileLogWriter(
                    cfg.ResolveLogDirectory(),
                    filePrefix: string.Empty,
                    cfg.Logging.MaxFileSizeMb,
                    cfg.Logging.MaxFiles,
                    cfg.Logging.Compress);
                ServerRuntimeState.FileLogger = fileLogger;
                ServerRuntimeState.CleanupOnExit = () => fileLogger.Dispose();
                AppDomain.CurrentDomain.ProcessExit += (_, _) => fileLogger.Dispose();
            }
            catch (Exception ex)
            {
                Monitor.Log($"初始化文件日志失败（将仅输出到 SMAPI 日志）: {ex.Message}", LogLevel.Warn);
            }
        }
        ServerRuntimeState.ExternalLogger = (level, message) => Monitor.Log(message, MapLogLevel(level));
        ServerRuntimeState.LoadedModsProvider = () => BuildLoadedModsList(helper.ModRegistry);

        ServerRuntimeState.Admins = AdminStore.LoadAndMerge(cfg.SaveDir, cfg.AdminIds, cfg.AdminNames);
        ServerRuntimeState.Whitelist = WhitelistStore.LoadAndMerge(
            cfg.SaveDir,
            cfg.WhitelistEnabled,
            cfg.WhitelistIds,
            cfg.WhitelistNames);

        Directory.CreateDirectory(ServerRuntimeState.GetSavesDirectory());

        // 确保在 Mod.Entry 执行时音频引擎已完成静音替换
        if (Game1.audioEngine == null || Game1.audioEngine.GetType().Name != "DummyAudioEngine")
        {
            HeadlessPatchHandlers.HandleInitializeSounds();
        }

        _controller = new HeadlessSessionController();
        ApplyHarmonyPatches(cfg);
        RegisterConsoleCommands(helper.ConsoleCommands);

        helper.Events.GameLoop.GameLaunched += OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
        helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
        helper.Events.GameLoop.DayStarted += OnDayStarted;

        ServerRuntimeState.LogInfo(
            $"StardewHeadlessServer 桥接 Mod 已就绪 (SaveDir={Path.GetFullPath(cfg.SaveDir)}, LogDir={ServerRuntimeState.FileLogger?.LogDirectory ?? "disabled"}, Latest={ServerRuntimeState.FileLogger?.LatestFileName ?? "disabled"}, SkipDraw={cfg.Mods.SkipDraw}, Port={cfg.Port})。");
    }

    private static ServerConfig LoadEffectiveConfig()
    {
        var snapshotPath = Environment.GetEnvironmentVariable("STARDEW_HEADLESS_RUNTIME_CONFIG");
        if (!string.IsNullOrWhiteSpace(snapshotPath) && File.Exists(snapshotPath))
        {
            return ServerConfig.LoadFromConfigAndArgs(
                new[] { "--config", snapshotPath },
                Path.GetDirectoryName(snapshotPath) ?? AppContext.BaseDirectory);
        }

        var configPath = Environment.GetEnvironmentVariable("STARDEW_HEADLESS_CONFIG");
        if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
        {
            return ServerConfig.LoadFromConfigAndArgs(
                new[] { "--config", configPath },
                Path.GetDirectoryName(configPath) ?? AppContext.BaseDirectory);
        }

        return new ServerConfig { Mods = { Enabled = true } };
    }

    private static LogLevel MapLogLevel(string level) => level.ToUpperInvariant() switch
    {
        "TRACE" => LogLevel.Trace,
        "DEBUG" => LogLevel.Debug,
        "WARN" => LogLevel.Warn,
        "ERROR" => LogLevel.Error,
        "ALERT" => LogLevel.Alert,
        _ => LogLevel.Info
    };

    private static IReadOnlyList<string> BuildLoadedModsList(IModRegistry registry)
    {
        return registry.GetAll()
            .Select(info => $"{info.Manifest.Name} {info.Manifest.Version} ({info.Manifest.UniqueID})")
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void ApplyHarmonyPatches(ServerConfig cfg)
    {
        var harmony = new Harmony(ModManifest.UniqueID);
        int count = 0;

        void PatchPrefix(MethodBase? target, string handlerName)
        {
            if (target == null)
            {
                throw new MissingMethodException($"Harmony 补丁目标方法未找到（handler={handlerName}）。");
            }
            var prefix = new HarmonyMethod(typeof(ModHarmonyPatches), handlerName);
            harmony.Patch(target, prefix: prefix);
            count++;
        }

        void PatchPostfix(MethodBase? target, string handlerName)
        {
            if (target == null)
            {
                throw new MissingMethodException($"Harmony 补丁目标方法未找到（handler={handlerName}）。");
            }
            var postfix = new HarmonyMethod(typeof(ModHarmonyPatches), handlerName);
            harmony.Patch(target, postfix: postfix);
            count++;
        }

        void PatchTranspiler(MethodBase? target, string handlerName)
        {
            if (target == null)
            {
                throw new MissingMethodException($"Harmony Transpiler 目标方法未找到（handler={handlerName}）。");
            }
            var transpiler = new HarmonyMethod(typeof(ModHarmonyPatches), handlerName);
            harmony.Patch(target, transpiler: transpiler);
            count++;
        }

        // 1-2. 重定向原版存档与 AppData 目录
        PatchPrefix(AccessTools.Method(typeof(Program), nameof(Program.GetSavesFolder), Type.EmptyTypes), nameof(ModHarmonyPatches.GetSavesFolderPrefix));
        PatchPrefix(AccessTools.Method(typeof(Program), nameof(Program.GetAppDataFolder), new[] { typeof(string), typeof(bool) }), nameof(ModHarmonyPatches.GetAppDataFolderPrefix));

        // 3-4. 拦截 SMAPI Constants 只读静态属性的 getter（严禁反射写入 initOnly 字段）
        var constantsType = AccessTools.TypeByName("StardewModdingAPI.Constants");
        if (constantsType != null)
        {
            var savesGetter = AccessTools.PropertyGetter(constantsType, "SavesPath");
            if (savesGetter != null)
            {
                PatchPrefix(savesGetter, nameof(ModHarmonyPatches.ConstantsSavesPathPrefix));
            }
            var dataGetter = AccessTools.PropertyGetter(constantsType, "DataPath");
            if (dataGetter != null)
            {
                PatchPrefix(dataGetter, nameof(ModHarmonyPatches.ConstantsDataPathPrefix));
            }
        }

        // 4b. Transpiler 重定向：防止 .NET 6 (TieredCompilation=false) 内联 Program.GetSavesFolder / Constants.get_SavesPath 绕过 Prefix
        PatchTranspiler(
            AccessTools.Method(typeof(SaveGame), "ensureFolderStructureExists", Type.EmptyTypes),
            nameof(ModHarmonyPatches.RedirectSavesPathTranspiler));
        PatchTranspiler(
            AccessTools.Method(typeof(SaveGame), nameof(SaveGame.IsNewGameSaveNameCollision), new[] { typeof(string) }),
            nameof(ModHarmonyPatches.RedirectSavesPathTranspiler));
        PatchTranspiler(
            AccessTools.Method(typeof(SaveGame), "TryReadSaveFile", new[] { typeof(string), typeof(string), typeof(string).MakeByRefType() }),
            nameof(ModHarmonyPatches.RedirectSavesPathTranspiler));
        var getSaveEnumType = typeof(SaveGame)
            .GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
            .FirstOrDefault(t => t.Name.Contains("getSaveEnumerator", StringComparison.Ordinal));
        var getSaveEnumMoveNext = getSaveEnumType != null
            ? AccessTools.Method(getSaveEnumType, "MoveNext", Type.EmptyTypes)
            : null;
        PatchTranspiler(getSaveEnumMoveNext, nameof(ModHarmonyPatches.RedirectSavesPathTranspiler));
        if (constantsType != null)
        {
            var getSaveFolder = AccessTools.Method(constantsType, "GetSaveFolder", Type.EmptyTypes);
            if (getSaveFolder != null)
            {
                PatchTranspiler(getSaveFolder, nameof(ModHarmonyPatches.RedirectSavesPathTranspiler));
            }
        }

        // 5. 静音音频初始化
        PatchPrefix(AccessTools.Method(typeof(Game1), "InitializeSounds", Type.EmptyTypes), nameof(ModHarmonyPatches.InitializeSoundsPrefix));

        // 6. Lidgren UDP 初始化
        PatchPrefix(AccessTools.Method(typeof(LidgrenServer), nameof(LidgrenServer.initialize), Type.EmptyTypes), nameof(ModHarmonyPatches.LidgrenInitializePrefix));

        // 7. 退出事件
        PatchPrefix(AccessTools.Method(typeof(Game1), "exitEvent", new[] { typeof(object), typeof(EventArgs) }), nameof(ModHarmonyPatches.ExitEventPrefix));

        // 8. SaveGameMenu.update 强制置 hasDrawn = true
        PatchPrefix(AccessTools.Method(typeof(SaveGameMenu), nameof(SaveGameMenu.update), new[] { typeof(GameTime) }), nameof(ModHarmonyPatches.SaveGameMenuUpdatePrefix));

        // 9. 聊天指令拦截
        PatchPrefix(AccessTools.Method(typeof(GameServer), "processIncomingMessage", new[] { typeof(IncomingMessage) }), nameof(ModHarmonyPatches.ProcessIncomingMessagePrefix));

        // 10. 虚拟主机陪睡防重复弹窗
        PatchPrefix(AccessTools.Method(typeof(DedicatedServer), "HostSleepInBed", Type.EmptyTypes), nameof(ModHarmonyPatches.HostSleepInBedPrefix));

        // 11. 白名单入服拦截
        PatchPrefix(
            AccessTools.Method(typeof(GameServer), nameof(GameServer.checkFarmhandRequest)),
            nameof(ModHarmonyPatches.CheckFarmhandRequestPrefix));

        // 12. DedicatedServer.Tick 后置保护
        PatchPostfix(AccessTools.Method(typeof(DedicatedServer), nameof(DedicatedServer.Tick), Type.EmptyTypes), nameof(ModHarmonyPatches.DedicatedTickPostfix));

        // 13. 玩家进服欢迎与日志
        PatchPostfix(AccessTools.Method(typeof(GameServer), nameof(GameServer.sendServerIntroduction), new[] { typeof(long) }), nameof(ModHarmonyPatches.SendServerIntroductionPostfix));

        // 14. 可选无头跳过渲染（Game.BeginDraw => false）
        if (cfg.Mods.SkipDraw)
        {
            var beginDraw = typeof(Game).GetMethod("BeginDraw", BindingFlags.Instance | BindingFlags.NonPublic);
            if (beginDraw != null)
            {
                PatchPrefix(beginDraw, nameof(ModHarmonyPatches.BeginDrawPrefix));
            }
            else
            {
                ServerRuntimeState.LogWarn("未找到 Microsoft.Xna.Framework.Game.BeginDraw，跳过渲染优化未生效。");
            }
        }

        ServerRuntimeState.LogInfo($"已挂载 Harmony 无头补丁 {count} 项。");
    }

    private static void RegisterConsoleCommands(ICommandHelper consoleCommands)
    {
        foreach (var verb in CommandExecutor.GetSupportedConsoleVerbs())
        {
            var capturedVerb = verb;
            consoleCommands.Add(
                capturedVerb,
                $"StardewHeadlessServer 管理指令: {capturedVerb}",
                (_, args) =>
                {
                    var cmd = new ParsedCommand(capturedVerb, args ?? Array.Empty<string>());
                    CommandExecutor.ExecuteFromConsole(cmd);
                });
        }
    }

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        _gameLaunched = true;
        _ticksAfterLaunch = 0;
        if (Game1.graphics != null)
        {
            Game1.graphics.SynchronizeWithVerticalRetrace = false;
        }
        var mods = ServerRuntimeState.LoadedModsProvider?.Invoke() ?? Array.Empty<string>();
        ServerRuntimeState.LogInfo($"SMAPI GameLaunched 完成，当前已加载 Mod 总数: {mods.Count}（将在数帧后自动载入/创建农场）。");
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        _controller.OnWorldReady();
    }

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        if (_gameLaunched)
        {
            _ticksAfterLaunch++;
        }
        // 等待 GameLaunched 后 5 tick 再创世/读档，确保 Content Patcher 等 Mod 完成数据补丁注册
        _controller.Tick(canStartBoot: _gameLaunched && _ticksAfterLaunch >= 5);
    }

    private void OnDayStarted(object? sender, DayStartedEventArgs e)
    {
        _controller.NotifyDayStarted();
    }
}

/// <summary>
/// Harmony 静态补丁转发集合（全部核心逻辑统一委托给 HeadlessPatchHandlers）。
/// </summary>
internal static class ModHarmonyPatches
{
    public static bool GetSavesFolderPrefix(ref string __result)
    {
        __result = HeadlessPatchHandlers.HandleGetSavesFolder();
        return false;
    }

    public static bool GetAppDataFolderPrefix(string? subfolder, bool createIfMissing, ref string __result)
    {
        __result = HeadlessPatchHandlers.HandleGetAppDataFolder(subfolder, createIfMissing);
        return false;
    }

    public static bool ConstantsSavesPathPrefix(ref string __result)
    {
        __result = HeadlessPatchHandlers.HandleGetSavesFolder();
        return false;
    }

    public static bool ConstantsDataPathPrefix(ref string __result)
    {
        __result = HeadlessPatchHandlers.HandleGetAppDataFolder(null, true);
        return false;
    }

    public static bool InitializeSoundsPrefix()
    {
        HeadlessPatchHandlers.HandleInitializeSounds();
        return false;
    }

    public static bool LidgrenInitializePrefix(object __instance)
    {
        HeadlessPatchHandlers.HandleLidgrenInitialize(__instance);
        return false;
    }

    public static void ExitEventPrefix()
    {
        HeadlessPatchHandlers.HandleExitEvent();
    }

    public static void SaveGameMenuUpdatePrefix(object __instance)
    {
        HeadlessPatchHandlers.HandleSaveGameMenuUpdate(__instance);
    }

    public static bool ProcessIncomingMessagePrefix(object message)
    {
        return HeadlessPatchHandlers.HandleProcessIncomingMessage(message);
    }

    public static bool HostSleepInBedPrefix()
    {
        return HeadlessPatchHandlers.HandleHostSleepInBed();
    }

    public static bool CheckFarmhandRequestPrefix(string userId, string connectionId, object farmer, object sendMessage)
    {
        return HeadlessPatchHandlers.HandleCheckFarmhandRequest(userId, connectionId, farmer, sendMessage);
    }

    public static void DedicatedTickPostfix()
    {
        HeadlessPatchHandlers.HandleDedicatedTick();
    }

    public static void SendServerIntroductionPostfix(long peer)
    {
        HeadlessPatchHandlers.HandleSendServerIntroduction(peer);
    }

    public static bool BeginDrawPrefix(ref bool __result)
    {
        __result = false;
        return false;
    }

    /// <summary>
    /// 将目标方法 IL 中对 Program.GetSavesFolder() 与 SMAPI Constants.get_SavesPath() 的直接调用
    /// 重定向为 HeadlessPatchHandlers.HandleGetSavesFolder()，根治 .NET 6 JIT 内联绕过 Prefix 的问题。
    /// </summary>
    public static IEnumerable<CodeInstruction> RedirectSavesPathTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var gameGetSaves = AccessTools.Method(typeof(Program), nameof(Program.GetSavesFolder), Type.EmptyTypes);
        var constantsType = AccessTools.TypeByName("StardewModdingAPI.Constants");
        var smapiGetSaves = constantsType != null ? AccessTools.PropertyGetter(constantsType, "SavesPath") : null;
        var replacement = AccessTools.Method(typeof(HeadlessPatchHandlers), nameof(HeadlessPatchHandlers.HandleGetSavesFolder), Type.EmptyTypes)
            ?? throw new MissingMethodException("未找到 HeadlessPatchHandlers.HandleGetSavesFolder。");

        foreach (var instr in instructions)
        {
            if ((instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt)
                && instr.operand is MethodInfo targetMethod
                && ((gameGetSaves != null && targetMethod == gameGetSaves)
                    || (smapiGetSaves != null && targetMethod == smapiGetSaves)))
            {
                instr.opcode = OpCodes.Call;
                instr.operand = replacement;
            }
            yield return instr;
        }
    }
}
