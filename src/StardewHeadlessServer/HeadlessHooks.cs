using System;

namespace StardewHeadlessServer;

/// <summary>
/// 供内存 IL 织入直接调用的纯 BCL 静态钩子转发层。
/// 严禁引用任何游戏、MonoGame 或 Lidgren 类型，以免在程序集解析完成前触发循环加载。
/// </summary>
public static class HeadlessHooks
{
    public static Func<string>? GetSavesFolderHandler { get; set; }
    public static Func<string?, bool, string>? GetAppDataFolderHandler { get; set; }
    public static Action? InitializeSoundsHandler { get; set; }
    public static Action<object>? LidgrenInitializeHandler { get; set; }
    public static Action? DedicatedTickHandler { get; set; }
    public static Func<object, bool>? ProcessIncomingMessageHandler { get; set; }
    public static Action<long>? SendServerIntroductionHandler { get; set; }
    public static Action? ExitEventHandler { get; set; }
    public static Action<object>? SaveGameMenuUpdateHandler { get; set; }
    public static Func<bool>? HostSleepInBedHandler { get; set; }
    public static Func<string, string, object, object, bool>? CheckFarmhandRequestHandler { get; set; }

    public static string OnGetSavesFolder() =>
        GetSavesFolderHandler != null
            ? GetSavesFolderHandler()
            : throw new InvalidOperationException("GetSavesFolderHandler 尚未注册。");

    public static string OnGetAppDataFolder(string? subfolder, bool createIfMissing) =>
        GetAppDataFolderHandler != null
            ? GetAppDataFolderHandler(subfolder, createIfMissing)
            : throw new InvalidOperationException("GetAppDataFolderHandler 尚未注册。");

    public static void OnInitializeSounds() => InitializeSoundsHandler?.Invoke();

    public static void OnLidgrenInitialize(object lidgrenServer) => LidgrenInitializeHandler?.Invoke(lidgrenServer);

    public static void OnDedicatedTick() => DedicatedTickHandler?.Invoke();

    public static bool OnProcessIncomingMessage(object message) => ProcessIncomingMessageHandler?.Invoke(message) ?? true;

    public static void OnSendServerIntroduction(long peer) => SendServerIntroductionHandler?.Invoke(peer);

    public static void OnExitEvent() => ExitEventHandler?.Invoke();

    public static void OnSaveGameMenuUpdate(object saveGameMenu) => SaveGameMenuUpdateHandler?.Invoke(saveGameMenu);

    public static bool OnHostSleepInBed() => HostSleepInBedHandler?.Invoke() ?? true;

    public static bool OnCheckFarmhandRequest(string userId, string connectionId, object farmer, object sendMessage) =>
        CheckFarmhandRequestHandler?.Invoke(userId, connectionId, farmer, sendMessage) ?? true;
}
