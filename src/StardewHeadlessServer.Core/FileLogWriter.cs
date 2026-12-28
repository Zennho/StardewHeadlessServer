using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 零第三方依赖的跨平台滚动文件日志写入器（Minecraft 风格）。
/// 默认实时写入 latest.log（其他前缀写入 {prefix}-latest.log），并在跨天、超体积或启动检测到旧日期日志时
/// 自动归档为 {prefix}-yyyy-MM-dd-N.log.gz（可关闭压缩保存为明文 .log），同时兼容清理旧版 yyyyMMdd 命名日志。
/// </summary>
public sealed class FileLogWriter : IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly byte[] NewLineBytes = Utf8NoBom.GetBytes(Environment.NewLine);

    private readonly object _sync = new();
    private readonly long _maxFileSizeBytes;
    private readonly int _maxFiles;
    private readonly Func<DateTime> _clock;

    private StreamWriter? _writer;
    private DateTime _currentDate;
    private string? _currentFilePath;
    private long _currentBytes;
    private long _totalLinesWritten;
    private bool _disposed;
    private bool _writeErrorReported;

    /// <summary>日志文件所在目录绝对路径。</summary>
    public string LogDirectory { get; }

    /// <summary>日志文件名前缀（如 server 或 smapi）。</summary>
    public string FilePrefix { get; }

    /// <summary>当前实时日志文件名（server 前缀为 latest.log，其余前缀为 {prefix}-latest.log）。</summary>
    public string LatestFileName { get; }

    /// <summary>当前实时日志文件完整绝对路径。</summary>
    public string LatestFilePath => Path.Combine(LogDirectory, LatestFileName);

    /// <summary>历史归档日志是否使用 GZip 压缩为 .log.gz。</summary>
    public bool CompressOldLogs { get; }

    /// <summary>当前正在写入的日志文件绝对路径（尚未打开时为 null）。</summary>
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
        string filePrefix = "server",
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
        string filePrefix,
        long maxFileSizeBytes,
        int maxFiles,
        Func<DateTime>? clock = null,
        bool compressOldLogs = true)
    {
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            throw new ArgumentException("日志目录不能为空。", nameof(logDirectory));
        }
        if (string.IsNullOrWhiteSpace(filePrefix))
        {
            throw new ArgumentException("日志文件前缀不能为空。", nameof(filePrefix));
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
        FilePrefix = filePrefix.Trim();
        LatestFileName = string.Equals(FilePrefix, "server", StringComparison.OrdinalIgnoreCase)
            ? "latest.log"
            : $"{FilePrefix}-latest.log";
        CompressOldLogs = compressOldLogs;
        _maxFileSizeBytes = maxFileSizeBytes;
        _maxFiles = maxFiles;
        _clock = clock ?? (() => DateTime.Now);

        Directory.CreateDirectory(LogDirectory);
    }

    /// <summary>
    /// 线程安全地写入一条带毫秒时间戳的日志（写入异常不会抛出以防阻断主循环）。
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
                EnsureWriterLocked(now, incomingBytes);
                _writer!.WriteLine(line);
                _currentBytes += incomingBytes;
                _totalLinesWritten++;
            }
            catch (Exception ex)
            {
                CloseWriterLocked();
                if (!_writeErrorReported)
                {
                    _writeErrorReported = true;
                    Console.Error.WriteLine($"[{now:HH:mm:ss}] [WARN] 写入日志文件失败（将尝试后续重试）: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// 刷新当前底层文件流缓冲区。
    /// </summary>
    public void Flush()
    {
        lock (_sync)
        {
            if (_disposed || _writer == null)
            {
                return;
            }

            try
            {
                _writer.Flush();
            }
            catch
            {
                // 忽略刷新异常
            }
        }
    }

    /// <summary>
    /// 幂等刷新并关闭当前日志文件流。
    /// </summary>
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            CloseWriterLocked();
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
    /// 新版 MC 风格 {prefix}-{yyyy-MM-dd}-{N}.log.gz / .log，以及旧版 {prefix}-{yyyyMMdd}[.{N}].log。
    /// </summary>
    internal static bool TryParseArchiveFileName(string fileName, string prefix, out int dateInt, out int partIndex)
    {
        if (TryParseMcArchiveFileName(fileName, prefix, out dateInt, out partIndex))
        {
            return true;
        }
        return TryParseLogFileName(fileName, prefix, out dateInt, out partIndex);
    }

    private static bool TryParseMcArchiveFileName(string fileName, string prefix, out int dateInt, out int partIndex)
    {
        dateInt = 0;
        partIndex = 0;

        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(prefix))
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

        var expectedHead = prefix + "-";
        if (!fileName.StartsWith(expectedHead, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // 期望 middle 格式为 "yyyy-MM-dd-N"
        var middle = fileName.Substring(expectedHead.Length, fileName.Length - expectedHead.Length - extLength);
        if (middle.Length < 12)
        {
            return false;
        }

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

    private void EnsureWriterLocked(DateTime now, long incomingBytes)
    {
        Directory.CreateDirectory(LogDirectory);
        var today = now.Date;

        if (_writer == null)
        {
            HandleExistingLatestOnOpenLocked(today, incomingBytes);
            OpenLatestLocked(today);
            PruneOldFilesLocked();
            return;
        }

        if (today != _currentDate)
        {
            CloseWriterLocked();
            ArchiveLatestLocked(_currentDate);
            OpenLatestLocked(today);
            PruneOldFilesLocked();
            return;
        }

        if (_maxFileSizeBytes > 0 && _currentBytes > 0 && _currentBytes + incomingBytes > _maxFileSizeBytes)
        {
            CloseWriterLocked();
            ArchiveLatestLocked(_currentDate);
            OpenLatestLocked(today);
            PruneOldFilesLocked();
        }
    }

    private void HandleExistingLatestOnOpenLocked(DateTime today, long incomingBytes)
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

        var existingDate = DetectLatestLogDate(latestPath, info);
        bool isOlderDay = existingDate < today;
        bool exceedsLimit = _maxFileSizeBytes > 0 && info.Length + incomingBytes > _maxFileSizeBytes;

        if (isOlderDay || exceedsLimit)
        {
            ArchiveLatestLocked(existingDate);
        }
    }

    private static DateTime DetectLatestLogDate(string latestPath, FileInfo info)
    {
        try
        {
            using var stream = new FileStream(latestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Utf8NoBom);
            var firstLine = reader.ReadLine();
            // 匹配行首 "[yyyy-MM-dd ..." 时间戳
            if (firstLine != null && firstLine.Length >= 11 && firstLine[0] == '[')
            {
                var dateText = firstLine.Substring(1, 10);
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

        if (CompressOldLogs)
        {
            var gzPath = Path.Combine(LogDirectory, $"{FilePrefix}-{dateStamp}-{nextPart}.log.gz");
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

        var plainArchivePath = Path.Combine(LogDirectory, $"{FilePrefix}-{dateStamp}-{nextPart}.log");
        File.Move(latestPath, plainArchivePath, overwrite: true);
    }

    private int ResolveNextArchiveIndex(int dateInt)
    {
        int maxPart = 0;
        foreach (var file in Directory.GetFiles(LogDirectory))
        {
            var name = Path.GetFileName(file);
            if (!TryParseArchiveFileName(name, FilePrefix, out int parsedDate, out int parsedPart))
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

    private void OpenLatestLocked(DateTime date)
    {
        var path = LatestFilePath;
        long existingLength = File.Exists(path) ? new FileInfo(path).Length : 0;

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, Utf8NoBom) { AutoFlush = true };
        _currentDate = date;
        _currentFilePath = path;
        _currentBytes = existingLength;
    }

    private void CloseWriterLocked()
    {
        if (_writer != null)
        {
            try
            {
                _writer.Flush();
            }
            catch
            {
                // 忽略关闭前刷新异常
            }
            try
            {
                _writer.Dispose();
            }
            catch
            {
                // 忽略关闭异常
            }
            _writer = null;
        }
    }

    private void PruneOldFilesLocked()
    {
        if (_maxFiles <= 0)
        {
            return;
        }

        var matched = new List<(string FullPath, int DateInt, int PartIndex)>();
        foreach (var file in Directory.GetFiles(LogDirectory))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, LatestFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (TryParseArchiveFileName(name, FilePrefix, out int dateInt, out int partIndex))
            {
                matched.Add((Path.GetFullPath(file), dateInt, partIndex));
            }
        }

        if (matched.Count <= _maxFiles)
        {
            return;
        }

        var toDelete = matched
            .OrderByDescending(x => x.DateInt)
            .ThenByDescending(x => x.PartIndex)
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
