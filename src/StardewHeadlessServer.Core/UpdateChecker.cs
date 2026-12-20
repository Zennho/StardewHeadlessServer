using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StardewHeadlessServer.Core;

/// <summary>更新检查结果状态。</summary>
public enum UpdateCheckStatus
{
    /// <summary>当前已是最新版本。</summary>
    UpToDate,

    /// <summary>检测到更高可用版本。</summary>
    UpdateAvailable,

    /// <summary>当前版本高于远端最新发布版本。</summary>
    AheadOfLatest,

    /// <summary>检查失败（网络错误、超时、限流或响应无效）。</summary>
    Failed
}

/// <summary>单次更新检查结果摘要。</summary>
public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? ReleaseName,
    DateTimeOffset? PublishedAtUtc,
    bool IsPrerelease,
    bool UsedRedirectFallback,
    string? ErrorMessage);

/// <summary>
/// 简化且严格遵循 SemVer 2.0.0 比较规则的语义化版本号结构。
/// </summary>
public readonly struct SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? Prerelease { get; }

    public SemanticVersion(int major, int minor, int patch, string? prerelease = null)
    {
        if (major < 0 || minor < 0 || patch < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(major), "版本号主/次/修订号不能为负数。");
        }
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = string.IsNullOrEmpty(prerelease) ? null : prerelease;
    }

    /// <summary>
    /// 解析语义化版本字符串（支持可选前导 v/V、Major.Minor 或 Major.Minor.Patch、可选 -prerelease 与 +build）。
    /// </summary>
    public static bool TryParse(string? raw, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        if (text[0] is 'v' or 'V')
        {
            text = text[1..];
        }
        if (text.Length == 0)
        {
            return false;
        }

        // 剥离构建元数据（+build）
        var plusIdx = text.IndexOf('+');
        if (plusIdx >= 0)
        {
            if (plusIdx == text.Length - 1)
            {
                return false;
            }
            text = text[..plusIdx];
        }

        // 拆分预发布标识（-prerelease）
        string? prerelease = null;
        var dashIdx = text.IndexOf('-');
        if (dashIdx >= 0)
        {
            prerelease = text[(dashIdx + 1)..];
            text = text[..dashIdx];
            if (!IsValidPrerelease(prerelease))
            {
                return false;
            }
        }

        var parts = text.Split('.');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        if (!TryParseNonNegativeInt(parts[0], out var major)
            || !TryParseNonNegativeInt(parts[1], out var minor))
        {
            return false;
        }

        int patch = 0;
        if (parts.Length == 3 && !TryParseNonNegativeInt(parts[2], out patch))
        {
            return false;
        }

        version = new SemanticVersion(major, minor, patch, prerelease);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        // 正式版优先级高于预发布版
        bool thisPre = Prerelease != null;
        bool otherPre = other.Prerelease != null;
        if (!thisPre && !otherPre) return 0;
        if (!thisPre) return 1;
        if (!otherPre) return -1;

        var leftIds = Prerelease!.Split('.');
        var rightIds = other.Prerelease!.Split('.');
        int minLen = Math.Min(leftIds.Length, rightIds.Length);
        for (int i = 0; i < minLen; i++)
        {
            cmp = ComparePrereleaseIdentifier(leftIds[i], rightIds[i]);
            if (cmp != 0) return cmp;
        }
        return leftIds.Length.CompareTo(rightIds.Length);
    }

    public bool Equals(SemanticVersion other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemanticVersion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease);

    public override string ToString() => Prerelease == null
        ? $"{Major}.{Minor}.{Patch}"
        : $"{Major}.{Minor}.{Patch}-{Prerelease}";

    public static bool operator ==(SemanticVersion left, SemanticVersion right) => left.Equals(right);
    public static bool operator !=(SemanticVersion left, SemanticVersion right) => !left.Equals(right);
    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;

    private static int ComparePrereleaseIdentifier(string left, string right)
    {
        bool leftNum = AllAsciiDigits(left);
        bool rightNum = AllAsciiDigits(right);
        if (leftNum && rightNum)
        {
            // 先去前导零按长度与字典序比较，兼容任意长度数字段且不溢出
            var lt = TrimLeadingZeros(left);
            var rt = TrimLeadingZeros(right);
            int lenCmp = lt.Length.CompareTo(rt.Length);
            return lenCmp != 0 ? lenCmp : string.CompareOrdinal(lt, rt);
        }
        // 纯数字标识优先级低于非数字标识
        if (leftNum) return -1;
        if (rightNum) return 1;
        return string.CompareOrdinal(left, right);
    }

    private static string TrimLeadingZeros(string digits)
    {
        int i = 0;
        while (i < digits.Length - 1 && digits[i] == '0')
        {
            i++;
        }
        return digits[i..];
    }

    private static bool IsValidPrerelease(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        foreach (var id in text.Split('.'))
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }
            foreach (char c in id)
            {
                bool ok = (c >= '0' && c <= '9')
                    || (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || c == '-';
                if (!ok)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool TryParseNonNegativeInt(string part, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(part) || !AllAsciiDigits(part))
        {
            return false;
        }
        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool AllAsciiDigits(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        foreach (char c in text)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// 零第三方依赖的 GitHub Releases 版本检查器（REST API 主通道 + /releases/latest 302 重定向兜底）。
/// </summary>
public static class UpdateChecker
{
    private const string TagPathMarker = "/releases/tag/";

    /// <summary>
    /// 读取指定程序集（默认 Core 程序集）的当前语义化版本号。
    /// </summary>
    public static string GetCurrentVersion(Assembly? assembly = null)
    {
        var asm = assembly ?? typeof(UpdateChecker).Assembly;
        var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoAttr))
        {
            var raw = infoAttr.Trim();
            var plusIdx = raw.IndexOf('+');
            if (plusIdx > 0)
            {
                raw = raw[..plusIdx];
            }
            if (raw.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                raw = raw[1..];
            }
            if (!string.IsNullOrWhiteSpace(raw))
            {
                return raw;
            }
        }

        var asmVer = asm.GetName().Version;
        if (asmVer != null)
        {
            int patch = asmVer.Build >= 0 ? asmVer.Build : 0;
            return $"{asmVer.Major}.{asmVer.Minor}.{patch}";
        }

        return "0.0.0";
    }

    /// <summary>
    /// 异步检查 GitHub Releases 最新版本（全部网络/解析异常均封装为 Failed，不抛出）。
    /// </summary>
    public static Task<UpdateCheckResult> CheckForUpdatesAsync(
        UpdateCheckConfig cfg,
        CancellationToken cancellationToken = default) =>
        CheckForUpdatesAsync(cfg, GetCurrentVersion(), customHandler: null, cancellationToken);

    /// <summary>
    /// 供单元测试注入当前版本号与自定义 HttpMessageHandler 的内部入口。
    /// </summary>
    internal static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        UpdateCheckConfig cfg,
        string currentVersionText,
        HttpMessageHandler? customHandler = null,
        CancellationToken cancellationToken = default)
    {
        if (!SemanticVersion.TryParse(currentVersionText, out var currentSemVer))
        {
            return Failed(currentVersionText, $"无法解析当前版本号: '{currentVersionText}'");
        }
        var currentNormalized = currentSemVer.ToString();

        var repo = cfg.Repository?.Trim() ?? string.Empty;
        if (!UpdateCheckConfig.IsValidRepository(repo))
        {
            return Failed(currentNormalized, $"无效的 GitHub 仓库标识: '{cfg.Repository}'");
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(cfg.TimeoutSeconds, 1, 60));
        HttpMessageHandler handler = customHandler ?? new HttpClientHandler { AllowAutoRedirect = false };
        bool disposeHandler = customHandler == null;

        try
        {
            using var http = new HttpClient(handler, disposeHandler)
            {
                Timeout = timeout
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"StardewHeadlessServer/{currentNormalized}");
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            if (cfg.IncludePrerelease)
            {
                return await CheckViaReleasesListAsync(http, repo, currentSemVer, cancellationToken).ConfigureAwait(false);
            }

            string? apiError;
            try
            {
                var apiResult = await CheckViaLatestApiAsync(http, repo, currentSemVer, cancellationToken).ConfigureAwait(false);
                if (apiResult.Result != null)
                {
                    return apiResult.Result;
                }
                apiError = apiResult.Error;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Failed(currentNormalized, "更新检查已取消。");
            }
            catch (Exception ex)
            {
                apiError = FormatExceptionMessage(ex);
            }

            // 主通道失败（例如匿名 API 限流 HTTP 403），尝试 /releases/latest 重定向兜底
            if (cancellationToken.IsCancellationRequested)
            {
                return Failed(currentNormalized, "更新检查已取消。");
            }

            return await CheckViaLatestRedirectAsync(http, repo, currentSemVer, apiError, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Failed(currentNormalized, "更新检查已取消。");
        }
        catch (TaskCanceledException)
        {
            return Failed(currentNormalized, $"请求超时（{timeout.TotalSeconds:0}s）。");
        }
        catch (Exception ex)
        {
            return Failed(currentNormalized, FormatExceptionMessage(ex));
        }
    }

    /// <summary>
    /// 将检查结果格式化为简洁清晰的中文日志行列表。
    /// </summary>
    public static IReadOnlyList<string> FormatLogLines(UpdateCheckResult result, bool verboseOrExplicit)
    {
        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable:
            {
                var urlSuffix = string.IsNullOrWhiteSpace(result.ReleaseUrl) ? string.Empty : $" ({result.ReleaseUrl})";
                return new[]
                {
                    $"[UPDATE] 发现新版本: v{result.CurrentVersion} -> v{result.LatestVersion}{urlSuffix}",
                    "[UPDATE] 可前往上述发布页下载对应平台发行包并替换二进制完成升级（可用 --no-update-check 关闭检查）。"
                };
            }
            case UpdateCheckStatus.UpToDate:
                return verboseOrExplicit
                    ? new[] { $"[UPDATE] 当前已是最新版本: v{result.CurrentVersion}" }
                    : Array.Empty<string>();
            case UpdateCheckStatus.AheadOfLatest:
                return verboseOrExplicit
                    ? new[] { $"[UPDATE] 当前版本 (v{result.CurrentVersion}) 高于最新发布版本 (v{result.LatestVersion})。" }
                    : Array.Empty<string>();
            case UpdateCheckStatus.Failed:
            default:
                return new[] { $"[UPDATE] 检查更新失败（不影响服务器运行）: {result.ErrorMessage ?? "未知错误"}" };
        }
    }

    private static async Task<(UpdateCheckResult? Result, string? Error)> CheckViaLatestApiAsync(
        HttpClient http,
        string repo,
        SemanticVersion current,
        CancellationToken cancellationToken)
    {
        var apiUrl = $"https://api.github.com/repos/{repo}/releases/latest";
        using var response = await http.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return (null, $"GitHub API 返回 HTTP {(int)response.StatusCode}");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, "GitHub API 响应格式无效。");
        }

        if (GetBoolProperty(root, "draft"))
        {
            return (null, "最新发布仍为草稿状态。");
        }

        var tagName = GetStringProperty(root, "tag_name");
        if (!SemanticVersion.TryParse(tagName, out var latest))
        {
            return (null, $"无法解析远端版本标签: '{tagName}'");
        }

        var htmlUrl = GetStringProperty(root, "html_url")
            ?? $"https://github.com/{repo}/releases/tag/{Uri.EscapeDataString(tagName!.Trim())}";
        var name = GetStringProperty(root, "name");
        var publishedAt = GetDateTimeOffsetProperty(root, "published_at");
        bool isPrerelease = GetBoolProperty(root, "prerelease");

        return (CompareAndBuild(current, latest, htmlUrl, name, publishedAt, isPrerelease, usedRedirectFallback: false), null);
    }

    private static async Task<UpdateCheckResult> CheckViaLatestRedirectAsync(
        HttpClient http,
        string repo,
        SemanticVersion current,
        string? apiError,
        CancellationToken cancellationToken)
    {
        var latestPageUrl = $"https://github.com/{repo}/releases/latest";
        try
        {
            using var response = await http.GetAsync(latestPageUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            Uri? targetUri = null;
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location != null)
            {
                targetUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(new Uri(latestPageUrl), response.Headers.Location);
            }
            else if (response.IsSuccessStatusCode && response.RequestMessage?.RequestUri != null)
            {
                targetUri = response.RequestMessage.RequestUri;
            }

            if (targetUri == null)
            {
                return Failed(current.ToString(), MergeError(apiError, $"重定向兜底返回 HTTP {(int)response.StatusCode}"));
            }

            var path = targetUri.AbsolutePath;
            var markerIdx = path.IndexOf(TagPathMarker, StringComparison.OrdinalIgnoreCase);
            if (markerIdx < 0)
            {
                return Failed(current.ToString(), MergeError(apiError, "未在重定向地址中找到 /releases/tag/（仓库可能尚无正式 Release）。"));
            }

            var rawTag = Uri.UnescapeDataString(path[(markerIdx + TagPathMarker.Length)..].TrimEnd('/'));
            if (rawTag.Contains('/'))
            {
                rawTag = rawTag[..rawTag.IndexOf('/')];
            }
            if (!SemanticVersion.TryParse(rawTag, out var latest))
            {
                return Failed(current.ToString(), MergeError(apiError, $"无法解析重定向标签版本号: '{rawTag}'"));
            }

            return CompareAndBuild(
                current,
                latest,
                targetUri.ToString(),
                releaseName: rawTag,
                publishedAtUtc: null,
                isPrerelease: latest.Prerelease != null,
                usedRedirectFallback: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Failed(current.ToString(), "更新检查已取消。");
        }
        catch (TaskCanceledException)
        {
            return Failed(current.ToString(), MergeError(apiError, "重定向兜底请求超时。"));
        }
        catch (Exception ex)
        {
            return Failed(current.ToString(), MergeError(apiError, FormatExceptionMessage(ex)));
        }
    }

    private static async Task<UpdateCheckResult> CheckViaReleasesListAsync(
        HttpClient http,
        string repo,
        SemanticVersion current,
        CancellationToken cancellationToken)
    {
        var apiUrl = $"https://api.github.com/repos/{repo}/releases?per_page=10";
        using var response = await http.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return Failed(current.ToString(), $"GitHub Releases API 返回 HTTP {(int)response.StatusCode}");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return Failed(current.ToString(), "GitHub Releases API 响应格式无效。");
        }

        bool found = false;
        SemanticVersion bestVer = default;
        string? bestUrl = null;
        string? bestName = null;
        DateTimeOffset? bestPublished = null;
        bool bestPrerelease = false;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || GetBoolProperty(item, "draft"))
            {
                continue;
            }
            var tagName = GetStringProperty(item, "tag_name");
            if (!SemanticVersion.TryParse(tagName, out var candidate))
            {
                continue;
            }
            if (!found || candidate > bestVer)
            {
                found = true;
                bestVer = candidate;
                bestUrl = GetStringProperty(item, "html_url")
                    ?? $"https://github.com/{repo}/releases/tag/{Uri.EscapeDataString(tagName!.Trim())}";
                bestName = GetStringProperty(item, "name");
                bestPublished = GetDateTimeOffsetProperty(item, "published_at");
                bestPrerelease = GetBoolProperty(item, "prerelease");
            }
        }

        if (!found)
        {
            return Failed(current.ToString(), "未找到可用的 GitHub Release 版本。");
        }

        return CompareAndBuild(current, bestVer, bestUrl, bestName, bestPublished, bestPrerelease, usedRedirectFallback: false);
    }

    private static UpdateCheckResult CompareAndBuild(
        SemanticVersion current,
        SemanticVersion latest,
        string? releaseUrl,
        string? releaseName,
        DateTimeOffset? publishedAtUtc,
        bool isPrerelease,
        bool usedRedirectFallback)
    {
        int cmp = latest.CompareTo(current);
        var status = cmp > 0
            ? UpdateCheckStatus.UpdateAvailable
            : cmp == 0
                ? UpdateCheckStatus.UpToDate
                : UpdateCheckStatus.AheadOfLatest;

        return new UpdateCheckResult(
            status,
            current.ToString(),
            latest.ToString(),
            releaseUrl,
            releaseName,
            publishedAtUtc,
            isPrerelease,
            usedRedirectFallback,
            ErrorMessage: null);
    }

    private static UpdateCheckResult Failed(string currentVersion, string message) =>
        new(
            UpdateCheckStatus.Failed,
            currentVersion,
            LatestVersion: null,
            ReleaseUrl: null,
            ReleaseName: null,
            PublishedAtUtc: null,
            IsPrerelease: false,
            UsedRedirectFallback: false,
            ErrorMessage: message);

    private static string? GetStringProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetBoolProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? GetDateTimeOffsetProperty(JsonElement obj, string name)
    {
        var text = GetStringProperty(obj, name);
        if (!string.IsNullOrWhiteSpace(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return parsed.ToUniversalTime();
        }
        return null;
    }

    private static string MergeError(string? primary, string fallback) =>
        string.IsNullOrWhiteSpace(primary) ? fallback : $"{primary}；兜底失败: {fallback}";

    private static string FormatExceptionMessage(Exception ex) =>
        ex is HttpRequestException hre ? hre.Message : $"{ex.GetType().Name}: {ex.Message}";
}
