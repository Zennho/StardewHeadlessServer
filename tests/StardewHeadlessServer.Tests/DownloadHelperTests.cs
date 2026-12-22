using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

/// <summary>
/// DownloadHelper 与 SmapiInstaller 三层版本探测离线单元测试。
/// </summary>
[Collection("EnvVars")]
public class DownloadHelperTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // 持续阻塞直至被读停滞超时令牌取消
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public void DownloadHelper_ApplyGitHubMirror_NormalizesAndGuardsUrls()
    {
        const string ghUrl = "https://github.com/Pathoschild/SMAPI/releases/download/4.5.2/SMAPI-4.5.2-installer.zip";
        const string rawUrl = "https://raw.githubusercontent.com/owner/repo/main/file.txt";
        const string nonGhUrl = "https://example.com/archive.zip";

        Assert.Equal("https://gh-proxy.org/" + ghUrl, DownloadHelper.ApplyGitHubMirror(ghUrl, "https://gh-proxy.org"));
        Assert.Equal("https://gh-proxy.org/" + ghUrl, DownloadHelper.ApplyGitHubMirror(ghUrl, "  https://gh-proxy.org/  "));
        Assert.Equal("https://gh-proxy.org/" + rawUrl, DownloadHelper.ApplyGitHubMirror(rawUrl, "https://gh-proxy.org/"));

        // 避免重复包裹与误代理非 GitHub 链接
        var alreadyMirrored = "https://gh-proxy.org/" + ghUrl;
        Assert.Equal(alreadyMirrored, DownloadHelper.ApplyGitHubMirror(alreadyMirrored, "https://gh-proxy.org/"));
        Assert.Equal(nonGhUrl, DownloadHelper.ApplyGitHubMirror(nonGhUrl, "https://gh-proxy.org/"));

        // 禁用值原样返回
        Assert.Equal(ghUrl, DownloadHelper.ApplyGitHubMirror(ghUrl, "off"));
        Assert.Equal(ghUrl, DownloadHelper.ApplyGitHubMirror(ghUrl, "NONE"));
        Assert.Equal(ghUrl, DownloadHelper.ApplyGitHubMirror(ghUrl, "false"));
        Assert.Equal(ghUrl, DownloadHelper.ApplyGitHubMirror(ghUrl, "direct"));
        Assert.Equal(ghUrl, DownloadHelper.ApplyGitHubMirror(ghUrl, ""));
    }

    [Fact]
    public void DownloadHelper_BuildCandidateUrls_RespectsPriorityAndFallbackToggle()
    {
        const string ghUrl = "https://github.com/Pathoschild/SMAPI/releases/download/4.5.2/SMAPI-4.5.2-installer.zip";
        const string nonGhUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz";

        Assert.Equal(new[] { nonGhUrl }, DownloadHelper.BuildCandidateUrls(nonGhUrl, "https://gh-proxy.org/"));
        Assert.Equal(new[] { ghUrl }, DownloadHelper.BuildCandidateUrls(ghUrl, "off"));
        Assert.Equal(new[] { ghUrl }, DownloadHelper.BuildCandidateUrls(ghUrl, explicitMirror: null, includeBuiltInFallback: false));

        Assert.Equal(
            new[] { ghUrl, DownloadHelper.DefaultFallbackGitHubMirror + ghUrl },
            DownloadHelper.BuildCandidateUrls(ghUrl, explicitMirror: null, includeBuiltInFallback: true));

        Assert.Equal(
            new[] { "https://my-mirror.example/" + ghUrl, ghUrl },
            DownloadHelper.BuildCandidateUrls(ghUrl, explicitMirror: "https://my-mirror.example"));
    }

    [Fact]
    public void DownloadHelper_DownloadFileWithFallback_SwitchesMirrorOnFailureAndLogsProgress()
    {
        const string ghUrl = "https://github.com/Pathoschild/SMAPI/releases/download/4.5.2/SMAPI-4.5.2-installer.zip";
        var payload = Encoding.UTF8.GetBytes("smapi-zip-payload-content-0123456789");
        var requested = new List<string>();
        var infos = new List<string>();
        var warns = new List<string>();
        var tmpFile = Path.Combine(Path.GetTempPath(), $"sd_dl_ok_{Guid.NewGuid():N}.zip");

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            Assert.Equal(HttpVersion.Version11, req.Version);
            var url = req.RequestUri!.ToString();
            requested.Add(url);

            if (url == ghUrl)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }

            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        });

        try
        {
            DownloadHelper.DownloadFileWithFallback(
                ghUrl,
                tmpFile,
                infos.Add,
                warns.Add,
                logTag: "SMAPI",
                explicitMirror: null,
                includeBuiltInFallback: true,
                maxAttemptsPerCandidate: 2,
                connectTimeout: TimeSpan.FromSeconds(5),
                stallTimeout: TimeSpan.FromSeconds(5),
                minBytesPerSecond: 0,
                customHandler: handler);

            Assert.Equal(payload, File.ReadAllBytes(tmpFile));
            Assert.False(File.Exists(tmpFile + ".part"));
            Assert.Contains(ghUrl, requested);
            Assert.Contains(DownloadHelper.DefaultFallbackGitHubMirror + ghUrl, requested);
            Assert.Contains(infos, m => m.Contains("下载进度:"));
            Assert.Contains(infos, m => m.Contains("下载完成:"));
            Assert.Contains(warns, m => m.Contains("正在自动切换备用源"));
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
            if (File.Exists(tmpFile + ".part")) File.Delete(tmpFile + ".part");
        }
    }

    [Fact]
    public void DownloadHelper_DownloadFileWithFallback_AbortsStalledStreamAndFallsBack()
    {
        const string ghUrl = "https://github.com/Pathoschild/SMAPI/releases/download/4.5.2/SMAPI-4.5.2-installer.zip";
        var payload = Encoding.UTF8.GetBytes("recovered-from-mirror");
        var infos = new List<string>();
        var warns = new List<string>();
        var tmpFile = Path.Combine(Path.GetTempPath(), $"sd_dl_stall_{Guid.NewGuid():N}.zip");

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url == ghUrl)
            {
                var stalledResp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new StallingStream())
                };
                return Task.FromResult(stalledResp);
            }

            var okResp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            okResp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(okResp);
        });

        try
        {
            DownloadHelper.DownloadFileWithFallback(
                ghUrl,
                tmpFile,
                infos.Add,
                warns.Add,
                logTag: "SMAPI",
                explicitMirror: null,
                includeBuiltInFallback: true,
                maxAttemptsPerCandidate: 1,
                connectTimeout: TimeSpan.FromSeconds(5),
                stallTimeout: TimeSpan.FromMilliseconds(150),
                minBytesPerSecond: 0,
                customHandler: handler);

            Assert.Equal(payload, File.ReadAllBytes(tmpFile));
            Assert.Contains(warns, m => m.Contains("数据读取停滞"));
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
            if (File.Exists(tmpFile + ".part")) File.Delete(tmpFile + ".part");
        }
    }

    [Fact]
    public void SmapiInstaller_ResolveDownloadUrl_FallsBackToRedirectAndDefaultVersion()
    {
        var prevMirror = Environment.GetEnvironmentVariable(DownloadHelper.GitHubMirrorEnvVar);
        Environment.SetEnvironmentVariable(DownloadHelper.GitHubMirrorEnvVar, null);
        try
        {
            var cfg = new ModsConfig { SmapiVersion = "latest" };

            // 1. API 失败时回退 302 重定向解析
            using (var redirectHandler = new StubHttpMessageHandler((req, _) =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("api.github.com", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                }

                var redir = new HttpResponseMessage(HttpStatusCode.Redirect);
                redir.Headers.Location = new Uri("https://github.com/Pathoschild/SMAPI/releases/tag/4.9.9");
                return Task.FromResult(redir);
            }))
            {
                var warns = new List<string>();
                var resolved = SmapiInstaller.ResolveDownloadUrl(cfg, _ => { }, warns.Add, redirectHandler);
                Assert.Equal(
                    "https://github.com/Pathoschild/SMAPI/releases/download/4.9.9/SMAPI-4.9.9-installer.zip",
                    resolved);
                Assert.NotEmpty(warns);
            }

            // 2. API 与 302 均失败时回退至内置稳定版本
            using (var failHandler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))))
            {
                var warns = new List<string>();
                var resolved = SmapiInstaller.ResolveDownloadUrl(cfg, _ => { }, warns.Add, failHandler);
                Assert.Equal(
                    $"https://github.com/Pathoschild/SMAPI/releases/download/{SmapiInstaller.DefaultSmapiFallbackVersion}/SMAPI-{SmapiInstaller.DefaultSmapiFallbackVersion}-installer.zip",
                    resolved);
                Assert.Contains(warns, m => m.Contains(SmapiInstaller.DefaultSmapiFallbackVersion));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(DownloadHelper.GitHubMirrorEnvVar, prevMirror);
        }
    }
}
