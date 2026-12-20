using System.Text.RegularExpressions;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 游戏内聊天区块排版：统一“标题 + `- ` 条目”结构，避免机器语法、GUID 与超长行。
/// </summary>
public sealed class ChatBlock
{
    /// <summary>条目前缀。</summary>
    public const string Bullet = "- ";

    private readonly List<string> _lines = new();

    /// <summary>追加一行普通文本（空白行会被忽略）。</summary>
    public ChatBlock Line(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            _lines.Add(text!.TrimEnd());
        }
        return this;
    }

    /// <summary>追加一条 “- 字段 | 字段 | 字段” 条目，自动忽略空字段。</summary>
    public ChatBlock Item(params string?[] cells)
    {
        var body = string.Join(" | ", cells.Where(c => !string.IsNullOrWhiteSpace(c)));
        return body.Length == 0 ? this : Line(Bullet + body);
    }

    /// <summary>已排版的行。</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>行数。</summary>
    public int Count => _lines.Count;

    /// <inheritdoc />
    public override string ToString() => string.Join("\n", _lines);

    /// <summary>隐式转换为可直接发送的多行字符串。</summary>
    public static implicit operator string(ChatBlock block) => block.ToString();
}

/// <summary>
/// 与游戏无关的聊天文本格式化（季节、天气、运行时长、Mod 名称等），便于单元测试。
/// </summary>
public static class ChatText
{
    /// <summary>把游戏内时间（HHMM）格式化为 HH:MM。</summary>
    public static string Clock(int timeOfDay) => $"{timeOfDay / 100:00}:{timeOfDay % 100:00}";

    /// <summary>季节名（中文单字 / 英文单词）。</summary>
    public static string Season(string? season, bool chinese) => (season ?? string.Empty).ToLowerInvariant() switch
    {
        "spring" => chinese ? "春" : "Spring",
        "summer" => chinese ? "夏" : "Summer",
        "fall" => chinese ? "秋" : "Fall",
        "winter" => chinese ? "冬" : "Winter",
        var other => other
    };

    /// <summary>天气名（中文 / 英文）。</summary>
    public static string Weather(string? weather, bool chinese) => (weather ?? string.Empty).ToLowerInvariant() switch
    {
        "sun" or "sunny" => chinese ? "晴" : "Sunny",
        "rain" => chinese ? "雨" : "Rain",
        "storm" => chinese ? "雷雨" : "Storm",
        "snow" => chinese ? "雪" : "Snow",
        "wind" => chinese ? "大风" : "Windy",
        "festival" => chinese ? "节日" : "Festival",
        "greenrain" => chinese ? "绿雨" : "Green rain",
        "" => chinese ? "未知" : "unknown",
        var other => other
    };

    /// <summary>运行时长（中文 / 英文）。</summary>
    public static string Uptime(TimeSpan span, bool chinese)
    {
        if (span.TotalMinutes < 1)
        {
            return chinese ? "不足 1 分钟" : "<1m";
        }
        if (span.TotalHours < 1)
        {
            return chinese ? $"{span.Minutes} 分钟" : $"{span.Minutes}m";
        }
        var hours = (int)span.TotalHours;
        var days = hours / 24;
        hours %= 24;
        if (days > 0)
        {
            return chinese
                ? $"{days} 天 {hours} 小时"
                : $"{days}d {hours}h";
        }
        return chinese ? $"{hours} 小时 {span.Minutes} 分" : $"{hours}h {span.Minutes}m";
    }

    /// <summary>去掉 SMAPI 提供的 Mod 条目尾部的 “(UniqueID)”，只保留 “名称 版本”。</summary>
    public static string ShortMod(string? entry) =>
        Regex.Replace(entry ?? string.Empty, @"\s*\([^()]*\)\s*$", string.Empty).Trim();

    /// <summary>文件大小显示。</summary>
    public static string FileSize(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / 1024.0 / 1024.0:F1} MB"
        : $"{bytes / 1024.0:F0} KB";
}
