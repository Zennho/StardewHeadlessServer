using System;
using System.IO;
using System.Linq;
using System.Text;
using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

/// <summary>
/// FileLogWriter 滚动文件日志与 ServerConfig.Logging 配置单元测试。
/// </summary>
[Collection("EnvVars")]
public class FileLogWriterTests
{
    [Fact]
    public void FileLogWriter_WritesTimestampedUtf8WithoutBomAndMultiline()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_utf8_{Guid.NewGuid():N}");
        var logDir = Path.Combine(tmp, "nested", "logs");
        try
        {
            var fixedTime = new DateTime(2026, 12, 20, 18, 30, 45, 123);
            using (var writer = new FileLogWriter(logDir, "server", maxFileSizeBytes: 1024 * 1024, maxFiles: 10, () => fixedTime))
            {
                Assert.True(Directory.Exists(logDir));
                writer.Write("INFO", "服务器启动完成");
                writer.Write("ERROR", "发生异常\n  at Test.Method()");
                Assert.Equal(2, writer.TotalLinesWritten);
                Assert.Equal(Path.Combine(logDir, "server-20261220.log"), writer.CurrentFilePath);
            }

            var path = Path.Combine(logDir, "server-20261220.log");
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
    public void FileLogWriter_AppendsToExistingFileOnRestart()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_append_{Guid.NewGuid():N}");
        try
        {
            var t = new DateTime(2026, 12, 20, 9, 0, 0);
            using (var w1 = new FileLogWriter(tmp, "server", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => t))
            {
                w1.Write("INFO", "first-boot");
            }

            t = t.AddMinutes(5);
            using (var w2 = new FileLogWriter(tmp, "server", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => t))
            {
                w2.Write("INFO", "second-boot");
                Assert.Equal(Path.Combine(tmp, "server-20261220.log"), w2.CurrentFilePath);
            }

            var content = File.ReadAllText(Path.Combine(tmp, "server-20261220.log"), Encoding.UTF8);
            Assert.Contains("first-boot", content);
            Assert.Contains("second-boot", content);
            Assert.Single(Directory.GetFiles(tmp, "server-*.log"));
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
    public void FileLogWriter_RollsOverWhenDateChanges()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_date_{Guid.NewGuid():N}");
        try
        {
            var now = new DateTime(2026, 12, 20, 23, 59, 59);
            using var writer = new FileLogWriter(tmp, "smapi", maxFileSizeBytes: 10 * 1024, maxFiles: 10, () => now);
            writer.Write("INFO", "day-one");
            Assert.Equal(Path.Combine(tmp, "smapi-20261220.log"), writer.CurrentFilePath);

            now = new DateTime(2026, 12, 21, 0, 0, 1);
            writer.Write("INFO", "day-two");
            Assert.Equal(Path.Combine(tmp, "smapi-20261221.log"), writer.CurrentFilePath);

            Assert.Contains("day-one", File.ReadAllText(Path.Combine(tmp, "smapi-20261220.log")));
            Assert.Contains("day-two", File.ReadAllText(Path.Combine(tmp, "smapi-20261221.log")));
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
    public void FileLogWriter_RollsOverBySizeAndResumesNextPartOnRestart()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_size_{Guid.NewGuid():N}");
        try
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0);
            var payload = new string('X', 80); // 单行约 115 字节，200 字节上限可容纳 1 行

            using (var w1 = new FileLogWriter(tmp, "server", maxFileSizeBytes: 200, maxFiles: 10, () => now))
            {
                w1.Write("INFO", payload);
                Assert.EndsWith("server-20261220.log", w1.CurrentFilePath);

                w1.Write("INFO", payload);
                Assert.EndsWith("server-20261220.1.log", w1.CurrentFilePath);

                w1.Write("INFO", payload);
                Assert.EndsWith("server-20261220.2.log", w1.CurrentFilePath);
            }

            // 模拟重启：当天最大分卷 .2.log 已超过或接近上限，写入超过阈值的内容应自动开新分卷 .3.log
            // 先把 .2.log 补满到 >= 200 字节，验证重启直接跳过已满文件创建 .3.log
            File.AppendAllText(Path.Combine(tmp, "server-20261220.2.log"), new string('Y', 120));

            using (var w2 = new FileLogWriter(tmp, "server", maxFileSizeBytes: 200, maxFiles: 10, () => now))
            {
                w2.Write("INFO", "after-restart");
                Assert.EndsWith("server-20261220.3.log", w2.CurrentFilePath);
            }

            Assert.True(File.Exists(Path.Combine(tmp, "server-20261220.log")));
            Assert.True(File.Exists(Path.Combine(tmp, "server-20261220.1.log")));
            Assert.True(File.Exists(Path.Combine(tmp, "server-20261220.2.log")));
            Assert.True(File.Exists(Path.Combine(tmp, "server-20261220.3.log")));
            Assert.Contains("after-restart", File.ReadAllText(Path.Combine(tmp, "server-20261220.3.log")));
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
    public void FileLogWriter_PrunesOldFilesAndPreservesUnrelatedFiles()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_prune_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            // 放入无关文件与不同前缀文件，验证清理逻辑绝不误删
            var otherLog = Path.Combine(tmp, "other.log");
            var smapiLog = Path.Combine(tmp, "smapi-20261201.log");
            var malformedLog = Path.Combine(tmp, "server-20261201.01.log");
            var invalidDateLog = Path.Combine(tmp, "server-20260230.log");
            File.WriteAllText(otherLog, "keep-me");
            File.WriteAllText(smapiLog, "keep-smapi");
            File.WriteAllText(malformedLog, "keep-malformed");
            File.WriteAllText(invalidDateLog, "keep-invalid");

            var now = new DateTime(2026, 12, 10, 8, 0, 0);
            using var writer = new FileLogWriter(tmp, "server", maxFileSizeBytes: 1024 * 1024, maxFiles: 3, () => now);

            writer.Write("INFO", "d10");
            now = now.AddDays(1);
            writer.Write("INFO", "d11");
            now = now.AddDays(1);
            writer.Write("INFO", "d12");
            now = now.AddDays(1);
            writer.Write("INFO", "d13");

            var remainingServerLogs = Directory.GetFiles(tmp, "server-202612*.log")
                .Select(Path.GetFileName)
                .Where(n => FileLogWriter.TryParseLogFileName(n!, "server", out _, out _))
                .OrderBy(n => n)
                .ToArray();

            Assert.Equal(new[] { "server-20261211.log", "server-20261212.log", "server-20261213.log" }, remainingServerLogs);
            Assert.False(File.Exists(Path.Combine(tmp, "server-20261210.log")));
            Assert.True(File.Exists(otherLog));
            Assert.True(File.Exists(smapiLog));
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
            var writer = new FileLogWriter(tmp, "server", maxFileSizeMb: 1, maxFiles: 5);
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
    public void ServerConfig_Logging_DefaultsEnvCliSnapshotAndValidation()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_log_cfg_{Guid.NewGuid():N}");
        var prevEnabled = Environment.GetEnvironmentVariable("LOG_TO_FILE");
        var prevDir = Environment.GetEnvironmentVariable("LOG_DIR");
        var prevSize = Environment.GetEnvironmentVariable("LOG_MAX_SIZE_MB");
        var prevFiles = Environment.GetEnvironmentVariable("LOG_MAX_FILES");
        try
        {
            // 1. 默认生成模板包含 logging 节点且默认目录为 <saveDir>/logs
            var initCfg = ServerConfig.LoadFromConfigAndArgs(new[] { "--init-config" }, tmp);
            var json = File.ReadAllText(initCfg.ConfigPath);
            Assert.Contains("\"logging\"", json);
            Assert.Contains("\"maxFileSizeMb\": 20", json);
            Assert.Contains("\"maxFiles\": 30", json);

            var defaultCfg = ServerConfig.LoadFromConfigAndArgs(Array.Empty<string>(), tmp);
            Assert.True(defaultCfg.Logging.Enabled);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "saves", "logs")), defaultCfg.ResolveLogDirectory());

            // 2. JSON 相对路径锚定至配置文件所在目录
            var jsonPath = Path.Combine(tmp, "with-log.json");
            File.WriteAllText(jsonPath, """
                {
                  "logging": {
                    "enabled": true,
                    "dir": "./custom-logs",
                    "maxFileSizeMb": 5,
                    "maxFiles": 7
                  }
                }
                """);
            var fromJson = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "custom-logs")), fromJson.Logging.Dir);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "custom-logs")), fromJson.ResolveLogDirectory());
            Assert.Equal(5, fromJson.Logging.MaxFileSizeMb);
            Assert.Equal(7, fromJson.Logging.MaxFiles);

            // 3. 环境变量覆盖 JSON
            Environment.SetEnvironmentVariable("LOG_TO_FILE", "false");
            Environment.SetEnvironmentVariable("LOG_DIR", "./env-logs");
            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", "15");
            Environment.SetEnvironmentVariable("LOG_MAX_FILES", "12");
            var fromEnv = ServerConfig.LoadFromConfigAndArgs(new[] { "-c", jsonPath }, tmp);
            Assert.False(fromEnv.Logging.Enabled);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "env-logs")), fromEnv.ResolveLogDirectory());
            Assert.Equal(15, fromEnv.Logging.MaxFileSizeMb);
            Assert.Equal(12, fromEnv.Logging.MaxFiles);

            // 4. CLI 覆盖环境变量并验证快照序列化
            var fromCli = ServerConfig.LoadFromConfigAndArgs(
                new[] { "-c", jsonPath, "--log-dir", Path.Combine(tmp, "cli-logs") },
                tmp);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "cli-logs")), fromCli.ResolveLogDirectory());

            Environment.SetEnvironmentVariable("LOG_TO_FILE", "true");
            var cliDisabled = ServerConfig.LoadFromConfigAndArgs(
                new[] { "-c", jsonPath, "--no-log-file" },
                tmp);
            Assert.False(cliDisabled.Logging.Enabled);

            var snapshotPath = Path.Combine(tmp, "snapshot.json");
            fromCli.WriteSnapshotToFile(snapshotPath);
            var snapshotText = File.ReadAllText(snapshotPath);
            Assert.Contains("\"logging\"", snapshotText);
            Assert.Contains("\"maxFileSizeMb\": 15", snapshotText);
            Assert.Contains("\"maxFiles\": 12", snapshotText);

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
        }
        finally
        {
            Environment.SetEnvironmentVariable("LOG_TO_FILE", prevEnabled);
            Environment.SetEnvironmentVariable("LOG_DIR", prevDir);
            Environment.SetEnvironmentVariable("LOG_MAX_SIZE_MB", prevSize);
            Environment.SetEnvironmentVariable("LOG_MAX_FILES", prevFiles);
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }
}
