using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewHeadlessServer.Core;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Menus;

namespace StardewHeadlessServer;

/// <summary>
/// 统一执行游戏内 `!` 聊天指令与服务器终端控制台指令（均在游戏主线程运行）。
/// </summary>
public static class CommandExecutor
{
    private static readonly string[] CabinSkins =
    {
        "Plank Cabin",
        "Log Cabin",
        "Stone Cabin",
        "Trailer Cabin",
        "Neighbor Cabin",
        "Rustic Cabin",
        "Beach Cabin"
    };

    private static readonly string[] ConsoleVerbs =
    {
        "status",
        "who",
        "whoami",
        "time",
        "mods",
        "pause",
        "resume",
        "settime",
        "sleep",
        "save",
        "backup",
        "backups",
        "buildcabin",
        "upgradehouse",
        "money",
        "kick",
        "ban",
        "bans",
        "unban",
        "whitelist",
        "admin",
        "stop"
    };

    /// <summary>返回供 SMAPI 控制台注册的全部指令名清单。</summary>
    public static IReadOnlyList<string> GetSupportedConsoleVerbs() => ConsoleVerbs;

    /// <summary>执行来自在线玩家的聊天指令（执行严格管理员鉴权）。</summary>
    public static void ExecuteFromPlayer(Farmer? sender, ParsedCommand cmd)
    {
        if (sender == null)
        {
            return;
        }
        var isAdmin = ServerRuntimeState.Admins.IsAdmin(sender.UniqueMultiplayerID, sender.Name);
        ServerRuntimeState.LogInfo(
            $"[CMD] player={sender.Name}({sender.UniqueMultiplayerID}) admin={isAdmin} cmd=!{cmd.Verb} {string.Join(' ', cmd.Args)}".TrimEnd());
        Execute(sender, isAdmin, isConsole: false, cmd);
    }

    /// <summary>执行来自服务器终端控制台的指令（始终拥有管理员权限）。</summary>
    public static void ExecuteFromConsole(ParsedCommand cmd)
    {
        ServerRuntimeState.LogInfo($"[CONSOLE] {cmd.Verb} {string.Join(' ', cmd.Args)}".TrimEnd());
        Execute(sender: null, isAdmin: true, isConsole: true, cmd);
    }

    private static void Execute(Farmer? sender, bool isAdmin, bool isConsole, ParsedCommand cmd)
    {
        void Reply(string message)
        {
            if (sender != null)
            {
                SendPrivateReply(sender.UniqueMultiplayerID, message);
            }
            if (isConsole || ServerRuntimeState.Config.Verbose)
            {
                ServerRuntimeState.LogInfo($"[REPLY] {message}");
            }
        }

        void Deny()
        {
            var uid = sender?.UniqueMultiplayerID ?? 0;
            Reply($"Permission denied: ID {uid} is not an admin. Add {uid} to server.json (admins.ids) or run 'admin add {uid}' in server console.");
        }

        int maxCabins = ServerRuntimeState.GetMaxCabinsLimit();

        switch (cmd.Verb)
        {
            case "help":
                if (isAdmin)
                {
                    Reply("Public: !whoami, !who, !time, !status, !mods, !help | Admin: !pause, !resume, !settime <600..2600>, !sleep, !save, !backup, !backups, !buildcabin [n], !upgradehouse [1..3], !money <val>, !kick, !ban, !unban, !bans, !whitelist, !admin, !stop");
                }
                else
                {
                    Reply("Commands: !whoami, !who, !time, !status, !mods, !help (Admin only: !pause, !resume, !settime, !sleep, !save, !backup, !buildcabin, !upgradehouse, !kick, !ban, !unban, !whitelist, !money, !admin)");
                }
                return;

            case "mods":
            {
                var provider = ServerRuntimeState.LoadedModsProvider;
                if (provider == null)
                {
                    Reply("Running in vanilla headless mode (SMAPI disabled; set mods.enabled=true to load mods).");
                    return;
                }
                var mods = provider();
                if (mods.Count == 0)
                {
                    Reply("SMAPI active — Loaded mods (0): none");
                    return;
                }
                Reply($"Loaded mods ({mods.Count}): {string.Join(", ", mods)}");
                return;
            }

            case "whoami":
                if (sender == null)
                {
                    Reply("Console (virtual host / full admin).");
                    return;
                }
                Reply(
                    $"Name={sender.Name}, ID={sender.UniqueMultiplayerID}, Role={(isAdmin ? "ADMIN" : "PLAYER")}, Loc={sender.currentLocation?.NameOrUniqueName ?? "?"}, Money={Game1.player.Money}g");
                return;

            case "who":
            {
                var players = GetRealOnlineFarmers();
                if (players.Count == 0)
                {
                    Reply("Online (0): none");
                    return;
                }
                var parts = players.Select(f =>
                {
                    var role = ServerRuntimeState.Admins.IsAdmin(f.UniqueMultiplayerID, f.Name) ? "[ADMIN]" : "";
                    var name = string.IsNullOrWhiteSpace(f.Name) ? $"Farmer_{f.UniqueMultiplayerID}" : f.Name;
                    return $"{name}({f.UniqueMultiplayerID}){role}@{f.currentLocation?.NameOrUniqueName ?? "?"}";
                });
                Reply($"Online ({players.Count}): {string.Join(", ", parts)}");
                return;
            }

            case "time":
            {
                var pauseLabel = ServerRuntimeState.ManualPaused
                    ? " [PAUSED:manual]"
                    : (Game1.netWorldState.Value.IsPaused ? " [PAUSED:auto]" : "");
                Reply(
                    $"Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth}, {Game1.timeOfDay / 100:00}:{Game1.timeOfDay % 100:00}, Online={GetRealOnlineFarmers().Count}{pauseLabel}");
                return;
            }

            case "status":
            {
                var uptime = DateTime.UtcNow - ServerRuntimeState.StartedAtUtc;
                var online = GetRealOnlineFarmers().Count;
                var cabins = SaveHelper.CountCabins();
                var houseLv = Game1.MasterPlayer?.HouseUpgradeLevel ?? 0;
                var backups = BackupManager.ListBackups(
                    ServerRuntimeState.GetBackupsDirectory(),
                    ServerRuntimeState.GetCurrentSaveFolderLabel() + "_").Count;
                var bans = Game1.bannedUsers?.Count ?? 0;
                var weather = Game1.netWorldState?.Value?.GetWeatherForLocation("Default")?.Weather ?? "Sun";
                var wl = ServerRuntimeState.Whitelist.Enabled ? "ON" : "OFF";
                var mode = ServerRuntimeState.IsSmapiMode
                    ? $"SMAPI(mods={ServerRuntimeState.LoadedModsProvider?.Invoke().Count ?? 0})"
                    : "Vanilla";
                Reply(
                    $"Mode={mode} | Up={(int)uptime.TotalHours}h{uptime.Minutes:00}m | Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth} {Game1.timeOfDay / 100:00}:{Game1.timeOfDay % 100:00} ({weather}) | Online={online}/{ServerRuntimeState.Config.MaxPlayers} | Cabins={cabins}/{maxCabins} | HouseLv={houseLv} | Backups={backups} | Whitelist={wl} | Bans={bans}");
                return;
            }

            case "pause":
                if (!isAdmin) { Deny(); return; }
                ServerRuntimeState.ManualPaused = true;
                Game1.netWorldState.Value.IsPaused = true;
                ServerRuntimeState.MultiplayerInstance.globalChatInfoMessage("Paused");
                Reply("World paused (manual).");
                return;

            case "resume":
                if (!isAdmin) { Deny(); return; }
                ServerRuntimeState.ManualPaused = false;
                if (GetRealOnlineFarmers().Count > 0)
                {
                    Game1.netWorldState.Value.IsPaused = false;
                }
                ServerRuntimeState.MultiplayerInstance.globalChatInfoMessage("Resumed");
                Reply("World resumed.");
                return;

            case "settime":
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1 || !CommandParser.TryParseTimeOfDay(cmd.Args[0], out var newTime))
                {
                    Reply("Usage: !settime <600..2600, step 10, HHMM>");
                    return;
                }
                Game1.timeOfDay = newTime;
                Game1.gameTimeInterval = 0;
                Game1.netWorldState.Value.UpdateFromGame1();
                Reply($"Time set to {newTime / 100:00}:{newTime % 100:00}.");
                return;

            case "sleep":
                if (!isAdmin) { Deny(); return; }
                TriggerSleep(Reply);
                return;

            case "save":
                if (!isAdmin) { Deny(); return; }
                if (SaveHelper.SaveNowBlocking(out var saveErr))
                {
                    Reply($"World saved ({ServerRuntimeState.GetCurrentSaveFolderLabel()}).");
                }
                else
                {
                    Reply($"Save failed: {saveErr}");
                }
                return;

            case "backup":
            {
                if (!isAdmin) { Deny(); return; }
                if (!Game1.newDay && !Game1.showingEndOfNightStuff && !SaveHelper.SaveNowBlocking(out var preSaveErr))
                {
                    Reply($"Save before backup failed: {preSaveErr}");
                    return;
                }
                var tag = $"manual_Y{Game1.year}_{Game1.currentSeason}_D{Game1.dayOfMonth}";
                if (SaveHelper.TryCreateBackup(tag, out var backupRes, out var backupErr) && backupRes != null)
                {
                    Reply($"Backup created: {backupRes.Backup.FileName} ({backupRes.Backup.SizeBytes / 1024.0:F1} KB), kept={backupRes.TotalKept}.");
                }
                else
                {
                    Reply($"Backup failed: {backupErr}");
                }
                return;
            }

            case "backups":
            {
                if (!isAdmin) { Deny(); return; }
                var list = BackupManager.ListBackups(
                    ServerRuntimeState.GetBackupsDirectory(),
                    ServerRuntimeState.GetCurrentSaveFolderLabel() + "_");
                if (list.Count == 0)
                {
                    Reply("Backups (0): none");
                    return;
                }
                var top = list.Take(5).Select(b => $"{b.FileName} ({b.SizeBytes / 1024.0:F0}KB)");
                Reply($"Backups ({list.Count}, latest {Math.Min(5, list.Count)}): {string.Join(", ", top)}");
                return;
            }

            case "buildcabin":
            {
                if (!isAdmin) { Deny(); return; }
                int count = 1;
                if (cmd.Args.Length > 0 && (!int.TryParse(cmd.Args[0], out count) || count is < 1 or > 16))
                {
                    Reply("Usage: !buildcabin [1..16]");
                    return;
                }
                int built = BuildAdditionalCabins(count);
                int total = SaveHelper.CountCabins();
                Reply(built > 0
                    ? $"Built {built} cabin(s). Total cabins: {total}/{maxCabins}."
                    : $"No new cabins built (total: {total}/{maxCabins}, no free slot or max reached).");
                return;
            }

            case "upgradehouse":
            {
                if (!isAdmin) { Deny(); return; }
                ExecuteUpgradeHouse(cmd.Args, Reply);
                return;
            }

            case "money":
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1 || !int.TryParse(cmd.Args[0], out var amount) || amount < 0)
                {
                    Reply("Usage: !money <amount>=0");
                    return;
                }
                Game1.player.Money = amount;
                Reply($"Money set to {amount}g.");
                return;

            case "kick":
            {
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1)
                {
                    Reply("Usage: !kick <farmer_id|name>");
                    return;
                }
                var target = FindOnlineTarget(cmd.Args[0]);
                if (target == null)
                {
                    Reply($"Player '{cmd.Args[0]}' not found online.");
                    return;
                }
                if (sender != null && target.UniqueMultiplayerID == sender.UniqueMultiplayerID)
                {
                    Reply("Cannot kick yourself.");
                    return;
                }
                Game1.server?.kick(target.UniqueMultiplayerID);
                Reply($"Kicked {target.Name} ({target.UniqueMultiplayerID}).");
                return;
            }

            case "ban":
            {
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1)
                {
                    Reply("Usage: !ban <farmer_id|name>");
                    return;
                }
                var target = FindOnlineTarget(cmd.Args[0]);
                if (target == null)
                {
                    Reply($"Player '{cmd.Args[0]}' not found online.");
                    return;
                }
                if (sender != null && target.UniqueMultiplayerID == sender.UniqueMultiplayerID)
                {
                    Reply("Cannot ban yourself.");
                    return;
                }
                var bannedUser = Game1.server?.ban(target.UniqueMultiplayerID);
                Reply(bannedUser != null
                    ? $"Banned {target.Name} ({target.UniqueMultiplayerID}, user={bannedUser})."
                    : $"Kicked {target.Name} (no external userId to ban).");
                return;
            }

            case "bans":
            {
                if (!isAdmin) { Deny(); return; }
                if (Game1.bannedUsers == null || Game1.bannedUsers.Count == 0)
                {
                    Reply("Banned users (0): none");
                    return;
                }
                var entries = Game1.bannedUsers.Select(kv => string.IsNullOrWhiteSpace(kv.Value) ? kv.Key : $"{kv.Value}({kv.Key})");
                Reply($"Banned users ({Game1.bannedUsers.Count}): {string.Join(", ", entries)}");
                return;
            }

            case "unban":
            {
                if (!isAdmin) { Deny(); return; }
                ExecuteUnban(cmd.Args, Reply);
                return;
            }

            case "whitelist":
                if (!isAdmin) { Deny(); return; }
                ExecuteWhitelistSubcommand(cmd.Args, Reply);
                return;

            case "admin":
                if (!isAdmin) { Deny(); return; }
                ExecuteAdminSubcommand(cmd.Args, Reply);
                return;

            case "stop":
                if (!isAdmin) { Deny(); return; }
                Reply("Server shutting down (saving first)...");
                ServerRuntimeState.ShutdownRequested = true;
                return;

            default:
                Reply($"Unknown command '!{cmd.Verb}'. Use !help for command list.");
                return;
        }
    }

    private static void ExecuteAdminSubcommand(string[] args, Action<string> reply)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        switch (sub)
        {
            case "list":
            {
                var ids = ServerRuntimeState.Admins.GetAdminIds();
                var names = ServerRuntimeState.Admins.GetAdminNames();
                reply($"Admins IDs=[{string.Join(", ", ids)}] Names=[{string.Join(", ", names)}]");
                return;
            }
            case "add":
                if (args.Length < 2 || !long.TryParse(args[1], out var addId))
                {
                    reply("Usage: !admin add <farmer_id>");
                    return;
                }
                reply(ServerRuntimeState.Admins.AddId(addId)
                    ? $"Added admin ID {addId}."
                    : $"ID {addId} is already an admin.");
                return;
            case "remove":
                if (args.Length < 2 || !long.TryParse(args[1], out var remId))
                {
                    reply("Usage: !admin remove <farmer_id>");
                    return;
                }
                reply(ServerRuntimeState.Admins.RemoveId(remId)
                    ? $"Removed admin ID {remId}."
                    : $"ID {remId} was not an admin.");
                return;
            case "addname":
                if (args.Length < 2)
                {
                    reply("Usage: !admin addname <farmer_name>");
                    return;
                }
                var addName = string.Join(' ', args.Skip(1));
                reply(ServerRuntimeState.Admins.AddName(addName)
                    ? $"Added admin name '{addName}'."
                    : $"Name '{addName}' is already in admin list.");
                return;
            case "removename":
                if (args.Length < 2)
                {
                    reply("Usage: !admin removename <farmer_name>");
                    return;
                }
                var remName = string.Join(' ', args.Skip(1));
                reply(ServerRuntimeState.Admins.RemoveName(remName)
                    ? $"Removed admin name '{remName}'."
                    : $"Name '{remName}' was not in admin list.");
                return;
            default:
                reply("Usage: !admin <list|add <id>|remove <id>|addname <name>|removename <name>>");
                return;
        }
    }

    private static void ExecuteUnban(string[] args, Action<string> reply)
    {
        if (args.Length < 1)
        {
            reply("Usage: !unban <userId|name|all>");
            return;
        }
        if (Game1.bannedUsers == null || Game1.bannedUsers.Count == 0)
        {
            reply("No users are currently banned.");
            return;
        }
        var target = string.Join(' ', args).Trim();
        if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            int count = Game1.bannedUsers.Count;
            Game1.bannedUsers.Clear();
            reply($"Cleared all {count} banned user(s).");
            return;
        }
        if (Game1.bannedUsers.Remove(target))
        {
            reply($"Unbanned userId '{target}'.");
            return;
        }
        var matchedKeys = Game1.bannedUsers
            .Where(kv => string.Equals(kv.Value, target, StringComparison.OrdinalIgnoreCase)
                || kv.Key.Equals(target, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();
        if (matchedKeys.Count == 0)
        {
            reply($"No banned user matched '{target}'. Use !bans to inspect.");
            return;
        }
        foreach (var key in matchedKeys)
        {
            Game1.bannedUsers.Remove(key);
        }
        reply($"Unbanned {matchedKeys.Count} entry(ies): {string.Join(", ", matchedKeys)}.");
    }

    private static void ExecuteWhitelistSubcommand(string[] args, Action<string> reply)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        var wl = ServerRuntimeState.Whitelist;
        switch (sub)
        {
            case "status":
            case "list":
                reply($"Whitelist={(wl.Enabled ? "ON" : "OFF")} IDs=[{string.Join(", ", wl.GetAllowedIds())}] Names=[{string.Join(", ", wl.GetAllowedNames())}] (admins always allowed)");
                return;
            case "on":
            case "enable":
                wl.SetEnabled(true);
                reply("Whitelist enabled (only admins and whitelisted players can join).");
                return;
            case "off":
            case "disable":
                wl.SetEnabled(false);
                reply("Whitelist disabled (server open to all non-banned players).");
                return;
            case "add":
                if (args.Length < 2 || !long.TryParse(args[1], out var addId))
                {
                    reply("Usage: !whitelist add <farmer_id>");
                    return;
                }
                reply(wl.AddId(addId) ? $"Added ID {addId} to whitelist." : $"ID {addId} is already whitelisted.");
                return;
            case "remove":
                if (args.Length < 2 || !long.TryParse(args[1], out var remId))
                {
                    reply("Usage: !whitelist remove <farmer_id>");
                    return;
                }
                reply(wl.RemoveId(remId) ? $"Removed ID {remId} from whitelist." : $"ID {remId} was not whitelisted.");
                return;
            case "addname":
                if (args.Length < 2)
                {
                    reply("Usage: !whitelist addname <farmer_name>");
                    return;
                }
                var addName = string.Join(' ', args.Skip(1));
                reply(wl.AddName(addName) ? $"Added name '{addName}' to whitelist." : $"Name '{addName}' is already whitelisted.");
                return;
            case "removename":
                if (args.Length < 2)
                {
                    reply("Usage: !whitelist removename <farmer_name>");
                    return;
                }
                var remName = string.Join(' ', args.Skip(1));
                reply(wl.RemoveName(remName) ? $"Removed name '{remName}' from whitelist." : $"Name '{remName}' was not whitelisted.");
                return;
            default:
                reply("Usage: !whitelist <status|on|off|list|add <id>|remove <id>|addname <name>|removename <name>>");
                return;
        }
    }

    private static void ExecuteUpgradeHouse(string[] args, Action<string> reply)
    {
        var host = Game1.MasterPlayer;
        var home = host != null ? Utility.getHomeOfFarmer(host) : null;
        if (host == null || home == null)
        {
            reply("Host FarmHouse is not ready.");
            return;
        }
        int current = host.HouseUpgradeLevel;
        int target = current + 1;
        if (args.Length > 0 && (!int.TryParse(args[0], out target) || target is < 1 or > 3))
        {
            reply("Usage: !upgradehouse [1..3] (1=Kitchen, 2=Nursery, 3=Cellar)");
            return;
        }
        if (target <= current)
        {
            reply($"Main FarmHouse is already level {current} (max 3).");
            return;
        }
        if (target > 3)
        {
            reply("Main FarmHouse is already at max level 3 (Cellar unlocked).");
            return;
        }
        try
        {
            for (int next = current + 1; next <= target; next++)
            {
                home.moveObjectsForHouseUpgrade(next);
                host.houseUpgradeLevel.Value = next;
                host.daysUntilHouseUpgrade.Value = -1;
                home.setMapForUpgradeLevel(next);
                if (next >= 3)
                {
                    Game1.updateCellarAssignments();
                }
            }
            Game1.stats.checkForBuildingUpgradeAchievements();
            ServerRuntimeState.LogInfo($"[HOUSE] 主农舍已升级: Lv.{current} -> Lv.{target}");
            BroadcastChat($"Main FarmHouse upgraded to level {target}!");
            reply($"Upgraded main FarmHouse from level {current} to level {target}.");
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogError($"[HOUSE] 升级主农舍失败: {ex}");
            reply($"Failed to upgrade FarmHouse: {ex.Message}");
        }
    }

    private static void TriggerSleep(Action<string> reply)
    {
        if (Game1.newDay)
        {
            reply("Already transitioning to the next day.");
            return;
        }

        ServerRuntimeState.ManualPaused = false;
        Game1.netWorldState.Value.IsPaused = false;

        int sleepReady = Game1.netReady.GetNumberReady("sleep");
        int sleepRequired = Game1.netReady.GetNumberRequired("sleep");
        if (sleepReady > 0 && sleepReady >= Math.Max(1, sleepRequired - 1))
        {
            if (EnsureHostReadyForSleep())
            {
                reply("Host joined sleep check — advancing to next day...");
                return;
            }
        }

        var awakeFarmers = GetRealOnlineFarmers().Where(f => !f.isInBed.Value).ToList();
        var hostSource = Game1.serverHost?.Value ?? Game1.player;
        var safeFarmHouse = Game1.getLocationFromName("FarmHouse");

        if (Game1.server != null && safeFarmHouse != null)
        {
            var farmHouseRoot = ServerRuntimeState.MultiplayerInstance.locationRoot(safeFarmHouse);
            foreach (var farmer in awakeFarmers)
            {
                bool alreadyIndoorsSafe = farmer.currentLocation is FarmHouse or IslandFarmHouse or Cellar;
                if (!alreadyIndoorsSafe)
                {
                    var locBytes = ServerRuntimeState.MultiplayerInstance.writeObjectFullBytes(
                        farmHouseRoot,
                        farmer.UniqueMultiplayerID);
                    Game1.server.sendMessage(farmer.UniqueMultiplayerID, 3, hostSource, true, locBytes);
                }
            }
        }

        Game1.timeOfDay = 2600;
        Game1.gameTimeInterval = 0;
        Game1.netWorldState.Value.UpdateFromGame1();
        ServerRuntimeState.ForcedSleepPending = true;
        Game1.performTenMinuteClockUpdate();

        ServerRuntimeState.MultiplayerInstance.broadcastWorldStateDeltas();
        Game1.server?.sendMessages();

        int warpedCount = 0;
        if (Game1.server != null)
        {
            foreach (var farmer in awakeFarmers)
            {
                var home = Utility.getHomeOfFarmer(farmer) ?? Utility.getHomeOfFarmer(Game1.player);
                if (home == null)
                {
                    continue;
                }
                Point bedSpot = home.GetPlayerBedSpot();
                bool hasBed = home.GetPlayerBed() != null;
                Game1.server.sendMessage(
                    farmer.UniqueMultiplayerID,
                    29,
                    hostSource,
                    home.NameOrUniqueName,
                    bedSpot.X,
                    bedSpot.Y,
                    hasBed);
                warpedCount++;
                ServerRuntimeState.LogInfo(
                    $"[SLEEP] 已强制传送玩家 {farmer.Name}({farmer.UniqueMultiplayerID}) 回小屋 {home.NameOrUniqueName} ({bedSpot.X},{bedSpot.Y}) 准备过夜");
            }
        }

        EnsureHostReadyForSleep();
        BroadcastChat("Admin triggered sleep — warping everyone back to their cabins for the night...");
        reply(warpedCount > 0
            ? $"Warped {warpedCount} player(s) to their cabins and started overnight sleep."
            : "Triggered overnight sleep.");
    }

    /// <summary>让虚拟主机在 sleep 就绪检查中立即就绪，防止玩家晕倒或上床后卡在“正在等待其他玩家”。</summary>
    public static bool EnsureHostReadyForSleep()
    {
        if (Game1.newDay
            || Game1.showingEndOfNightStuff
            || Game1.netReady == null
            || Game1.player == null
            || Game1.activeClickableMenu is ReadyCheckDialog { checkName: "sleep" }
            || Game1.activeClickableMenu is SaveGameMenu)
        {
            return false;
        }

        bool acted = false;
        if (!Game1.netReady.IsReady("sleep"))
        {
            try
            {
                var hostHome = Utility.getHomeOfFarmer(Game1.player);
                if (hostHome != null)
                {
                    Game1.currentLocation = hostHome;
                    Game1.player.currentLocation = hostHome;
                    Game1.player.Position = Utility.PointToVector2(hostHome.GetPlayerBedSpot()) * 64f;
                    Game1.player.isInBed.Value = true;
                    hostHome.answerDialogueAction("Sleep_Yes", null);
                    acted = true;
                }
            }
            catch (Exception ex)
            {
                ServerRuntimeState.LogWarn($"虚拟主机触发 Sleep_Yes 告警: {ex.Message}");
            }

            if (Game1.activeClickableMenu is not ReadyCheckDialog { checkName: "sleep" })
            {
                Game1.netReady.SetLocalReady("sleep", true);
                acted = true;
            }
        }

        if (acted)
        {
            ServerRuntimeState.LogInfo(
                $"[SLEEP] 虚拟主机已上床等待 (ready={Game1.netReady.GetNumberReady("sleep")}/{Game1.netReady.GetNumberRequired("sleep")}, menu={Game1.activeClickableMenu?.GetType().Name ?? "null"})");
        }
        return acted;
    }

    /// <summary>确保农场至少拥有指定数量的小屋。</summary>
    public static void EnsureCabins(int desiredCount)
    {
        int maxCabins = ServerRuntimeState.GetMaxCabinsLimit();
        int current = SaveHelper.CountCabins();
        int missing = Math.Min(maxCabins, desiredCount) - current;
        if (missing > 0)
        {
            int built = BuildAdditionalCabins(missing);
            ServerRuntimeState.LogInfo($"自动补建联机小屋: 现有={current}, 目标={desiredCount}, 本次建成={built}");
        }
    }

    /// <summary>在农场安全空地上立即建成若干间联机小屋（无需等待罗宾施工）。</summary>
    public static int BuildAdditionalCabins(int count)
    {
        var farm = Game1.getFarm();
        if (farm == null)
        {
            return 0;
        }

        int maxCabins = ServerRuntimeState.GetMaxCabinsLimit();
        int existing = SaveHelper.CountCabins();
        int canBuild = Math.Min(count, Math.Max(0, maxCabins - existing));
        if (canBuild <= 0)
        {
            return 0;
        }

        int built = 0;
        for (int i = 0; i < canBuild; i++)
        {
            var spot = FindFreeCabinTile(farm);
            if (!spot.HasValue)
            {
                ServerRuntimeState.LogWarn($"未找到可用于建造联机小屋的空闲地块（当前小屋数={existing + built}/{maxCabins}）。");
                break;
            }
            var tile = spot.Value;
            farm.removeObjectsAndSpawned((int)tile.X, (int)tile.Y, 5, 3);
            farm.removeObjectsAndSpawned((int)tile.X + 2, (int)tile.Y + 3, 1, 1);
            farm.terrainFeatures.Remove(new Vector2(tile.X + 2, tile.Y + 3));

            var cabin = new Building("Cabin", tile);
            cabin.magical.Value = true;
            cabin.skinId.Value = CabinSkins[(existing + built) % CabinSkins.Length];
            cabin.daysOfConstructionLeft.Value = 0;
            cabin.load();
            if (farm.buildStructure(cabin, tile, Game1.player, skipSafetyChecks: true))
            {
                cabin.removeOverlappingBushes(farm);
                if (cabin.GetIndoors() is Cabin cabinIndoors && !cabinIndoors.HasOwner)
                {
                    cabinIndoors.CreateFarmhand();
                }
                built++;
                ServerRuntimeState.LogInfo($"已新建联机小屋 #{existing + built}: tile=({tile.X},{tile.Y}), skin={cabin.skinId.Value}");
            }
            else
            {
                ServerRuntimeState.LogWarn($"buildStructure 返回 false：tile=({tile.X},{tile.Y})，停止继续建造小屋。");
                break;
            }
        }
        return built;
    }

    private static Vector2? FindFreeCabinTile(Farm farm)
    {
        var preferred = new Vector2[]
        {
            new(50, 14),
            new(42, 14),
            new(35, 14),
            new(35, 22),
            new(38, 32),
            new(45, 32),
            new(65, 32),
            new(23, 31),
            new(17, 10),
            new(17, 48)
        };
        foreach (var tile in preferred)
        {
            if (CanPlaceCabinAt(farm, tile))
            {
                return tile;
            }
        }

        for (int y = 14; y <= 52; y += 5)
        {
            for (int x = 12; x <= 64; x += 6)
            {
                var tile = new Vector2(x, y);
                if (CanPlaceCabinAt(farm, tile))
                {
                    return tile;
                }
            }
        }
        return null;
    }

    private static bool CanPlaceCabinAt(Farm farm, Vector2 tile)
    {
        var buildableRect = farm.GetBuildableRectangle();
        var buildingsLayer = farm.map?.GetLayer("Buildings");
        for (int dx = 0; dx < 5; dx++)
        {
            for (int dy = 0; dy < 3; dy++)
            {
                int tx = (int)tile.X + dx;
                int ty = (int)tile.Y + dy;
                var pos = new Vector2(tx, ty);
                if (!farm.isTileOnMap(pos) || farm.isWaterTile(tx, ty))
                {
                    return false;
                }
                if (buildableRect != Rectangle.Empty && !buildableRect.Contains(tx, ty))
                {
                    return false;
                }
                if (farm.getBuildingAt(pos) != null)
                {
                    return false;
                }
                if (buildingsLayer != null && buildingsLayer.Tiles[tx, ty] != null)
                {
                    return false;
                }
                string buildableProp = farm.doesTileHavePropertyNoNull(tx, ty, "Buildable", "Back");
                bool isExplicitlyBuildable = buildableProp.Equals("t", StringComparison.OrdinalIgnoreCase)
                    || buildableProp.Equals("true", StringComparison.OrdinalIgnoreCase);
                bool isBlocked = buildableProp.Equals("f", StringComparison.OrdinalIgnoreCase);
                bool isDiggable = farm.doesTileHaveProperty(tx, ty, "Diggable", "Back") != null;
                if (isBlocked || (!isExplicitlyBuildable && !isDiggable))
                {
                    return false;
                }
                if (farm.IsTileOccupiedBy(
                    pos,
                    CollisionMask.Buildings
                    | CollisionMask.Furniture
                    | CollisionMask.Farmers
                    | CollisionMask.Characters
                    | CollisionMask.LocationSpecific))
                {
                    return false;
                }
                if (farm.resourceClumps.Any(rc => rc.occupiesTile(tx, ty)))
                {
                    return false;
                }
                if (farm.GetHoeDirtAtTile(pos)?.crop != null)
                {
                    return false;
                }
                if (farm.objects.TryGetValue(pos, out var obj)
                    && !(obj.IsWeeds() || obj.IsTwig() || obj.IsBreakableStone()))
                {
                    return false;
                }
            }
        }
        var doorFront = new Vector2(tile.X + 2, tile.Y + 3);
        int dfx = (int)doorFront.X;
        int dfy = (int)doorFront.Y;
        return farm.isTileOnMap(doorFront)
            && !farm.isWaterTile(dfx, dfy)
            && farm.getBuildingAt(doorFront) == null
            && (buildingsLayer == null || buildingsLayer.Tiles[dfx, dfy] == null);
    }

    /// <summary>获取所有在线真人玩家（排除虚拟专用主机）。</summary>
    public static List<Farmer> GetRealOnlineFarmers()
    {
        var result = new List<Farmer>();
        foreach (var farmer in Game1.getOnlineFarmers())
        {
            if (farmer != null
                && farmer.UniqueMultiplayerID != Game1.player?.UniqueMultiplayerID
                && !ServerRuntimeState.MultiplayerInstance.isDisconnecting(farmer))
            {
                result.Add(farmer);
            }
        }
        return result.OrderBy(f => f.UniqueMultiplayerID).ToList();
    }

    private static Farmer? FindOnlineTarget(string key)
    {
        var online = GetRealOnlineFarmers();
        if (long.TryParse(key, out var id))
        {
            return online.FirstOrDefault(f => f.UniqueMultiplayerID == id);
        }
        return online.FirstOrDefault(f =>
            string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>向指定玩家发送私聊消息（msg 10）。</summary>
    public static void SendPrivateReply(long targetFarmerId, string message)
    {
        Game1.server?.sendMessage(
            targetFarmerId,
            10,
            Game1.player,
            targetFarmerId,
            LocalizedContentManager.CurrentLanguageCode,
            message);
    }

    /// <summary>向所有在线真人玩家广播普通聊天提示（msg 10）。</summary>
    public static void BroadcastChat(string message)
    {
        foreach (var farmer in GetRealOnlineFarmers())
        {
            Game1.server?.sendMessage(
                farmer.UniqueMultiplayerID,
                10,
                Game1.player,
                Multiplayer.AllPlayers,
                LocalizedContentManager.CurrentLanguageCode,
                message);
        }
    }
}
