using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

/// <summary>
/// FileLogWriter Minecraft 风格统一每日滚动归档日志、ConsoleLogFormatter 终端着色、
/// SMAPI 配色同步与 ServerConfig.Logging 配置单元测试。
/// </summary>
[Collection("EnvVars")]
public class FileLogWriterTests
{
    private static string ReadGzipUtf8(string gzPath)
    {
        using var fs = File.OpenRead(gzPath);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public void FileLogWriter_WritesLatestLogUtf8WithoutBomAndMultiline()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_utf8_{Guid.NewGuid():N}");
        var logDir = Path.Combine(tmp, "nested", "logs");
        try
        {
            var fixedTime = new DateTime(2026, 12, 20, 18, 30, 45, 123);
            using (var writer = new FileLogWriter(logDir, "", maxFileSizeBytes: 1024 * 1024, maxFiles: 10, () => fixedTime))
            {
                Assert.True(Directory.Exists(logDir));
                Assert.Equal("latest.log", writer.LatestFileName);
                writer.Write("INFO", "服务器启动完成");
                writer.Write("ERROR", "发生异常\n  at Test.Method()");
                Assert.Equal(2, writer.TotalLinesWritten);
                Assert.Equal(Path.Combine(logDir, "latest.log"), writer.CurrentFilePath);
            }

            var path = Path.Combine(logDir, "latest.log");
            Assert.True(File.Exists(path));

            var rawBytes = File.ReadAllBytes(path);
            // 断言不含 UTF-8 BOM (EF BB BF)
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

            var content = Encoding.UTF8.GetString(rawBytes);
            Assert.Contains("[2026-12-20 18:30:45.123] [INFO] 服务器启动完成", content);
            Assert.Contains("[2026-12-20 18:30:45.123] [ERROR] 发生异常\n  at Test.Method()", content);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void FileLogWriter_AppendsSameDayOnRestartAndArchivesPreviousDayOnStartup()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_append_{Guid.NewGuid():N}");
        try
        {
            var t = new DateTime(2026, 12, 20, 9, 0, 0);
            using (var w1 = new FileLogWriter(tmp, "", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => t))
            {
                w1.Write("INFO", "first-boot");
            }

            // 同日重启续写到 latest.log
            t = t.AddMinutes(5);
            using (var w2 = new FileLogWriter(tmp, "", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => t))
            {
                w2.Write("INFO", "second-boot");
                Assert.Equal(Path.Combine(tmp, "latest.log"), w2.CurrentFilePath);
            }

            var content = File.ReadAllText(Path.Combine(tmp, "latest.log"), Encoding.UTF8);
            Assert.Contains("first-boot", content);
            Assert.Contains("second-boot", content);
            Assert.Empty(Directory.GetFiles(tmp, "*.log.gz"));

            // 次日重启时自动把前一日 latest.log 压缩归档为统一 yyyy-MM-dd-1.log.gz 并开启新 latest.log
            t = new DateTime(2026, 12, 21, 8, 0, 0);
            using (var w3 = new FileLogWriter(tmp, "", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => t))
            {
                w3.Write("INFO", "next-day-boot");
            }

            var archivePath = Path.Combine(tmp, "2026-12-20-1.log.gz");
            Assert.True(File.Exists(archivePath));
            var archivedContent = ReadGzipUtf8(archivePath);
            Assert.Contains("first-boot", archivedContent);
            Assert.Contains("second-boot", archivedContent);

            var newLatest = File.ReadAllText(Path.Combine(tmp, "latest.log"), Encoding.UTF8);
            Assert.DoesNotContain("first-boot", newLatest);
            Assert.Contains("next-day-boot", newLatest);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void FileLogWriter_RollsOverAndCompressesWhenDateChanges()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_date_{Guid.NewGuid():N}");
        try
        {
            var now = new DateTime(2026, 12, 20, 23, 59, 59);
            using var writer = new FileLogWriter(tmp, "", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => now);
            Assert.Equal("latest.log", writer.LatestFileName);
            writer.Write("INFO", "day-one");
            Assert.Equal(Path.Combine(tmp, "latest.log"), writer.CurrentFilePath);

            now = new DateTime(2026, 12, 21, 0, 0, 1);
            writer.Write("INFO", "day-two");
            Assert.Equal(Path.Combine(tmp, "latest.log"), writer.CurrentFilePath);

            var dayOneArchive = Path.Combine(tmp, "2026-12-20-1.log.gz");
            Assert.True(File.Exists(dayOneArchive));
            Assert.Contains("day-one", ReadGzipUtf8(dayOneArchive));

            var latestText = File.ReadAllText(Path.Combine(tmp, "latest.log"), Encoding.UTF8);
            Assert.DoesNotContain("day-one", latestText);
            Assert.Contains("day-two", latestText);

            // 自定义前缀仍独立工作
            var customTime = new DateTime(2026, 12, 20, 23, 59, 59);
            using var customWriter = new FileLogWriter(tmp, "custom", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => customTime);
            Assert.Equal("custom-latest.log", customWriter.LatestFileName);
            customWriter.Write("INFO", "custom-d1");
            customTime = new DateTime(2026, 12, 21, 0, 0, 1);
            customWriter.Write("INFO", "custom-d2");
            Assert.True(File.Exists(Path.Combine(tmp, "custom-2026-12-20-1.log.gz")));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public async Task FileLogWriter_SharedWritersMergeIntoSingleDailyFileSafely()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_shared_{Guid.NewGuid():N}");
        try
        {
            var now = new DateTime(2026, 12, 20, 14, 0, 0);
            using var parentWriter = new FileLogWriter(tmp, "", maxFileSizeBytes: 1024 * 1024, maxFiles: 10, () => now);
            using var childWriter = new FileLogWriter(tmp, "", maxFileSizeBytes: 1024 * 1024, maxFiles: 10, () => now);

            // 模拟父进程与 SMAPI 子进程并发写入同一每日日志
            var t1 = Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    parentWriter.Write("INFO", $"[SUPERVISOR] msg-{i}");
                }
            });
            var t2 = Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    childWriter.Write("INFO", $"[MOD] msg-{i}");
                }
            });
            await Task.WhenAll(t1, t2);

            // 日志目录仅存在唯一 latest.log，无 smapi-latest.log 或隐藏锁文件
            var filesDay1 = Directory.GetFiles(tmp).Select(Path.GetFileName).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { "latest.log" }, filesDay1);

            var day1Lines = File.ReadAllLines(Path.Combine(tmp, "latest.log"), Encoding.UTF8);
            Assert.Equal(40, day1Lines.Length);
            Assert.Equal(20, day1Lines.Count(l => l.Contains("[SUPERVISOR]")));
            Assert.Equal(20, day1Lines.Count(l => l.Contains("[MOD]")));

            // 跨天后子进程先写触发统一归档，父进程随后继续写入同一最新 latest.log
            now = new DateTime(2026, 12, 21, 0, 0, 5);
            childWriter.Write("INFO", "[MOD] day2-first");
            parentWriter.Write("INFO", "[SUPERVISOR] day2-second");

            var filesDay2 = Directory.GetFiles(tmp).Select(Path.GetFileName).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { "2026-12-20-1.log.gz", "latest.log" }, filesDay2);

            var archived = ReadGzipUtf8(Path.Combine(tmp, "2026-12-20-1.log.gz"));
            Assert.Contains("[SUPERVISOR] msg-0", archived);
            Assert.Contains("[MOD] msg-19", archived);

            var latestDay2 = File.ReadAllText(Path.Combine(tmp, "latest.log"), Encoding.UTF8);
            Assert.Contains("[MOD] day2-first", latestDay2);
            Assert.Contains("[SUPERVISOR] day2-second", latestDay2);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void FileLogWriter_RollsOverBySizeAndSupportsUncompressedArchives()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_size_{Guid.NewGuid():N}");
        try
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0);
            var payload = new string('X', 80); // 单行约 115 字节，200 字节上限可容纳 1 行

            using (var w1 = new FileLogWriter(tmp, "", maxFileSizeBytes: 200, maxFiles: 10, () => now, compressOldLogs: true))
            {
                w1.Write("INFO", payload);
                Assert.EndsWith("latest.log", w1.CurrentFilePath);

                w1.Write("INFO", payload);
                Assert.True(File.Exists(Path.Combine(tmp, "2026-12-20-1.log.gz")));

                w1.Write("INFO", payload);
                Assert.True(File.Exists(Path.Combine(tmp, "2026-12-20-2.log.gz")));
            }

            // 模拟重启且关闭压缩：将 latest.log 补满到 >= 200 字节，重启时自动归档为明文 -3.log
            File.AppendAllText(Path.Combine(tmp, "latest.log"), new string('Y', 120));

            using (var w2 = new FileLogWriter(tmp, "", maxFileSizeBytes: 200, maxFiles: 10, () => now, compressOldLogs: false))
            {
                w2.Write("INFO", "after-restart");
                Assert.EndsWith("latest.log", w2.CurrentFilePath);
            }

            Assert.True(File.Exists(Path.Combine(tmp, "2026-12-20-1.log.gz")));
            Assert.True(File.Exists(Path.Combine(tmp, "2026-12-20-2.log.gz")));
            Assert.True(File.Exists(Path.Combine(tmp, "2026-12-20-3.log")));
            Assert.Contains("after-restart", File.ReadAllText(Path.Combine(tmp, "latest.log")));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void FileLogWriter_PrunesOldAndLegacyArchivesAndPreservesUnrelatedFiles()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_prune_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            // 放入无关文件、自定义前缀文件、畸形文件名，以及旧版 server-*/smapi-* 归档文件
            var otherLog = Path.Combine(tmp, "other.log");
            var customLog = Path.Combine(tmp, "custom-2026-12-01-1.log.gz");
            var malformedLog = Path.Combine(tmp, "server-20261201.01.log");
            var invalidDateLog = Path.Combine(tmp, "server-20260230.log");
            var legacyServerOldLog = Path.Combine(tmp, "server-20261205.log");
            var legacySmapiMcLog = Path.Combine(tmp, "smapi-2026-12-06-1.log.gz");
            var legacyServerMcLog = Path.Combine(tmp, "server-2026-12-07-1.log.gz");
            File.WriteAllText(otherLog, "keep-me");
            File.WriteAllText(customLog, "keep-custom");
            File.WriteAllText(malformedLog, "keep-malformed");
            File.WriteAllText(invalidDateLog, "keep-invalid");
            File.WriteAllText(legacyServerOldLog, "prune-legacy-server");
            File.WriteAllText(legacySmapiMcLog, "prune-legacy-smapi");
            File.WriteAllText(legacyServerMcLog, "prune-legacy-server-mc");

            var now = new DateTime(2026, 12, 10, 8, 0, 0);
            using var writer = new FileLogWriter(tmp, "", maxFileSizeBytes: 1024 * 1024, maxFiles: 3, () => now);

            writer.Write("INFO", "d10");
            now = now.AddDays(1);
            writer.Write("INFO", "d11");
            now = now.AddDays(1);
            writer.Write("INFO", "d12");
            now = now.AddDays(1);
            writer.Write("INFO", "d13");
            now = now.AddDays(1);
            writer.Write("INFO", "d14");

            var remainingArchives = Directory.GetFiles(tmp)
                .Select(Path.GetFileName)
                .Where(n => FileLogWriter.TryParseArchiveFileName(n!, "", out _, out _))
                .OrderBy(n => n)
                .ToArray();

            Assert.Equal(
                new[] { "2026-12-11-1.log.gz", "2026-12-12-1.log.gz", "2026-12-13-1.log.gz" },
                remainingArchives);
            Assert.True(File.Exists(Path.Combine(tmp, "latest.log")));
            Assert.False(File.Exists(Path.Combine(tmp, "2026-12-10-1.log.gz")));
            Assert.False(File.Exists(legacyServerOldLog));
            Assert.False(File.Exists(legacySmapiMcLog));
            Assert.False(File.Exists(legacyServerMcLog));
            Assert.True(File.Exists(otherLog));
            Assert.True(File.Exists(customLog));
            Assert.True(File.Exists(malformedLog));
            Assert.True(File.Exists(invalidDateLog));

            Assert.True(FileLogWriter.TryParseLogFileName("server-20261220.log", "server", out var d1, out var p1));
            Assert.Equal(20261220, d1);
            Assert.Equal(0, p1);
            Assert.True(FileLogWriter.TryParseLogFileName("server-20261220.12.log", "server", out var d2, out var p2));
            Assert.Equal(20261220, d2);
            Assert.Equal(12, p2);
            Assert.False(FileLogWriter.TryParseLogFileName("server-20261220.0.log", "server", out _, out _));
            Assert.False(FileLogWriter.TryParseLogFileName("server-20261220.01.log", "server", out _, out _));
            Assert.False(FileLogWriter.TryParseLogFileName("other-20261220.log", "server", out _, out _));

            Assert.True(FileLogWriter.TryParseArchiveFileName("2026-12-20-1.log.gz", "", out var d3, out var p3));
            Assert.Equal(20261220, d3);
            Assert.Equal(1, p3);
            Assert.True(FileLogWriter.TryParseArchiveFileName("2026-12-20-12.log", "", out var d4, out var p4));
            Assert.Equal(20261220, d4);
            Assert.Equal(12, p4);
            Assert.True(FileLogWriter.TryParseArchiveFileName("server-2026-12-20-1.log.gz", "", out var d5, out var p5));
            Assert.Equal(20261220, d5);
            Assert.Equal(1, p5);
            Assert.True(FileLogWriter.TryParseArchiveFileName("smapi-2026-12-20-2.log.gz", "", out var d6, out var p6));
            Assert.Equal(20261220, d6);
            Assert.Equal(2, p6);
            Assert.False(FileLogWriter.TryParseArchiveFileName("2026-12-20-0.log.gz", "", out _, out _));
            Assert.False(FileLogWriter.TryParseArchiveFileName("2026-12-20-01.log.gz", "", out _, out _));
            Assert.False(FileLogWriter.TryParseArchiveFileName("custom-2026-12-20-1.log.gz", "", out _, out _));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void FileLogWriter_WriteAfterDispose_DoesNotThrow()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_dispose_{Guid.NewGuid():N}");
        try
        {
            var writer = new FileLogWriter(tmp, "", maxFileSizeMb: 1, maxFiles: 5);
            writer.Write("INFO", "before-dispose");
            writer.Flush();
            writer.Dispose();
            writer.Dispose();
            writer.Write("INFO", "after-dispose");
            Assert.Equal(1, writer.TotalLinesWritten);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ConsoleLogFormatter_ResolvesModesAndFormatsHighContrastLines()
    {
        Assert.Equal(
            ConsoleLogFormatter.ResolvedColorMode.None,
            ConsoleLogFormatter.ResolveEffectiveMode("auto", getEnv: k => k == "NO_COLOR" ? "1" : null, isRedirected: false));

        Assert.Equal(
            ConsoleLogFormatter.ResolvedColorMode.None,
            ConsoleLogFormatter.ResolveEffectiveMode("auto", getEnv: _ => null, isRedirected: true));

        Assert.Equal(
            ConsoleLogFormatter.ResolvedColorMode.Light,
            ConsoleLogFormatter.ResolveEffectiveMode("auto", getEnv: k => k == "COLORFGBG" ? "0;15" : null, isRedirected: false));

        Assert.Equal(
            ConsoleLogFormatter.ResolvedColorMode.Dark,
            ConsoleLogFormatter.ResolveEffectiveMode("auto", getEnv: k => k == "COLORFGBG" ? "15;0" : null, isRedirected: false));

        Assert.Equal(
            ConsoleLogFormatter.ResolvedColorMode.Light,
            ConsoleLogFormatter.ResolveEffectiveMode("auto", getEnv: _ => null, isRedirected: false, backgroundColor: ConsoleColor.White));

        Assert.Equal(
            ConsoleLogFormatter.ResolvedColorMode.Dark,
            ConsoleLogFormatter.ResolveEffectiveMode("auto", getEnv: _ => null, isRedirected: false, backgroundColor: ConsoleColor.Black));

        Assert.Equal(
            ConsoleLogFormatter.ResolvedColorMode.Dark,
            ConsoleLogFormatter.ResolveEffectiveMode("dark", getEnv: _ => null, isRedirected: true));

        var plain = ConsoleLogFormatter.FormatLine("12:00:00", "INFO", "hello", ConsoleLogFormatter.ResolvedColorMode.None);
        Assert.Equal("[12:00:00] [INFO] hello", plain);
        Assert.DoesNotContain("\x1b[", plain, StringComparison.Ordinal);

        var darkInfo = ConsoleLogFormatter.FormatLine("12:00:00", "INFO", "hello", ConsoleLogFormatter.ResolvedColorMode.Dark);
        Assert.Contains("\x1b[1;92m[INFO]\x1b[0m", darkInfo, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b[90m", darkInfo, StringComparison.Ordinal);
        Assert.EndsWith("\x1b[0m", darkInfo, StringComparison.Ordinal);

        var lightWarn256 = ConsoleLogFormatter.FormatLine("12:00:00", "WARN", "careful", ConsoleLogFormatter.ResolvedColorMode.Light, use256Color: true);
        Assert.Contains("38;5;130m", lightWarn256, StringComparison.Ordinal);
        Assert.EndsWith("\x1b[0m", lightWarn256, StringComparison.Ordinal);

        var lightWarn16 = ConsoleLogFormatter.FormatLine("12:00:00", "WARN", "careful", ConsoleLogFormatter.ResolvedColorMode.Light, use256Color: false);
        Assert.Contains("\x1b[1;33m[WARN]\x1b[0m", lightWarn16, StringComparison.Ordinal);
    }

    [Fact]
    public void SmapiInstaller_EnsureConsoleColorScheme_MergesWithoutOverwritingUserFields()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_smapi_color_{Guid.NewGuid():N}");
        var internalDir = Path.Combine(tmp, "smapi-internal");
        Directory.CreateDirectory(internalDir);
        try
        {
            var userCfgPath = Path.Combine(internalDir, "config.user.json");
            // 包含用户自定义字段及旧版本遗留的无效 ConsoleColors 节点
            File.WriteAllText(userCfgPath, """
                {
                  "DeveloperMode": true,
                  "ConsoleColors": {
                    "UseScheme": "AutoDetect"
                  }
                }
                """);

            bool changed = SmapiInstaller.EnsureConsoleColorScheme(
                tmp,
                "auto",
                _ => { },
                _ => { },
                getEnv: _ => null,
                isRedirected: false);
            Assert.True(changed);

            var root = JsonNode.Parse(File.ReadAllText(userCfgPath))!.AsObject();
            Assert.True(root["DeveloperMode"]!.GetValue<bool>());
            Assert.Null(root["ConsoleColors"]);
            // auto 在深色终端下应显式写入 DarkBackground（而非会在 Linux/macOS 误判浅色的 AutoDetect）
            Assert.Equal("DarkBackground", root["ConsoleColorScheme"]!.GetValue<string>());
            Assert.Equal("Gray", root["ConsoleColorSchemes"]!["DarkBackground"]!["Trace"]!.GetValue<string>());
            Assert.Equal("Cyan", root["ConsoleColorSchemes"]!["DarkBackground"]!["Debug"]!.GetValue<string>());
            Assert.Equal("White", root["ConsoleColorSchemes"]!["DarkBackground"]!["Info"]!.GetValue<string>());
            Assert.Equal("Green", root["ConsoleColorSchemes"]!["DarkBackground"]!["Success"]!.GetValue<string>());
            Assert.Equal("DarkCyan", root["ConsoleColorSchemes"]!["LightBackground"]!["Trace"]!.GetValue<string>());
            Assert.Equal("DarkBlue", root["ConsoleColorSchemes"]!["LightBackground"]!["Debug"]!.GetValue<string>());
            Assert.Equal("Black", root["ConsoleColorSchemes"]!["LightBackground"]!["Info"]!.GetValue<string>());

            // 再次调用内容未变应返回 false
            bool changedAgain = SmapiInstaller.EnsureConsoleColorScheme(
                tmp,
                "auto",
                _ => { },
                _ => { },
                getEnv: _ => null,
                isRedirected: false);
            Assert.False(changedAgain);

            // 显式指定 light 应切换 ConsoleColorScheme 为 LightBackground
            bool changedLight = SmapiInstaller.EnsureConsoleColorScheme(tmp, "light", _ => { }, _ => { });
            Assert.True(changedLight);
            var rootLight = JsonNode.Parse(File.ReadAllText(userCfgPath))!.AsObject();
            Assert.Equal("LightBackground", rootLight["ConsoleColorScheme"]!.GetValue<string>());

            // auto 下检测到重定向输出应切换为 None
            bool changedRedirect = SmapiInstaller.EnsureConsoleColorScheme(
                tmp,
                "auto",
                _ => { },
                _ => { },
                getEnv: _ => null,
                isRedirected: true);
            Assert.True(changedRedirect);
            var rootRedirect = JsonNode.Parse(File.ReadAllText(userCfgPath))!.AsObject();
            Assert.Equal("None", rootRedirect["ConsoleColorScheme"]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerConfig_Logging_DefaultsEnvCliSnapshotAndValidation()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_cfg_{Guid.NewGuid():N}");
        var prevEnabled = Environment.GetEnvironmentVariable("LOG_TO_FILE");
        var prevDir = Environment.GetEnvironmentVariable("LOG_DIR");
        var prevSize = Environment.GetEnvironmentVariable("LOG_MAX_SIZE_MB");
        var prevFiles = Environment.GetEnvironmentVariable("LOG_MAX_FILES");
        var prevCompress = Environment.GetEnvironmentVariable("LOG_COMPRESS");
        var prevColor = Environment.GetEnvironmentVariable("LOG_COLOR");
        try
        {
            // 1. 默认生成模板包含 logging 节点且默认目录为 <saveDir>/logs
            var initCfg = ServerConfig.LoadFromConfigAndArgs(new[] { "--init-config" }, tmp);
            var json = File.ReadAllText(initCfg.ConfigPath);
            Assert.Contains("\"logging\"", json);
            Assert.Contains("\"maxFileSizeMb\": 20", json);
            Assert.Contains("\"maxFiles\": 30", json);
            Assert.Contains("\"compress\": true", json);
            Assert.Contains("\"colorMode\": \"auto\"", json);

            var defaultCfg = ServerConfig.LoadFromConfigAndArgs(Array.Empty<string>(), tmp);
            Assert.True(defaultCfg.Logging.Enabled);
            Assert.True(defaultCfg.Logging.Compress);
            Assert.Equal("auto", defaultCfg.Logging.ColorMode);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "saves", "logs")), defaultCfg.ResolveLogDirectory());

            // 2. JSON 相对路径锚定至配置文件所在目录
            var jsonPath = Path.Combine(tmp, "with-log.json");
            File.WriteAllText(jsonPath, """
                {
                  "logging": {
                    "enabled": true,
                    "dir": "./custom-logs",
                    "maxFileSizeMb": 5,
                    "maxFiles": 7,
                    "compress": false,
                    "colorMode": "light"
                  }
                }
                """);
            var fromJson = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "custom-logs")), fromJson.Logging.Dir);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "custom-logs")), fromJson.ResolveLogDirectory());
            Assert.Equal(5, fromJson.Logging.MaxFileSizeMb);
            Assert.Equal(7, fromJson.Logging.MaxFiles);
            Assert.False(fromJson.Logging.Compress);
            Assert.Equal("light", fromJson.Logging.ColorMode);

            // 3. 环境变量覆盖 JSON
            Environment.SetEnvironmentVariable("LOG_TO_FILE", "false");
            Environment.SetEnvironmentVariable("LOG_DIR", "./env-logs");
            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", "15");
            Environment.SetEnvironmentVariable("LOG_MAX_FILES", "12");
            Environment.SetEnvironmentVariable("LOG_COMPRESS", "true");
            Environment.SetEnvironmentVariable("LOG_COLOR", "dark");
            var fromEnv = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp);
            Assert.False(fromEnv.Logging.Enabled);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "env-logs")), fromEnv.ResolveLogDirectory());
            Assert.Equal(15, fromEnv.Logging.MaxFileSizeMb);
            Assert.Equal(12, fromEnv.Logging.MaxFiles);
            Assert.True(fromEnv.Logging.Compress);
            Assert.Equal("dark", fromEnv.Logging.ColorMode);

            // 4. CLI 覆盖环境变量并验证快照序列化
            var fromCli = ServerConfig.LoadFromConfigAndArgs(
                new[] { "-c", jsonPath, "--log-dir", Path.Combine(tmp, "cli-logs"), "--log-color", "light" },
                tmp);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "cli-logs")), fromCli.ResolveLogDirectory());
            Assert.Equal("light", fromCli.Logging.ColorMode);

            Environment.SetEnvironmentVariable("LOG_TO_FILE", "true");
            var cliDisabled = ServerConfig.LoadFromConfigAndArgs(
                new[] { "-c", jsonPath, "--no-log-file", "--no-log-color" },
                tmp);
            Assert.False(cliDisabled.Logging.Enabled);
            Assert.Equal("none", cliDisabled.Logging.ColorMode);

            var snapshotPath = Path.Combine(tmp, "snapshot.json");
            fromCli.WriteSnapshotToFile(snapshotPath);
            var snapshotText = File.ReadAllText(snapshotPath);
            Assert.Contains("\"logging\"", snapshotText);
            Assert.Contains("\"maxFileSizeMb\": 15", snapshotText);
            Assert.Contains("\"maxFiles\": 12", snapshotText);
            Assert.Contains("\"compress\": true", snapshotText);
            Assert.Contains("\"colorMode\": \"light\"", snapshotText);

            // 5. 非法取值校验
            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", "2048");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp));

            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", "-1");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp));

            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", "abc");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp));

            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", "10");
            Environment.SetEnvironmentVariable("LOG_MAX_FILES", "400");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp));

            Environment.SetEnvironmentVariable("LOG_MAX_FILES", "10");
            Environment.SetEnvironmentVariable("LOG_COLOR", "rainbow");
            Assert.Throws<ArgumentException>(() => ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp));
        }
        finally
        {
            Environment.SetEnvironmentVariable("LOG_TO_FILE", prevEnabled);
            Environment.SetEnvironmentVariable("LOG_DIR", prevDir);
            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", prevSize);
            Environment.SetEnvironmentVariable("LOG_MAX_FILES", prevFiles);
            Environment.SetEnvironmentVariable("LOG_COMPRESS", prevCompress);
            Environment.SetEnvironmentVariable("LOG_COLOR", prevColor);
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }
}
