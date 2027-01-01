using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewHeadlessServer.Core;
using StardewValley;
using StardewValley.Events;
using StardewValley.Menus;

namespace StardewHeadlessServer;

/// <summary>
/// 无头服务器生命周期状态机控制器（供原版 HeadlessGameRunner 与 SMAPI 桥接 Mod 共享）。
/// </summary>
public sealed class HeadlessSessionController
{
    private const int StuckEventTimeoutTicks = HeadlessLifecycleGuard.DefaultStuckNonFestivalEventTicks;
    private const int OvernightDiagStartTicks = 900;
    private const int OvernightDiagIntervalTicks = 300;

    private enum HostPhase
    {
        Booting,
        WaitingForWorldReady,
        Running,
        Exiting
    }

    private HostPhase _phase = HostPhase.Booting;
    private bool _createdNewSave;
    private int _bootTicks;
    private int _idleTicks;
    private int _signalPollTicks;
    private string _lastObservedDateKey = string.Empty;
    private Event? _lastHostEvent;
    private int _lastHostEventCommand = -1;
    private int _hostEventStalledTicks;
    private int _stuckNewDayFadeTicks;
    private int _overnightActiveTicks;
    private int _emptyFestivalTicks;

    /// <summary>当前是否已进入 Running 阶段。</summary>
    public bool IsRunning => _phase == HostPhase.Running;

    /// <summary>
    /// 推进一帧无头状态机（由原版 Update 或 SMAPI UpdateTicked 调用）。
    /// </summary>
    public void Tick(bool canStartBoot)
    {
        CheckExternalShutdownSignal();

        if (ServerRuntimeState.ShutdownRequested && _phase != HostPhase.Exiting)
        {
            PerformGracefulShutdown();
            return;
        }

        switch (_phase)
        {
            case HostPhase.Booting:
                if (!canStartBoot)
                {
                    return;
                }
                _bootTicks++;
                if (Game1.gameMode == 0 || _bootTicks > 30)
                {
                    StartOrLoadWorld();
                }
                break;

            case HostPhase.WaitingForWorldReady:
                _idleTicks++;
                if (_idleTicks % 60 == 0)
                {
                    ServerRuntimeState.LogVerbose(
                        $"等待世界就绪: gameMode={Game1.gameMode}, loader={(Game1.currentLoader != null)}, newDay={Game1.newDay}, newDaySync={(Game1.newDaySync != null)}, loc={Game1.currentLocation?.NameOrUniqueName ?? "null"}");
                }
                if (Game1.gameMode == 3
                    && !Game1.newDay
                    && Game1.currentLocation != null)
                {
                    if (Game1.currentLoader != null)
                    {
                        try
                        {
                            while (Game1.currentLoader.MoveNext())
                            {
                            }
                        }
                        catch
                        {
                            // 忽略尾部收尾异常
                        }
                        Game1.currentLoader = null;
                    }
                    _idleTicks = 0;
                    OnWorldReady();
                }
                break;

            case HostPhase.Running:
                TickRunning();
                break;

            case HostPhase.Exiting:
                break;
        }
    }

    /// <summary>加载既有存档或创建新多人农场（支持 1.6 扩展与 Mod 自定义农场 ID）。</summary>
    public void StartOrLoadWorld()
    {
        var cfg = ServerRuntimeState.Config;
        Game1.multiplayerMode = 2;
        Game1.options.enableServer = true;
        Game1.options.ipConnectionsEnabled = true;
        Game1.options.enableFarmhandCreation = true;
        Game1.options.serverPrivacy = ServerPrivacy.Public;
        Game1.options.pauseWhenOutOfFocus = false;
        ServerRuntimeState.MultiplayerInstance.playerLimit = cfg.MaxPlayers;

        var existingSave = SaveHelper.FindExistingSaveFolder(cfg);
        if (existingSave != null)
        {
            ServerRuntimeState.LogInfo($"发现已有存档，正在加载: {existingSave}");
            _createdNewSave = false;
            SaveGame.Load(existingSave);
            _phase = HostPhase.WaitingForWorldReady;
            return;
        }

        ServerRuntimeState.LogInfo(
            $"未找到既有存档，正在创建新多人农场: farm={cfg.FarmName}, type={cfg.FarmType}, modFarmId={cfg.ModFarmId ?? "none"}, cabins={cfg.StartingCabins}");
        _createdNewSave = true;

        Game1.resetPlayer();
        Game1.startingCabins = cfg.StartingCabins;
        Game1.cabinsSeparate = cfg.CabinsSeparate;
        ApplyFarmTypeSelection(cfg);
        ServerRuntimeState.MultiplayerInstance.playerLimit = cfg.MaxPlayers;

        Game1.player.Name = cfg.HostName;
        Game1.player.displayName = cfg.HostName;
        Game1.player.farmName.Value = cfg.FarmName;
        Game1.player.favoriteThing.Value = "StardewServer";
        Game1.player.isCustomized.Value = true;
        Game1.player.hidden.Value = true;

        Game1.multiplayerMode = 2;
        Game1.options.enableServer = true;
        Game1.options.ipConnectionsEnabled = true;
        Game1.options.enableFarmhandCreation = true;
        Game1.options.serverPrivacy = ServerPrivacy.Public;
        Game1.options.pauseWhenOutOfFocus = false;

        Game1.game1.loadForNewGame();
        Game1.saveOnNewDay = true;
        Game1.player.eventsSeen.Add("60367");
        Game1.player.currentLocation = Utility.getHomeOfFarmer(Game1.player);
        Game1.player.Position = new Vector2(9f, 9f) * 64f;
        Game1.player.isInBed.Value = true;
        ServerRuntimeState.SetHasDedicatedHost(true);
        if (Game1.netWorldState?.Value != null)
        {
            Game1.netWorldState.Value.IsPaused = false;
        }
        Game1.NewDay(0f);
        Game1.exitActiveMenu();
        Game1.setGameMode(3);

        _phase = HostPhase.WaitingForWorldReady;
    }

    /// <summary>世界就绪回调（幂等：允许由 SMAPI SaveLoaded 与状态机同时触发）。</summary>
    public void OnWorldReady()
    {
        if (_phase == HostPhase.Running || _phase == HostPhase.Exiting)
        {
            return;
        }

        var cfg = ServerRuntimeState.Config;
        ServerRuntimeState.SetHasDedicatedHost(true);
        if (Game1.player != null)
        {
            Game1.player.hidden.Value = true;
        }
        Game1.multiplayerMode = 2;
        Game1.options.enableServer = true;
        Game1.options.ipConnectionsEnabled = true;
        Game1.options.enableFarmhandCreation = true;
        Game1.options.serverPrivacy = ServerPrivacy.Public;
        Game1.options.pauseWhenOutOfFocus = false;
        ServerRuntimeState.MultiplayerInstance.playerLimit = cfg.MaxPlayers;

        CommandExecutor.EnsureCabins(cfg.StartingCabins);
        CommandExecutor.SyncHostHouseUpgradeLevel();
        CommandExecutor.DrainHostMailbox();

        if (Game1.server == null)
        {
            ServerRuntimeState.MultiplayerInstance.StartServer();
        }
        if (Game1.serverHost == null)
        {
            Game1.server?.initializeHost();
        }

        if (_createdNewSave)
        {
            SaveHelper.SaveNowBlocking(out _);
            _createdNewSave = false;
        }

        int cabins = SaveHelper.CountCabins();
        var adminIds = string.Join(", ", ServerRuntimeState.Admins.GetAdminIds());
        var adminNames = string.Join(", ", ServerRuntimeState.Admins.GetAdminNames());
        _lastObservedDateKey = GetCurrentDateKey();
        ServerRuntimeState.LogInfo(
            $"[READY] StardewHeadlessServer listening on UDP port {cfg.Port}, mode={(ServerRuntimeState.IsSmapiMode ? "SMAPI" : "Vanilla")}, farm={Game1.player?.farmName.Value}, date=Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth}, cabins={cabins}, maxPlayers={cfg.MaxPlayers}, whitelist={ServerRuntimeState.Whitelist.Enabled}, maxBackups={cfg.MaxBackups}, adminIds=[{adminIds}], adminNames=[{adminNames}]");
        ServerRuntimeState.LogInfo(
            "控制台可直接输入指令: help | status | who | time | mods | pause | resume | settime <HHMM> | sleep | save | backup | backups | buildcabin [n] | upgradehouse [1..3] | whitelist | bans | unban | admin | stop");
        _phase = HostPhase.Running;
    }

    /// <summary>响应 SMAPI DayStarted 事件（与轮询按日期键去重，确保每日仅备份一次）。</summary>
    public void NotifyDayStarted()
    {
        if (_phase != HostPhase.Running || ServerRuntimeState.IsOvernightTransitionActive())
        {
            return;
        }
        HandleDayTransitionIfNeeded();
    }

    /// <summary>检测父进程写入的外部优雅停服信号文件。</summary>
    public void CheckExternalShutdownSignal()
    {
        var signalPath = ServerRuntimeState.ShutdownSignalPath;
        if (string.IsNullOrWhiteSpace(signalPath) || ServerRuntimeState.ShutdownRequested)
        {
            return;
        }
        _signalPollTicks++;
        if (_signalPollTicks < 5)
        {
            return;
        }
        _signalPollTicks = 0;
        if (!File.Exists(signalPath))
        {
            return;
        }
        try
        {
            File.Delete(signalPath);
        }
        catch
        {
            // 忽略并发删除告警
        }
        ServerRuntimeState.LogInfo("收到父进程停服信号，请求保存并优雅停服...");
        ServerRuntimeState.ShutdownRequested = true;
    }

    /// <summary>执行优雅停服（存盘 -> 断连 -> 清理 -> 退出码 0）。</summary>
    public void PerformGracefulShutdown()
    {
        _phase = HostPhase.Exiting;
        ServerRuntimeState.LogInfo("正在优雅停服...");
        if (!ServerRuntimeState.IsOvernightTransitionActive() && Game1.gameMode == 3 && Game1.currentLocation != null)
        {
            SaveHelper.SaveNowBlocking(out _);
        }
        try
        {
            ServerRuntimeState.MultiplayerInstance.Disconnect(Multiplayer.DisconnectType.ServerOfflineMode);
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"断开客户端连接时发生告警: {ex.Message}");
        }
        ServerRuntimeState.LogInfo("StardewHeadlessServer 已停止。");
        try
        {
            ServerRuntimeState.CleanupOnExit?.Invoke();
        }
        catch
        {
            // 忽略退出清理异常，确保进程以 0 退出
        }
        Environment.Exit(0);
    }

    private void TickRunning()
    {
        _idleTicks++;

        if (!ServerRuntimeState.GetHasDedicatedHost())
        {
            ServerRuntimeState.SetHasDedicatedHost(true);
        }
        if (Game1.player != null && !Game1.player.hidden.Value)
        {
            Game1.player.hidden.Value = true;
        }

        // 无论原版 DedicatedServer.Tick 是否运行，始终在过夜/活动/淡出过渡期解除世界暂停，防止状态机冻死
        if (Game1.netWorldState?.Value != null
            && HeadlessLifecycleGuard.ShouldForceUnpause(ServerRuntimeState.CapturePauseGuardSnapshot()))
        {
            Game1.netWorldState.Value.IsPaused = false;
        }

        // 自动处理虚拟主机上的 NamingMenu（如畜棚产仔等 QuestionEvent）
        if (Game1.activeClickableMenu is NamingMenu namingMenu)
        {
            HandleHeadlessNamingMenu(namingMenu);
        }

        // 确保 SaveGameMenu 在跳过绘制时仍可推进存盘
        if (Game1.activeClickableMenu is SaveGameMenu saveMenu && !saveMenu.hasDrawn)
        {
            saveMenu.hasDrawn = true;
        }

        // 清理虚拟主机上的非协议阻塞 UI（保留白名单菜单及核心协议弹窗）
        if (Game1.activeClickableMenu != null
            && Game1.activeClickableMenu is not DialogueBox
            && Game1.activeClickableMenu is not ReadyCheckDialog
            && Game1.activeClickableMenu is not SaveGameMenu
            && Game1.activeClickableMenu is not NamingMenu
            && !IsMenuAllowedByConfig(Game1.activeClickableMenu))
        {
            ServerRuntimeState.LogVerbose(
                $"[HEADLESS] 自动关闭非白名单菜单: {Game1.activeClickableMenu.GetType().FullName}");
            Game1.exitActiveMenu();
        }

        // 自愈原版 DedicatedServer 卡死的传送标志位，并兜底处理节日主活动/结束/无人滞留
        GuardDedicatedServerAndFestivals();

        // 过夜/夜间事件/存盘过渡期自愈保护与长耗时诊断日志
        GuardOvernightTransition();

        // 防止非节日剧情事件将虚拟主机长期锁死（绝不跳过节日事件）
        GuardStuckHostEvent();

        var overnightSnapshot = ServerRuntimeState.CaptureOvernightSnapshot();
        bool canRunMaintenance = HeadlessLifecycleGuard.CanRunDayTransitionMaintenance(
            overnightSnapshot,
            isReadyCheckMenuActive: Game1.activeClickableMenu is ReadyCheckDialog,
            isWarping: Game1.isWarping,
            hasLocationRequest: Game1.locationRequest != null,
            hasCurrentEvent: Game1.CurrentEvent != null);

        // 检测玩家离线并记录日志，并在安全窗口内同步升级主农舍与签收房主邮箱
        if (_idleTicks % 60 == 0)
        {
            var currentOnline = CommandExecutor.GetRealOnlineFarmers()
                .Select(f => f.UniqueMultiplayerID)
                .ToHashSet();
            foreach (var oldId in ServerRuntimeState.KnownOnlineFarmers.ToList())
            {
                if (!currentOnline.Contains(oldId))
                {
                    ServerRuntimeState.KnownOnlineFarmers.Remove(oldId);
                    ServerRuntimeState.LogInfo($"[LEAVE] id={oldId} online={currentOnline.Count}");
                }
            }

            if (canRunMaintenance)
            {
                CommandExecutor.SyncHostHouseUpgradeLevel();
                CommandExecutor.DrainHostMailbox();
            }
        }

        // 仅在整套过夜同步与 SaveGameMenu 彻底结束后才判定进入新的一天（严禁与 _newDayTask / SaveGame 并发）
        if (canRunMaintenance)
        {
            if (!HandleDayTransitionIfNeeded()
                && ServerRuntimeState.ForcedSleepPending
                && Game1.timeOfDay < 1200)
            {
                ServerRuntimeState.ForcedSleepPending = false;
            }
        }

        // 防止玩家在 sleep 命令晕倒或上床后卡在“正在等待其他玩家”（不与原版 DedicatedServer 传送或过夜流程踩踏）
        if (Game1.netReady != null)
        {
            int sleepReady = Game1.netReady.GetNumberReady("sleep");
            int sleepRequired = Game1.netReady.GetNumberRequired("sleep");
            bool hostSleepReady = Game1.netReady.IsReady("sleep");
            if (HeadlessLifecycleGuard.ShouldEnsureHostSleepReady(
                overnightSnapshot,
                hasCurrentEvent: Game1.CurrentEvent != null,
                isWarping: Game1.isWarping,
                hasLocationRequest: Game1.locationRequest != null,
                isSleepDialogActive: Game1.activeClickableMenu is ReadyCheckDialog { checkName: "sleep" },
                forcedSleepPending: ServerRuntimeState.ForcedSleepPending,
                sleepReady: sleepReady,
                sleepRequired: sleepRequired,
                isHostSleepReady: hostSleepReady))
            {
                CommandExecutor.EnsureHostReadyForSleep();
            }
        }

        // 消费终端控制台命令队列（仅原版模式入队；SMAPI 模式由 ConsoleCommands 直接调用）
        while (ServerRuntimeState.PendingConsoleCommands.TryDequeue(out var line))
        {
            if (CommandParser.TryParseConsoleLine(line, out var cmd))
            {
                CommandExecutor.ExecuteFromConsole(cmd);
            }
        }
    }

    /// <summary>
    /// 检测并自愈原版 DedicatedServer 内部标志位锁死及节日活动阻塞问题：
    /// 1. 清理已无实际传送的 warpingSleep / warpingFestival / warpingHostBroadcastEvent，避免 IsWarping() 永久瘫痪 Tick()；
    /// 2. 节日中若其他玩家已就绪 MainEvent_* 或 festivalEnd，但主机因残留菜单或标志位未复位而无响应时自动接管推进；
    /// 3. 无人在线却滞留在节日时强制结束节日，避免玩家重连一直显示“等待主机活动结束”。
    /// </summary>
    private void GuardDedicatedServerAndFestivals()
    {
        var warpFlags = ServerRuntimeState.CaptureDedicatedWarpFlags();
        var stale = HeadlessLifecycleGuard.EvaluateStaleDedicatedWarpFlags(warpFlags);
        if (stale.ResetWarpingSleep)
        {
            ServerRuntimeState.SetDedicatedWarpingSleep(false);
            ServerRuntimeState.LogWarn("[HEADLESS] 检测到 DedicatedServer.warpingSleep 残留卡死，已自动复位。");
        }
        if (stale.ResetWarpingFestival)
        {
            ServerRuntimeState.SetDedicatedWarpingFestival(false);
            ServerRuntimeState.LogWarn("[HEADLESS] 检测到 DedicatedServer.warpingFestival 残留卡死，已自动复位。");
        }
        if (stale.ResetWarpingHostBroadcastEvent)
        {
            ServerRuntimeState.SetDedicatedWarpingHostBroadcastEvent(false);
            ServerRuntimeState.LogWarn("[HEADLESS] 检测到 DedicatedServer.warpingHostBroadcastEvent 残留卡死，已自动复位。");
        }

        var currentEvent = Game1.CurrentEvent;
        if (currentEvent is not { isFestival: true })
        {
            _emptyFestivalTicks = 0;
            return;
        }

        if (Game1.eventOver || Game1.fadeToBlack || Game1.globalFade || ServerRuntimeState.IsEventFinished(currentEvent))
        {
            _emptyFestivalTicks = 0;
            return;
        }

        // 兜底自动推进虚拟主机在节日内弹出的 DialogueBox（防止阻塞 TryStartEndFestivalDialogue / MainEvent）
        if (Game1.activeClickableMenu is DialogueBox festivalDialogue)
        {
            AdvanceHeadlessDialogueBox(festivalDialogue);
        }

        int onlineHumans = CommandExecutor.GetRealOnlineFarmers().Count;
        if (onlineHumans == 0)
        {
            _emptyFestivalTicks++;
            if (_emptyFestivalTicks >= 120)
            {
                ServerRuntimeState.LogWarn(
                    $"[FESTIVAL] 检测到所有玩家已离线但虚拟主机仍滞留在节日 {currentEvent.id ?? "unknown"}，正在强制结束节日以恢复可连接状态。");
                ForceExitHostFestival(currentEvent);
                _emptyFestivalTicks = 0;
            }
            return;
        }
        _emptyFestivalTicks = 0;

        if (Game1.netReady == null || Game1.player == null)
        {
            return;
        }

        // 1. 兜底推进节日结束（festivalEnd）：解决原版 TryStartEndFestivalDialogue 因 activeClickableMenu 非空静默失败但 startedFestivalEnd 已置 true 的死锁
        int endReady = Game1.netReady.GetNumberReady("festivalEnd");
        int endRequired = Game1.netReady.GetNumberRequired("festivalEnd");
        if (HeadlessLifecycleGuard.AreAllOtherPlayersReady(endReady, endRequired, Game1.netReady.IsReady("festivalEnd"))
            && Game1.activeClickableMenu is not ReadyCheckDialog { checkName: "festivalEnd" })
        {
            if (Game1.activeClickableMenu != null)
            {
                Game1.exitActiveMenu();
            }
            ServerRuntimeState.SetDedicatedStartedFestivalEnd(false);
            try
            {
                currentEvent.TryStartEndFestivalDialogue(Game1.player);
                ServerRuntimeState.SetDedicatedStartedFestivalEnd(true);
                ServerRuntimeState.LogInfo(
                    $"[FESTIVAL] 虚拟主机已加入结束节日就绪检查 (festival={currentEvent.id}, ready={endReady}/{endRequired})");
            }
            catch (Exception ex)
            {
                ServerRuntimeState.LogWarn($"[FESTIVAL] 触发 TryStartEndFestivalDialogue 告警: {ex.Message}");
            }
            return;
        }

        // 2. 兜底推进节日主活动（MainEvent_<id>）：排除秋 16 农庄展示评比（fall16 由客户端 JudgeGrange 触发）
        var festivalHost = ServerRuntimeState.GetFestivalHost(currentEvent);
        if (festivalHost != null
            && !currentEvent.eventSwitched
            && !string.IsNullOrEmpty(currentEvent.id)
            && !string.Equals(currentEvent.id, "festival_fall16", StringComparison.OrdinalIgnoreCase))
        {
            var mainCheckId = "MainEvent_" + currentEvent.id;
            int mainReady = Game1.netReady.GetNumberReady(mainCheckId);
            int mainRequired = Game1.netReady.GetNumberRequired(mainCheckId);
            bool isMainDialogActive = Game1.activeClickableMenu is ReadyCheckDialog activeCheck
                && string.Equals(activeCheck.checkName, mainCheckId, StringComparison.Ordinal);
            if (!isMainDialogActive
                && HeadlessLifecycleGuard.AreAllOtherPlayersReady(mainReady, mainRequired, Game1.netReady.IsReady(mainCheckId)))
            {
                if (Game1.activeClickableMenu != null)
                {
                    Game1.exitActiveMenu();
                }
                ServerRuntimeState.SetDedicatedStartedFestivalMainEvent(false);
                try
                {
                    currentEvent.answerDialogueQuestion(festivalHost, "yes");
                    ServerRuntimeState.SetDedicatedStartedFestivalMainEvent(true);
                    ServerRuntimeState.LogInfo(
                        $"[FESTIVAL] 虚拟主机已加入节日主活动就绪检查 (check={mainCheckId}, ready={mainReady}/{mainRequired})");
                }
                catch (Exception ex)
                {
                    ServerRuntimeState.LogWarn($"[FESTIVAL] 触发节日主活动 {mainCheckId} 告警: {ex.Message}");
                }
            }
        }
    }

    private static void ForceExitHostFestival(Event festivalEvent)
    {
        try
        {
            if (Game1.activeClickableMenu != null)
            {
                Game1.exitActiveMenu();
            }
            ServerRuntimeState.SetDedicatedStartedFestivalEnd(false);
            festivalEvent.forceEndFestival(Game1.player);
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"[FESTIVAL] 强制结束无人节日失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 监控过夜/夜间事件/存盘过渡态：
    /// 1. 自愈 Game1.newDay == true 却未启动淡出的卡死（如 isInBed 为 false 导致漏调 FadeScreenToBlack）；
    /// 2. 夜间 FarmEvent（地震/陨石/猫头鹰/畜棚产仔）弹出 DialogueBox 时确保自动点击推进；
    /// 3. 过夜耗时超过 15 秒时定期输出详细状态快照日志，便于定位 Mod 或网络同步阻塞。
    /// </summary>
    private void GuardOvernightTransition()
    {
        var snapshot = ServerRuntimeState.CaptureOvernightSnapshot();
        if (!HeadlessLifecycleGuard.IsOvernightTransitionActive(snapshot))
        {
            _stuckNewDayFadeTicks = 0;
            _overnightActiveTicks = 0;
            return;
        }

        _overnightActiveTicks++;

        // 修复原版 1.6 QiPlaneEvent 仅在 draw() 中递增 finalFadeTimer 导致无头跳过渲染时永久卡死在 1/1 的问题
        if (Game1.farmEvent != null
            && HeadlessLifecycleGuard.RequiresHeadlessFarmEventCompletion(Game1.farmEvent.GetType().Name)
            && ServerRuntimeState.TryCompleteHeadlessQiPlaneEvent(Game1.farmEvent))
        {
            ServerRuntimeState.LogInfo(
                $"[OVERNIGHT] 检测到依赖 Draw 推进的夜间事件 {Game1.farmEvent.GetType().Name}，虚拟主机已自动推进结束以进入存盘。");
        }

        // 夜间 FarmEvent 若弹出 DialogueBox，主动推进以防因任何原因无人点击导致卡死在过夜阶段
        if (Game1.farmEvent != null && Game1.activeClickableMenu is DialogueBox nightDialogue)
        {
            AdvanceHeadlessDialogueBox(nightDialogue);
        }

        // 自愈：Game1.newDay 已置位，但没有后台 _newDayTask、也没有 fadeToBlack / globalFade / showingEndOfNightStuff / farmEvent
        if (snapshot.NewDay
            && !snapshot.NewDayTaskActive
            && !Game1.fadeToBlack
            && !Game1.globalFade
            && !snapshot.ShowingEndOfNightStuff
            && !snapshot.HasFarmEvent)
        {
            _stuckNewDayFadeTicks++;
            if (HeadlessLifecycleGuard.ShouldRecoverStuckNewDayFade(
                snapshot.NewDay,
                snapshot.NewDayTaskActive,
                Game1.fadeToBlack,
                Game1.globalFade,
                snapshot.ShowingEndOfNightStuff,
                snapshot.HasFarmEvent,
                _stuckNewDayFadeTicks))
            {
                ServerRuntimeState.LogWarn(
                    "[OVERNIGHT] 检测到 Game1.newDay 已置位但未触发淡出（可能虚拟主机 isInBed=false），正在自动补发淡出以推进过夜。");
                if (Game1.player != null)
                {
                    Game1.player.isInBed.Value = true;
                    Game1.player.passedOut = false;
                }
                Game1.nonWarpFade = true;
                Game1.pauseTime = 0f;
                Game1.fadeScreenToBlack();
                _stuckNewDayFadeTicks = 0;
            }
        }
        else
        {
            _stuckNewDayFadeTicks = 0;
        }

        if (_overnightActiveTicks >= OvernightDiagStartTicks
            && (_overnightActiveTicks - OvernightDiagStartTicks) % OvernightDiagIntervalTicks == 0)
        {
            var warpFlags = ServerRuntimeState.CaptureDedicatedWarpFlags();
            int readySave = Game1.netReady?.GetNumberReady("ready_for_save") ?? 0;
            int reqSave = Game1.netReady?.GetNumberRequired("ready_for_save") ?? 0;
            int readyWake = Game1.netReady?.GetNumberReady("wakeup") ?? 0;
            int reqWake = Game1.netReady?.GetNumberRequired("wakeup") ?? 0;
            ServerRuntimeState.LogWarn(
                $"[OVERNIGHT] 过夜/存盘过渡已持续 {_overnightActiveTicks / 60}s: newDay={snapshot.NewDay}, newDayTask={snapshot.NewDayTaskActive}, sync={snapshot.NewDaySyncHasInstance}(saved={Game1.newDaySync?.hasSaved()},finished={Game1.newDaySync?.hasFinished()}), endOfNight={snapshot.ShowingEndOfNightStuff}, isSaving={snapshot.IsSaving}, farmEvent={Game1.farmEvent?.GetType().Name ?? "none"}, menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}, readySave={readySave}/{reqSave}, wakeup={readyWake}/{reqWake}, paused={Game1.netWorldState?.Value?.IsPaused}, fade={Game1.fadeToBlack}/{Game1.globalFade}, warpFlags=({warpFlags.WarpingSleep},{warpFlags.WarpingFestival},{warpFlags.WarpingHostBroadcastEvent})");
        }
    }

    private static void AdvanceHeadlessDialogueBox(DialogueBox dialogueBox)
    {
        try
        {
            if (dialogueBox.isQuestion)
            {
                dialogueBox.selectedResponse = 0;
            }
            dialogueBox.receiveLeftClick(0, 0, playSound: true);
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogVerbose($"[HEADLESS] 推进 DialogueBox 告警: {ex.Message}");
        }
    }

    private bool HandleDayTransitionIfNeeded()
    {
        var currentDateKey = GetCurrentDateKey();
        if (string.Equals(currentDateKey, _lastObservedDateKey, StringComparison.Ordinal))
        {
            return false;
        }
        _lastObservedDateKey = currentDateKey;
        ServerRuntimeState.ForcedSleepPending = false;
        ServerRuntimeState.LogInfo(
            $"[NEWDAY] 已进入新的一天: Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth}");
        CommandExecutor.SyncHostHouseUpgradeLevel();
        CommandExecutor.DrainHostMailbox();
        if (ServerRuntimeState.Config.MaxBackups > 0)
        {
            SaveHelper.TryCreateBackup($"Y{Game1.year}_{Game1.currentSeason}_D{Game1.dayOfMonth}", out _, out _);
        }
        return true;
    }

    private void GuardStuckHostEvent()
    {
        var currentEvent = Game1.CurrentEvent;
        if (currentEvent == null)
        {
            _lastHostEvent = null;
            _lastHostEventCommand = -1;
            _hostEventStalledTicks = 0;
            return;
        }

        // 节日活动绝不能按超时跳过，否则虚拟主机会被踢出节日并导致客户端永久卡死在活动中
        if (currentEvent.isFestival)
        {
            _lastHostEvent = currentEvent;
            _lastHostEventCommand = currentEvent.CurrentCommand;
            _hostEventStalledTicks = 0;
            return;
        }

        int currentCommand = currentEvent.CurrentCommand;
        if (!ReferenceEquals(currentEvent, _lastHostEvent) || currentCommand != _lastHostEventCommand)
        {
            _lastHostEvent = currentEvent;
            _lastHostEventCommand = currentCommand;
            _hostEventStalledTicks = 0;
            return;
        }

        _hostEventStalledTicks++;

        // 若非节日事件停在 DialogueBox，先尝试点击推进对话框
        if (_hostEventStalledTicks % 30 == 0 && Game1.activeClickableMenu is DialogueBox eventDialogue)
        {
            AdvanceHeadlessDialogueBox(eventDialogue);
        }

        if (HeadlessLifecycleGuard.ShouldSkipStuckHostEvent(
            isFestival: currentEvent.isFestival,
            stalledTicks: _hostEventStalledTicks,
            timeoutTicks: StuckEventTimeoutTicks))
        {
            ServerRuntimeState.LogWarn(
                $"[HEADLESS] 检测到虚拟主机在非节日事件 {currentEvent.id ?? "unknown"} (cmd={currentCommand}) 中连续无进展超过 {StuckEventTimeoutTicks / 60} 秒，尝试自动跳过以防全服阻塞。");
            try
            {
                currentEvent.skipEvent();
            }
            catch (Exception ex)
            {
                ServerRuntimeState.LogWarn($"[HEADLESS] 自动跳过事件失败: {ex.Message}");
            }
            _hostEventStalledTicks = 0;
        }
    }

    private static bool IsMenuAllowedByConfig(IClickableMenu menu)
    {
        var allowMenus = ServerRuntimeState.Config.Mods.AllowMenus;
        if (allowMenus.Count == 0)
        {
            return false;
        }
        var type = menu.GetType();
        var shortName = type.Name;
        var fullName = type.FullName ?? shortName;
        return allowMenus.Any(entry =>
            string.Equals(entry, shortName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry, fullName, StringComparison.OrdinalIgnoreCase));
    }

    private static void ApplyFarmTypeSelection(ServerConfig cfg)
    {
        Game1.whichModFarm = null;
        if (!string.IsNullOrWhiteSpace(cfg.ModFarmId))
        {
            try
            {
                var additionalFarms = DataLoader.AdditionalFarms(Game1.content);
                var matched = additionalFarms?.FirstOrDefault(f =>
                    string.Equals(f.Id, cfg.ModFarmId, StringComparison.OrdinalIgnoreCase));
                if (matched != null)
                {
                    Game1.whichFarm = Farm.mod_layout;
                    Game1.whichModFarm = matched;
                    ServerRuntimeState.LogInfo($"已选择扩展/Mod 农场: id={matched.Id}, map={matched.MapName}");
                    return;
                }
                ServerRuntimeState.LogWarn(
                    $"未在 DataLoader.AdditionalFarms 中找到 modFarmId='{cfg.ModFarmId}'，回退使用 farmType={cfg.FarmType}。");
            }
            catch (Exception ex)
            {
                ServerRuntimeState.LogWarn(
                    $"读取扩展农场列表失败（modFarmId='{cfg.ModFarmId}'）: {ex.Message}，回退使用 farmType={cfg.FarmType}。");
            }
        }
        Game1.whichFarm = cfg.FarmType;
    }

    private static string GetCurrentDateKey() => $"{Game1.year}:{Game1.currentSeason}:{Game1.dayOfMonth}";

    private static void HandleHeadlessNamingMenu(NamingMenu namingMenu)
    {
        try
        {
            if (namingMenu.textBox != null)
            {
                if (string.IsNullOrWhiteSpace(namingMenu.textBox.Text) || namingMenu.textBox.Text.Length < namingMenu.minLength)
                {
                    namingMenu.textBox.Text = Dialogue.randomName();
                }
                var chosen = namingMenu.textBox.Text;
                ServerRuntimeState.LogInfo($"[HEADLESS] 自动提交 NamingMenu (title={namingMenu.title}, name={chosen})");
                namingMenu.textBoxEnter(namingMenu.textBox);
            }
            else if (namingMenu.doneNaming != null)
            {
                var chosen = Dialogue.randomName();
                ServerRuntimeState.LogInfo($"[HEADLESS] 自动提交 NamingMenu 回调 (title={namingMenu.title}, name={chosen})");
                namingMenu.doneNaming(chosen);
            }
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"[HEADLESS] 自动提交 NamingMenu 告警: {ex.Message}");
        }

        if (Game1.activeClickableMenu == namingMenu)
        {
            Game1.exitActiveMenu();
        }
        if (Game1.farmEvent is QuestionEvent questionEvent)
        {
            questionEvent.forceProceed = true;
        }
    }
}
