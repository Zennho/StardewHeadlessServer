using System;
using System.IO;
using System.Reflection;
using Lidgren.Network;
using Netcode;
using StardewHeadlessServer.Core;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Network;

namespace StardewHeadlessServer;

/// <summary>
/// 无头运行所需的最小运行时补丁回调集合（通过 Mono.Cecil 内存 IL 织入挂载至 HeadlessHooks）。
/// </summary>
public static class HeadlessPatches
{
    /// <summary>注册全部 11 项无头运行时补丁回调。</summary>
    public static void ApplyAll()
    {
        HeadlessHooks.GetSavesFolderHandler = HandleGetSavesFolder;
        HeadlessHooks.GetAppDataFolderHandler = HandleGetAppDataFolder;
        HeadlessHooks.InitializeSoundsHandler = HandleInitializeSounds;
        HeadlessHooks.LidgrenInitializeHandler = HandleLidgrenInitialize;
        HeadlessHooks.DedicatedTickHandler = HandleDedicatedTick;
        HeadlessHooks.ProcessIncomingMessageHandler = HandleProcessIncomingMessage;
        HeadlessHooks.SendServerIntroductionHandler = HandleSendServerIntroduction;
        HeadlessHooks.ExitEventHandler = HandleExitEvent;
        HeadlessHooks.SaveGameMenuUpdateHandler = HandleSaveGameMenuUpdate;
        HeadlessHooks.HostSleepInBedHandler = HandleHostSleepInBed;
        HeadlessHooks.CheckFarmhandRequestHandler = HandleCheckFarmhandRequest;

        ServerRuntimeState.LogInfo("无头补丁钩子已全部注册（11 项，基于内存 IL 织入）。");
    }

    private static string HandleGetSavesFolder()
    {
        var dir = ServerRuntimeState.GetSavesDirectory();
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string HandleGetAppDataFolder(string? subfolder, bool createIfMissing)
    {
        var root = Path.GetFullPath(ServerRuntimeState.Config.SaveDir);
        var dir = string.IsNullOrEmpty(subfolder) ? root : Path.Combine(root, subfolder);
        if (createIfMissing)
        {
            Directory.CreateDirectory(dir);
        }
        return dir;
    }

    private static void HandleInitializeSounds()
    {
        try
        {
            Game1.audioEngine = ServerRuntimeState.CreateDummyAudioEngine();
            Game1.soundBank = new DummySoundBank();
            Game1.audioEngine.Update();

            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            typeof(Game1).GetField("musicCategory", flags)?.SetValue(null, Game1.audioEngine.GetCategory("Music"));
            typeof(Game1).GetField("soundCategory", flags)?.SetValue(null, Game1.audioEngine.GetCategory("Sound"));
            typeof(Game1).GetField("ambientCategory", flags)?.SetValue(null, Game1.audioEngine.GetCategory("Ambient"));
            typeof(Game1).GetField("footstepCategory", flags)?.SetValue(null, Game1.audioEngine.GetCategory("Footsteps"));
            ServerRuntimeState.LogInfo("已启用 DummyAudioEngine / DummySoundBank（静音无头模式）。");
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"DummyAudioEngine 初始化出现告警（将继续运行）: {ex.Message}");
        }
    }

    private static void HandleLidgrenInitialize(object lidgrenServerObj)
    {
        var instance = (LidgrenServer)lidgrenServerObj;
        var port = ServerRuntimeState.Config.Port;
        ServerRuntimeState.LogInfo($"正在启动原版 LidgrenServer，UDP 端口={port}...");
        var config = new NetPeerConfiguration("StardewValley")
        {
            Port = port,
            ConnectionTimeout = 30f,
            PingInterval = 5f,
            MaximumConnections = Math.Max(ServerRuntimeState.MultiplayerInstance.playerLimit * 2, 16),
            MaximumTransmissionUnit = 1200
        };
        config.EnableMessageType(NetIncomingMessageType.DiscoveryRequest);
        config.EnableMessageType(NetIncomingMessageType.ConnectionApproval);

        var netServer = new NetServer(config);
        netServer.Start();
        instance.server = netServer;
    }

    private static void HandleDedicatedTick()
    {
        if (Game1.netWorldState?.Value == null)
        {
            return;
        }
        // 在创世、过夜同步、存盘菜单或就绪检查期间绝不暂停，确保 ScreenFade / _newDayAfterFade / SaveGameMenu 正常推进
        if (Game1.newDay
            || Game1.showingEndOfNightStuff
            || Game1.activeClickableMenu is SaveGameMenu
            || Game1.activeClickableMenu is ReadyCheckDialog
            || ServerRuntimeState.ForcedSleepPending)
        {
            Game1.netWorldState.Value.IsPaused = false;
            return;
        }
        if (ServerRuntimeState.ManualPaused)
        {
            Game1.netWorldState.Value.IsPaused = true;
        }
    }

    private static void HandleSaveGameMenuUpdate(object saveGameMenuObj)
    {
        var menu = (SaveGameMenu)saveGameMenuObj;
        if (!menu.hasDrawn)
        {
            menu.hasDrawn = true;
        }
    }

    private static bool HandleHostSleepInBed()
    {
        if (Game1.activeClickableMenu is ReadyCheckDialog { checkName: "sleep" })
        {
            return false;
        }
        if (Game1.player != null)
        {
            Game1.player.isInBed.Value = true;
        }
        return true;
    }

    private static bool HandleCheckFarmhandRequest(
        string userId,
        string connectionId,
        object farmerObj,
        object sendMessageObj)
    {
        var farmer = farmerObj as NetFarmerRoot;
        if (!ServerRuntimeState.Whitelist.Enabled || farmer?.Value == null)
        {
            return true;
        }

        long id = farmer.Value.UniqueMultiplayerID;
        string? name = farmer.Value.Name;
        if (ServerRuntimeState.Admins.IsAdmin(id, name) || ServerRuntimeState.Whitelist.IsAllowed(id, name))
        {
            return true;
        }

        ServerRuntimeState.LogWarn(
            $"[WHITELIST] 拒绝未在白名单的玩家: name={name ?? "?"} id={id} userId={userId} conn={connectionId}");
        try
        {
            if (sendMessageObj is Action<OutgoingMessage> sendMessage)
            {
                sendMessage(new OutgoingMessage(23, Game1.player));
            }
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"[WHITELIST] 发送拒绝消息失败: {ex.Message}");
        }
        return false;
    }

    private static bool HandleProcessIncomingMessage(object messageObj)
    {
        if (messageObj is not IncomingMessage message || message.MessageType != 10)
        {
            return true;
        }

        var stream = message.Reader.BaseStream;
        long savedPos = stream.Position;
        try
        {
            _ = message.Reader.ReadInt64(); // recipientID
            _ = message.Reader.ReadEnum<LocalizedContentManager.LanguageCode>();
            string text = message.Reader.ReadString();

            if (CommandParser.TryExtractChatCommand(text, out var cmd))
            {
                CommandExecutor.ExecuteFromPlayer(message.SourceFarmer, cmd);
                return false; // 吞掉指令消息，避免向全员广播或触发原版异常
            }
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"解析聊天消息时出错: {ex.Message}");
        }
        finally
        {
            stream.Position = savedPos;
        }
        return true;
    }

    private static void HandleSendServerIntroduction(long peer)
    {
        var farmer = Game1.GetPlayer(peer, onlyOnline: true) ?? Game1.MasterPlayer;
        if (farmer == null)
        {
            return;
        }
        bool isAdmin = ServerRuntimeState.Admins.IsAdmin(farmer.UniqueMultiplayerID, farmer.Name);
        ServerRuntimeState.KnownOnlineFarmers.Add(peer);
        ServerRuntimeState.LogInfo(
            $"[JOIN] name={farmer.Name} id={farmer.UniqueMultiplayerID} admin={isAdmin} loc={farmer.currentLocation?.NameOrUniqueName}");

        var greeting = string.IsNullOrWhiteSpace(farmer.Name) ? "Welcome!" : $"Welcome {farmer.Name}!";
        var welcome = isAdmin
            ? $"{greeting} Your ID={farmer.UniqueMultiplayerID} [ADMIN]. Use !help for commands."
            : $"{greeting} Your ID={farmer.UniqueMultiplayerID}. Use !help (add ID to server.json or run 'admin add {farmer.UniqueMultiplayerID}' in console).";
        CommandExecutor.SendPrivateReply(peer, welcome);
    }

    private static void HandleExitEvent()
    {
        ServerRuntimeState.LogInfo("收到 exitEvent。");
    }
}
