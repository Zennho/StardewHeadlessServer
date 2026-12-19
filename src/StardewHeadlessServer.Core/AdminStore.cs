using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 管理员白名单存储（支持 ID 与角色名预设，并原子持久化到 admins.json）。
/// </summary>
public sealed class AdminStore
{
    private readonly object _sync = new();
    private readonly HashSet<long> _adminIds = new();
    private readonly HashSet<string> _adminNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _filePath;

    private sealed class AdminFileModel
    {
        public int Version { get; set; } = 1;
        public List<long> AdminIds { get; set; } = new();
        public List<string> AdminNames { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// 构造内存或文件持久化的管理员存储。
    /// </summary>
    public AdminStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
    }

    /// <summary>
    /// 从磁盘加载（若存在）并与 CLI 初始参数合并。
    /// </summary>
    public static AdminStore LoadAndMerge(string saveDir, IEnumerable<long> cliIds, IEnumerable<string> cliNames)
    {
        var path = Path.Combine(Path.GetFullPath(saveDir), "admins.json");
        var store = new AdminStore(path);
        store.LoadIfExists();
        bool changed = false;
        foreach (var id in cliIds)
        {
            changed |= store.AddIdInternal(id);
        }
        foreach (var name in cliNames)
        {
            changed |= store.AddNameInternal(name);
        }
        if (changed || !File.Exists(path))
        {
            store.Save();
        }
        return store;
    }

    /// <summary>当前管理员 ID 快照（升序）。</summary>
    public IReadOnlyList<long> GetAdminIds()
    {
        lock (_sync)
        {
            return _adminIds.OrderBy(x => x).ToList();
        }
    }

    /// <summary>当前预设管理员角色名快照（字典序）。</summary>
    public IReadOnlyList<string> GetAdminNames()
    {
        lock (_sync)
        {
            return _adminNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>
    /// 判定指定玩家是否为管理员；若仅通过角色名匹配，会自动把该玩家 ID 绑定并持久化。
    /// </summary>
    public bool IsAdmin(long farmerId, string? farmerName)
    {
        bool shouldSave = false;
        bool allowed;
        lock (_sync)
        {
            if (_adminIds.Contains(farmerId))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(farmerName) && _adminNames.Contains(farmerName.Trim()))
            {
                shouldSave = _adminIds.Add(farmerId);
                allowed = true;
            }
            else
            {
                allowed = false;
            }
        }
        if (shouldSave)
        {
            Save();
        }
        return allowed;
    }

    /// <summary>添加管理员 ID 并原子落盘。</summary>
    public bool AddId(long farmerId)
    {
        bool added;
        lock (_sync)
        {
            added = _adminIds.Add(farmerId);
        }
        if (added)
        {
            Save();
        }
        return added;
    }

    /// <summary>移除管理员 ID 并原子落盘。</summary>
    public bool RemoveId(long farmerId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _adminIds.Remove(farmerId);
        }
        if (removed)
        {
            Save();
        }
        return removed;
    }

    /// <summary>添加预设管理员角色名并原子落盘。</summary>
    public bool AddName(string farmerName)
    {
        if (string.IsNullOrWhiteSpace(farmerName))
        {
            return false;
        }
        bool added;
        lock (_sync)
        {
            added = _adminNames.Add(farmerName.Trim());
        }
        if (added)
        {
            Save();
        }
        return added;
    }

    /// <summary>移除预设管理员角色名并原子落盘。</summary>
    public bool RemoveName(string farmerName)
    {
        if (string.IsNullOrWhiteSpace(farmerName))
        {
            return false;
        }
        bool removed;
        lock (_sync)
        {
            removed = _adminNames.Remove(farmerName.Trim());
        }
        if (removed)
        {
            Save();
        }
        return removed;
    }

    private bool AddIdInternal(long id)
    {
        lock (_sync)
        {
            return _adminIds.Add(id);
        }
    }

    private bool AddNameInternal(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }
        lock (_sync)
        {
            return _adminNames.Add(name.Trim());
        }
    }

    private void LoadIfExists()
    {
        if (_filePath == null || !File.Exists(_filePath))
        {
            return;
        }
        try
        {
            var json = File.ReadAllText(_filePath);
            var model = JsonSerializer.Deserialize<AdminFileModel>(json, JsonOptions);
            if (model == null)
            {
                return;
            }
            lock (_sync)
            {
                foreach (var id in model.AdminIds)
                {
                    _adminIds.Add(id);
                }
                foreach (var name in model.AdminNames.Where(n => !string.IsNullOrWhiteSpace(n)))
                {
                    _adminNames.Add(name.Trim());
                }
            }
        }
        catch
        {
            // 损坏的 admins.json 不阻断启动，后续 Save 会重写
        }
    }

    /// <summary>将管理员列表原子写入磁盘（.tmp -> target）。</summary>
    public void Save()
    {
        if (_filePath == null)
        {
            return;
        }
        AdminFileModel model;
        lock (_sync)
        {
            model = new AdminFileModel
            {
                Version = 1,
                AdminIds = _adminIds.OrderBy(x => x).ToList(),
                AdminNames = _adminNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()
            };
        }

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        var tmp = _filePath + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(model, JsonOptions);
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, _filePath, overwrite: true);
    }
}
