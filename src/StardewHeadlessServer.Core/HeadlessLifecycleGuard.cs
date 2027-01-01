namespace StardewHeadlessServer.Core;

/// <summary>
/// 过夜与存盘过渡期的只读状态快照（纯数据，便于跨层复用与单元测试）。
/// </summary>
public readonly record struct OvernightTransitionSnapshot(
    bool NewDay,
    bool NewDayTaskActive,
    bool NewDaySyncHasInstance,
    bool ShowingEndOfNightStuff,
    bool IsSaving,
    bool HasFarmEvent,
    bool IsSaveGameMenuActive);

/// <summary>
/// 世界暂停保护判定所需的状态快照。
/// </summary>
public readonly record struct PauseGuardSnapshot(
    OvernightTransitionSnapshot Overnight,
    bool HasCurrentEvent,
    bool HasWeddingsToday,
    bool FadeToBlack,
    bool GlobalFade,
    bool IsReadyCheckMenuActive,
    bool ForcedSleepPending);

/// <summary>
/// 原版 DedicatedServer 内部传送标志位的健康检查输入快照。
/// </summary>
public readonly record struct DedicatedWarpFlagsSnapshot(
    bool WarpingSleep,
    bool WarpingFestival,
    bool WarpingHostBroadcastEvent,
    bool GameIsWarping,
    bool HasLocationRequest,
    bool IsFestivalStartDialogActive);

/// <summary>
/// 原版 DedicatedServer 内部传送标志位需要复位的判定结果。
/// </summary>
public readonly record struct StaleDedicatedWarpFlags(
    bool ResetWarpingSleep,
    bool ResetWarpingFestival,
    bool ResetWarpingHostBroadcastEvent)
{
    public bool Any => ResetWarpingSleep || ResetWarpingFestival || ResetWarpingHostBroadcastEvent;
}

/// <summary>
/// 无头专用服生命周期与防死锁纯逻辑判定器：
/// 统一覆盖过夜存盘过渡期判定、免暂停保护、卡死事件保护与 DedicatedServer 标志位自愈。
/// </summary>
public static class HeadlessLifecycleGuard
{
    /// <summary>非节日剧情事件连续无进展超过 30 秒（1800 ticks）后才允许兜底跳过。</summary>
    public const int DefaultStuckNonFestivalEventTicks = 1800;

    /// <summary>Game1.newDay 已置位却未触发淡出超过 1 秒（60 ticks）时触发自愈补淡出。</summary>
    public const int DefaultStuckNewDayFadeTicks = 60;

    /// <summary>
    /// 判断当前是否处于过夜/夜间事件/存盘同步的任意阶段。
    /// 原版 _newDayAfterFade() 后台线程会在 IL_1d3f 提前将 Game1.newDay 设为 false，
    /// 随后仍要执行 farmEvent 同步、mail/checkcompletion 屏障及 SaveGameMenu 存盘，
    /// 因此必须结合 newDaySync.hasInstance()、_newDayTask、farmEvent 与 IsSaving 综合判断。
    /// </summary>
    public static bool IsOvernightTransitionActive(in OvernightTransitionSnapshot state) =>
        state.NewDay
        || state.NewDayTaskActive
        || state.NewDaySyncHasInstance
        || state.ShowingEndOfNightStuff
        || state.IsSaving
        || state.HasFarmEvent
        || state.IsSaveGameMenuActive;

    /// <summary>
    /// 判断当前是否必须强制解除世界暂停（IsPaused = false），
    /// 防止过夜存盘、夜间事件、淡出切场或节日/婚礼活动在无人在线或手动暂停时被冻死。
    /// </summary>
    public static bool ShouldForceUnpause(in PauseGuardSnapshot state) =>
        IsOvernightTransitionActive(state.Overnight)
        || state.HasCurrentEvent
        || state.HasWeddingsToday
        || state.FadeToBlack
        || state.GlobalFade
        || state.IsReadyCheckMenuActive
        || state.ForcedSleepPending;

    /// <summary>
    /// 判断当前是否安全执行日常维护（新一天检测、自动备份、主农舍同步升级、邮箱签收）。
    /// 严禁在过夜过渡期、活动或传送期间执行，防止与 _newDayTask / SaveGame 后台线程并发冲突。
    /// </summary>
    public static bool CanRunDayTransitionMaintenance(
        in OvernightTransitionSnapshot overnight,
        bool isReadyCheckMenuActive,
        bool isWarping,
        bool hasLocationRequest,
        bool hasCurrentEvent) =>
        !IsOvernightTransitionActive(overnight)
        && !isReadyCheckMenuActive
        && !isWarping
        && !hasLocationRequest
        && !hasCurrentEvent;

    /// <summary>
    /// 判断某项 ReadyCheck 中是否所有其他在线玩家均已就绪（仅差虚拟主机自己）。
    /// 对齐原版 DedicatedServer.CheckOthersReady() 语义。
    /// </summary>
    public static bool AreAllOtherPlayersReady(int numberReady, int numberRequired, bool isLocalReady) =>
        numberReady > 0
        && !isLocalReady
        && numberRequired > 0
        && numberReady >= Math.Max(1, numberRequired - 1);

    /// <summary>
    /// 判断主循环兜底逻辑是否应让虚拟主机进入睡觉就绪状态。
    /// 当正在过夜、处于活动/节日中，或原版 DedicatedServer 正在传送回农舍时，严禁强行介入踩踏。
    /// </summary>
    public static bool ShouldEnsureHostSleepReady(
        in OvernightTransitionSnapshot overnight,
        bool hasCurrentEvent,
        bool isWarping,
        bool hasLocationRequest,
        bool isSleepDialogActive,
        bool forcedSleepPending,
        int sleepReady,
        int sleepRequired,
        bool isHostSleepReady)
    {
        if (IsOvernightTransitionActive(overnight)
            || hasCurrentEvent
            || isWarping
            || hasLocationRequest
            || isSleepDialogActive)
        {
            return false;
        }

        if (forcedSleepPending && !isHostSleepReady)
        {
            return true;
        }

        return AreAllOtherPlayersReady(sleepReady, sleepRequired, isHostSleepReady);
    }

    /// <summary>
    /// 判断虚拟主机当前所在的 Event 是否应当被兜底跳过。
    /// 节日事件（isFestival）绝对不能被跳过，否则会导致虚拟主机被强行踢出节日、
    /// 不再响应 MainEvent_* / festivalEnd，令客户端永远卡死在节日活动或“等待主机活动结束”。
    /// </summary>
    public static bool ShouldSkipStuckHostEvent(
        bool isFestival,
        int stalledTicks,
        int timeoutTicks = DefaultStuckNonFestivalEventTicks)
    {
        if (isFestival)
        {
            return false;
        }

        return stalledTicks >= timeoutTicks;
    }

    /// <summary>
    /// 检查原版 DedicatedServer 的三个内部传送锁是否已失效卡死。
    /// 一旦任一标志位卡在 true，DedicatedServer.IsWarping() 将永久返回 true，
    /// 导致 DedicatedServer.Tick() 提前返回、无法点击 DialogueBox、无法响应节日与睡觉。
    /// </summary>
    public static StaleDedicatedWarpFlags EvaluateStaleDedicatedWarpFlags(in DedicatedWarpFlagsSnapshot state)
    {
        if (state.GameIsWarping || state.HasLocationRequest)
        {
            return default;
        }

        return new StaleDedicatedWarpFlags(
            ResetWarpingSleep: state.WarpingSleep,
            ResetWarpingFestival: state.WarpingFestival && !state.IsFestivalStartDialogActive,
            ResetWarpingHostBroadcastEvent: state.WarpingHostBroadcastEvent);
    }

    /// <summary>
    /// 判断指定类型名的夜间 FarmEvent 是否依赖 Draw() 推进结束计时器，必须在无头主机上主动推进完成。
    /// 原版 1.6 的 QiPlaneEvent 仅在 draw(SpriteBatch)（或按 Esc 键）中递增 textTimer 与 finalFadeTimer，
    /// 在跳过渲染（BeginDraw => false）的无头服务器上会永久返回 tickUpdate() == false，导致过夜存盘卡死在 1/1。
    /// </summary>
    public static bool RequiresHeadlessFarmEventCompletion(string? farmEventTypeName) =>
        string.Equals(farmEventTypeName, "QiPlaneEvent", StringComparison.Ordinal)
        || string.Equals(farmEventTypeName, "StardewValley.Events.QiPlaneEvent", StringComparison.Ordinal);

    /// <summary>
    /// 判断是否出现了 Game1.newDay == true 却未启动淡出（例如 isInBed 为 false 导致 NewDay 跳过 FadeScreenToBlack）
    /// 的卡死状态，需要主循环自愈补发淡出。
    /// </summary>
    public static bool ShouldRecoverStuckNewDayFade(
        bool newDay,
        bool newDayTaskActive,
        bool fadeToBlack,
        bool globalFade,
        bool showingEndOfNightStuff,
        bool hasFarmEvent,
        int stuckTicks,
        int thresholdTicks = DefaultStuckNewDayFadeTicks) =>
        newDay
        && !newDayTaskActive
        && !fadeToBlack
        && !globalFade
        && !showingEndOfNightStuff
        && !hasFarmEvent
        && stuckTicks >= thresholdTicks;
}
