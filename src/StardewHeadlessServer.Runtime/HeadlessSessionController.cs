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
    private const int StuckEventTimeoutTicks = 600;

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
    private int _hostEventTicks;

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
        if (_phase != HostPhase.Running)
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
        if (!Game1.newDay && Game1.gameMode == 3 && Game1.currentLocation != null)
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

        // 防止 Mod 剧情事件将虚拟主机长期锁死在 Event 中
        GuardStuckHostEvent();

        // 检测玩家离线并记录日志，并检查是否需要按最高玩家房子等级同步升级主农舍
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

            if (!Game1.newDay
                && !Game1.showingEndOfNightStuff
                && Game1.activeClickableMenu is not SaveGameMenu
                && Game1.activeClickableMenu is not ReadyCheckDialog)
            {
                CommandExecutor.SyncHostHouseUpgradeLevel();
                CommandExecutor.DrainHostMailbox();
            }
        }

        // 检测进入新的一天（原版 SaveGameMenu 刚完成 XML 落盘）：重置强制睡觉标记并触发每日自动备份
        if (!Game1.newDay
            && !Game1.showingEndOfNightStuff
            && Game1.activeClickableMenu is not SaveGameMenu
            && Game1.activeClickableMenu is not ReadyCheckDialog)
        {
            if (!HandleDayTransitionIfNeeded()
                && ServerRuntimeState.ForcedSleepPending
                && Game1.timeOfDay < 1200)
            {
                ServerRuntimeState.ForcedSleepPending = false;
            }
        }

        // 防止玩家在 sleep 命令晕倒或上床后卡在“正在等待其他玩家”
        int sleepReady = Game1.netReady.GetNumberReady("sleep");
        int sleepRequired = Game1.netReady.GetNumberRequired("sleep");
        if (!Game1.newDay
            && !Game1.showingEndOfNightStuff
            && (ServerRuntimeState.ForcedSleepPending || (sleepReady > 0 && sleepReady >= Math.Max(1, sleepRequired - 1))))
        {
            CommandExecutor.EnsureHostReadyForSleep();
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
            _hostEventTicks = 0;
            return;
        }

        if (!ReferenceEquals(currentEvent, _lastHostEvent))
        {
            _lastHostEvent = currentEvent;
            _hostEventTicks = 0;
            return;
        }

        _hostEventTicks++;
        if (_hostEventTicks >= StuckEventTimeoutTicks)
        {
            ServerRuntimeState.LogWarn(
                $"[HEADLESS] 检测到虚拟主机在事件 {currentEvent.id ?? "unknown"} 中停留超过 10 秒，尝试自动跳过以防全服阻塞。");
            try
            {
                currentEvent.skipEvent();
            }
            catch (Exception ex)
            {
                ServerRuntimeState.LogWarn($"[HEADLESS] 自动跳过事件失败: {ex.Message}");
            }
            _hostEventTicks = 0;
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
