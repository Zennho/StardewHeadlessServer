using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 玩家入服白名单存储（支持开关、UniqueMultiplayerID 与角色名预设，原子持久化至 whitelist.json）。
/// </summary>
public sealed class WhitelistStore
{
    private readonly object _sync = new();
    private bool _enabled;
    private readonly HashSet<long> _allowedIds = new();
    private readonly HashSet<string> _allowedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _filePath;

    private sealed class WhitelistFileModel
    {
        public int Version { get; set; } = 1;
        public bool Enabled { get; set; }
        public List<long> AllowedIds { get; set; } = new();
        public List<string> AllowedNames { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>构造内存或文件持久化的白名单存储。</summary>
    public WhitelistStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
    }

    /// <summary>从磁盘加载（若存在）并与 CLI 参数合并。</summary>
    public static WhitelistStore LoadAndMerge(
        string saveDir,
        bool? cliEnabled,
        IEnumerable<long> cliIds,
        IEnumerable<string> cliNames)
    {
        var path = Path.Combine(Path.GetFullPath(saveDir), "whitelist.json");
        var store = new WhitelistStore(path);
        store.LoadIfExists();

        bool changed = false;
        if (cliEnabled.HasValue && store.Enabled != cliEnabled.Value)
        {
            store._enabled = cliEnabled.Value;
            changed = true;
        }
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

    /// <summary>当前是否启用白名单拦截。</summary>
    public bool Enabled
    {
        get
        {
            lock (_sync)
            {
                return _enabled;
            }
        }
    }

    /// <summary>设置白名单启用状态并持久化。</summary>
    public bool SetEnabled(bool enabled)
    {
        bool changed;
        lock (_sync)
        {
            changed = _enabled != enabled;
            _enabled = enabled;
        }
        if (changed)
        {
            Save();
        }
        return changed;
    }

    /// <summary>返回白名单 ID 列表（升序）。</summary>
    public IReadOnlyList<long> GetAllowedIds()
    {
        lock (_sync)
        {
            return _allowedIds.OrderBy(x => x).ToList();
        }
    }

    /// <summary>返回白名单角色名列表（字典序）。</summary>
    public IReadOnlyList<string> GetAllowedNames()
    {
        lock (_sync)
        {
            return _allowedNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>
    /// 检查指定玩家是否在白名单内；若未启用白名单始终返回 true；若按角色名匹配成功则自动绑定其 ID 并落盘。
    /// </summary>
    public bool IsAllowed(long farmerId, string? farmerName)
    {
        bool shouldSave = false;
        bool allowed;
        lock (_sync)
        {
            if (!_enabled)
            {
                return true;
            }
            if (_allowedIds.Contains(farmerId))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(farmerName) && _allowedNames.Contains(farmerName.Trim()))
            {
                shouldSave = _allowedIds.Add(farmerId);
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

    /// <summary>添加白名单玩家 ID 并原子落盘。</summary>
    public bool AddId(long farmerId)
    {
        bool added;
        lock (_sync)
        {
            added = _allowedIds.Add(farmerId);
        }
        if (added)
        {
            Save();
        }
        return added;
    }

    /// <summary>移除白名单玩家 ID 并原子落盘。</summary>
    public bool RemoveId(long farmerId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _allowedIds.Remove(farmerId);
        }
        if (removed)
        {
            Save();
        }
        return removed;
    }

    /// <summary>添加白名单角色名并原子落盘。</summary>
    public bool AddName(string farmerName)
    {
        if (string.IsNullOrWhiteSpace(farmerName))
        {
            return false;
        }
        bool added;
        lock (_sync)
        {
            added = _allowedNames.Add(farmerName.Trim());
        }
        if (added)
        {
            Save();
        }
        return added;
    }

    /// <summary>移除白名单角色名并原子落盘。</summary>
    public bool RemoveName(string farmerName)
    {
        if (string.IsNullOrWhiteSpace(farmerName))
        {
            return false;
        }
        bool removed;
        lock (_sync)
        {
            removed = _allowedNames.Remove(farmerName.Trim());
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
            return _allowedIds.Add(id);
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
            return _allowedNames.Add(name.Trim());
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
            var model = JsonSerializer.Deserialize<WhitelistFileModel>(json, JsonOptions);
            if (model == null)
            {
                return;
            }
            lock (_sync)
            {
                _enabled = model.Enabled;
                foreach (var id in model.AllowedIds)
                {
                    _allowedIds.Add(id);
                }
                foreach (var name in model.AllowedNames.Where(n => !string.IsNullOrWhiteSpace(n)))
                {
                    _allowedNames.Add(name.Trim());
                }
            }
        }
        catch
        {
            // 损坏的 whitelist.json 不阻断启动，后续 Save 会重写
        }
    }

    /// <summary>原子写入 whitelist.json。</summary>
    public void Save()
    {
        if (_filePath == null)
        {
            return;
        }
        WhitelistFileModel model;
        lock (_sync)
        {
            model = new WhitelistFileModel
            {
                Version = 1,
                Enabled = _enabled,
                AllowedIds = _allowedIds.OrderBy(x => x).ToList(),
                AllowedNames = _allowedNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()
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
