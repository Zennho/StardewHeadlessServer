using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 零第三方依赖的跨平台滚动文件日志写入器（支持按天滚动、按体积分卷、重启续写与历史清理）。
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
    private int _currentPartIndex;
    private string? _currentFilePath;
    private long _currentBytes;
    private long _totalLinesWritten;
    private bool _disposed;
    private bool _writeErrorReported;

    /// <summary>日志文件所在目录绝对路径。</summary>
    public string LogDirectory { get; }

    /// <summary>日志文件名前缀（如 server 或 smapi）。</summary>
    public string FilePrefix { get; }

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
    /// 创建按天与按 MB 大小滚动的文件日志写入器。
    /// </summary>
    public FileLogWriter(string logDirectory, string filePrefix = "server", int maxFileSizeMb = 20, int maxFiles = 30)
        : this(
            logDirectory,
            filePrefix,
            maxFileSizeMb <= 0 ? 0L : (long)maxFileSizeMb * 1024L * 1024L,
            maxFiles,
            clock: null)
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
        Func<DateTime>? clock = null)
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
    /// 严格解析日志文件名（仅识别 {prefix}-{yyyyMMdd}.log 与 {prefix}-{yyyyMMdd}.{part}.log）。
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

    private void EnsureWriterLocked(DateTime now, long incomingBytes)
    {
        Directory.CreateDirectory(LogDirectory);

        if (_writer == null || now.Date != _currentDate)
        {
            CloseWriterLocked();
            var date = now.Date;
            int dateInt = int.Parse(date.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

            int targetPart = ResolveResumePartIndex(dateInt);
            OpenPartLocked(date, targetPart);
            PruneOldFilesLocked();
            return;
        }

        if (_maxFileSizeBytes > 0 && _currentBytes > 0 && _currentBytes + incomingBytes > _maxFileSizeBytes)
        {
            CloseWriterLocked();
            int nextPart = _currentPartIndex + 1;
            while (true)
            {
                var candidatePath = BuildLogFilePath(_currentDate, nextPart);
                if (!File.Exists(candidatePath))
                {
                    break;
                }
                var existingLen = new FileInfo(candidatePath).Length;
                if (existingLen < _maxFileSizeBytes)
                {
                    break;
                }
                nextPart++;
            }

            OpenPartLocked(_currentDate, nextPart);
            PruneOldFilesLocked();
        }
    }

    private int ResolveResumePartIndex(int dateInt)
    {
        int maxPart = -1;
        foreach (var file in Directory.GetFiles(LogDirectory, "*.log"))
        {
            var name = Path.GetFileName(file);
            if (!TryParseLogFileName(name, FilePrefix, out int parsedDate, out int parsedPart))
            {
                continue;
            }
            if (parsedDate == dateInt && parsedPart > maxPart)
            {
                maxPart = parsedPart;
            }
        }

        if (maxPart < 0)
        {
            return 0;
        }

        if (_maxFileSizeBytes <= 0)
        {
            return maxPart;
        }

        var latestPath = BuildLogFilePath(_clockDateFromInt(dateInt), maxPart);
        var info = new FileInfo(latestPath);
        if (info.Exists && info.Length >= _maxFileSizeBytes)
        {
            return maxPart + 1;
        }

        return maxPart;
    }

    private void OpenPartLocked(DateTime date, int partIndex)
    {
        var path = BuildLogFilePath(date, partIndex);
        long existingLength = File.Exists(path) ? new FileInfo(path).Length : 0;

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, Utf8NoBom) { AutoFlush = true };
        _currentDate = date;
        _currentPartIndex = partIndex;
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
        foreach (var file in Directory.GetFiles(LogDirectory, "*.log"))
        {
            var name = Path.GetFileName(file);
            if (TryParseLogFileName(name, FilePrefix, out int dateInt, out int partIndex))
            {
                matched.Add((Path.GetFullPath(file), dateInt, partIndex));
            }
        }

        if (matched.Count <= _maxFiles)
        {
            return;
        }

        var currentFull = _currentFilePath != null ? Path.GetFullPath(_currentFilePath) : null;
        var toDelete = matched
            .OrderByDescending(x => x.DateInt)
            .ThenByDescending(x => x.PartIndex)
            .Skip(_maxFiles);

        foreach (var entry in toDelete)
        {
            if (currentFull != null && string.Equals(entry.FullPath, currentFull, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            try
            {
                File.Delete(entry.FullPath);
            }
            catch
            {
                // 忽略单文件删除失败（如被外部查看器锁定）
            }
        }
    }

    private string BuildLogFilePath(DateTime date, int partIndex)
    {
        var dateStamp = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var fileName = partIndex <= 0
            ? $"{FilePrefix}-{dateStamp}.log"
            : $"{FilePrefix}-{dateStamp}.{partIndex}.log";
        return Path.Combine(LogDirectory, fileName);
    }

    private static DateTime _clockDateFromInt(int dateInt) =>
        DateTime.ParseExact(dateInt.ToString("D8", CultureInfo.InvariantCulture), "yyyyMMdd", CultureInfo.InvariantCulture);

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
