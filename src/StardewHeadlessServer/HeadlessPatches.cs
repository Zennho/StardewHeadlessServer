namespace StardewHeadlessServer;

/// <summary>
/// 无头运行所需的最小运行时补丁绑定层（通过 Mono.Cecil 内存 IL 织入挂载至 HeadlessHooks，实现统一复用 Runtime）。
/// </summary>
public static class HeadlessPatches
{
    /// <summary>注册全部 11 项无头运行时补丁回调。</summary>
    public static void ApplyAll()
    {
        HeadlessHooks.GetSavesFolderHandler = HeadlessPatchHandlers.HandleGetSavesFolder;
        HeadlessHooks.GetAppDataFolderHandler = HeadlessPatchHandlers.HandleGetAppDataFolder;
        HeadlessHooks.InitializeSoundsHandler = HeadlessPatchHandlers.HandleInitializeSounds;
        HeadlessHooks.LidgrenInitializeHandler = HeadlessPatchHandlers.HandleLidgrenInitialize;
        HeadlessHooks.DedicatedTickHandler = HeadlessPatchHandlers.HandleDedicatedTick;
        HeadlessHooks.ProcessIncomingMessageHandler = HeadlessPatchHandlers.HandleProcessIncomingMessage;
        HeadlessHooks.SendServerIntroductionHandler = HeadlessPatchHandlers.HandleSendServerIntroduction;
        HeadlessHooks.ExitEventHandler = HeadlessPatchHandlers.HandleExitEvent;
        HeadlessHooks.SaveGameMenuUpdateHandler = HeadlessPatchHandlers.HandleSaveGameMenuUpdate;
        HeadlessHooks.HostSleepInBedHandler = HeadlessPatchHandlers.HandleHostSleepInBed;
        HeadlessHooks.CheckFarmhandRequestHandler = HeadlessPatchHandlers.HandleCheckFarmhandRequest;

        ServerRuntimeState.LogInfo("无头补丁钩子已全部注册（11 项，基于内存 IL 织入）。");
    }
}
