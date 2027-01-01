using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

public class HeadlessLifecycleGuardTests
{
    private static OvernightTransitionSnapshot IdleOvernight => new(
        NewDay: false,
        NewDayTaskActive: false,
        NewDaySyncHasInstance: false,
        ShowingEndOfNightStuff: false,
        IsSaving: false,
        HasFarmEvent: false,
        IsSaveGameMenuActive: false);

    [Fact]
    public void IsOvernightTransitionActive_ReturnsFalseOnlyWhenAllFlagsCleared()
    {
        Assert.False(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight));
        Assert.True(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight with { NewDay = true }));
        Assert.True(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight with { NewDayTaskActive = true }));
        Assert.True(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight with { NewDaySyncHasInstance = true }));
        Assert.True(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight with { ShowingEndOfNightStuff = true }));
        Assert.True(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight with { IsSaving = true }));
        Assert.True(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight with { HasFarmEvent = true }));
        Assert.True(HeadlessLifecycleGuard.IsOvernightTransitionActive(IdleOvernight with { IsSaveGameMenuActive = true }));
    }

    [Fact]
    public void CanRunDayTransitionMaintenance_BlocksDuringNewDayAfterFadeWindowBeforeSaveGameMenu()
    {
        // 模拟 _newDayAfterFade() 在 IL_1d3f 将 Game1.newDay 设为 false，但 newDaySync 仍在运行且尚未进入 SaveGameMenu
        var midOvernight = IdleOvernight with { NewDaySyncHasInstance = true, NewDayTaskActive = true };
        Assert.False(HeadlessLifecycleGuard.CanRunDayTransitionMaintenance(
            midOvernight,
            isReadyCheckMenuActive: false,
            isWarping: false,
            hasLocationRequest: false,
            hasCurrentEvent: false));

        // 模拟夜间农场事件（仙女/女巫/陨石/地震/畜棚产仔）期间，newDay=false 但 farmEvent 非空
        var farmEventNight = IdleOvernight with { HasFarmEvent = true, NewDaySyncHasInstance = true };
        Assert.False(HeadlessLifecycleGuard.CanRunDayTransitionMaintenance(
            farmEventNight,
            isReadyCheckMenuActive: false,
            isWarping: false,
            hasLocationRequest: false,
            hasCurrentEvent: false));

        // 模拟节日或切场期间也不应执行日常维护
        Assert.False(HeadlessLifecycleGuard.CanRunDayTransitionMaintenance(
            IdleOvernight,
            isReadyCheckMenuActive: false,
            isWarping: false,
            hasLocationRequest: false,
            hasCurrentEvent: true));
        Assert.False(HeadlessLifecycleGuard.CanRunDayTransitionMaintenance(
            IdleOvernight,
            isReadyCheckMenuActive: false,
            isWarping: true,
            hasLocationRequest: false,
            hasCurrentEvent: false));

        // 全部过夜同步与存盘彻底完成后允许执行
        Assert.True(HeadlessLifecycleGuard.CanRunDayTransitionMaintenance(
            IdleOvernight,
            isReadyCheckMenuActive: false,
            isWarping: false,
            hasLocationRequest: false,
            hasCurrentEvent: false));
    }

    [Fact]
    public void ShouldForceUnpause_ProtectsOvernightEventsFestivalsAndFades()
    {
        var idlePause = new PauseGuardSnapshot(
            Overnight: IdleOvernight,
            HasCurrentEvent: false,
            HasWeddingsToday: false,
            FadeToBlack: false,
            GlobalFade: false,
            IsReadyCheckMenuActive: false,
            ForcedSleepPending: false);

        Assert.False(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { Overnight = IdleOvernight with { HasFarmEvent = true } }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { Overnight = IdleOvernight with { NewDaySyncHasInstance = true } }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { Overnight = IdleOvernight with { IsSaving = true } }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { HasCurrentEvent = true }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { HasWeddingsToday = true }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { FadeToBlack = true }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { GlobalFade = true }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { IsReadyCheckMenuActive = true }));
        Assert.True(HeadlessLifecycleGuard.ShouldForceUnpause(idlePause with { ForcedSleepPending = true }));
    }

    [Fact]
    public void ShouldSkipStuckHostEvent_NeverSkipsFestivalEvents()
    {
        Assert.False(HeadlessLifecycleGuard.ShouldSkipStuckHostEvent(isFestival: true, stalledTicks: 600));
        Assert.False(HeadlessLifecycleGuard.ShouldSkipStuckHostEvent(isFestival: true, stalledTicks: 100_000));

        Assert.False(HeadlessLifecycleGuard.ShouldSkipStuckHostEvent(isFestival: false, stalledTicks: 600));
        Assert.False(HeadlessLifecycleGuard.ShouldSkipStuckHostEvent(isFestival: false, stalledTicks: 1799));
        Assert.True(HeadlessLifecycleGuard.ShouldSkipStuckHostEvent(isFestival: false, stalledTicks: 1800));
    }

    [Fact]
    public void EvaluateStaleDedicatedWarpFlags_ResetsOnlyWhenNotActivelyWarping()
    {
        // 正在正常传送时不复位
        var activelyWarping = new DedicatedWarpFlagsSnapshot(
            WarpingSleep: true,
            WarpingFestival: true,
            WarpingHostBroadcastEvent: true,
            GameIsWarping: true,
            HasLocationRequest: false,
            IsFestivalStartDialogActive: false);
        Assert.False(HeadlessLifecycleGuard.EvaluateStaleDedicatedWarpFlags(activelyWarping).Any);

        // 等待 festivalStart 就绪框时保留 warpingFestival
        var waitingFestivalDialog = new DedicatedWarpFlagsSnapshot(
            WarpingSleep: false,
            WarpingFestival: true,
            WarpingHostBroadcastEvent: false,
            GameIsWarping: false,
            HasLocationRequest: false,
            IsFestivalStartDialogActive: true);
        var resWait = HeadlessLifecycleGuard.EvaluateStaleDedicatedWarpFlags(waitingFestivalDialog);
        Assert.False(resWait.ResetWarpingFestival);

        // 传送和就绪框均已结束但标志仍为 true，必须复位防止 DedicatedServer.Tick() 永久停摆
        var stale = new DedicatedWarpFlagsSnapshot(
            WarpingSleep: true,
            WarpingFestival: true,
            WarpingHostBroadcastEvent: true,
            GameIsWarping: false,
            HasLocationRequest: false,
            IsFestivalStartDialogActive: false);
        var resStale = HeadlessLifecycleGuard.EvaluateStaleDedicatedWarpFlags(stale);
        Assert.True(resStale.ResetWarpingSleep);
        Assert.True(resStale.ResetWarpingFestival);
        Assert.True(resStale.ResetWarpingHostBroadcastEvent);
    }

    [Fact]
    public void ShouldEnsureHostSleepReady_DoesNotCollideWithWarpingEventsOrOvernight()
    {
        // 正在由 DedicatedServer.Tick() 传送回农舍时不抢先干预
        Assert.False(HeadlessLifecycleGuard.ShouldEnsureHostSleepReady(
            IdleOvernight,
            hasCurrentEvent: false,
            isWarping: true,
            hasLocationRequest: false,
            isSleepDialogActive: false,
            forcedSleepPending: false,
            sleepReady: 1,
            sleepRequired: 2,
            isHostSleepReady: false));

        // 正在过夜同步中途（即使 newDay 已被后台线程置 false）绝对不能再次触发睡觉
        Assert.False(HeadlessLifecycleGuard.ShouldEnsureHostSleepReady(
            IdleOvernight with { NewDaySyncHasInstance = true },
            hasCurrentEvent: false,
            isWarping: false,
            hasLocationRequest: false,
            isSleepDialogActive: false,
            forcedSleepPending: true,
            sleepReady: 1,
            sleepRequired: 2,
            isHostSleepReady: false));

        // 节日活动期间不触发睡觉
        Assert.False(HeadlessLifecycleGuard.ShouldEnsureHostSleepReady(
            IdleOvernight,
            hasCurrentEvent: true,
            isWarping: false,
            hasLocationRequest: false,
            isSleepDialogActive: false,
            forcedSleepPending: true,
            sleepReady: 1,
            sleepRequired: 2,
            isHostSleepReady: false));

        // 所有其他玩家已上床且主机未在传送/过夜时应触发
        Assert.True(HeadlessLifecycleGuard.ShouldEnsureHostSleepReady(
            IdleOvernight,
            hasCurrentEvent: false,
            isWarping: false,
            hasLocationRequest: false,
            isSleepDialogActive: false,
            forcedSleepPending: false,
            sleepReady: 2,
            sleepRequired: 3,
            isHostSleepReady: false));

        // 仅部分玩家上床时不提前触发
        Assert.False(HeadlessLifecycleGuard.ShouldEnsureHostSleepReady(
            IdleOvernight,
            hasCurrentEvent: false,
            isWarping: false,
            hasLocationRequest: false,
            isSleepDialogActive: false,
            forcedSleepPending: false,
            sleepReady: 1,
            sleepRequired: 3,
            isHostSleepReady: false));
    }

    [Fact]
    public void ShouldRecoverStuckNewDayFade_TriggersOnlyWhenNewDayStallsWithoutFadeOrTask()
    {
        Assert.False(HeadlessLifecycleGuard.ShouldRecoverStuckNewDayFade(
            newDay: true,
            newDayTaskActive: false,
            fadeToBlack: false,
            globalFade: false,
            showingEndOfNightStuff: false,
            hasFarmEvent: false,
            stuckTicks: 59));

        Assert.True(HeadlessLifecycleGuard.ShouldRecoverStuckNewDayFade(
            newDay: true,
            newDayTaskActive: false,
            fadeToBlack: false,
            globalFade: false,
            showingEndOfNightStuff: false,
            hasFarmEvent: false,
            stuckTicks: 60));

        // 若正在淡出或 _newDayTask 已在运行，则不误触发
        Assert.False(HeadlessLifecycleGuard.ShouldRecoverStuckNewDayFade(
            newDay: true,
            newDayTaskActive: true,
            fadeToBlack: false,
            globalFade: false,
            showingEndOfNightStuff: false,
            hasFarmEvent: false,
            stuckTicks: 120));
        Assert.False(HeadlessLifecycleGuard.ShouldRecoverStuckNewDayFade(
            newDay: true,
            newDayTaskActive: false,
            fadeToBlack: true,
            globalFade: false,
            showingEndOfNightStuff: false,
            hasFarmEvent: false,
            stuckTicks: 120));
    }

    [Theory]
    [InlineData("QiPlaneEvent", true)]
    [InlineData("StardewValley.Events.QiPlaneEvent", true)]
    [InlineData("FairyEvent", false)]
    [InlineData("WitchEvent", false)]
    [InlineData("SoundInTheNightEvent", false)]
    [InlineData("QuestionEvent", false)]
    [InlineData(null, false)]
    public void RequiresHeadlessFarmEventCompletion_MatchesDrawDependentFarmEvents(string? typeName, bool expected)
    {
        Assert.Equal(expected, HeadlessLifecycleGuard.RequiresHeadlessFarmEventCompletion(typeName));
    }
}
