namespace StardewHeadlessServer.Core;

/// <summary>
/// 启动自动检查更新配置（对应 server.json 中的 updateCheck 节点）。
/// </summary>
public sealed class UpdateCheckConfig
{
    /// <summary>默认检查的 GitHub 仓库（owner/repo）。</summary>
    public const string DefaultRepository = "Zennho/StardewHeadlessServer";

    /// <summary>是否在服务器启动时后台检查更新（默认开启）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>要检查的 GitHub 仓库（格式 owner/repo）。</summary>
    public string Repository { get; set; } = DefaultRepository;

    /// <summary>HTTP 检查超时秒数（允许范围 1..=60，默认 5 秒）。</summary>
    public int TimeoutSeconds { get; set; } = 5;

    /// <summary>是否将预发布版本（pre-release）纳入更新检查。</summary>
    public bool IncludePrerelease { get; set; }

    /// <summary>
    /// 校验 GitHub 仓库标识是否符合 owner/repo 格式且仅含安全字符。
    /// </summary>
    public static bool IsValidRepository(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            return false;
        }

        var trimmed = repository.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        var slashIndex = trimmed.IndexOf('/');
        if (slashIndex <= 0 || slashIndex == trimmed.Length - 1)
        {
            return false;
        }
        // 仅允许单个 '/'
        if (trimmed.IndexOf('/', slashIndex + 1) >= 0)
        {
            return false;
        }

        var owner = trimmed[..slashIndex];
        var repo = trimmed[(slashIndex + 1)..];
        return IsValidSegment(owner) && IsValidSegment(repo);
    }

    private static bool IsValidSegment(string segment)
    {
        if (string.IsNullOrEmpty(segment) || segment is "." or "..")
        {
            return false;
        }
        foreach (char c in segment)
        {
            bool valid = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '-' or '_' or '.';
            if (!valid)
            {
                return false;
            }
        }
        return true;
    }
}
