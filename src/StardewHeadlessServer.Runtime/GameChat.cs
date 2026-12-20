using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Locations;
using StardewHeadlessServer.Core;

namespace StardewHeadlessServer;

/// <summary>
/// 一次游戏内聊天回复的发送上下文：自动跟随收件人客户端语言，
/// 并把排版后的区块通过私聊消息（msg 10）发给玩家，同时按需写终端日志。
/// </summary>
public sealed class ChatReply
{
    /// <summary>单个区块最多展示的条目数（聊天框最多保留 10 条消息，避免一次性刷屏）。</summary>
    public const int MaxItemsPerBlock = 6;

    private readonly Farmer? _sender;
    private readonly bool _alsoLog;

    /// <summary>回复使用的语言（决定客户端字体，避免中文显示成方框）。</summary>
    public LocalizedContentManager.LanguageCode Language { get; }

    /// <summary>收件人是否中文客户端。</summary>
    public bool IsChinese => Language == LocalizedContentManager.LanguageCode.zh;

    public ChatReply(Farmer? sender, bool isConsole)
    {
        _sender = sender;
        _alsoLog = isConsole || ServerRuntimeState.Config.Verbose;
        Language = sender != null
            ? ServerRuntimeState.GetPlayerLanguage(sender.UniqueMultiplayerID)
            : LocalizedContentManager.CurrentLanguageCode;
    }

    /// <summary>按收件人语言二选一。</summary>
    public string T(string chinese, string english) => IsChinese ? chinese : english;

    /// <summary>发送一个已排版好的聊天区块（支持换行）。</summary>
    public void Send(string? block)
    {
        if (string.IsNullOrWhiteSpace(block))
        {
            return;
        }
        var text = block!.TrimEnd();
        if (_sender != null)
        {
            CommandExecutor.SendPrivateReply(_sender.UniqueMultiplayerID, text, Language);
        }
        if (_alsoLog)
        {
            ServerRuntimeState.LogInfo("[REPLY] " + text.Replace("\n", " / "));
        }
    }

    /// <summary>按收件人语言发送单条消息。</summary>
    public void Say(string chinese, string english) => Send(T(chinese, english));
}

/// <summary>依赖游戏状态（日期、地点、玩家）的聊天文本辅助。</summary>
public static class GameText
{
    /// <summary>当前游戏内日期。</summary>
    public static string Date(bool chinese) => chinese
        ? $"第 {Game1.year} 年 {ChatText.Season(Game1.currentSeason, true)} {Game1.dayOfMonth} 日"
        : $"Y{Game1.year} {ChatText.Season(Game1.currentSeason, false)} {Game1.dayOfMonth}";

    /// <summary>地点的可读名称（优先本地化显示名，绝不回显实例唯一名/GUID）。</summary>
    public static string Location(GameLocation? location, bool chinese)
    {
        if (location == null)
        {
            return chinese ? "未知地点" : "unknown";
        }
        var name = location.DisplayName;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = location.Name;
        }
        if (location is MineShaft mine && mine.mineLevel > 0)
        {
            name = chinese ? $"{name} {mine.mineLevel} 层" : $"{name} lv.{mine.mineLevel}";
        }
        return name;
    }

    /// <summary>玩家条目：“名字 | 身份 | 地点”。</summary>
    public static string PlayerLine(Farmer farmer, bool chinese)
    {
        var name = string.IsNullOrWhiteSpace(farmer.Name)
            ? $"Farmer_{farmer.UniqueMultiplayerID}"
            : farmer.Name;
        var role = ServerRuntimeState.Admins.IsAdmin(farmer.UniqueMultiplayerID, farmer.Name)
            ? (chinese ? "管理员" : "admin")
            : (chinese ? "成员" : "member");
        return string.Join(" | ", new[] { name, role, Location(farmer.currentLocation, chinese) });
    }
}
