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
/// 无头运行所需的 11 项核心补丁回调实现（由原版 Mono.Cecil 织入与 SMAPI Harmony 补丁共同复用）。
/// </summary>
public static class HeadlessPatchHandlers
{
    /// <summary>重定向原版存档目录至独立 saveDir/Saves。</summary>
    public static string HandleGetSavesFolder()
    {
        var dir = ServerRuntimeState.GetSavesDirectory();
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>重定向原版 AppData 目录至独立 saveDir。</summary>
    public static string HandleGetAppDataFolder(string? subfolder, bool createIfMissing)
    {
        var root = Path.GetFullPath(ServerRuntimeState.Config.SaveDir);
        var dir = string.IsNullOrEmpty(subfolder) ? root : Path.Combine(root, subfolder);
        if (createIfMissing)
        {
            Directory.CreateDirectory(dir);
        }
        return dir;
    }

    /// <summary>启用静音 DummyAudioEngine 与 DummySoundBank。</summary>
    public static void HandleInitializeSounds()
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

    /// <summary>按配置端口与连接上限初始化原版 LidgrenServer。</summary>
    public static void HandleLidgrenInitialize(object lidgrenServerObj)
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

    /// <summary>防止 DedicatedServer.Tick 在创世/过夜/存盘/活动/切场/就绪检查期间误暂停，并维持手动暂停。</summary>
    public static void HandleDedicatedTick()
    {
        if (Game1.netWorldState?.Value == null)
        {
            return;
        }
        var pauseSnapshot = ServerRuntimeState.CapturePauseGuardSnapshot();
        if (HeadlessLifecycleGuard.ShouldForceUnpause(pauseSnapshot))
        {
            Game1.netWorldState.Value.IsPaused = false;
            return;
        }
        if (ServerRuntimeState.ManualPaused)
        {
            Game1.netWorldState.Value.IsPaused = true;
        }
    }

    /// <summary>确保 SaveGameMenu 即使跳过 Draw() 也能推进过夜存盘。</summary>
    public static void HandleSaveGameMenuUpdate(object saveGameMenuObj)
    {
        var menu = (SaveGameMenu)saveGameMenuObj;
        if (!menu.hasDrawn)
        {
            menu.hasDrawn = true;
        }
    }

    /// <summary>
    /// 拦截原版 DedicatedServer.HostSleepInBed()：
    /// 1. 无论是否跳过原版方法，都必须复位 DedicatedServer.warpingSleep = false，
    ///    避免原版末尾的 warpingSleep = false 被跳过导致 IsWarping() 永久返回 true 并瘫痪 DedicatedServer.Tick()；
    /// 2. 过夜过渡期或已有 sleep 就绪框时阻止重复发起；
    /// 3. 放行前确保 Game1.player.isInBed.Value = true，避免 Game1.NewDay() 跳过 FadeScreenToBlack。
    /// </summary>
    public static bool HandleHostSleepInBed()
    {
        if (ServerRuntimeState.IsOvernightTransitionActive()
            || Game1.activeClickableMenu is ReadyCheckDialog { checkName: "sleep" })
        {
            ServerRuntimeState.SetDedicatedWarpingSleep(false);
            return false;
        }
        if (Game1.player != null)
        {
            Game1.player.isInBed.Value = true;
        }
        // 若主机存在非 sleep 阻塞菜单（如残留 DialogueBox），先安全关闭以免干扰睡眠检查框
        if (Game1.activeClickableMenu != null
            && Game1.activeClickableMenu is not SaveGameMenu
            && Game1.activeClickableMenu is not ReadyCheckDialog)
        {
            Game1.exitActiveMenu();
        }
        return true;
    }

    /// <summary>白名单入服拦截（管理员始终放行）。</summary>
    public static bool HandleCheckFarmhandRequest(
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

    /// <summary>
    /// 拦截聊天消息以执行 `!` 指令；仅吞掉 `!` 指令与已知 `/` 指令，普通聊天或第三方 Mod 指令保持放行。
    /// </summary>
    public static bool HandleProcessIncomingMessage(object messageObj)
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
            var language = message.Reader.ReadEnum<LocalizedContentManager.LanguageCode>();
            string text = message.Reader.ReadString();

            // 记录客户端语言：后续回复必须使用同一语言，否则中文会被英文点阵字体渲染成方框。
            if (message.SourceFarmer != null)
            {
                ServerRuntimeState.RememberPlayerLanguage(message.SourceFarmer.UniqueMultiplayerID, language);
            }

            var trimmed = text?.Trim() ?? string.Empty;
            if (CommandParser.TryExtractChatCommand(text, out var cmd))
            {
                bool isBang = trimmed.StartsWith("!", StringComparison.Ordinal);
                bool isKnownVerb = CommandParser.IsPublicVerb(cmd.Verb) || CommandParser.IsAdminVerb(cmd.Verb);
                if (isBang || isKnownVerb)
                {
                    CommandExecutor.ExecuteFromPlayer(message.SourceFarmer, cmd);
                    return false; // 吞掉指令消息，避免向全员广播或触发原版异常
                }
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

    /// <summary>玩家入服介绍完成后记录日志并下发欢迎语。</summary>
    public static void HandleSendServerIntroduction(long peer)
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

        var chat = new ChatReply(farmer, isConsole: false);
        chat.Send(new ChatBlock()
            .Line(chat.T($"欢迎，{farmer.Name}！", $"Welcome, {farmer.Name}!"))
            .Item(chat.T("你的 ID", "your ID"), farmer.UniqueMultiplayerID.ToString(),
                  chat.T(isAdmin ? "管理员" : "成员", isAdmin ? "admin" : "member"))
            .Item(chat.T("输入 !help 查看服务器指令", "type !help for the command list")));
    }

    /// <summary>记录游戏退出事件。</summary>
    public static void HandleExitEvent()
    {
        ServerRuntimeState.LogInfo("收到 exitEvent。");
    }
}
