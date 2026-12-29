using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 零第三方依赖的跨平台滚动文件日志写入器（Minecraft 风格，支持多进程安全共享写入）。
/// 默认统一实时写入 latest.log，并在跨天、超体积或启动检测到旧日期日志时自动归档为
/// yyyy-MM-dd-N.log.gz（指定自定义前缀时为 {prefix}-latest.log 与 {prefix}-yyyy-MM-dd-N.log.gz；
/// 可关闭压缩保存为明文 .log），同时兼容清理旧版 server-* / smapi-* 历史归档日志。
/// </summary>
public sealed class FileLogWriter : IDisposable
{
    private const int InterProcessLockTimeoutMs = 3000;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly byte[] NewLineBytes = Utf8NoBom.GetBytes(Environment.NewLine);
    private static readonly string[] LegacyUnifiedPrefixes = { "server", "smapi" };

    private readonly object _sync = new();
    private readonly long _maxFileSizeBytes;
    private readonly int _maxFiles;
    private readonly Func<DateTime> _clock;
    private readonly string _lockFilePath;

    private string? _currentFilePath;
    private long _totalLinesWritten;
    private bool _initialized;
    private bool _disposed;
    private bool _writeErrorReported;

    /// <summary>日志文件所在目录绝对路径。</summary>
    public string LogDirectory { get; }

    /// <summary>日志文件名前缀（默认为空字符串，表示原版与 SMAPI 统一日志）。</summary>
    public string FilePrefix { get; }

    /// <summary>当前实时日志文件名（默认与 server 前缀为 latest.log，其余自定义前缀为 {prefix}-latest.log）。</summary>
    public string LatestFileName { get; }

    /// <summary>当前实时日志文件完整绝对路径。</summary>
    public string LatestFilePath => Path.Combine(LogDirectory, LatestFileName);

    /// <summary>历史归档日志是否使用 GZip 压缩为 .log.gz。</summary>
    public bool CompressOldLogs { get; }

    /// <summary>当前正在写入的日志文件绝对路径（尚未写入时为 null）。</summary>
    public string? CurrentFilePath
    {
        get
        {
            lock (_sync)
            {
                return _currentFilePath;
            }
        }
    }

    /// <summary>本次实例累计成功写入的日志条数。</summary>
    public long TotalLinesWritten
    {
        get
        {
            lock (_sync)
            {
                return _totalLinesWritten;
            }
        }
    }

    /// <summary>
    /// 创建按天与按 MB 大小滚动的 Minecraft 风格文件日志写入器。
    /// </summary>
    public FileLogWriter(
        string logDirectory,
        string filePrefix = "",
        int maxFileSizeMb = 20,
        int maxFiles = 30,
        bool compressOldLogs = true)
        : this(
            logDirectory,
            filePrefix,
            maxFileSizeMb <= 0 ? 0L : (long)maxFileSizeMb * 1024L * 1024L,
            maxFiles,
            clock: null,
            compressOldLogs: compressOldLogs)
    {
    }

    /// <summary>
    /// 供单元测试注入字节级分卷阈值与可控时钟的内部构造函数。
    /// </summary>
    internal FileLogWriter(
        string logDirectory,
        string? filePrefix,
        long maxFileSizeBytes,
        int maxFiles,
        Func<DateTime>? clock = null,
        bool compressOldLogs = true)
    {
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            throw new ArgumentException("日志目录不能为空。", nameof(logDirectory));
        }
        if (maxFileSizeBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFileSizeBytes), "单文件最大体积不能为负数。");
        }
        if (maxFiles < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFiles), "保留日志文件上限不能为负数。");
        }

        LogDirectory = Path.GetFullPath(logDirectory);
        FilePrefix = (filePrefix ?? string.Empty).Trim();
        LatestFileName = string.IsNullOrEmpty(FilePrefix)
            || string.Equals(FilePrefix, "server", StringComparison.OrdinalIgnoreCase)
            ? "latest.log"
            : $"{FilePrefix}-latest.log";
        CompressOldLogs = compressOldLogs;
        _maxFileSizeBytes = maxFileSizeBytes;
        _maxFiles = maxFiles;
        _clock = clock ?? (() => DateTime.Now);
        _lockFilePath = ComputeLockFilePath(LatestFilePath);

        Directory.CreateDirectory(LogDirectory);
    }

    /// <summary>
    /// 线程安全且跨进程安全地写入一条带毫秒时间戳的日志（写入异常不会抛出以防阻断主循环）。
    /// </summary>
    public void Write(string level, string message)
    {
        var now = _clock();
        var line = $"[{now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}";
        long incomingBytes = Utf8NoBom.GetByteCount(line) + NewLineBytes.Length;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                using var interProcessLock = AcquireInterProcessLock();
                WriteUnderLock(now, line, incomingBytes);
                _totalLinesWritten++;
            }
            catch (Exception ex)
            {
                if (!_writeErrorReported)
                {
                    _writeErrorReported = true;
                    Console.Error.WriteLine($"[{now:HH:mm:ss}] [WARN] 写入日志文件失败（将尝试后续重试）: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// 刷新日志写入器（每次写入均即时落盘并释放句柄，此方法保持幂等兼容）。
    /// </summary>
    public void Flush()
    {
        lock (_sync)
        {
            // 每次 Write 已完成刷新与关闭，确保跨进程轮转零句柄占用
        }
    }

    /// <summary>
    /// 幂等释放日志写入器。
    /// </summary>
    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
        }
    }

    /// <summary>
    /// 严格解析旧版日志文件名（仅识别 {prefix}-{yyyyMMdd}.log 与 {prefix}-{yyyyMMdd}.{part}.log）。
    /// </summary>
    internal static bool TryParseLogFileName(string fileName, string prefix, out int dateInt, out int partIndex)
    {
        dateInt = 0;
        partIndex = 0;

        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(prefix))
        {
            return false;
        }
        if (!fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expectedHead = prefix + "-";
        if (!fileName.StartsWith(expectedHead, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // 剥离前缀与 .log 后缀
        var middle = fileName.Substring(expectedHead.Length, fileName.Length - expectedHead.Length - 4);
        if (middle.Length < 8)
        {
            return false;
        }

        string datePart;
        string? partText = null;
        int dotIdx = middle.IndexOf('.');
        if (dotIdx < 0)
        {
            datePart = middle;
        }
        else
        {
            datePart = middle[..dotIdx];
            partText = middle[(dotIdx + 1)..];
        }

        if (datePart.Length != 8 || !AllAsciiDigits(datePart))
        {
            return false;
        }
        if (!DateTime.TryParseExact(datePart, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return false;
        }
        if (!int.TryParse(datePart, NumberStyles.None, CultureInfo.InvariantCulture, out dateInt))
        {
            return false;
        }

        if (partText != null)
        {
            if (partText.Length == 0 || !AllAsciiDigits(partText))
            {
                return false;
            }
            if (!int.TryParse(partText, NumberStyles.None, CultureInfo.InvariantCulture, out partIndex) || partIndex < 1)
            {
                return false;
            }
            // 拒绝前导零等非规范分卷号，避免歧义
            if (!string.Equals(partIndex.ToString(CultureInfo.InvariantCulture), partText, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 严格解析历史归档日志文件名：
    /// - 统一模式（prefix 为空）：匹配 yyyy-MM-dd-N.log(.gz)，同时兼容旧版 server-* / smapi-* 归档便于统一清理；
    /// - 指定前缀模式：仅匹配 {prefix}-yyyy-MM-dd-N.log(.gz) 与旧版 {prefix}-yyyyMMdd[.N].log。
    /// </summary>
    internal static bool TryParseArchiveFileName(string fileName, string? prefix, out int dateInt, out int partIndex)
    {
        var normalizedPrefix = (prefix ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(normalizedPrefix))
        {
            if (TryParseMcArchiveFileName(fileName, string.Empty, out dateInt, out partIndex))
            {
                return true;
            }

            foreach (var legacyPrefix in LegacyUnifiedPrefixes)
            {
                if (TryParseMcArchiveFileName(fileName, legacyPrefix, out dateInt, out partIndex)
                    || TryParseLogFileName(fileName, legacyPrefix, out dateInt, out partIndex))
                {
                    return true;
                }
            }

            dateInt = 0;
            partIndex = 0;
            return false;
        }

        if (TryParseMcArchiveFileName(fileName, normalizedPrefix, out dateInt, out partIndex))
        {
            return true;
        }
        return TryParseLogFileName(fileName, normalizedPrefix, out dateInt, out partIndex);
    }

    private static bool TryParseMcArchiveFileName(string fileName, string? prefix, out int dateInt, out int partIndex)
    {
        dateInt = 0;
        partIndex = 0;

        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        int extLength;
        if (fileName.EndsWith(".log.gz", StringComparison.OrdinalIgnoreCase))
        {
            extLength = 7;
        }
        else if (fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
        {
            extLength = 4;
        }
        else
        {
            return false;
        }

        var normalizedPrefix = (prefix ?? string.Empty).Trim();
        int headLength = 0;
        if (!string.IsNullOrEmpty(normalizedPrefix))
        {
            var expectedHead = normalizedPrefix + "-";
            if (!fileName.StartsWith(expectedHead, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            headLength = expectedHead.Length;
        }

        // 期望 middle 格式为 "yyyy-MM-dd-N"
        if (fileName.Length - headLength - extLength < 12)
        {
            return false;
        }
        var middle = fileName.Substring(headLength, fileName.Length - headLength - extLength);

        var datePart = middle[..10];
        if (middle[10] != '-')
        {
            return false;
        }
        if (!DateTime.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            return false;
        }

        var partText = middle[11..];
        if (partText.Length == 0 || !AllAsciiDigits(partText))
        {
            return false;
        }
        if (!int.TryParse(partText, NumberStyles.None, CultureInfo.InvariantCulture, out partIndex) || partIndex < 1)
        {
            return false;
        }
        if (!string.Equals(partIndex.ToString(CultureInfo.InvariantCulture), partText, StringComparison.Ordinal))
        {
            return false;
        }

        dateInt = parsedDate.Year * 10000 + parsedDate.Month * 100 + parsedDate.Day;
        return true;
    }

    private void WriteUnderLock(DateTime now, string line, long incomingBytes)
    {
        Directory.CreateDirectory(LogDirectory);
        var today = now.Date;
        var latestPath = LatestFilePath;
        bool archived = false;

        if (File.Exists(latestPath))
        {
            var info = new FileInfo(latestPath);
            if (info.Length > 0)
            {
                var existingDate = DetectLatestLogDate(latestPath, info);
                bool isOlderDay = existingDate < today;
                bool exceedsLimit = _maxFileSizeBytes > 0 && info.Length + incomingBytes > _maxFileSizeBytes;

                if (isOlderDay || exceedsLimit)
                {
                    ArchiveLatestLocked(existingDate);
                    archived = true;
                }
            }
        }

        using (var stream = new FileStream(latestPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        using (var writer = new StreamWriter(stream, Utf8NoBom))
        {
            writer.WriteLine(line);
            writer.Flush();
        }

        _currentFilePath = latestPath;

        if (!_initialized || archived)
        {
            PruneOldFilesLocked();
            _initialized = true;
        }
    }

    private FileStream? AcquireInterProcessLock()
    {
        var deadline = Environment.TickCount64 + InterProcessLockTimeoutMs;
        int delayMs = 5;

        while (true)
        {
            try
            {
                return new FileStream(_lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (Environment.TickCount64 >= deadline)
                {
                    return null;
                }
                Thread.Sleep(delayMs);
                if (delayMs < 25)
                {
                    delayMs += 5;
                }
            }
            catch
            {
                // 临时目录权限异常等非预期情况降级为无跨进程锁写入，确保不丢失日志
                return null;
            }
        }
    }

    private static string ComputeLockFilePath(string latestFilePath)
    {
        var normalized = OperatingSystem.IsLinux()
            ? latestFilePath
            : latestFilePath.ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        var shortHex = Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
        return Path.Combine(Path.GetTempPath(), $"stardew-headless-log-{shortHex}.lock");
    }

    private static DateTime DetectLatestLogDate(string latestPath, FileInfo info)
    {
        try
        {
            using var stream = new FileStream(latestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> header = stackalloc byte[20];
            int read = stream.Read(header);
            int offset = 0;
            if (read >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
            {
                offset = 3;
            }
            // 匹配行首 "[yyyy-MM-dd ..." 时间戳
            if (read - offset >= 11 && header[offset] == (byte)'[')
            {
                var dateText = Encoding.ASCII.GetString(header.Slice(offset + 1, 10));
                if (DateTime.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    return parsed.Date;
                }
            }
        }
        catch
        {
            // 读取首行失败时回退文件修改时间
        }

        return info.LastWriteTime.Date;
    }

    private void ArchiveLatestLocked(DateTime archiveDate)
    {
        var latestPath = LatestFilePath;
        if (!File.Exists(latestPath))
        {
            return;
        }

        var info = new FileInfo(latestPath);
        if (info.Length <= 0)
        {
            return;
        }

        int dateInt = archiveDate.Year * 10000 + archiveDate.Month * 100 + archiveDate.Day;
        int nextPart = ResolveNextArchiveIndex(dateInt);
        var dateStamp = archiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var archiveBaseName = string.IsNullOrEmpty(FilePrefix)
            ? $"{dateStamp}-{nextPart}"
            : $"{FilePrefix}-{dateStamp}-{nextPart}";

        if (CompressOldLogs)
        {
            var gzPath = Path.Combine(LogDirectory, $"{archiveBaseName}.log.gz");
            var tmpGzPath = gzPath + ".tmp";
            try
            {
                using (var src = new FileStream(latestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var dst = new FileStream(tmpGzPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var gz = new GZipStream(dst, CompressionLevel.Optimal))
                {
                    src.CopyTo(gz);
                }
                File.Move(tmpGzPath, gzPath, overwrite: true);
                File.Delete(latestPath);
                return;
            }
            catch
            {
                TryDeleteFile(tmpGzPath);
                // 压缩失败时回退为明文归档，确保不丢失日志
            }
        }

        var plainArchivePath = Path.Combine(LogDirectory, $"{archiveBaseName}.log");
        File.Move(latestPath, plainArchivePath, overwrite: true);
    }

    private int ResolveNextArchiveIndex(int dateInt)
    {
        int maxPart = 0;
        foreach (var file in Directory.GetFiles(LogDirectory))
        {
            var name = Path.GetFileName(file);
            if (!TryParseMcArchiveFileName(name, FilePrefix, out int parsedDate, out int parsedPart))
            {
                continue;
            }
            if (parsedDate == dateInt && parsedPart > maxPart)
            {
                maxPart = parsedPart;
            }
        }
        return maxPart + 1;
    }

    private void PruneOldFilesLocked()
    {
        if (_maxFiles <= 0)
        {
            return;
        }

        var matched = new List<(string FullPath, int DateInt, int PartIndex, bool IsCurrentStyle)>();
        foreach (var file in Directory.GetFiles(LogDirectory))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, LatestFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (TryParseArchiveFileName(name, FilePrefix, out int dateInt, out int partIndex))
            {
                bool isCurrentStyle = TryParseMcArchiveFileName(name, FilePrefix, out _, out _);
                matched.Add((Path.GetFullPath(file), dateInt, partIndex, isCurrentStyle));
            }
        }

        if (matched.Count <= _maxFiles)
        {
            return;
        }

        var toDelete = matched
            .OrderByDescending(x => x.DateInt)
            .ThenByDescending(x => x.PartIndex)
            .ThenByDescending(x => x.IsCurrentStyle)
            .Skip(_maxFiles);

        foreach (var entry in toDelete)
        {
            TryDeleteFile(entry.FullPath);
        }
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
            // 忽略单文件删除失败（如被外部查看器锁定）
        }
    }

    private static bool AllAsciiDigits(string text)
    {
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
