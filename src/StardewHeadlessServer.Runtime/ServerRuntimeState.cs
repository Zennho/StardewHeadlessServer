using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Netcode;
using StardewHeadlessServer.Core;
using StardewValley;
using StardewValley.Audio;
using StardewValley.Buildings;
using StardewValley.Events;
using StardewValley.Menus;
using StardewValley.Network.Dedicated;

namespace StardewHeadlessServer;

/// <summary>
/// 服务器全局运行态与日志辅助（供原版内存织入、SMAPI 桥接 Mod、主循环与控制台线程共享）。
/// </summary>
public static class ServerRuntimeState
{
    public static ServerConfig Config { get; set; } = new();
    public static AdminStore Admins { get; set; } = new();
    public static WhitelistStore Whitelist { get; set; } = new();
    public static DateTime StartedAtUtc { get; } = DateTime.UtcNow;

    /// <summary>是否处于 SMAPI 托管模式。</summary>
    public static bool IsSmapiMode { get; set; }

    /// <summary>外部日志输出转发回调（SMAPI 模式下转发至 IMonitor.Log）。</summary>
    public static Action<string, string>? ExternalLogger { get; set; }

    /// <summary>滚动文件日志写入器（原版与 SMAPI 模式统一写入 latest.log，按天/体积归档为 yyyy-MM-dd-N.log.gz）。</summary>
    public static FileLogWriter? FileLogger { get; set; }

    /// <summary>最近一次后台更新检查的结果（供管理员 !status 查看）。</summary>
    public static volatile UpdateCheckResult? LatestUpdateResult;

    /// <summary>提供当前已加载 Mod 列表摘要的回调（SMAPI 模式下读取 ModRegistry）。</summary>
    public static Func<IReadOnlyList<string>>? LoadedModsProvider { get; set; }

    /// <summary>父进程写入的优雅停服信号文件路径（SMAPI 模式下使用）。</summary>
    public static string? ShutdownSignalPath { get; set; }

    /// <summary>管理员手动暂停标记（启用时阻止 DedicatedServer.Tick 自动取消暂停）。</summary>
    public static volatile bool ManualPaused;

    /// <summary>停服请求标记（由 Ctrl+C、stop 命令或外部停服信号触发，在主线程优雅存盘并退出）。</summary>
    public static volatile bool ShutdownRequested;

    /// <summary>标记是否在当前帧主动发起过一次过夜睡眠（避免重复触发）。</summary>
    public static volatile bool ForcedSleepPending;

    /// <summary>待在游戏主线程执行的终端控制台指令队列。</summary>
    public static ConcurrentQueue<string> PendingConsoleCommands { get; } = new();

    /// <summary>当前已知在线真人玩家集合（用于打印上下线日志）。</summary>
    public static HashSet<long> KnownOnlineFarmers { get; } = new();

    /// <summary>玩家客户端语言缓存（来自其聊天消息的 LanguageCode，用于聊天回复的字体与文案）。</summary>
    private static readonly ConcurrentDictionary<long, LocalizedContentManager.LanguageCode> PlayerLanguages = new();

    /// <summary>记录玩家客户端语言，供后续聊天回复使用。</summary>
    public static void RememberPlayerLanguage(long farmerId, LocalizedContentManager.LanguageCode language)
    {
        if (farmerId != 0)
        {
            PlayerLanguages[farmerId] = language;
        }
    }

    /// <summary>读取玩家客户端语言；未知时回退到服务端当前语言。</summary>
    public static LocalizedContentManager.LanguageCode GetPlayerLanguage(long farmerId)
    {
        if (farmerId != 0 && PlayerLanguages.TryGetValue(farmerId, out var language))
        {
            return language;
        }
        return LocalizedContentManager.CurrentLanguageCode;
    }

    /// <summary>优雅停服退出前执行的宿主清理回调（如刷新并关闭日志文件）。</summary>
    public static Action? CleanupOnExit { get; set; }

    private static readonly FieldInfo? MultiplayerField =
        typeof(Game1).GetField("multiplayer", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);

    private static readonly FieldInfo? NewDayTaskField =
        typeof(Game1).GetField("_newDayTask", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);

    private static readonly FieldInfo? HasDedicatedHostField =
        typeof(FarmerTeam).GetField("hasDedicatedHost", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? DedicatedWarpingSleepField =
        typeof(DedicatedServer).GetField("warpingSleep", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? DedicatedWarpingFestivalField =
        typeof(DedicatedServer).GetField("warpingFestival", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? DedicatedWarpingHostBroadcastEventField =
        typeof(DedicatedServer).GetField("warpingHostBroadcastEvent", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? DedicatedStartedFestivalMainEventField =
        typeof(DedicatedServer).GetField("startedFestivalMainEvent", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? DedicatedStartedFestivalEndField =
        typeof(DedicatedServer).GetField("startedFestivalEnd", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? EventFinishedField =
        typeof(Event).GetField("eventFinished", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? EventFestivalHostField =
        typeof(Event).GetField("festivalHost", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    private static readonly FieldInfo? QiPlaneFinalFadeTimerField =
        typeof(QiPlaneEvent).GetField("finalFadeTimer", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

    /// <summary>反射访问 Game1.multiplayer（原版为 protected internal）。</summary>
    public static Multiplayer MultiplayerInstance =>
        (Multiplayer)(MultiplayerField?.GetValue(null)
            ?? throw new InvalidOperationException("无法访问 Game1.multiplayer"));

    /// <summary>检查原版后台过夜协程任务 Game1._newDayTask 是否仍在运行。</summary>
    public static bool IsNewDayTaskActive() => NewDayTaskField?.GetValue(null) != null;

    /// <summary>采集当前帧的过夜/存盘过渡态快照。</summary>
    public static OvernightTransitionSnapshot CaptureOvernightSnapshot() => new(
        NewDay: Game1.newDay,
        NewDayTaskActive: IsNewDayTaskActive(),
        NewDaySyncHasInstance: Game1.newDaySync != null && Game1.newDaySync.hasInstance(),
        ShowingEndOfNightStuff: Game1.showingEndOfNightStuff,
        IsSaving: Game1.game1?.IsSaving == true,
        HasFarmEvent: Game1.farmEvent != null,
        IsSaveGameMenuActive: Game1.activeClickableMenu is SaveGameMenu);

    /// <summary>判断当前是否处于过夜/夜间事件/存盘同步的任意过渡阶段。</summary>
    public static bool IsOvernightTransitionActive() =>
        HeadlessLifecycleGuard.IsOvernightTransitionActive(CaptureOvernightSnapshot());

    /// <summary>采集当前帧的世界免暂停判定快照。</summary>
    public static PauseGuardSnapshot CapturePauseGuardSnapshot() => new(
        Overnight: CaptureOvernightSnapshot(),
        HasCurrentEvent: Game1.CurrentEvent != null,
        HasWeddingsToday: Game1.weddingsToday is { Count: > 0 },
        FadeToBlack: Game1.fadeToBlack,
        GlobalFade: Game1.globalFade,
        IsReadyCheckMenuActive: Game1.activeClickableMenu is ReadyCheckDialog,
        ForcedSleepPending: ForcedSleepPending);

    /// <summary>采集原版 DedicatedServer 内部传送锁状态快照。</summary>
    public static DedicatedWarpFlagsSnapshot CaptureDedicatedWarpFlags()
    {
        var dedicated = Game1.dedicatedServer;
        return new DedicatedWarpFlagsSnapshot(
            WarpingSleep: GetDedicatedBool(dedicated, DedicatedWarpingSleepField),
            WarpingFestival: GetDedicatedBool(dedicated, DedicatedWarpingFestivalField),
            WarpingHostBroadcastEvent: GetDedicatedBool(dedicated, DedicatedWarpingHostBroadcastEventField),
            GameIsWarping: Game1.isWarping,
            HasLocationRequest: Game1.locationRequest != null,
            IsFestivalStartDialogActive: Game1.activeClickableMenu is ReadyCheckDialog { checkName: "festivalStart" });
    }

    /// <summary>安全读写原版 DedicatedServer 的内部布尔状态位，防止传送/节日状态锁死。</summary>
    public static void SetDedicatedWarpingSleep(bool value) => SetDedicatedBool(Game1.dedicatedServer, DedicatedWarpingSleepField, value);
    public static void SetDedicatedWarpingFestival(bool value) => SetDedicatedBool(Game1.dedicatedServer, DedicatedWarpingFestivalField, value);
    public static void SetDedicatedWarpingHostBroadcastEvent(bool value) => SetDedicatedBool(Game1.dedicatedServer, DedicatedWarpingHostBroadcastEventField, value);
    public static bool GetDedicatedStartedFestivalMainEvent() => GetDedicatedBool(Game1.dedicatedServer, DedicatedStartedFestivalMainEventField);
    public static void SetDedicatedStartedFestivalMainEvent(bool value) => SetDedicatedBool(Game1.dedicatedServer, DedicatedStartedFestivalMainEventField, value);
    public static bool GetDedicatedStartedFestivalEnd() => GetDedicatedBool(Game1.dedicatedServer, DedicatedStartedFestivalEndField);
    public static void SetDedicatedStartedFestivalEnd(bool value) => SetDedicatedBool(Game1.dedicatedServer, DedicatedStartedFestivalEndField, value);

    /// <summary>安全读取 Event.eventFinished（原版为 internal）。</summary>
    public static bool IsEventFinished(Event? evt) =>
        evt != null && EventFinishedField?.GetValue(evt) is true;

    /// <summary>安全读取 Event.festivalHost（原版为 internal）。</summary>
    public static NPC? GetFestivalHost(Event? evt) =>
        evt != null ? EventFestivalHostField?.GetValue(evt) as NPC : null;

    /// <summary>
    /// 推进无头主机上的 QiPlaneEvent 结束计时器（finalFadeTimer > 4000f），
    /// 解决原版仅在 draw() 中递增该计时器、无头跳过渲染时 tickUpdate() 永久返回 false 的死锁。
    /// </summary>
    /// <returns>若成功推进了计时器则返回 true。</returns>
    public static bool TryCompleteHeadlessQiPlaneEvent(FarmEvent? farmEvent)
    {
        if (farmEvent is not QiPlaneEvent || QiPlaneFinalFadeTimerField == null)
        {
            return false;
        }
        if (QiPlaneFinalFadeTimerField.GetValue(farmEvent) is float current && current > 4000f)
        {
            return false;
        }
        QiPlaneFinalFadeTimerField.SetValue(farmEvent, 4001f);
        return true;
    }

    private static bool GetDedicatedBool(DedicatedServer? dedicated, FieldInfo? field) =>
        dedicated != null && field?.GetValue(dedicated) is true;

    private static void SetDedicatedBool(DedicatedServer? dedicated, FieldInfo? field, bool value)
    {
        if (dedicated == null || field == null)
        {
            return;
        }
        if (field.GetValue(dedicated) is bool current && current != value)
        {
            field.SetValue(dedicated, value);
        }
    }

    /// <summary>读取或设置 FarmerTeam.hasDedicatedHost（原版为 internal）。</summary>
    public static bool GetHasDedicatedHost()
    {
        var team = Game1.player?.team;
        if (team == null)
        {
            return false;
        }
        var netBool = HasDedicatedHostField?.GetValue(team) as NetBool;
        return netBool?.Value ?? false;
    }

    /// <summary>设置 FarmerTeam.hasDedicatedHost。</summary>
    public static void SetHasDedicatedHost(bool value)
    {
        var team = Game1.player?.team;
        if (team == null)
        {
            return;
        }
        if (HasDedicatedHostField?.GetValue(team) is NetBool netBool && netBool.Value != value)
        {
            netBool.Value = value;
        }
    }

    /// <summary>创建原版 internal DummyAudioEngine 实例。</summary>
    public static IAudioEngine CreateDummyAudioEngine()
    {
        var type = typeof(Game1).Assembly.GetType("StardewValley.Audio.DummyAudioEngine")
            ?? throw new TypeLoadException("未找到 StardewValley.Audio.DummyAudioEngine");
        return (IAudioEngine)(Activator.CreateInstance(type, nonPublic: true)
            ?? throw new InvalidOperationException("无法实例化 DummyAudioEngine"));
    }

    /// <summary>返回当前原版存档目录标识。</summary>
    public static string GetCurrentSaveFolderLabel()
    {
        var farmName = Game1.player?.farmName?.Value ?? Config.FarmName;
        return $"{farmName}_{Game1.uniqueIDForThisGame}";
    }

    /// <summary>返回独立存档目录下的 Saves/ 绝对路径。</summary>
    public static string GetSavesDirectory() =>
        Path.Combine(Path.GetFullPath(Config.SaveDir), "Saves");

    /// <summary>返回独立存档目录下的 backups/ 绝对路径。</summary>
    public static string GetBackupsDirectory() =>
        Path.Combine(Path.GetFullPath(Config.SaveDir), "backups");

    /// <summary>返回当前生效的日志文件目录绝对路径。</summary>
    public static string GetLogsDirectory() => Config.ResolveLogDirectory();

    /// <summary>返回当前模式下允许的最大联机小屋数量。</summary>
    public static int GetMaxCabinsLimit() => IsSmapiMode ? 64 : 7;

    /// <summary>打印带时间戳的日志行（并同步写入持久化文件日志）。</summary>
    public static void Log(string level, string message)
    {
        FileLogger?.Write(level, message);
        var external = ExternalLogger;
        if (external != null)
        {
            external(level, message);
            return;
        }
        ConsoleLogFormatter.WriteLine(level, message, Config.Logging.ColorMode);
    }

    public static void LogInfo(string message) => Log("INFO", message);
    public static void LogWarn(string message) => Log("WARN", message);
    public static void LogError(string message) => Log("ERROR", message);

    public static void LogVerbose(string message)
    {
        if (Config.Verbose)
        {
            Log("DEBUG", message);
        }
    }
}

/// <summary>
/// 存档扫描与同步落盘辅助。
/// </summary>
public static class SaveHelper
{
    /// <summary>
    /// 在独立 Saves/ 目录查找要加载的存档文件夹名（精确匹配 SaveName 或匹配 FarmName_* 最新目录）。
    /// </summary>
    public static string? FindExistingSaveFolder(ServerConfig cfg)
    {
        var savesDir = ServerRuntimeState.GetSavesDirectory();
        if (!Directory.Exists(savesDir))
        {
            return null;
        }

        var candidates = new List<(string Name, DateTime LastWrite)>();
        foreach (var dir in Directory.GetDirectories(savesDir))
        {
            var folderName = Path.GetFileName(dir);
            var saveFile = Path.Combine(dir, folderName);
            if (!File.Exists(saveFile))
            {
                continue;
            }
            candidates.Add((folderName, File.GetLastWriteTimeUtc(saveFile)));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(cfg.SaveName))
        {
            var exact = candidates.FirstOrDefault(c =>
                string.Equals(c.Name, cfg.SaveName, StringComparison.OrdinalIgnoreCase));
            if (exact.Name != null)
            {
                return exact.Name;
            }
            var prefix = candidates
                .Where(c => c.Name.StartsWith(cfg.SaveName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.LastWrite)
                .FirstOrDefault();
            return prefix.Name;
        }

        var byFarm = candidates
            .Where(c => c.Name.StartsWith(cfg.FarmName + "_", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.LastWrite)
            .FirstOrDefault();
        return byFarm.Name;
    }

    /// <summary>
    /// 在主线程同步推进原版 SaveGame.getSaveEnumerator() 完成 XML 原子存盘。
    /// </summary>
    public static bool SaveNowBlocking(out string? error)
    {
        error = null;
        if (Game1.gameMode != 3 || Game1.currentLocation == null)
        {
            error = "世界尚未就绪，暂不能存盘。";
            return false;
        }
        try
        {
            Directory.CreateDirectory(ServerRuntimeState.GetSavesDirectory());
            var iter = SaveGame.getSaveEnumerator();
            while (iter.MoveNext())
            {
                // 同步推进原版存档协程直至完成（100）
            }
            ServerRuntimeState.LogInfo(
                $"世界已存盘: folder={ServerRuntimeState.GetCurrentSaveFolderLabel()}, date=Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            ServerRuntimeState.LogError($"存盘失败: {ex}");
            return false;
        }
    }

    /// <summary>统计当前农场的小屋（Cabin）数量。</summary>
    public static int CountCabins()
    {
        var farm = Game1.getFarm();
        if (farm == null)
        {
            return 0;
        }
        int count = 0;
        foreach (Building b in farm.buildings)
        {
            if (b.isCabin)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>为当前世界存档创建压缩备份并按配置轮转清理旧备份。</summary>
    public static bool TryCreateBackup(string tag, out BackupResult? result, out string? error)
    {
        result = null;
        error = null;
        if (Game1.gameMode != 3 || Game1.currentLocation == null)
        {
            error = "世界尚未就绪，暂不能备份。";
            return false;
        }
        var folder = ServerRuntimeState.GetCurrentSaveFolderLabel();
        var savesDir = ServerRuntimeState.GetSavesDirectory();
        var sourceDir = Path.Combine(savesDir, folder);
        if (!Directory.Exists(sourceDir))
        {
            if (!SaveNowBlocking(out error))
            {
                return false;
            }
        }
        try
        {
            int keep = ServerRuntimeState.Config.MaxBackups;
            result = BackupManager.CreateBackup(
                savesDir,
                folder,
                ServerRuntimeState.GetBackupsDirectory(),
                tag,
                keep);
            double kb = result.Backup.SizeBytes / 1024.0;
            ServerRuntimeState.LogInfo(
                $"[BACKUP] 已生成备份 {result.Backup.FileName} ({kb:F1} KB), 保留={result.TotalKept}, 清理={result.PrunedCount}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            ServerRuntimeState.LogError($"[BACKUP] 备份失败: {ex}");
            return false;
        }
    }
}
