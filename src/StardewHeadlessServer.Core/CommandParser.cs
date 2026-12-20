using System;
using System.Collections.Generic;
using System.Linq;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 解析后的指令对象。
/// </summary>
public sealed record ParsedCommand(string Verb, string[] Args);

/// <summary>
/// 聊天指令与终端控制台指令解析及权限分类器。
/// </summary>
public static class CommandParser
{
    private static readonly HashSet<string> PublicVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "help",
        "whoami",
        "who",
        "time",
        "status",
        "mods"
    };

    private static readonly HashSet<string> AdminVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "pause",
        "resume",
        "settime",
        "sleep",
        "save",
        "backup",
        "backups",
        "buildcabin",
        "upgradehouse",
        "kick",
        "ban",
        "unban",
        "bans",
        "whitelist",
        "money",
        "admin",
        "stop"
    };

    /// <summary>
    /// 从游戏内聊天文本提取 `!`（主前缀）或 `/`（兼容前缀）指令。
    /// </summary>
    public static bool TryExtractChatCommand(string? rawText, out ParsedCommand command)
    {
        command = new ParsedCommand(string.Empty, Array.Empty<string>());
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }
        var trimmed = rawText.Trim();
        if (trimmed[0] != '!' && trimmed[0] != '/')
        {
            return false;
        }
        var body = trimmed[1..].Trim();
        if (body.Length == 0)
        {
            return false;
        }
        command = ParseBody(body);
        return !string.IsNullOrEmpty(command.Verb);
    }

    /// <summary>
    /// 解析服务器终端控制台输入（可省略 `!`/`/` 前缀）。
    /// </summary>
    public static bool TryParseConsoleLine(string? line, out ParsedCommand command)
    {
        command = new ParsedCommand(string.Empty, Array.Empty<string>());
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }
        var trimmed = line.Trim();
        if (trimmed[0] == '!' || trimmed[0] == '/')
        {
            trimmed = trimmed[1..].Trim();
        }
        if (trimmed.Length == 0)
        {
            return false;
        }
        command = ParseBody(trimmed);
        return !string.IsNullOrEmpty(command.Verb);
    }

    /// <summary>判定指令是否属于公开只读指令。</summary>
    public static bool IsPublicVerb(string verb) => PublicVerbs.Contains(verb);

    /// <summary>判定指令是否需要管理员权限。</summary>
    public static bool IsAdminVerb(string verb) => AdminVerbs.Contains(verb);

    /// <summary>
    /// 校验并解析时间参数（600..=2600，10 分钟步进，HHMM 格式）。
    /// </summary>
    public static bool TryParseTimeOfDay(string text, out int timeOfDay)
    {
        timeOfDay = 0;
        if (!int.TryParse(text, out var val))
        {
            return false;
        }
        if (val is < 600 or > 2600)
        {
            return false;
        }
        if (val % 100 >= 60 || val % 10 != 0)
        {
            return false;
        }
        timeOfDay = val;
        return true;
    }

    private static ParsedCommand ParseBody(string body)
    {
        var parts = body.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var verb = parts[0].ToLowerInvariant();
        var args = parts.Length > 1 ? parts.Skip(1).ToArray() : Array.Empty<string>();
        return new ParsedCommand(verb, args);
    }
}
