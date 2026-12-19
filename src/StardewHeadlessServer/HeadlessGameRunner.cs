using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewHeadlessServer.Core;
using StardewValley;
using StardewValley.Events;
using StardewValley.Menus;

namespace StardewHeadlessServer;

/// <summary>
/// 无头游戏宿主（继承官方 GameRunner，彻底关闭渲染并托管 DedicatedServer 全生命周期）。
/// </summary>
public sealed class HeadlessGameRunner : GameRunner
{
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
    private string _lastObservedDateKey = string.Empty;

    /// <summary>
    /// 构造无头 GameRunner（关闭后台休眠节流并隐藏光标）。
    /// </summary>
    public HeadlessGameRunner()
    {
        InactiveSleepTime = TimeSpan.Zero;
        IsMouseVisible = false;
        IsFixedTimeStep = true;
    }

    protected override void Initialize()
    {
        base.Initialize();
        if (Game1.graphics != null)
        {
            Game1.graphics.SynchronizeWithVerticalRetrace = false;
        }
    }

    /// <summary>彻底跳过渲染流程（零 GPU 绘制、零 SwapBuffers）。</summary>
    protected override bool BeginDraw() => false;

    /// <summary>空 Draw 实现。</summary>
    protected override void Draw(GameTime gameTime)
    {
    }

    protected override void Update(GameTime gameTime)
    {
        try
        {
            base.Update(gameTime);
            DriveHeadlessStateMachine();
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogError($"主循环异常: {ex}");
            throw;
        }
    }

    private void DriveHeadlessStateMachine()
    {
        if (ServerRuntimeState.ShutdownRequested && _phase != HostPhase.Exiting)
        {
            PerformGracefulShutdown();
            return;
        }

        switch (_phase)
        {
            case HostPhase.Booting:
                _bootTicks++;
                if (!shouldLoadContent || Game1.game1 == null)
                {
                    return;
                }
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
                    // SaveGame.Load() 在最后一次 yield 100 时已将 gameMode 置为 3，导致 UpdateTitleScreenDuringLoadingMode 不再被调用，currentLoader 会残留非空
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

    private void StartOrLoadWorld()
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
            $"未找到既有存档，正在创建新多人农场: farm={cfg.FarmName}, type={cfg.FarmType}, cabins={cfg.StartingCabins}");
        _createdNewSave = true;

        Game1.resetPlayer();
        Game1.startingCabins = cfg.StartingCabins;
        Game1.cabinsSeparate = cfg.CabinsSeparate;
        Game1.whichFarm = cfg.FarmType;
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
        // 创世阶段先保持未暂停以便 UpdateOther 驱动 ScreenFade 完成首次 NewDay(0f) 落盘初始化
        if (Game1.netWorldState?.Value != null)
        {
            Game1.netWorldState.Value.IsPaused = false;
        }
        Game1.NewDay(0f);
        Game1.exitActiveMenu();
        Game1.setGameMode(3);

        _phase = HostPhase.WaitingForWorldReady;
    }

    private void OnWorldReady()
    {
        var cfg = ServerRuntimeState.Config;
        ServerRuntimeState.SetHasDedicatedHost(true);
        Game1.player.hidden.Value = true;
        Game1.multiplayerMode = 2;
        Game1.options.enableServer = true;
        Game1.options.ipConnectionsEnabled = true;
        Game1.options.enableFarmhandCreation = true;
        Game1.options.serverPrivacy = ServerPrivacy.Public;
        Game1.options.pauseWhenOutOfFocus = false;
        ServerRuntimeState.MultiplayerInstance.playerLimit = cfg.MaxPlayers;

        // 保证至少有 StartingCabins 间联机小屋
        CommandExecutor.EnsureCabins(cfg.StartingCabins);

        if (Game1.server == null)
        {
            ServerRuntimeState.MultiplayerInstance.StartServer();
        }
        if (Game1.serverHost == null)
        {
            Game1.server?.initializeHost();
        }

        // 新建存档后立刻落盘一次，确保随时重启都可恢复
        if (_createdNewSave)
        {
            SaveHelper.SaveNowBlocking(out _);
        }

        int cabins = SaveHelper.CountCabins();
        var adminIds = string.Join(", ", ServerRuntimeState.Admins.GetAdminIds());
        var adminNames = string.Join(", ", ServerRuntimeState.Admins.GetAdminNames());
        _lastObservedDateKey = GetCurrentDateKey();
        ServerRuntimeState.LogInfo(
            $"[READY] StardewHeadlessServer listening on UDP port {cfg.Port}, farm={Game1.player.farmName.Value}, date=Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth}, cabins={cabins}, maxPlayers={cfg.MaxPlayers}, whitelist={ServerRuntimeState.Whitelist.Enabled}, maxBackups={cfg.MaxBackups}, adminIds=[{adminIds}], adminNames=[{adminNames}]");
        ServerRuntimeState.LogInfo(
            "控制台可直接输入指令: help | status | who | time | pause | resume | settime <HHMM> | sleep | save | backup | backups | buildcabin [n] | upgradehouse [1..3] | whitelist | bans | unban | admin | stop");
        _phase = HostPhase.Running;
    }

    private void TickRunning()
    {
        _idleTicks++;

        // 维持虚拟主机标记与隐身状态
        if (!ServerRuntimeState.GetHasDedicatedHost())
        {
            ServerRuntimeState.SetHasDedicatedHost(true);
        }
        if (Game1.player != null && !Game1.player.hidden.Value)
        {
            Game1.player.hidden.Value = true;
        }

        // 自动处理虚拟主机上的 NamingMenu（如畜棚产仔等 QuestionEvent），避免直接关闭导致反复重开卡住过夜
        if (Game1.activeClickableMenu is NamingMenu namingMenu)
        {
            HandleHeadlessNamingMenu(namingMenu);
        }

        // 清理虚拟主机上的非协议阻塞 UI（如信件、升级、出货结算菜单）
        // 严禁关闭 DialogueBox（由 DedicatedServer.Tick 自动处理）、ReadyCheckDialog（sleep/节日就绪检查）、SaveGameMenu（过夜存盘与 newDaySync 同步）与 NamingMenu（上方已自动提交）
        if (Game1.activeClickableMenu is SaveGameMenu saveMenu && !saveMenu.hasDrawn)
        {
            saveMenu.hasDrawn = true;
        }
        if (Game1.activeClickableMenu != null
            && Game1.activeClickableMenu is not DialogueBox
            && Game1.activeClickableMenu is not ReadyCheckDialog
            && Game1.activeClickableMenu is not SaveGameMenu
            && Game1.activeClickableMenu is not NamingMenu)
        {
            Game1.exitActiveMenu();
        }

        // 检测玩家离线并记录日志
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
        }

        // 检测进入新的一天（原版 SaveGameMenu 刚完成 XML 落盘）：重置强制睡觉标记并触发每日自动备份
        if (!Game1.newDay
            && !Game1.showingEndOfNightStuff
            && Game1.activeClickableMenu is not SaveGameMenu
            && Game1.activeClickableMenu is not ReadyCheckDialog)
        {
            var currentDateKey = GetCurrentDateKey();
            if (!string.Equals(currentDateKey, _lastObservedDateKey, StringComparison.Ordinal))
            {
                _lastObservedDateKey = currentDateKey;
                ServerRuntimeState.ForcedSleepPending = false;
                ServerRuntimeState.LogInfo(
                    $"[NEWDAY] 已进入新的一天: Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth}");
                if (ServerRuntimeState.Config.MaxBackups > 0)
                {
                    SaveHelper.TryCreateBackup($"Y{Game1.year}_{Game1.currentSeason}_D{Game1.dayOfMonth}", out _, out _);
                }
            }
            else if (ServerRuntimeState.ForcedSleepPending && Game1.timeOfDay < 1200)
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

        // 消费终端控制台命令队列
        while (ServerRuntimeState.PendingConsoleCommands.TryDequeue(out var line))
        {
            if (CommandParser.TryParseConsoleLine(line, out var cmd))
            {
                CommandExecutor.ExecuteFromConsole(cmd);
            }
        }
    }

    private void PerformGracefulShutdown()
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
        // 原版 GameRunner.Exiting 会调用 Process.GetCurrentProcess().Kill()（退出码 137），
        // 此处已完成存盘与断连，直接以 0 正常退出便于跨平台服务托管。
        Environment.Exit(0);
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
