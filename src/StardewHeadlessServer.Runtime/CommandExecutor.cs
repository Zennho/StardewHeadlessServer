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
    /// <summary>原版农舍最高升级等级（1 厨房 / 2 婴儿房 / 3 地窖）。</summary>
    public const int MaxHouseUpgradeLevel = 3;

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
        var chat = new ChatReply(sender, isConsole);

        void Deny()
        {
            var uid = sender?.UniqueMultiplayerID ?? 0;
            chat.Send(new ChatBlock()
                .Line(chat.T("没有权限", "Permission denied"))
                .Item(chat.T("你不是管理员", "you are not an admin"), chat.T($"你的 ID {uid}", $"your ID {uid}"))
                .Item(chat.T("把该 ID 加入 server.json 的 admins.ids 即可", "add this ID to admins.ids in server.json")));
        }

        int maxCabins = ServerRuntimeState.GetMaxCabinsLimit();

        switch (cmd.Verb)
        {
            case "help":
                chat.Send(BuildHelp(chat.IsChinese, isAdmin));
                return;

            case "mods":
            {
                var provider = ServerRuntimeState.LoadedModsProvider;
                if (provider == null)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("原版无头模式", "Vanilla headless mode"))
                        .Item(chat.T("未启用 SMAPI，无第三方 Mod", "SMAPI is disabled, no third-party mods")));
                    return;
                }

                var mods = provider();
                var block = new ChatBlock().Line(chat.T($"已加载 Mod {mods.Count} 个", $"Loaded mods ({mods.Count})"));
                if (mods.Count == 0)
                {
                    block.Item(chat.T("无", "none"));
                }
                foreach (var mod in mods.Take(6))
                {
                    block.Item(ChatText.ShortMod(mod));
                }
                if (mods.Count > 6)
                {
                    block.Item(chat.T($"另有 {mods.Count - 6} 个", $"{mods.Count - 6} more"));
                }
                chat.Send(block);
                return;
            }

            case "whoami":
            {
                if (sender == null)
                {
                    chat.Say("控制台（虚拟主机 / 全部权限）", "Console (virtual host / full admin).");
                    return;
                }

                chat.Send(new ChatBlock()
                    .Line(chat.T("你的信息", "Your info"))
                    .Item(chat.T("名称", "name"), sender.Name, chat.T("身份", "role"), chat.T(isAdmin ? "管理员" : "成员", isAdmin ? "admin" : "member"))
                    .Item("ID", sender.UniqueMultiplayerID.ToString(), chat.T("金币", "gold") + $" {sender.Money}g")
                    .Item(chat.T("位置", "location"), GameText.Location(sender.currentLocation, chat.IsChinese)));
                return;
            }

            case "who":
            {
                var players = GetRealOnlineFarmers();
                var block = new ChatBlock().Line(chat.T(
                    $"在线玩家 {players.Count}/{ServerRuntimeState.Config.MaxPlayers}",
                    $"Online {players.Count}/{ServerRuntimeState.Config.MaxPlayers}"));
                if (players.Count == 0)
                {
                    block.Item(chat.T("暂无其他玩家在线", "no other players online"));
                }
                foreach (var farmer in players.Take(ChatReply.MaxItemsPerBlock))
                {
                    block.Item(GameText.PlayerLine(farmer, chat.IsChinese));
                }
                if (players.Count > ChatReply.MaxItemsPerBlock)
                {
                    var rest = players.Count - ChatReply.MaxItemsPerBlock;
                    block.Item(chat.T($"另有 {rest} 人未显示", $"{rest} more not shown"));
                }
                chat.Send(block);
                return;
            }

            case "time":
            {
                var online = GetRealOnlineFarmers().Count;
                var state = ServerRuntimeState.ManualPaused
                    ? chat.T("手动暂停", "paused (manual)")
                    : Game1.netWorldState.Value.IsPaused
                        ? chat.T("自动暂停", "paused (auto)")
                        : chat.T("运行中", "running");
                chat.Send(new ChatBlock()
                    .Line($"{GameText.Date(chat.IsChinese)} | {ChatText.Clock(Game1.timeOfDay)}")
                    .Item(state, chat.T($"在线 {online} 人", $"online {online}")));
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
                var whitelist = ServerRuntimeState.Whitelist.Enabled ? chat.T("开", "on") : chat.T("关", "off");
                var mods = ServerRuntimeState.LoadedModsProvider?.Invoke().Count;
                var mode = ServerRuntimeState.IsSmapiMode
                    ? (mods.HasValue ? $"SMAPI / {mods.Value} Mod" : "SMAPI")
                    : chat.T("原版", "vanilla");

                var statusBlock = new ChatBlock()
                    .Line(chat.T("服务器状态", "Server status"))
                    .Item(chat.T("模式", "mode"), mode)
                    .Item(chat.T("在线", "online") + $" {online}/{ServerRuntimeState.Config.MaxPlayers}",
                          chat.T("小屋", "cabins") + $" {cabins}/{maxCabins}",
                          chat.T("主屋", "house") + $" Lv.{houseLv}")
                    .Item(GameText.Date(chat.IsChinese), ChatText.Clock(Game1.timeOfDay), ChatText.Weather(weather, chat.IsChinese))
                    .Item(chat.T("运行", "up") + " " + ChatText.Uptime(uptime, chat.IsChinese),
                          chat.T("备份", "backups") + $" {backups}")
                    .Item(chat.T("白名单", "whitelist") + " " + whitelist,
                          chat.T("封禁", "banned") + $" {bans}");
                if (isAdmin
                    && ServerRuntimeState.LatestUpdateResult is { Status: UpdateCheckStatus.UpdateAvailable, LatestVersion: { } latestVer })
                {
                    statusBlock.Item(chat.T("更新", "update"), chat.T($"有新版本 v{latestVer}", $"v{latestVer} available"));
                }
                chat.Send(statusBlock);
                return;
            }

            case "pause":
                if (!isAdmin) { Deny(); return; }
                ServerRuntimeState.ManualPaused = true;
                Game1.netWorldState.Value.IsPaused = true;
                ServerRuntimeState.MultiplayerInstance.globalChatInfoMessage("Paused");
                ServerRuntimeState.LogInfo("[CMD] 世界已暂停（手动）。");
                return;

            case "resume":
                if (!isAdmin) { Deny(); return; }
                ServerRuntimeState.ManualPaused = false;
                if (GetRealOnlineFarmers().Count > 0)
                {
                    Game1.netWorldState.Value.IsPaused = false;
                }
                ServerRuntimeState.MultiplayerInstance.globalChatInfoMessage("Resumed");
                ServerRuntimeState.LogInfo("[CMD] 世界已恢复。");
                return;

            case "settime":
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1 || !CommandParser.TryParseTimeOfDay(cmd.Args[0], out var newTime))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("时间格式不对", "Invalid time"))
                        .Item(chat.T("用法 !settime 600-2600，步进 10", "usage: !settime 600-2600, step 10"))
                        .Item(chat.T("例 !settime 620 表示 06:20", "e.g. !settime 620 means 06:20")));
                    return;
                }
                Game1.timeOfDay = newTime;
                Game1.gameTimeInterval = 0;
                Game1.netWorldState.Value.UpdateFromGame1();
                chat.Send(new ChatBlock()
                    .Line(chat.T($"时间已设为 {ChatText.Clock(newTime)}", $"Time set to {ChatText.Clock(newTime)}")));
                return;

            case "sleep":
                if (!isAdmin) { Deny(); return; }
                TriggerSleep(chat);
                return;

            case "save":
                if (!isAdmin) { Deny(); return; }
                if (SaveHelper.SaveNowBlocking(out var saveErr))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("世界已保存", "World saved"))
                        .Item(chat.T("需要归档时可用 !backup", "use !backup to create an archive")));
                }
                else
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("保存失败", "Save failed"))
                        .Item(chat.IsChinese ? saveErr : null)
                        .Item(chat.T("详见服务器终端日志", "see the server console log")));
                }
                return;

            case "backup":
            {
                if (!isAdmin) { Deny(); return; }
                if (!ServerRuntimeState.IsOvernightTransitionActive() && !SaveHelper.SaveNowBlocking(out var preSaveErr))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("备份前保存失败", "Save before backup failed"))
                        .Item(chat.IsChinese ? preSaveErr : null));
                    return;
                }
                var tag = $"manual_Y{Game1.year}_{Game1.currentSeason}_D{Game1.dayOfMonth}";
                if (SaveHelper.TryCreateBackup(tag, out var backupRes, out var backupErr) && backupRes != null)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("备份完成", "Backup created"))
                        .Item(ChatText.FileSize(backupRes.Backup.SizeBytes),
                              chat.T($"保留 {backupRes.TotalKept} 份", $"kept {backupRes.TotalKept}"),
                              backupRes.Backup.CreatedUtc.ToLocalTime().ToString("MM-dd HH:mm")));
                }
                else
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("备份失败", "Backup failed"))
                        .Item(chat.IsChinese ? backupErr : null));
                }
                return;
            }

            case "backups":
            {
                if (!isAdmin) { Deny(); return; }
                var list = BackupManager.ListBackups(
                    ServerRuntimeState.GetBackupsDirectory(),
                    ServerRuntimeState.GetCurrentSaveFolderLabel() + "_");
                var block = new ChatBlock().Line(chat.T($"备份 {list.Count} 份", $"Backups ({list.Count})"));
                if (list.Count == 0)
                {
                    block.Item(chat.T("暂无备份", "none yet"));
                }
                foreach (var backup in list.Take(3))
                {
                    block.Item(backup.CreatedUtc.ToLocalTime().ToString("MM-dd HH:mm"), ChatText.FileSize(backup.SizeBytes));
                }
                if (list.Count > 3)
                {
                    block.Item(chat.T($"另有 {list.Count - 3} 份", $"{list.Count - 3} more"));
                }
                chat.Send(block);
                return;
            }

            case "buildcabin":
            {
                if (!isAdmin) { Deny(); return; }
                int count = 1;
                if (cmd.Args.Length > 0 && (!int.TryParse(cmd.Args[0], out count) || count is < 1 or > 16))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !buildcabin 1-16", "usage: !buildcabin 1-16")));
                    return;
                }
                int built = BuildAdditionalCabins(count);
                int total = SaveHelper.CountCabins();
                chat.Send(new ChatBlock()
                    .Line(built > 0
                        ? chat.T($"已建成 {built} 间小屋", $"Built {built} cabin(s)")
                        : chat.T("没有新建小屋", "No cabins built"))
                    .Item(chat.T($"当前 {total}/{maxCabins}", $"cabins {total}/{maxCabins}"),
                          built > 0 ? null : chat.T("已达上限或没有空位", "max reached or no free slot")));
                return;
            }

            case "upgradehouse":
            {
                if (!isAdmin) { Deny(); return; }
                ExecuteUpgradeHouse(cmd.Args, chat);
                return;
            }

            case "money":
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1 || !int.TryParse(cmd.Args[0], out var amount) || amount < 0)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !money 金额（0 或正整数）", "usage: !money <amount>, 0 or more")));
                    return;
                }
                Game1.player.Money = amount;
                chat.Send(new ChatBlock().Line(chat.T($"金币已设为 {amount}g", $"Money set to {amount}g")));
                return;

            case "kick":
            {
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !kick 玩家名或 ID", "usage: !kick <name|id>")));
                    return;
                }
                var target = FindOnlineTarget(cmd.Args[0]);
                if (target == null)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("找不到该在线玩家", "Player not found online"))
                        .Item(cmd.Args[0]));
                    return;
                }
                if (sender != null && target.UniqueMultiplayerID == sender.UniqueMultiplayerID)
                {
                    chat.Say("不能踢出自己", "Cannot kick yourself.");
                    return;
                }
                Game1.server?.kick(target.UniqueMultiplayerID);
                chat.Send(new ChatBlock()
                    .Line(chat.T($"已将 {target.Name} 踢出服务器", $"Kicked {target.Name}"))
                    .Item("ID", target.UniqueMultiplayerID.ToString()));
                return;
            }

            case "ban":
            {
                if (!isAdmin) { Deny(); return; }
                if (cmd.Args.Length < 1)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !ban 玩家名或 ID", "usage: !ban <name|id>")));
                    return;
                }
                var target = FindOnlineTarget(cmd.Args[0]);
                if (target == null)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("找不到该在线玩家", "Player not found online"))
                        .Item(cmd.Args[0]));
                    return;
                }
                if (sender != null && target.UniqueMultiplayerID == sender.UniqueMultiplayerID)
                {
                    chat.Say("不能封禁自己", "Cannot ban yourself.");
                    return;
                }
                var bannedUser = Game1.server?.ban(target.UniqueMultiplayerID);
                chat.Send(new ChatBlock()
                    .Line(chat.T($"已封禁 {target.Name}", $"Banned {target.Name}"))
                    .Item("ID", target.UniqueMultiplayerID.ToString(),
                          bannedUser != null
                              ? chat.T($"账号 {bannedUser}", $"user {bannedUser}")
                              : chat.T("无外部账号，仅本次踢出", "no external userId, kicked only")));
                return;
            }

            case "bans":
            {
                if (!isAdmin) { Deny(); return; }
                if (Game1.bannedUsers == null || Game1.bannedUsers.Count == 0)
                {
                    chat.Send(new ChatBlock().Line(chat.T("封禁名单为空", "No banned users")));
                    return;
                }
                var block = new ChatBlock().Line(chat.T($"封禁名单 {Game1.bannedUsers.Count} 人", $"Banned users ({Game1.bannedUsers.Count})"));
                foreach (var entry in Game1.bannedUsers.Take(4))
                {
                    block.Item(string.IsNullOrWhiteSpace(entry.Value) ? entry.Key : entry.Value, entry.Key);
                }
                if (Game1.bannedUsers.Count > 4)
                {
                    block.Item(chat.T($"另有 {Game1.bannedUsers.Count - 4} 人", $"{Game1.bannedUsers.Count - 4} more"));
                }
                chat.Send(block);
                return;
            }

            case "unban":
            {
                if (!isAdmin) { Deny(); return; }
                ExecuteUnban(cmd.Args, chat);
                return;
            }

            case "whitelist":
                if (!isAdmin) { Deny(); return; }
                ExecuteWhitelistSubcommand(cmd.Args, chat);
                return;

            case "admin":
                if (!isAdmin) { Deny(); return; }
                ExecuteAdminSubcommand(cmd.Args, chat);
                return;

            case "stop":
                if (!isAdmin) { Deny(); return; }
                chat.Send(new ChatBlock()
                    .Line(chat.T("服务器即将关闭", "Server shutting down"))
                    .Item(chat.T("正在保存世界，请稍候", "saving the world, please wait")));
                ServerRuntimeState.ShutdownRequested = true;
                return;

            default:
                chat.Send(new ChatBlock()
                    .Line(chat.T($"未知指令 !{cmd.Verb}", $"Unknown command !{cmd.Verb}"))
                    .Item(chat.T("输入 !help 查看全部指令", "type !help for the command list")));
                return;
        }
    }

    /// <summary>构建 !help 区块（管理员额外展示管理指令）。</summary>
    private static ChatBlock BuildHelp(bool chinese, bool isAdmin)
    {
        var block = new ChatBlock()
            .Line(chinese ? "服务器指令" : "Server commands")
            .Item(chinese ? "!who 在线 | !time 时间 | !status 状态" : "!who online | !time clock | !status status")
            .Item(chinese ? "!mods 模组 | !whoami 我的信息 | !help 帮助" : "!mods mods | !whoami my info | !help help");
        if (!isAdmin)
        {
            return block;
        }
        block.Line(chinese ? "管理员指令" : "Admin commands")
            .Item("!pause !resume !settime !sleep !save")
            .Item("!backup !backups !buildcabin !upgradehouse")
            .Item("!kick !ban !unban !bans !whitelist !admin !stop");
        return block;
    }

    private static void ExecuteAdminSubcommand(string[] args, ChatReply chat)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        switch (sub)
        {
            case "list":
            {
                var ids = ServerRuntimeState.Admins.GetAdminIds();
                var names = ServerRuntimeState.Admins.GetAdminNames();
                var block = new ChatBlock().Line(chat.T(
                    $"管理员 {ids.Count} 个 ID / {names.Count} 个名称",
                    $"Admins: {ids.Count} ID(s) / {names.Count} name(s)"));
                if (ids.Count == 0 && names.Count == 0)
                {
                    block.Item(chat.T("暂无管理员", "none"));
                }
                foreach (var id in ids.Take(4))
                {
                    block.Item("ID", id.ToString());
                }
                if (ids.Count > 4)
                {
                    block.Item(chat.T($"另有 {ids.Count - 4} 个 ID", $"{ids.Count - 4} more IDs"));
                }
                foreach (var name in names.Take(4))
                {
                    block.Item(chat.T("名称", "name"), name);
                }
                if (names.Count > 4)
                {
                    block.Item(chat.T($"另有 {names.Count - 4} 个名称", $"{names.Count - 4} more names"));
                }
                chat.Send(block);
                return;
            }
            case "add":
                if (args.Length < 2 || !long.TryParse(args[1], out var addId))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !admin add 玩家ID", "usage: !admin add <farmer_id>")));
                    return;
                }
                chat.Send(new ChatBlock().Line(ServerRuntimeState.Admins.AddId(addId)
                    ? chat.T($"已添加管理员 ID {addId}", $"Added admin ID {addId}")
                    : chat.T($"ID {addId} 已经是管理员", $"ID {addId} is already an admin")));
                return;
            case "remove":
                if (args.Length < 2 || !long.TryParse(args[1], out var remId))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !admin remove 玩家ID", "usage: !admin remove <farmer_id>")));
                    return;
                }
                chat.Send(new ChatBlock().Line(ServerRuntimeState.Admins.RemoveId(remId)
                    ? chat.T($"已移除管理员 ID {remId}", $"Removed admin ID {remId}")
                    : chat.T($"ID {remId} 不在管理员列表", $"ID {remId} was not an admin")));
                return;
            case "addname":
                if (args.Length < 2)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !admin addname 玩家名", "usage: !admin addname <farmer_name>")));
                    return;
                }
                var addName = string.Join(' ', args.Skip(1));
                chat.Send(new ChatBlock().Line(ServerRuntimeState.Admins.AddName(addName)
                    ? chat.T($"已添加管理员名称 {addName}", $"Added admin name {addName}")
                    : chat.T($"名称 {addName} 已在管理员列表", $"Name {addName} is already in admin list")));
                return;
            case "removename":
                if (args.Length < 2)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !admin removename 玩家名", "usage: !admin removename <farmer_name>")));
                    return;
                }
                var remName = string.Join(' ', args.Skip(1));
                chat.Send(new ChatBlock().Line(ServerRuntimeState.Admins.RemoveName(remName)
                    ? chat.T($"已移除管理员名称 {remName}", $"Removed admin name {remName}")
                    : chat.T($"名称 {remName} 不在管理员列表", $"Name {remName} was not in admin list")));
                return;
            default:
                chat.Send(new ChatBlock()
                    .Line(chat.T("用法 !admin <list|add|remove|addname|removename>", "usage: !admin <list|add|remove|addname|removename>")));
                return;
        }
    }

    private static void ExecuteUnban(string[] args, ChatReply chat)
    {
        if (args.Length < 1)
        {
            chat.Send(new ChatBlock()
                .Line(chat.T("参数不对", "Invalid arguments"))
                .Item(chat.T("用法 !unban 账号/名称/all", "usage: !unban <userId|name|all>")));
            return;
        }
        if (Game1.bannedUsers == null || Game1.bannedUsers.Count == 0)
        {
            chat.Send(new ChatBlock().Line(chat.T("封禁名单为空", "No users are currently banned")));
            return;
        }
        var target = string.Join(' ', args).Trim();
        if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            int count = Game1.bannedUsers.Count;
            Game1.bannedUsers.Clear();
            chat.Send(new ChatBlock().Line(chat.T($"已清空封禁名单（{count} 人）", $"Cleared all {count} banned user(s)")));
            return;
        }
        if (Game1.bannedUsers.Remove(target))
        {
            chat.Send(new ChatBlock().Line(chat.T($"已解除封禁 {target}", $"Unbanned {target}")));
            return;
        }
        var matchedKeys = Game1.bannedUsers
            .Where(kv => string.Equals(kv.Value, target, StringComparison.OrdinalIgnoreCase)
                || kv.Key.Equals(target, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();
        if (matchedKeys.Count == 0)
        {
            chat.Send(new ChatBlock()
                .Line(chat.T($"没有匹配 {target} 的封禁记录", $"No banned user matched {target}"))
                .Item(chat.T("用 !bans 查看名单", "use !bans to inspect")));
            return;
        }
        foreach (var key in matchedKeys)
        {
            Game1.bannedUsers.Remove(key);
        }
        chat.Send(new ChatBlock().Line(chat.T($"已解除封禁 {matchedKeys.Count} 条", $"Unbanned {matchedKeys.Count} entry(ies)")));
    }

    private static void ExecuteWhitelistSubcommand(string[] args, ChatReply chat)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        var wl = ServerRuntimeState.Whitelist;
        switch (sub)
        {
            case "status":
            case "list":
            {
                var ids = wl.GetAllowedIds();
                var names = wl.GetAllowedNames();
                var block = new ChatBlock().Line(wl.Enabled
                    ? chat.T("白名单 已开启", "Whitelist: ON")
                    : chat.T("白名单 已关闭", "Whitelist: OFF"));
                block.Item(chat.T($"{ids.Count} 个 ID", $"{ids.Count} ID(s)"),
                           chat.T($"{names.Count} 个名称", $"{names.Count} name(s)"),
                           chat.T("管理员始终可进", "admins always allowed"));
                foreach (var id in ids.Take(4))
                {
                    block.Item("ID", id.ToString());
                }
                if (ids.Count > 4)
                {
                    block.Item(chat.T($"另有 {ids.Count - 4} 个 ID", $"{ids.Count - 4} more IDs"));
                }
                foreach (var name in names.Take(4))
                {
                    block.Item(chat.T("名称", "name"), name);
                }
                if (names.Count > 4)
                {
                    block.Item(chat.T($"另有 {names.Count - 4} 个名称", $"{names.Count - 4} more names"));
                }
                chat.Send(block);
                return;
            }
            case "on":
            case "enable":
                wl.SetEnabled(true);
                chat.Send(new ChatBlock().Line(chat.T("白名单已开启", "Whitelist enabled"))
                    .Item(chat.T("仅管理员与白名单玩家可进服", "only admins and whitelisted players can join")));
                return;
            case "off":
            case "disable":
                wl.SetEnabled(false);
                chat.Send(new ChatBlock().Line(chat.T("白名单已关闭", "Whitelist disabled"))
                    .Item(chat.T("除封禁名单外的玩家都可进服", "any non-banned player can join")));
                return;
            case "add":
                if (args.Length < 2 || !long.TryParse(args[1], out var addId))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !whitelist add 玩家ID", "usage: !whitelist add <farmer_id>")));
                    return;
                }
                chat.Send(new ChatBlock().Line(wl.AddId(addId)
                    ? chat.T($"已把 ID {addId} 加入白名单", $"Added ID {addId} to whitelist")
                    : chat.T($"ID {addId} 已在白名单", $"ID {addId} is already whitelisted")));
                return;
            case "remove":
                if (args.Length < 2 || !long.TryParse(args[1], out var remId))
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !whitelist remove 玩家ID", "usage: !whitelist remove <farmer_id>")));
                    return;
                }
                chat.Send(new ChatBlock().Line(wl.RemoveId(remId)
                    ? chat.T($"已从白名单移除 ID {remId}", $"Removed ID {remId} from whitelist")
                    : chat.T($"ID {remId} 不在白名单", $"ID {remId} was not whitelisted")));
                return;
            case "addname":
                if (args.Length < 2)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !whitelist addname 玩家名", "usage: !whitelist addname <farmer_name>")));
                    return;
                }
                var addName = string.Join(' ', args.Skip(1));
                chat.Send(new ChatBlock().Line(wl.AddName(addName)
                    ? chat.T($"已把名称 {addName} 加入白名单", $"Added name {addName} to whitelist")
                    : chat.T($"名称 {addName} 已在白名单", $"Name {addName} is already whitelisted")));
                return;
            case "removename":
                if (args.Length < 2)
                {
                    chat.Send(new ChatBlock()
                        .Line(chat.T("参数不对", "Invalid arguments"))
                        .Item(chat.T("用法 !whitelist removename 玩家名", "usage: !whitelist removename <farmer_name>")));
                    return;
                }
                var remName = string.Join(' ', args.Skip(1));
                chat.Send(new ChatBlock().Line(wl.RemoveName(remName)
                    ? chat.T($"已从白名单移除名称 {remName}", $"Removed name {remName} from whitelist")
                    : chat.T($"名称 {remName} 不在白名单", $"Name {remName} was not whitelisted")));
                return;
            default:
                chat.Send(new ChatBlock()
                    .Line(chat.T("用法 !whitelist <status|on|off|add|remove|addname|removename>", "usage: !whitelist <status|on|off|add|remove|addname|removename>")));
                return;
        }
    }

    private static void ExecuteUpgradeHouse(string[] args, ChatReply chat)
    {
        var host = Game1.MasterPlayer;
        var home = host != null ? Utility.getHomeOfFarmer(host) : null;
        if (host == null || home == null)
        {
            chat.Say("主农舍尚未就绪", "Host FarmHouse is not ready.");
            return;
        }
        int current = host.HouseUpgradeLevel;
        int target = current + 1;
        if (args.Length > 0 && (!int.TryParse(args[0], out target) || target is < 1 or > MaxHouseUpgradeLevel))
        {
            chat.Send(new ChatBlock()
                .Line(chat.T("参数不对", "Invalid arguments"))
                .Item(chat.T("用法 !upgradehouse 1-3", "usage: !upgradehouse 1-3"))
                .Item(chat.T("1 厨房 | 2 婴儿房 | 3 地窖", "1 kitchen | 2 nursery | 3 cellar")));
            return;
        }
        if (target <= current)
        {
            chat.Send(new ChatBlock().Line(chat.T(
                current >= MaxHouseUpgradeLevel
                    ? $"主屋已是最高等级 Lv.{current}（地窖已解锁）"
                    : $"主屋已是 Lv.{current}（最高 {MaxHouseUpgradeLevel}）",
                current >= MaxHouseUpgradeLevel
                    ? $"Main FarmHouse is already at max level {current} (Cellar unlocked)"
                    : $"Main FarmHouse is already level {current} (max {MaxHouseUpgradeLevel})")));
            return;
        }
        if (target > MaxHouseUpgradeLevel)
        {
            chat.Send(new ChatBlock().Line(chat.T("主屋已是最高等级 Lv.3（地窖已解锁）", "Main FarmHouse is already at max level 3 (Cellar unlocked)")));
            return;
        }
        if (UpgradeHostHouseTo(target, out int previous, out var error))
        {
            var unlock = GetHouseUnlockLabel(target, chat.IsChinese);
            var unlockZh = GetHouseUnlockLabel(target, chinese: true);
            var unlockEn = GetHouseUnlockLabel(target, chinese: false);
            ServerRuntimeState.LogInfo($"[HOUSE] 主农舍已升级: Lv.{previous} -> Lv.{target}");
            BroadcastChat($"主屋已升级至 Lv.{target}，解锁{unlockZh}！", $"Main FarmHouse upgraded to level {target} ({unlockEn} unlocked)!");
            chat.Send(new ChatBlock()
                .Line(chat.T($"主屋已升级至 Lv.{target}", $"Main FarmHouse upgraded to level {target}"))
                .Item(chat.T("解锁", "unlocked"), unlock));
        }
        else
        {
            chat.Send(new ChatBlock()
                .Line(chat.T("升级失败", "Upgrade failed"))
                .Item(chat.IsChinese ? error : null)
                .Item(chat.T("详见服务器终端日志", "see the server console log")));
        }
    }

    /// <summary>
    /// 自动签收虚拟主机（MasterPlayer）未读邮箱中的邮件并标记为已读（写入 mailReceived），
    /// 不打开 LetterViewerMenu，避免触发附件金币/物品/任务或共享钱包重复加钱。
    /// 解决原版 DedicatedServer 房主从不读邮箱导致 *n spring_2_1（春 2 日威利赠竹鱼竿事件 739330）等
    /// 依赖房主已读邮件的联机事件对晚进服/未读邮箱玩家失效的问题。
    /// </summary>
    /// <returns>本次新记入 MasterPlayer.mailReceived 的邮件数量。</returns>
    public static int DrainHostMailbox()
    {
        if (Game1.netWorldState?.Value == null)
        {
            return 0;
        }

        var host = Game1.MasterPlayer;
        if (host?.mailbox == null || host.mailReceived == null)
        {
            return 0;
        }

        try
        {
            var received = HostMailboxHelper.DrainMailbox(
                host.mailbox,
                id => host.mailReceived.Contains(id),
                id => host.mailReceived.Add(id),
                Game1.year,
                Game1.currentSeason,
                Game1.dayOfMonth);
            if (received.Count > 0)
            {
                ServerRuntimeState.LogInfo(
                    $"[MAIL] 虚拟主机已自动签收 {received.Count} 封邮件: {string.Join(", ", received)}");
            }
            return received.Count;
        }
        catch (Exception ex)
        {
            ServerRuntimeState.LogWarn($"[MAIL] 虚拟主机自动签收邮箱失败: {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// 检查所有玩家（在线与离线）的房子等级，自动将房主主农舍同步至最高等级（最高 Lv.3）；
    /// 达到满级时自动确保地窖已分配并开放入口。
    /// </summary>
    /// <returns>若执行了主屋升级或补开放地窖则返回 true。</returns>
    public static bool SyncHostHouseUpgradeLevel()
    {
        if (Game1.netWorldState?.Value == null)
        {
            return false;
        }
        var host = Game1.MasterPlayer;
        var home = host != null ? Utility.getHomeOfFarmer(host) : null;
        if (host == null || home == null)
        {
            return false;
        }

        int maxPlayerLevel = 0;
        foreach (var farmer in Game1.getAllFarmers())
        {
            if (farmer == null || farmer.UniqueMultiplayerID == host.UniqueMultiplayerID)
            {
                continue;
            }
            if (farmer.HouseUpgradeLevel > maxPlayerLevel)
            {
                maxPlayerLevel = farmer.HouseUpgradeLevel;
            }
        }

        int current = host.HouseUpgradeLevel;
        int target = Math.Min(MaxHouseUpgradeLevel, maxPlayerLevel);

        if (current < target)
        {
            if (!UpgradeHostHouseTo(target, out int previous, out _))
            {
                return false;
            }
            var unlockZh = GetHouseUnlockLabel(target, chinese: true);
            var unlockEn = GetHouseUnlockLabel(target, chinese: false);
            var cellarNoteZh = target >= MaxHouseUpgradeLevel ? "，地窖已自动开放" : "";
            ServerRuntimeState.LogInfo(
                $"[HOUSE] 检测到玩家房子最高等级 Lv.{maxPlayerLevel} 高于主农舍 Lv.{previous}，已自动同步升级主农舍: Lv.{previous} -> Lv.{target}{cellarNoteZh}");
            BroadcastChat(
                target >= MaxHouseUpgradeLevel
                    ? $"检测到玩家房子升级，主屋已同步升级至 Lv.{target}，地窖已自动开放！"
                    : $"检测到玩家房子升级，主屋已同步升级至 Lv.{target}（解锁{unlockZh}）！",
                target >= MaxHouseUpgradeLevel
                    ? $"Player house upgraded - main FarmHouse synced to level {target} (cellar automatically unlocked)!"
                    : $"Player house upgraded - main FarmHouse synced to level {target} ({unlockEn} unlocked)!");
            return true;
        }

        // 若主农舍已满级但地窖尚未分配（如旧存档遗留状态），自动补开放地窖
        if (current >= MaxHouseUpgradeLevel && home.GetCellarName() == null)
        {
            try
            {
                EnsureHostCellarUnlocked(host, home);
                var cellarName = home.GetCellarName();
                if (cellarName != null)
                {
                    ServerRuntimeState.LogInfo($"[HOUSE] 检测到主农舍已满级但地窖未开放，已自动开放地窖: {cellarName}");
                    BroadcastChat("主屋已满级，地窖已自动开放！", "Main FarmHouse is at max level - cellar unlocked!");
                    return true;
                }
            }
            catch (Exception ex)
            {
                ServerRuntimeState.LogError($"[HOUSE] 自动开放主农舍地窖失败: {ex}");
            }
        }

        return false;
    }

    private static bool UpgradeHostHouseTo(int target, out int previousLevel, out string? error)
    {
        previousLevel = 0;
        error = null;
        var host = Game1.MasterPlayer;
        var home = host != null ? Utility.getHomeOfFarmer(host) : null;
        if (host == null || home == null)
        {
            error = "主农舍尚未就绪";
            return false;
        }
        previousLevel = host.HouseUpgradeLevel;
        int clampedTarget = Math.Min(MaxHouseUpgradeLevel, target);
        if (clampedTarget <= previousLevel)
        {
            return false;
        }
        try
        {
            for (int next = previousLevel + 1; next <= clampedTarget; next++)
            {
                home.moveObjectsForHouseUpgrade(next);
                host.houseUpgradeLevel.Value = next;
                host.daysUntilHouseUpgrade.Value = -1;
                if (next >= MaxHouseUpgradeLevel)
                {
                    // 先分配地窖索引，确保 setMapForUpgradeLevel 内部 createCellarWarps 能解析到 Cellar
                    Game1.updateCellarAssignments();
                }
                home.setMapForUpgradeLevel(next);
                if (next >= MaxHouseUpgradeLevel && home.GetCellarName() == null)
                {
                    EnsureHostCellarUnlocked(host, home);
                }
            }
            Game1.stats?.checkForBuildingUpgradeAchievements();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            ServerRuntimeState.LogError($"[HOUSE] 升级主农舍失败: {ex}");
            return false;
        }
    }

    private static void EnsureHostCellarUnlocked(Farmer host, FarmHouse home)
    {
        Game1.updateCellarAssignments();
        home.AddCellarTiles();
        home.createCellarWarps();
        host.craftingRecipes.TryAdd("Cask", 0);
    }

    private static string GetHouseUnlockLabel(int level, bool chinese) => level switch
    {
        1 => chinese ? "厨房" : "kitchen",
        2 => chinese ? "婴儿房" : "nursery",
        _ => chinese ? "地窖" : "cellar"
    };

    private static void TriggerSleep(ChatReply chat)
    {
        if (ServerRuntimeState.IsOvernightTransitionActive())
        {
            chat.Say("已经在进入下一天了", "Already transitioning to the next day.");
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
                chat.Say("主机已加入睡觉检查，正在进入下一天…", "Host joined sleep check - advancing to next day...");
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
        BroadcastChat(
            "管理员触发集体睡觉，正在送大家回小屋…",
            "Admin triggered sleep - warping everyone back to their cabins for the night...");
        chat.Send(new ChatBlock().Line(warpedCount > 0
            ? chat.T($"已送 {warpedCount} 人回小屋并开始过夜", $"Warped {warpedCount} player(s) to their cabins and started overnight sleep")
            : chat.T("已触发过夜", "Triggered overnight sleep")));
    }

    /// <summary>让虚拟主机在 sleep 就绪检查中立即就绪，防止玩家晕倒或上床后卡在“正在等待其他玩家”。</summary>
    public static bool EnsureHostReadyForSleep()
    {
        if (ServerRuntimeState.IsOvernightTransitionActive()
            || Game1.CurrentEvent != null
            || Game1.isWarping
            || Game1.locationRequest != null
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
                    if (Game1.activeClickableMenu != null)
                    {
                        Game1.exitActiveMenu();
                    }
                    Game1.currentLocation = hostHome;
                    Game1.player.currentLocation = hostHome;
                    Game1.player.Position = Utility.PointToVector2(hostHome.GetPlayerBedSpot()) * 64f;
                    Game1.player.isInBed.Value = true;
                    ServerRuntimeState.SetDedicatedWarpingSleep(false);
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

    /// <summary>向指定玩家发送私聊消息（msg 10）；language 决定客户端字体，中文客户端必须传 zh。</summary>
    public static void SendPrivateReply(long targetFarmerId, string message, LocalizedContentManager.LanguageCode? language = null)
    {
        Game1.server?.sendMessage(
            targetFarmerId,
            10,
            Game1.player,
            targetFarmerId,
            language ?? ServerRuntimeState.GetPlayerLanguage(targetFarmerId),
            message);
    }

    /// <summary>向所有在线真人玩家广播聊天提示（msg 10），按各自客户端语言渲染字体。</summary>
    public static void BroadcastChat(string message)
    {
        foreach (var farmer in GetRealOnlineFarmers())
        {
            Game1.server?.sendMessage(
                farmer.UniqueMultiplayerID,
                10,
                Game1.player,
                Multiplayer.AllPlayers,
                ServerRuntimeState.GetPlayerLanguage(farmer.UniqueMultiplayerID),
                message);
        }
    }

    /// <summary>按收件人语言广播中英双语提示。</summary>
    public static void BroadcastChat(string chinese, string english)
    {
        foreach (var farmer in GetRealOnlineFarmers())
        {
            var language = ServerRuntimeState.GetPlayerLanguage(farmer.UniqueMultiplayerID);
            Game1.server?.sendMessage(
                farmer.UniqueMultiplayerID,
                10,
                Game1.player,
                Multiplayer.AllPlayers,
                language,
                language == LocalizedContentManager.LanguageCode.zh ? chinese : english);
        }
    }
}
