using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

public class HostMailboxHelperTests
{
    [Theory]
    [InlineData("spring_2_1", true, "spring_2_1")]
    [InlineData("  spring_12  ", true, "spring_12")]
    [InlineData("willyBackRoomInvitation%&NL&%", true, "willyBackRoomInvitation")]
    [InlineData("passedOut", false, "")]
    [InlineData("passedOut 500", false, "")]
    [InlineData("Cooking", false, "")]
    [InlineData("Cooking_Cookie", false, "")]
    [InlineData("", false, "")]
    [InlineData("   ", false, "")]
    [InlineData("%&NL&%", false, "")]
    [InlineData(null, false, "")]
    public void ShouldRecordAsReceived_FollowsVanillaMailboxRules(string? raw, bool expected, string expectedNormalized)
    {
        var ok = HostMailboxHelper.ShouldRecordAsReceived(raw, out var normalized);
        Assert.Equal(expected, ok);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Theory]
    [InlineData(1, "spring", 1, false)]
    [InlineData(1, "spring", 2, true)]
    [InlineData(1, "spring", 28, true)]
    [InlineData(1, "summer", 1, true)]
    [InlineData(1, "fall", 1, true)]
    [InlineData(1, "winter", 1, true)]
    [InlineData(2, "spring", 1, true)]
    [InlineData(0, "spring", 2, false)]
    [InlineData(1, "spring", 0, false)]
    [InlineData(1, "", 2, false)]
    public void IsWillyRodInviteAvailable_MatchesSpringDay2AndLater(int year, string season, int day, bool expected)
    {
        Assert.Equal(expected, HostMailboxHelper.IsWillyRodInviteAvailable(year, season, day));
    }

    [Fact]
    public void DrainMailbox_RecordsNormalMailsAndClearsSpecialMailsWithoutRecording()
    {
        var mailbox = new List<string>
        {
            "spring_2_1",
            "passedOut 500",
            "Cooking_Cookie",
            "spring_12%&NL&%",
            "   ",
            "spring_2_1"
        };
        var received = new HashSet<string>(StringComparer.Ordinal);

        var added = HostMailboxHelper.DrainMailbox(
            mailbox,
            received.Contains,
            received.Add,
            year: 1,
            season: "spring",
            dayOfMonth: 2);

        Assert.Empty(mailbox);
        Assert.Equal(new[] { "spring_2_1", "spring_12" }, added);
        Assert.Contains("spring_2_1", received);
        Assert.Contains("spring_12", received);
        Assert.DoesNotContain("passedOut 500", received);
        Assert.DoesNotContain("Cooking_Cookie", received);
    }

    [Fact]
    public void DrainMailbox_DoesNotBackfillWillyInviteOnSpringDay1()
    {
        var mailbox = new List<string>();
        var received = new HashSet<string>(StringComparer.Ordinal);

        var added = HostMailboxHelper.DrainMailbox(
            mailbox,
            received.Contains,
            received.Add,
            year: 1,
            season: "spring",
            dayOfMonth: 1);

        Assert.Empty(added);
        Assert.DoesNotContain(HostMailboxHelper.WillyRodInviteMailId, received);
    }

    [Fact]
    public void DrainMailbox_BackfillsWillyInviteOnSpringDay2OrLaterAndIsIdempotent()
    {
        var mailbox = new List<string>();
        var received = new HashSet<string>(StringComparer.Ordinal);

        var first = HostMailboxHelper.DrainMailbox(
            mailbox,
            received.Contains,
            received.Add,
            year: 1,
            season: "spring",
            dayOfMonth: 2);

        Assert.Equal(new[] { HostMailboxHelper.WillyRodInviteMailId }, first);
        Assert.Contains(HostMailboxHelper.WillyRodInviteMailId, received);

        var second = HostMailboxHelper.DrainMailbox(
            mailbox,
            received.Contains,
            received.Add,
            year: 1,
            season: "spring",
            dayOfMonth: 3);

        Assert.Empty(second);
    }
}
