using System;
using System.Linq;
using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

/// <summary>
/// 游戏内聊天排版（ChatBlock / ChatText）纯逻辑单元测试。
/// </summary>
public class ChatFormatTests
{
    [Fact]
    public void ChatBlock_RendersTitleAndBulletItems()
    {
        var block = new ChatBlock()
            .Line("在线玩家 1/4")
            .Item("曼波一号", "管理员", null, "农舍")
            .Item();

        Assert.Equal("在线玩家 1/4\n- 曼波一号 | 管理员 | 农舍", block.ToString());
        Assert.Equal(2, block.Count);
    }

    [Fact]
    public void ChatBlock_ImplicitStringConversion_And_WhitespaceIgnored()
    {
        string text = new ChatBlock().Line("  ").Line(null).Item("only");
        Assert.Equal("- only", text);
    }

    [Theory]
    [InlineData(600, "06:00")]
    [InlineData(1020, "10:20")]
    [InlineData(2600, "26:00")]
    public void ChatText_Clock_FormatsHhmm(int timeOfDay, string expected)
    {
        Assert.Equal(expected, ChatText.Clock(timeOfDay));
    }

    [Theory]
    [InlineData("winter", true, "冬")]
    [InlineData("winter", false, "Winter")]
    [InlineData("fall", true, "秋")]
    [InlineData("unknown", true, "unknown")]
    public void ChatText_Season_Translates(string season, bool chinese, string expected)
    {
        Assert.Equal(expected, ChatText.Season(season, chinese));
    }

    [Theory]
    [InlineData("Sun", true, "晴")]
    [InlineData("storm", false, "Storm")]
    [InlineData("GreenRain", true, "绿雨")]
    [InlineData(null, false, "unknown")]
    public void ChatText_Weather_Translates(string? weather, bool chinese, string expected)
    {
        Assert.Equal(expected, ChatText.Weather(weather, chinese));
    }

    [Fact]
    public void ChatText_Uptime_FormatsDaysHoursMinutes()
    {
        Assert.Equal("<1m", ChatText.Uptime(TimeSpan.FromSeconds(30), false));
        Assert.Equal("不足 1 分钟", ChatText.Uptime(TimeSpan.FromSeconds(30), true));
        Assert.Equal("5 分钟", ChatText.Uptime(TimeSpan.FromMinutes(5), true));
        Assert.Equal("2 小时 30 分", ChatText.Uptime(new TimeSpan(2, 30, 0), true));
        Assert.Equal("1 天 3 小时", ChatText.Uptime(new TimeSpan(1, 3, 0, 0), true));
    }

    [Fact]
    public void ChatText_ShortMod_StripsUniqueId()
    {
        Assert.Equal("Content Patcher 2.4.3", ChatText.ShortMod("Content Patcher 2.4.3 (Pathoschild.ContentPatcher)"));
        Assert.Equal("Plain", ChatText.ShortMod("Plain"));
    }

    [Fact]
    public void ChatText_FileSize_UsesKbBelowOneMegabyte()
    {
        Assert.Equal("512 KB", ChatText.FileSize(512 * 1024));
        Assert.Equal("1.5 MB", ChatText.FileSize((long)(1.5 * 1024 * 1024)));
    }
}
