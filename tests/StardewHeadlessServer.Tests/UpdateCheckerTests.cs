using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

[CollectionDefinition("EnvVars", DisableParallelization = true)]
public sealed class EnvVarsCollectionDefinition
{
}

/// <summary>
/// SemanticVersion、UpdateChecker 与 ServerConfig.UpdateCheck 离线单元测试。
/// </summary>
[Collection("EnvVars")]
public class UpdateCheckerTests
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

    [Fact]
    public void SemanticVersion_ParseAndCompare_FollowsSemVerRules()
    {
        Assert.True(SemanticVersion.TryParse("v1.5.0", out var v150));
        Assert.Equal("1.5.0", v150.ToString());

        Assert.True(SemanticVersion.TryParse("1.6", out var v160));
        Assert.Equal("1.6.0", v160.ToString());

        Assert.True(SemanticVersion.TryParse("V2.0.1+build.42", out var v201Build));
        Assert.True(SemanticVersion.TryParse("2.0.1+other", out var v201Other));
        Assert.Equal(v201Build, v201Other);

        Assert.True(SemanticVersion.TryParse("1.6.0-alpha.1", out var alpha1));
        Assert.True(SemanticVersion.TryParse("1.6.0-alpha.2", out var alpha2));
        Assert.True(SemanticVersion.TryParse("1.6.0-alpha.10", out var alpha10));
        Assert.True(SemanticVersion.TryParse("1.6.0-alpha.beta", out var alphaBeta));
        Assert.True(SemanticVersion.TryParse("1.6.0-beta", out var beta));

        Assert.True(v150 < v160);
        Assert.True(alpha1 < alpha2);
        Assert.True(alpha2 < alpha10);
        Assert.True(alpha10 < alphaBeta);
        Assert.True(alphaBeta < beta);
        Assert.True(beta < v160);

        Assert.False(SemanticVersion.TryParse("", out _));
        Assert.False(SemanticVersion.TryParse("v", out _));
        Assert.False(SemanticVersion.TryParse("1", out _));
        Assert.False(SemanticVersion.TryParse("1.2.3.4", out _));
        Assert.False(SemanticVersion.TryParse("1.2.3-", out _));
        Assert.False(SemanticVersion.TryParse("1.2.3+", out _));
        Assert.False(SemanticVersion.TryParse("1.2.3-alpha..1", out _));
    }

    [Fact]
    public void UpdateChecker_GetCurrentVersion_ReturnsAssemblySemVer()
    {
        var current = UpdateChecker.GetCurrentVersion();
        var rawInfo = typeof(UpdateChecker).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.False(string.IsNullOrWhiteSpace(rawInfo));
        var expected = rawInfo!.Split('+')[0].TrimStart('v', 'V');
        Assert.Equal(expected, current);
        Assert.NotEqual("0.0.0", current);
        Assert.True(SemanticVersion.TryParse(current, out _));
    }

    [Fact]
    public async Task UpdateChecker_GitHubApi_DetectsUpdateUpToDateAndAhead()
    {
        var cfg = new UpdateCheckConfig { Repository = "Zennho/StardewHeadlessServer", TimeoutSeconds = 5 };

        using var newerHandler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                {
                  "tag_name": "v1.6.0",
                  "name": "StardewHeadlessServer v1.6.0",
                  "html_url": "https://github.com/Zennho/StardewHeadlessServer/releases/tag/v1.6.0",
                  "published_at": "2026-12-21T00:00:00Z",
                  "prerelease": false,
                  "draft": false
                }
                """,
                Encoding.UTF8,
                "application/json")
        }));

        var updateRes = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.5.0", newerHandler);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, updateRes.Status);
        Assert.Equal("1.5.0", updateRes.CurrentVersion);
        Assert.Equal("1.6.0", updateRes.LatestVersion);
        Assert.Equal("https://github.com/Zennho/StardewHeadlessServer/releases/tag/v1.6.0", updateRes.ReleaseUrl);
        Assert.False(updateRes.UsedRedirectFallback);
        var logLines = UpdateChecker.FormatLogLines(updateRes, verboseOrExplicit: false);
        Assert.Equal(2, logLines.Count);
        Assert.Contains("v1.5.0 -> v1.6.0", logLines[0]);

        var sameRes = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.6.0", newerHandler);
        Assert.Equal(UpdateCheckStatus.UpToDate, sameRes.Status);
        Assert.Empty(UpdateChecker.FormatLogLines(sameRes, verboseOrExplicit: false));
        Assert.Single(UpdateChecker.FormatLogLines(sameRes, verboseOrExplicit: true));

        var aheadRes = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.7.0", newerHandler);
        Assert.Equal(UpdateCheckStatus.AheadOfLatest, aheadRes.Status);
        Assert.Single(UpdateChecker.FormatLogLines(aheadRes, verboseOrExplicit: true));
    }

    [Fact]
    public async Task UpdateChecker_ApiRateLimited_FallsBackToLatestRedirect()
    {
        var cfg = new UpdateCheckConfig { Repository = "Zennho/StardewHeadlessServer", TimeoutSeconds = 5 };

        // 1. 相对路径 Location 兜底成功
        using var relativeRedirectHandler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "api.github.com")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("/Zennho/StardewHeadlessServer/releases/tag/v1.8.2", UriKind.Relative);
            return Task.FromResult(resp);
        });

        var res = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.5.0", relativeRedirectHandler);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, res.Status);
        Assert.Equal("1.8.2", res.LatestVersion);
        Assert.True(res.UsedRedirectFallback);
        Assert.Equal("https://github.com/Zennho/StardewHeadlessServer/releases/tag/v1.8.2", res.ReleaseUrl);

        // 2. 无 Release 时重定向到 /releases（不含 /releases/tag/），应优雅返回 Failed
        using var noReleaseHandler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "api.github.com")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("https://github.com/Zennho/StardewHeadlessServer/releases");
            return Task.FromResult(resp);
        });

        var noRelRes = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.5.0", noReleaseHandler);
        Assert.Equal(UpdateCheckStatus.Failed, noRelRes.Status);
        Assert.Contains("releases/tag", noRelRes.ErrorMessage);
    }

    [Fact]
    public async Task UpdateChecker_IncludePrerelease_SkipsDraftAndSelectsNewest()
    {
        var cfg = new UpdateCheckConfig
        {
            Repository = "Zennho/StardewHeadlessServer",
            IncludePrerelease = true,
            TimeoutSeconds = 5
        };

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            Assert.Contains("/releases?per_page=10", req.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    [
                      { "tag_name": "v2.0.0", "draft": true, "prerelease": false, "html_url": "https://example/draft" },
                      { "tag_name": "v1.6.0-beta.2", "draft": false, "prerelease": true, "html_url": "https://example/beta2" },
                      { "tag_name": "v1.6.0-beta.10", "draft": false, "prerelease": true, "html_url": "https://example/beta10" },
                      { "tag_name": "not-a-semver", "draft": false, "prerelease": false, "html_url": "https://example/bad" },
                      { "tag_name": "v1.5.0", "draft": false, "prerelease": false, "html_url": "https://example/150" }
                    ]
                    """,
                    Encoding.UTF8,
                    "application/json")
            });
        });

        var res = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.5.0", handler);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, res.Status);
        Assert.Equal("1.6.0-beta.10", res.LatestVersion);
        Assert.True(res.IsPrerelease);
        Assert.Equal("https://example/beta10", res.ReleaseUrl);
    }

    [Fact]
    public async Task UpdateChecker_NetworkErrorAndTimeout_ReturnsFailedGracefully()
    {
        var cfg = new UpdateCheckConfig { Repository = "Zennho/StardewHeadlessServer", TimeoutSeconds = 1 };

        using var errorHandler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("dns failed"));
        var errRes = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.5.0", errorHandler);
        Assert.Equal(UpdateCheckStatus.Failed, errRes.Status);
        Assert.Contains("dns failed", errRes.ErrorMessage);

        using var timeoutHandler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var timeoutRes = await UpdateChecker.CheckForUpdatesAsync(cfg, "1.5.0", timeoutHandler);
        Assert.Equal(UpdateCheckStatus.Failed, timeoutRes.Status);
        Assert.Contains("超时", timeoutRes.ErrorMessage);
    }

    [Fact]
    public void ServerConfig_UpdateCheck_DefaultsEnvCliSnapshotAndValidation()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_upd_cfg_{Guid.NewGuid():N}");
        var prevEnabled = Environment.GetEnvironmentVariable("UPDATE_CHECK_ENABLED");
        var prevRepo = Environment.GetEnvironmentVariable("UPDATE_CHECK_REPO");
        var prevTimeout = Environment.GetEnvironmentVariable("UPDATE_CHECK_TIMEOUT_SECONDS");
        var prevPre = Environment.GetEnvironmentVariable("UPDATE_CHECK_PRERELEASE");
        try
        {
            // 1. -v / --version 提前返回且不创建配置文件
            var verCfg = ServerConfig.LoadFromConfigAndArgs(new[] { "--version" }, tmp);
            Assert.True(verCfg.ShowVersion);
            Assert.False(File.Exists(Path.Combine(tmp, ServerConfig.DefaultConfigFileName)));

            // 2. 默认模板包含 updateCheck 节点
            var initCfg = ServerConfig.LoadFromConfigAndArgs(new[] { "--init-config" }, tmp);
            var json = File.ReadAllText(initCfg.ConfigPath);
            Assert.Contains("\"updateCheck\"", json);
            Assert.Contains("\"repository\": \"Zennho/StardewHeadlessServer\"", json);

            // 3. JSON 读取
            var customPath = Path.Combine(tmp, "upd.json");
            File.WriteAllText(customPath, """
                {
                  "updateCheck": {
                    "enabled": true,
                    "repository": "Foo/Bar_Repo.1",
                    "timeoutSeconds": 8,
                    "includePrerelease": true
                  }
                }
                """);
            var fromJson = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", customPath }, tmp);
            Assert.True(fromJson.UpdateCheck.Enabled);
            Assert.Equal("Foo/Bar_Repo.1", fromJson.UpdateCheck.Repository);
            Assert.Equal(8, fromJson.UpdateCheck.TimeoutSeconds);
            Assert.True(fromJson.UpdateCheck.IncludePrerelease);

            // 4. 环境变量覆盖 JSON
            Environment.SetEnvironmentVariable("UPDATE_CHECK_ENABLED", "false");
            Environment.SetEnvironmentVariable("UPDATE_CHECK_REPO", "Org/Custom");
            Environment.SetEnvironmentVariable("UPDATE_CHECK_TIMEOUT_SECONDS", "12");
            Environment.SetEnvironmentVariable("UPDATE_CHECK_PRERELEASE", "false");
            var fromEnv = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", customPath }, tmp);
            Assert.False(fromEnv.UpdateCheck.Enabled);
            Assert.Equal("Org/Custom", fromEnv.UpdateCheck.Repository);
            Assert.Equal(12, fromEnv.UpdateCheck.TimeoutSeconds);
            Assert.False(fromEnv.UpdateCheck.IncludePrerelease);

            // 5. CLI 覆盖与快照序列化
            var cliCheck = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", customPath, "--check-update" }, tmp);
            Assert.True(cliCheck.CheckUpdateOnly);
            Assert.True(cliCheck.UpdateCheck.Enabled);

            Environment.SetEnvironmentVariable("UPDATE_CHECK_ENABLED", "true");
            var cliOff = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", customPath, "--no-update-check" }, tmp);
            Assert.False(cliOff.UpdateCheck.Enabled);

            var snapshotPath = Path.Combine(tmp, "snapshot.json");
            cliCheck.WriteSnapshotToFile(snapshotPath);
            var snapshotText = File.ReadAllText(snapshotPath);
            Assert.Contains("\"updateCheck\"", snapshotText);
            Assert.Contains("\"repository\": \"Org/Custom\"", snapshotText);
            Assert.Contains("\"timeoutSeconds\": 12", snapshotText);

            // 6. 非法值校验
            Assert.False(UpdateCheckConfig.IsValidRepository("https://github.com/a/b"));
            Assert.False(UpdateCheckConfig.IsValidRepository("only-one-part"));
            Assert.False(UpdateCheckConfig.IsValidRepository("a/b/c"));
            Assert.False(UpdateCheckConfig.IsValidRepository("a/ b"));

            Environment.SetEnvironmentVariable("UPDATE_CHECK_TIMEOUT_SECONDS", "0");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", customPath }, tmp));

            Environment.SetEnvironmentVariable("UPDATE_CHECK_TIMEOUT_SECONDS", "61");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", customPath }, tmp));

            Environment.SetEnvironmentVariable("UPDATE_CHECK_TIMEOUT_SECONDS", "5");
            Environment.SetEnvironmentVariable("UPDATE_CHECK_REPO", "invalid-repo");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", customPath }, tmp));
        }
        finally
        {
            Environment.SetEnvironmentVariable("UPDATE_CHECK_ENABLED", prevEnabled);
            Environment.SetEnvironmentVariable("UPDATE_CHECK_REPO", prevRepo);
            Environment.SetEnvironmentVariable("UPDATE_CHECK_TIMEOUT_SECONDS", prevTimeout);
            Environment.SetEnvironmentVariable("UPDATE_CHECK_PRERELEASE", prevPre);
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }
}
