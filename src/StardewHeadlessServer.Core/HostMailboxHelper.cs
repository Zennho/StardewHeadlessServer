namespace StardewHeadlessServer.Core;

/// <summary>
/// 虚拟主机（MasterPlayer）邮箱自动签收规则辅助类。
/// 在无头专用服中，虚拟主机不会手动点击农舍邮箱，导致依赖 HostOrLocalMail (*n) 或 HostMail (Hn)
/// 的事件（例如春 2 日海滩威利赠竹鱼竿事件 739330 的 *n spring_2_1）无法通过房主已读邮件兜底。
/// 本类按原版 GameLocation.mailbox() 的旗标语义，仅将可记录邮件移入 mailReceived，不触发 LetterViewerMenu
/// 的金钱/物品/任务附件，避免共享钱包重复加钱或污染虚拟主机状态。
/// </summary>
public static class HostMailboxHelper
{
    /// <summary>第 1 年春 2 日威利海滩鱼竿邀请信 ID（事件 739330 依赖 *n spring_2_1）。</summary>
    public const string WillyRodInviteMailId = "spring_2_1";

    private const string NoLetterMarker = "%&NL&%";

    /// <summary>
    /// 判断一封来自邮箱的邮件 ID 是否应记入 mailReceived（严格对齐原版 GameLocation.mailbox 规则），
    /// 并返回清理后的规范化邮件 ID。
    /// </summary>
    public static bool ShouldRecordAsReceived(string? rawMailId, out string normalizedMailId)
    {
        normalizedMailId = string.Empty;
        if (string.IsNullOrWhiteSpace(rawMailId))
        {
            return false;
        }

        var cleaned = rawMailId.Replace(NoLetterMarker, string.Empty, StringComparison.Ordinal).Trim();
        if (cleaned.Length == 0)
        {
            return false;
        }

        // 对齐原版 GameLocation.mailbox()：昏倒账单与烹饪配方信不写入 mailReceived
        if (cleaned.Contains("passedOut", StringComparison.Ordinal)
            || cleaned.Contains("Cooking", StringComparison.Ordinal))
        {
            return false;
        }

        normalizedMailId = cleaned;
        return true;
    }

    /// <summary>
    /// 判断当前日期是否已到达或超过第 1 年春 2 日（威利邀请信 spring_2_1 应已投递）。
    /// </summary>
    public static bool IsWillyRodInviteAvailable(int year, string? season, int dayOfMonth)
    {
        if (year < 1 || dayOfMonth < 1 || string.IsNullOrWhiteSpace(season))
        {
            return false;
        }

        return year > 1
            || !string.Equals(season.Trim(), "spring", StringComparison.OrdinalIgnoreCase)
            || dayOfMonth >= 2;
    }

    /// <summary>
    /// 清空虚拟主机未读邮箱，并将符合原版规则的邮件标记为已读（写入 mailReceived）。
    /// 同时在第 1 年春 2 日及之后，兜底确保 spring_2_1 已记入房主 mailReceived。
    /// </summary>
    /// <returns>本次新写入 mailReceived 的邮件 ID 列表。</returns>
    public static IReadOnlyList<string> DrainMailbox(
        IList<string> mailbox,
        Func<string, bool> containsReceived,
        Func<string, bool> addReceived,
        int year,
        string? season,
        int dayOfMonth)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        ArgumentNullException.ThrowIfNull(containsReceived);
        ArgumentNullException.ThrowIfNull(addReceived);

        var newlyReceived = new List<string>();

        while (mailbox.Count > 0)
        {
            var rawMailId = mailbox[0];
            mailbox.RemoveAt(0);

            if (ShouldRecordAsReceived(rawMailId, out var mailId)
                && !containsReceived(mailId)
                && addReceived(mailId))
            {
                newlyReceived.Add(mailId);
            }
        }

        // 兜底：若已到第 1 年春 2 日及以后（如历史存档曾丢失或跳过投递），确保房主已读 spring_2_1，
        // 让新加入或未读邮箱的队友在 6:00-17:10 去海滩即可正常触发 739330 领取竹鱼竿。
        if (IsWillyRodInviteAvailable(year, season, dayOfMonth)
            && !containsReceived(WillyRodInviteMailId)
            && addReceived(WillyRodInviteMailId))
        {
            newlyReceived.Add(WillyRodInviteMailId);
        }

        return newlyReceived;
    }
}
