using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace StardewHeadlessServer.Core;

/// <summary>单条存档备份元数据。</summary>
public sealed record BackupInfo(string FileName, string FullPath, long SizeBytes, DateTime CreatedUtc);

/// <summary>执行一次备份的结果摘要。</summary>
public sealed record BackupResult(BackupInfo Backup, int TotalKept, int PrunedCount);

/// <summary>
/// 原版 XML 存档自动压缩备份与轮转清理管理器（原子写入 .tmp -> .zip）。
/// </summary>
public static class BackupManager
{
    /// <summary>
    /// 将指定存档目录压缩备份到 backupsDir，并按 maxBackups 保留最新备份。
    /// </summary>
    public static BackupResult CreateBackup(
        string savesRootDir,
        string saveFolderName,
        string backupsDir,
        string tag,
        int maxBackups)
    {
        if (string.IsNullOrWhiteSpace(saveFolderName))
        {
            throw new ArgumentException("存档文件夹名不能为空。", nameof(saveFolderName));
        }

        var sourceDir = Path.Combine(Path.GetFullPath(savesRootDir), saveFolderName);
        if (!Directory.Exists(sourceDir))
        {
            throw new DirectoryNotFoundException($"找不到要备份的存档目录: {sourceDir}");
        }

        var targetDir = Path.GetFullPath(backupsDir);
        Directory.CreateDirectory(targetDir);

        var safeTag = SanitizeToken(tag);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var fileName = string.IsNullOrEmpty(safeTag)
            ? $"{saveFolderName}_{stamp}.zip"
            : $"{saveFolderName}_{safeTag}_{stamp}.zip";
        var finalPath = Path.Combine(targetDir, fileName);
        var tmpPath = finalPath + ".tmp";

        if (File.Exists(tmpPath))
        {
            File.Delete(tmpPath);
        }

        try
        {
            ZipFile.CreateFromDirectory(sourceDir, tmpPath, CompressionLevel.Optimal, includeBaseDirectory: true);
            File.Move(tmpPath, finalPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); } catch { }
            }
            throw;
        }

        var fi = new FileInfo(finalPath);
        var info = new BackupInfo(fileName, finalPath, fi.Length, fi.LastWriteTimeUtc);
        int pruned = PruneOldBackups(targetDir, saveFolderName + "_", maxBackups);
        int totalKept = ListBackups(targetDir, saveFolderName + "_").Count;
        return new BackupResult(info, totalKept, pruned);
    }

    /// <summary>按时间倒序列出已有备份。</summary>
    public static IReadOnlyList<BackupInfo> ListBackups(string backupsDir, string? filePrefix = null)
    {
        var targetDir = Path.GetFullPath(backupsDir);
        if (!Directory.Exists(targetDir))
        {
            return Array.Empty<BackupInfo>();
        }

        var list = new List<BackupInfo>();
        foreach (var file in Directory.GetFiles(targetDir, "*.zip"))
        {
            var name = Path.GetFileName(file);
            if (!string.IsNullOrEmpty(filePrefix) && !name.StartsWith(filePrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var fi = new FileInfo(file);
            list.Add(new BackupInfo(name, fi.FullName, fi.Length, fi.LastWriteTimeUtc));
        }

        return list
            .OrderByDescending(b => b.CreatedUtc)
            .ThenByDescending(b => b.FileName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>清理超出上限的最旧备份。</summary>
    public static int PruneOldBackups(string backupsDir, string? filePrefix, int maxBackups)
    {
        if (maxBackups <= 0)
        {
            return 0;
        }
        var existing = ListBackups(backupsDir, filePrefix);
        if (existing.Count <= maxBackups)
        {
            return 0;
        }
        int pruned = 0;
        foreach (var old in existing.Skip(maxBackups))
        {
            try
            {
                File.Delete(old.FullPath);
                pruned++;
            }
            catch
            {
                // 忽略单文件删除失败
            }
        }
        return pruned;
    }

    private static string SanitizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }
        var chars = raw.Trim().Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray();
        return new string(chars);
    }
}
