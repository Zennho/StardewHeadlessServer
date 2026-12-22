using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 零依赖通用 HTTP/1.1 稳健下载工具（支持 GITHUB_MIRROR 镜像加速、备用镜像回退、停滞/低速熔断与进度日志）。
/// </summary>
public static class DownloadHelper
{
    /// <summary>默认内置 GitHub 备用加速镜像前缀（直连失败或停滞时自动切换）。</summary>
    public const string DefaultFallbackGitHubMirror = "https://gh-proxy.org/";

    /// <summary>环境变量名：GitHub 加速镜像前缀（设为 off / none / false / direct 可禁用内置备用镜像）。</summary>
    public const string GitHubMirrorEnvVar = "GITHUB_MIRROR";

    private const string UserAgentHeader = "StardewHeadlessServer";
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// 读取环境变量 GITHUB_MIRROR（去除首尾空白；未设置或全空白时返回 null）。
    /// </summary>
    public static string? GetConfiguredGitHubMirror()
    {
        var raw = Environment.GetEnvironmentVariable(GitHubMirrorEnvVar);
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    /// <summary>
    /// 判断镜像配置是否显式禁用了 GitHub 加速/回退。
    /// </summary>
    public static bool IsMirrorDisabled(string? mirror)
    {
        if (string.IsNullOrWhiteSpace(mirror))
        {
            return false;
        }
        return mirror.Trim().ToLowerInvariant() is "off" or "none" or "false" or "direct";
    }

    /// <summary>
    /// 判断 URL 是否指向 GitHub 官方域名（github.com / raw.githubusercontent.com）。
    /// </summary>
    public static bool IsGitHubUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }
        return url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 为 GitHub URL 拼接规范化加速镜像前缀（自动补齐末尾斜杠、避免重复包裹、忽略非 GitHub 链接与禁用值）。
    /// </summary>
    public static string ApplyGitHubMirror(string url, string? mirrorPrefix)
    {
        if (string.IsNullOrWhiteSpace(url)
            || string.IsNullOrWhiteSpace(mirrorPrefix)
            || IsMirrorDisabled(mirrorPrefix)
            || !IsGitHubUrl(url))
        {
            return url;
        }

        var prefix = mirrorPrefix.Trim().TrimEnd('/') + "/";
        if (url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }
        return prefix + url;
    }

    /// <summary>
    /// 生成去重后的有序下载候选 URL 列表。
    /// 规则：
    /// 1) 非 GitHub URL 或显式禁用镜像 -> 仅保留原始 URL；
    /// 2) 显式指定了镜像前缀 -> 镜像 URL 优先，原始 URL 兜底；
    /// 3) 未显式指定镜像前缀 -> 原始 URL 优先，允许内置回退时追加默认备用镜像。
    /// </summary>
    public static IReadOnlyList<string> BuildCandidateUrls(
        string originalUrl,
        string? explicitMirror = null,
        bool includeBuiltInFallback = true)
    {
        var result = new List<string>(2);
        void AddUnique(string u)
        {
            if (!string.IsNullOrWhiteSpace(u) && !result.Contains(u, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(u);
            }
        }

        if (!IsGitHubUrl(originalUrl) || IsMirrorDisabled(explicitMirror))
        {
            AddUnique(originalUrl);
            return result;
        }

        if (!string.IsNullOrWhiteSpace(explicitMirror))
        {
            AddUnique(ApplyGitHubMirror(originalUrl, explicitMirror));
            AddUnique(originalUrl);
            return result;
        }

        AddUnique(originalUrl);
        if (includeBuiltInFallback)
        {
            AddUnique(ApplyGitHubMirror(originalUrl, DefaultFallbackGitHubMirror));
        }
        return result;
    }

    /// <summary>
    /// 使用 HTTP/1.1 执行带停滞/低速熔断、自动重试、备用镜像回退与进度日志的原子文件下载。
    /// </summary>
    public static void DownloadFileWithFallback(
        string originalUrl,
        string destinationPath,
        Action<string> logInfo,
        Action<string> logWarn,
        string logTag = "DOWNLOAD",
        string? explicitMirror = null,
        bool includeBuiltInFallback = true,
        int maxAttemptsPerCandidate = 2,
        TimeSpan? connectTimeout = null,
        TimeSpan? stallTimeout = null,
        long minBytesPerSecond = 4096,
        HttpMessageHandler? customHandler = null)
    {
        if (string.IsNullOrWhiteSpace(originalUrl))
        {
            throw new ArgumentException("下载 URL 不能为空。", nameof(originalUrl));
        }
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            throw new ArgumentException("目标文件路径不能为空。", nameof(destinationPath));
        }

        var fullDest = Path.GetFullPath(destinationPath);
        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        var partPath = fullDest + ".part";
        var effectiveAttempts = Math.Max(1, maxAttemptsPerCandidate);
        var effectiveConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(15);
        var effectiveStallTimeout = stallTimeout ?? TimeSpan.FromSeconds(20);
        var candidates = BuildCandidateUrls(originalUrl, explicitMirror, includeBuiltInFallback);

        HttpMessageHandler handler = customHandler ?? new SocketsHttpHandler
        {
            ConnectTimeout = effectiveConnectTimeout,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        bool disposeHandler = customHandler == null;

        var errors = new List<string>();
        try
        {
            using var http = new HttpClient(handler, disposeHandler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };

            for (int c = 0; c < candidates.Count; c++)
            {
                var url = candidates[c];
                for (int attempt = 1; attempt <= effectiveAttempts; attempt++)
                {
                    try
                    {
                        logInfo(attempt == 1
                            ? $"[{logTag}] 正在下载: {url}"
                            : $"[{logTag}] 正在重试（{attempt}/{effectiveAttempts}）: {url}");

                        DownloadSingleAttempt(
                            http,
                            url,
                            partPath,
                            logInfo,
                            logTag,
                            effectiveConnectTimeout,
                            effectiveStallTimeout,
                            minBytesPerSecond);

                        File.Move(partPath, fullDest, overwrite: true);
                        return;
                    }
                    catch (Exception ex)
                    {
                        TryDeleteFile(partPath);
                        var msg = $"{url} (尝试 {attempt}/{effectiveAttempts}): {ex.Message}";
                        errors.Add(msg);

                        if (attempt < effectiveAttempts)
                        {
                            logWarn($"[{logTag}] 下载失败，准备重试: {ex.Message}");
                            Thread.Sleep(500);
                        }
                        else if (c < candidates.Count - 1)
                        {
                            logWarn($"[{logTag}] 当前源不可用（{ex.Message}），正在自动切换备用源: {candidates[c + 1]}");
                        }
                    }
                }
            }
        }
        finally
        {
            TryDeleteFile(partPath);
        }

        throw new InvalidOperationException(
            $"下载失败（已尝试 {candidates.Count} 个源）: {string.Join(" | ", errors)}。" +
            "如服务器直连 GitHub 较慢或受限，可设置环境变量 GITHUB_MIRROR（如 https://gh-proxy.org/）后重试。");
    }

    private static void DownloadSingleAttempt(
        HttpClient http,
        string url,
        string partPath,
        Action<string> logInfo,
        string logTag,
        TimeSpan headerTimeout,
        TimeSpan stallTimeout,
        long minBytesPerSecond)
    {
        TryDeleteFile(partPath);

        using var request = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.UserAgent.ParseAdd(UserAgentHeader);

        using var headerCts = new CancellationTokenSource(headerTimeout);
        HttpResponseMessage response;
        try
        {
            response = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                .GetAwaiter()
                .GetResult();
        }
        catch (OperationCanceledException) when (headerCts.IsCancellationRequested)
        {
            throw new TimeoutException($"连接或等待响应头超时（>{headerTimeout.TotalSeconds:0.#}s）");
        }

        using (response)
        {
            response.EnsureSuccessStatusCode();

            long? expectedLength = response.Content.Headers.ContentLength;
            using var netStream = response.Content.ReadAsStreamAsync(headerCts.Token).GetAwaiter().GetResult();
            using var fileStream = File.Create(partPath);

            var buffer = new byte[BufferSize];
            long totalRead = 0;
            var totalWatch = Stopwatch.StartNew();
            var progressWatch = Stopwatch.StartNew();
            var windowWatch = Stopwatch.StartNew();
            long windowBytes = 0;
            int lastPercent = -1;

            while (true)
            {
                using var readCts = new CancellationTokenSource(stallTimeout);
                int read;
                try
                {
                    read = netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }
                catch (OperationCanceledException) when (readCts.IsCancellationRequested)
                {
                    throw new TimeoutException($"数据读取停滞超过 {stallTimeout.TotalSeconds:0.#}s");
                }

                if (read <= 0)
                {
                    break;
                }

                fileStream.Write(buffer, 0, read);
                totalRead += read;
                windowBytes += read;

                // 低速熔断：连续窗口时间内平均吞吐低于阈值时立即切换重试/备用镜像
                if (minBytesPerSecond > 0 && windowWatch.Elapsed >= stallTimeout)
                {
                    double windowSpeed = windowBytes / Math.Max(0.001, windowWatch.Elapsed.TotalSeconds);
                    if (windowSpeed < minBytesPerSecond)
                    {
                        throw new TimeoutException(
                            $"下载速率过低（{FormatSpeed(windowSpeed)} < {FormatSpeed(minBytesPerSecond)}），已熔断切换源");
                    }
                    windowWatch.Restart();
                    windowBytes = 0;
                }

                double avgSpeed = totalRead / Math.Max(0.001, totalWatch.Elapsed.TotalSeconds);
                if (expectedLength.HasValue && expectedLength.Value > 0)
                {
                    int pct = (int)Math.Min(100, totalRead * 100L / expectedLength.Value);
                    if (pct >= lastPercent + 10 || progressWatch.Elapsed >= TimeSpan.FromSeconds(3))
                    {
                        lastPercent = pct;
                        progressWatch.Restart();
                        logInfo($"[{logTag}] 下载进度: {pct}% ({FormatBytes(totalRead)} / {FormatBytes(expectedLength.Value)}, {FormatSpeed(avgSpeed)})");
                    }
                }
                else if (progressWatch.Elapsed >= TimeSpan.FromSeconds(3))
                {
                    progressWatch.Restart();
                    logInfo($"[{logTag}] 已下载: {FormatBytes(totalRead)} ({FormatSpeed(avgSpeed)})");
                }
            }

            if (expectedLength.HasValue && expectedLength.Value >= 0 && totalRead != expectedLength.Value)
            {
                throw new IOException($"下载内容不完整（已接收 {totalRead} 字节，预期 {expectedLength.Value} 字节）");
            }

            double finalSpeed = totalRead / Math.Max(0.001, totalWatch.Elapsed.TotalSeconds);
            logInfo($"[{logTag}] 下载完成: {FormatBytes(totalRead)} ({FormatSpeed(finalSpeed)})");
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024L)
        {
            return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        }
        if (bytes >= 1024L)
        {
            return $"{bytes / 1024.0:0.0} KB";
        }
        return $"{bytes} B";
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond >= 1024.0 * 1024.0)
        {
            return $"{bytesPerSecond / (1024.0 * 1024.0):0.00} MB/s";
        }
        if (bytesPerSecond >= 1024.0)
        {
            return $"{bytesPerSecond / 1024.0:0.0} KB/s";
        }
        return $"{bytesPerSecond:0} B/s";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 忽略临时文件清理异常
        }
    }
}
