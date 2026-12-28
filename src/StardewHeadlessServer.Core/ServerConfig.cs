using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StardewHeadlessServer.Core;

/// <summary>
/// 无头服务器运行配置（默认读取 server.json 配置文件，支持可选 CLI 参数覆盖与跨平台游戏目录探测）。
/// </summary>
public sealed class ServerConfig
{
    /// <summary>默认配置文件名（位于可执行文件同目录）。</summary>
    public const string DefaultConfigFileName = "server.json";

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    /// <summary>最终使用的配置文件绝对路径。</summary>
    public string ConfigPath { get; set; } = string.Empty;

    /// <summary>是否仅生成默认配置文件后退出（--init-config）。</summary>
    public bool InitConfigOnly { get; set; }

    /// <summary>本次启动是否自动创建了默认配置文件。</summary>
    public bool ConfigAutoCreated { get; set; }

    /// <summary>游戏托管程序集所在目录。</summary>
    public string GameDir { get; set; } = DetectDefaultGameDir();

    /// <summary>Lidgren UDP 监听端口。</summary>
    public int Port { get; set; } = 24642;

    /// <summary>农场名称（创世时使用，或用于匹配既有存档）。</summary>
    public string FarmName { get; set; } = "Stardew";

    /// <summary>虚拟专用主机角色名。</summary>
    public string HostName { get; set; } = "ServerHost";

    /// <summary>农场类型（0=标准, 1=河边, 2=森林, 3=山顶, 4=荒野, 5=四角, 6=海滩）。</summary>
    public int FarmType { get; set; }

    /// <summary>可选：1.6 扩展或 Mod 自定义农场 ID（如 "MeadowlandsFarm" 或 SVE 农场 ID；优先级高于 farmType）。</summary>
    public string? ModFarmId { get; set; }

    /// <summary>起始/最少联机小屋数量（原版 1..=7，SMAPI 模式 1..=64）。</summary>
    public int StartingCabins { get; set; } = 3;

    /// <summary>联机小屋是否分散放置。</summary>
    public bool CabinsSeparate { get; set; }

    /// <summary>独立存档与配置根目录（实际 XML 存档位于其下的 Saves/ 子目录）。</summary>
    public string SaveDir { get; set; } = "./saves";

    /// <summary>可选：指定要加载的存档目录名（精确匹配或前缀匹配）。</summary>
    public string? SaveName { get; set; }

    /// <summary>启动时指定的管理员 UniqueMultiplayerID 列表。</summary>
    public List<long> AdminIds { get; } = new();

    /// <summary>启动时指定的管理员角色名列表（玩家进服匹配后自动绑定其 ID 到 admins.json）。</summary>
    public List<string> AdminNames { get; } = new();

    /// <summary>是否显式开启/关闭白名单（null 表示沿用 whitelist.json）。</summary>
    public bool? WhitelistEnabled { get; set; }

    /// <summary>启动时指定的白名单玩家 ID 列表。</summary>
    public List<long> WhitelistIds { get; } = new();

    /// <summary>启动时指定的白名单角色名列表。</summary>
    public List<string> WhitelistNames { get; } = new();

    /// <summary>每日自动备份保留上限（0 表示关闭自动备份，默认 28 份即 1 个游戏月）。</summary>
    public int MaxBackups { get; set; } = 28;

    /// <summary>最大同时在线玩家数（含虚拟主机占位，原版上限通常为 8）。</summary>
    public int MaxPlayers { get; set; } = 8;

    /// <summary>是否输出详细调试日志。</summary>
    public bool Verbose { get; set; }

    /// <summary>是否仅显示帮助信息。</summary>
    public bool ShowHelp { get; set; }

    /// <summary>是否仅显示当前版本信息（-v / --version）。</summary>
    public bool ShowVersion { get; set; }

    /// <summary>是否仅执行一次更新检查后退出（--check-update）。</summary>
    public bool CheckUpdateOnly { get; set; }

    /// <summary>SteamCMD 自动拉取与更新配置。</summary>
    public SteamCmdConfig SteamCmd { get; } = new();

    /// <summary>SMAPI 与 Mod 托管运行配置。</summary>
    public ModsConfig Mods { get; } = new();

    /// <summary>文件日志持久化配置。</summary>
    public LoggingConfig Logging { get; } = new();

    /// <summary>启动自动检查更新配置。</summary>
    public UpdateCheckConfig UpdateCheck { get; } = new();

    /// <summary>解析最终生效的日志文件目录绝对路径（留空时默认为 &lt;saveDir&gt;/logs）。</summary>
    public string ResolveLogDirectory()
    {
        if (string.IsNullOrWhiteSpace(Logging.Dir))
        {
            return Path.Combine(Path.GetFullPath(SaveDir), "logs");
        }
        return Path.GetFullPath(Logging.Dir);
    }

    /// <summary>是否仅安装/校验 SMAPI 后退出（--install-smapi）。</summary>
    public bool InstallSmapiOnly { get; set; }

    /// <summary>是否仅通过 SteamCMD 拉取/更新游戏文件后退出（--install-game）。</summary>
    public bool InstallGameOnly { get; set; }

    /// <summary>是否强制在启动前通过 SteamCMD 检查并更新游戏（--update-game）。</summary>
    public bool ForceUpdateGame { get; set; }

    /// <summary>
    /// 供 server.json 序列化与反序列化的 DTO。
    /// </summary>
    private sealed class ConfigFileDto
    {
        public string? GameDir { get; set; } = "";
        public int? Port { get; set; } = 24642;
        public string? FarmName { get; set; } = "Stardew";
        public string? HostName { get; set; } = "ServerHost";
        public int? FarmType { get; set; } = 0;
        public string? ModFarmId { get; set; }
        public int? StartingCabins { get; set; } = 3;
        public bool? CabinsSeparate { get; set; } = false;
        public string? SaveDir { get; set; } = "./saves";
        public string? SaveName { get; set; }
        public int? MaxPlayers { get; set; } = 8;
        public int? MaxBackups { get; set; } = 28;
        public AdminsSectionDto? Admins { get; set; } = new();
        public WhitelistSectionDto? Whitelist { get; set; } = new();
        public SteamCmdSectionDto? SteamCmd { get; set; } = new();
        public ModsSectionDto? Mods { get; set; } = new();
        public LoggingSectionDto? Logging { get; set; } = new();
        public UpdateCheckSectionDto? UpdateCheck { get; set; } = new();
        public bool? Verbose { get; set; } = false;
    }

    private sealed class UpdateCheckSectionDto
    {
        public bool? Enabled { get; set; } = true;
        public string? Repository { get; set; } = UpdateCheckConfig.DefaultRepository;
        public int? TimeoutSeconds { get; set; } = 5;
        public bool? IncludePrerelease { get; set; } = false;
    }

    private sealed class LoggingSectionDto
    {
        public bool? Enabled { get; set; } = true;
        public string? Dir { get; set; } = "";
        public int? MaxFileSizeMb { get; set; } = 20;
        public int? MaxFiles { get; set; } = 30;
        public bool? Compress { get; set; } = true;
        public string? ColorMode { get; set; } = "auto";
    }

    private sealed class ModsSectionDto
    {
        public bool? Enabled { get; set; } = false;
        public string? ModsDir { get; set; } = "./mods";
        public bool? AutoInstallSmapi { get; set; } = true;
        public string? SmapiVersion { get; set; } = "latest";
        public string? SmapiZipPath { get; set; } = "";
        public string? SmapiDownloadUrl { get; set; } = "";
        public bool? SkipDraw { get; set; } = true;
        public bool? InstallConsoleCommandsMod { get; set; } = true;
        public List<string>? AllowMenus { get; set; } = new();
        public List<string>? ExtraSmapiArgs { get; set; } = new();
    }

    private sealed class AdminsSectionDto
    {
        public List<long>? Ids { get; set; } = new();
        public List<string>? Names { get; set; } = new();
    }

    private sealed class WhitelistSectionDto
    {
        public bool? Enabled { get; set; }
        public List<long>? Ids { get; set; } = new();
        public List<string>? Names { get; set; } = new();
    }

    private sealed class SteamCmdSectionDto
    {
        public bool? Enabled { get; set; } = false;
        public bool? AutoUpdateOnStart { get; set; } = false;
        public bool? AutoBootstrap { get; set; } = true;
        public string? Backend { get; set; } = "auto";
        public string? DepotDownloaderPath { get; set; } = "";
        public string? DepotDownloaderVersion { get; set; } = SteamCmdInstaller.DefaultDepotDownloaderVersion;
        public string? DepotDownloaderDownloadUrl { get; set; } = "";
        public bool? UseQrLogin { get; set; } = false;
        public bool? NoMobileConfirmation { get; set; } = false;
        public string? ExecutablePath { get; set; } = "";
        public string? ToolDir { get; set; } = "./steamcmd";
        public string? InstallDir { get; set; } = "./game";
        public int? AppId { get; set; } = SteamCmdInstaller.StardewValleyAppId;
        public string? Username { get; set; } = "";
        public bool? Validate { get; set; } = true;
        public string? Platform { get; set; } = "auto";
    }

    /// <summary>
    /// 按配置文件优先、环境变量兜底、可选 CLI 覆盖的顺序加载配置。
    /// </summary>
    public static ServerConfig LoadFromConfigAndArgs(string[] args, string baseDirectory)
    {
        var cfg = new ServerConfig();
        string? explicitConfigPath = null;
        var overrideArgs = new List<string>();
        string? positionalConfig = null;

        // 第一遍扫描：提取 --help、--init-config、-c/--config 与唯一位置配置文件参数
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h":
                case "--help":
                    cfg.ShowHelp = true;
                    return cfg;
                case "-v":
                case "--version":
                    cfg.ShowVersion = true;
                    return cfg;
                case "--init-config":
                    cfg.InitConfigOnly = true;
                    break;
                case "-c":
                case "--config":
                    explicitConfigPath = RequireValue(args, ref i, arg);
                    break;
                default:
                    if (!arg.StartsWith("-", StringComparison.Ordinal) && positionalConfig == null)
                    {
                        positionalConfig = arg;
                    }
                    else
                    {
                        overrideArgs.Add(arg);
                        // 带值选项连同其值一起保留至第二遍覆盖解析
                        if (OptionTakesValue(arg) && i + 1 < args.Length)
                        {
                            overrideArgs.Add(args[++i]);
                        }
                    }
                    break;
            }
        }

        // 若存在多余的位置参数，交给第二遍报“未知参数”错误
        if (explicitConfigPath != null && positionalConfig != null)
        {
            overrideArgs.Insert(0, positionalConfig);
            positionalConfig = null;
        }

        var rawConfigPath = explicitConfigPath
            ?? positionalConfig
            ?? Path.Combine(baseDirectory, DefaultConfigFileName);
        var configPath = Path.GetFullPath(rawConfigPath);
        cfg.ConfigPath = configPath;

        if (!File.Exists(configPath))
        {
            WriteDefaultConfig(configPath);
            cfg.ConfigAutoCreated = true;
            if (cfg.InitConfigOnly)
            {
                cfg.GameDir = DetectDefaultGameDir();
                return cfg;
            }
            // 与加载空 gameDir 的默认 server.json 保持一致，以便优先探测本地 ./game
            cfg.GameDir = string.Empty;
        }
        else
        {
            LoadDtoIntoConfig(configPath, cfg);
            if (cfg.InitConfigOnly)
            {
                return cfg;
            }
        }

        // 环境变量覆盖（位于 server.json 之上、CLI 参数之下，便于 Docker 部署）
        ApplyEnvironmentOverrides(cfg);

        // 合并 CLI 覆盖参数（优先级高于 server.json 与环境变量）
        bool hasCliGameDir = false;
        if (overrideArgs.Count > 0)
        {
            ApplyCliArgs(cfg, overrideArgs.ToArray(), out hasCliGameDir);
        }

        var configDir = Path.GetDirectoryName(configPath) ?? baseDirectory;

        // 相对路径统一锚定到配置文件所在目录，防止切换 CurrentDirectory 后路径漂移
        if (!string.IsNullOrWhiteSpace(cfg.SaveDir) && !Path.IsPathRooted(cfg.SaveDir))
        {
            cfg.SaveDir = Path.GetFullPath(Path.Combine(configDir, cfg.SaveDir));
        }
        if (!string.IsNullOrWhiteSpace(cfg.SteamCmd.ToolDir) && !Path.IsPathRooted(cfg.SteamCmd.ToolDir))
        {
            cfg.SteamCmd.ToolDir = Path.GetFullPath(Path.Combine(configDir, cfg.SteamCmd.ToolDir));
        }
        if (!string.IsNullOrWhiteSpace(cfg.SteamCmd.InstallDir) && !Path.IsPathRooted(cfg.SteamCmd.InstallDir))
        {
            cfg.SteamCmd.InstallDir = Path.GetFullPath(Path.Combine(configDir, cfg.SteamCmd.InstallDir));
        }
        if (!string.IsNullOrWhiteSpace(cfg.SteamCmd.ExecutablePath)
            && !Path.IsPathRooted(cfg.SteamCmd.ExecutablePath)
            && (cfg.SteamCmd.ExecutablePath.Contains(Path.DirectorySeparatorChar)
                || cfg.SteamCmd.ExecutablePath.Contains(Path.AltDirectorySeparatorChar)))
        {
            cfg.SteamCmd.ExecutablePath = Path.GetFullPath(Path.Combine(configDir, cfg.SteamCmd.ExecutablePath));
        }
        if (!string.IsNullOrWhiteSpace(cfg.SteamCmd.DepotDownloaderPath)
            && !Path.IsPathRooted(cfg.SteamCmd.DepotDownloaderPath)
            && (cfg.SteamCmd.DepotDownloaderPath.Contains(Path.DirectorySeparatorChar)
                || cfg.SteamCmd.DepotDownloaderPath.Contains(Path.AltDirectorySeparatorChar)))
        {
            cfg.SteamCmd.DepotDownloaderPath = Path.GetFullPath(Path.Combine(configDir, cfg.SteamCmd.DepotDownloaderPath));
        }
        if (!string.IsNullOrWhiteSpace(cfg.Mods.ModsDir) && !Path.IsPathRooted(cfg.Mods.ModsDir))
        {
            cfg.Mods.ModsDir = Path.GetFullPath(Path.Combine(configDir, cfg.Mods.ModsDir));
        }
        if (!string.IsNullOrWhiteSpace(cfg.Mods.SmapiZipPath) && !Path.IsPathRooted(cfg.Mods.SmapiZipPath))
        {
            cfg.Mods.SmapiZipPath = Path.GetFullPath(Path.Combine(configDir, cfg.Mods.SmapiZipPath));
        }
        if (!string.IsNullOrWhiteSpace(cfg.Logging.Dir) && !Path.IsPathRooted(cfg.Logging.Dir))
        {
            cfg.Logging.Dir = Path.GetFullPath(Path.Combine(configDir, cfg.Logging.Dir));
        }

        // gameDir 解析顺序：CLI/JSON 显式配置 > steamCmd.installDir（若已就绪）> STARDEW_GAME_DIR > 自动探测
        if (string.IsNullOrWhiteSpace(cfg.GameDir))
        {
            var localInstalled = !string.IsNullOrWhiteSpace(cfg.SteamCmd.InstallDir)
                ? NormalizeGameDir(cfg.SteamCmd.InstallDir)
                : string.Empty;
            if (!string.IsNullOrEmpty(localInstalled)
                && File.Exists(Path.Combine(localInstalled, "Stardew Valley.dll")))
            {
                cfg.GameDir = localInstalled;
            }
            else
            {
                cfg.GameDir = DetectDefaultGameDir();
            }
        }
        else if (!hasCliGameDir && !Path.IsPathRooted(cfg.GameDir))
        {
            cfg.GameDir = NormalizeGameDir(Path.Combine(configDir, cfg.GameDir));
        }
        else
        {
            cfg.GameDir = NormalizeGameDir(cfg.GameDir);
        }

        cfg.Validate();
        return cfg;
    }

    /// <summary>
    /// 写入默认 server.json 模板文件。
    /// </summary>
    public static void WriteDefaultConfig(string configPath)
    {
        var dir = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var dto = new ConfigFileDto
        {
            GameDir = "",
            Port = 24642,
            FarmName = "Stardew",
            HostName = "ServerHost",
            FarmType = 0,
            ModFarmId = null,
            StartingCabins = 3,
            CabinsSeparate = false,
            SaveDir = "./saves",
            SaveName = null,
            MaxPlayers = 8,
            MaxBackups = 28,
            Admins = new AdminsSectionDto(),
            Whitelist = new WhitelistSectionDto { Enabled = null },
            SteamCmd = new SteamCmdSectionDto(),
            Mods = new ModsSectionDto(),
            Logging = new LoggingSectionDto(),
            UpdateCheck = new UpdateCheckSectionDto(),
            Verbose = false
        };

        var json = JsonSerializer.Serialize(dto, WriteJsonOptions);
        File.WriteAllText(configPath, json + Environment.NewLine);
    }

    /// <summary>
    /// 仅解析命令行参数（供单元测试与向后兼容调用）。
    /// </summary>
    public static ServerConfig ParseArgs(string[] args)
    {
        var cfg = new ServerConfig();
        ApplyCliArgs(cfg, args, out _);
        if (!cfg.ShowHelp && !cfg.ShowVersion)
        {
            cfg.Validate();
        }
        return cfg;
    }

    /// <summary>
    /// 归一化游戏目录：若用户指向了 macOS .app 或外层目录，自动定位至 Contents/MacOS。
    /// </summary>
    public static string NormalizeGameDir(string raw)
    {
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        var full = Path.GetFullPath(trimmed);
        if (File.Exists(Path.Combine(full, "Stardew Valley.dll")))
        {
            return full;
        }

        var macOsSub = Path.Combine(full, "Contents", "MacOS");
        if (File.Exists(Path.Combine(macOsSub, "Stardew Valley.dll")))
        {
            return macOsSub;
        }

        return full;
    }

    /// <summary>
    /// 跨平台探测本机正版《星露谷物语》安装目录（环境变量 -> Steam libraryfolders.vdf -> 常见默认路径）。
    /// </summary>
    public static string DetectDefaultGameDir()
    {
        var env = Environment.GetEnvironmentVariable("STARDEW_GAME_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return NormalizeGameDir(env);
        }

        // 1. 解析 Steam libraryfolders.vdf，覆盖自定义 Steam 库盘符/挂载点
        foreach (var vdfPath in GetSteamLibraryVdfCandidates())
        {
            foreach (var libPath in ParseSteamLibraryPaths(vdfPath))
            {
                var candidate = Path.Combine(libPath, "steamapps", "common", "Stardew Valley");
                var normalized = NormalizeGameDir(candidate);
                if (File.Exists(Path.Combine(normalized, "Stardew Valley.dll")))
                {
                    return normalized;
                }
            }
        }

        // 2. 扫描当前平台常见默认安装路径
        var defaults = GetDefaultGameDirCandidates();
        foreach (var candidate in defaults)
        {
            var normalized = NormalizeGameDir(candidate);
            if (File.Exists(Path.Combine(normalized, "Stardew Valley.dll")))
            {
                return normalized;
            }
        }

        // 3. 均未命中时返回当前平台最典型路径（不硬编码开发者个人目录）
        return defaults[0];
    }

    /// <summary>
    /// 校验所有配置项合法性。
    /// </summary>
    public void Validate()
    {
        if (Port is < 1 or > 65535)
        {
            throw new ArgumentException($"配置项 port 必须为 1..=65535 的整数（当前: {Port}）。");
        }
        if (string.IsNullOrWhiteSpace(FarmName))
        {
            throw new ArgumentException("配置项 farmName 不能为空。");
        }
        if (string.IsNullOrWhiteSpace(HostName))
        {
            throw new ArgumentException("配置项 hostName 不能为空。");
        }
        if (FarmType is < 0 or > 6)
        {
            throw new ArgumentException($"配置项 farmType 必须为 0..=6 的整数（当前: {FarmType}）。");
        }
        int maxCabins = Mods.Enabled ? 64 : 7;
        if (StartingCabins < 1 || StartingCabins > maxCabins)
        {
            throw new ArgumentException($"配置项 startingCabins 必须为 1..={maxCabins} 的整数（当前: {StartingCabins}）。");
        }
        if (MaxBackups is < 0 or > 365)
        {
            throw new ArgumentException($"配置项 maxBackups 必须为 0..=365 的整数（当前: {MaxBackups}）。");
        }
        int maxAllowedPlayers = Mods.Enabled ? 64 : 16;
        if (MaxPlayers < 2 || MaxPlayers > maxAllowedPlayers)
        {
            throw new ArgumentException($"配置项 maxPlayers 必须为 2..={maxAllowedPlayers} 的整数（当前: {MaxPlayers}）。");
        }
        if (string.IsNullOrWhiteSpace(SaveDir))
        {
            throw new ArgumentException("配置项 saveDir 不能为空。");
        }
        if (Mods.Enabled && string.IsNullOrWhiteSpace(Mods.ModsDir))
        {
            throw new ArgumentException("启用 SMAPI 模式时配置项 mods.modsDir 不能为空。");
        }
        if (SteamCmd.AppId <= 0)
        {
            throw new ArgumentException($"配置项 steamCmd.appId 必须为正整数（当前: {SteamCmd.AppId}）。");
        }
        _ = SteamCmdInstaller.ResolvePlatformType(SteamCmd.Platform);
        var normalizedBackend = SteamCmdInstaller.NormalizeBackend(SteamCmd.Backend);
        if (SteamCmd.UseQrLogin && normalizedBackend == "steamcmd")
        {
            throw new ArgumentException("QR 扫码登录（steamCmd.useQrLogin / --steam-qr / STEAM_QR）仅支持 DepotDownloader 后端，不能与 steamcmd 后端同时启用。");
        }
        if (Logging.MaxFileSizeMb is < 0 or > 1024)
        {
            throw new ArgumentException($"配置项 logging.maxFileSizeMb 必须为 0..=1024 的整数（当前: {Logging.MaxFileSizeMb}）。");
        }
        if (Logging.MaxFiles is < 0 or > 365)
        {
            throw new ArgumentException($"配置项 logging.maxFiles 必须为 0..=365 的整数（当前: {Logging.MaxFiles}）。");
        }
        if (!ConsoleLogFormatter.IsValidColorMode(Logging.ColorMode))
        {
            throw new ArgumentException($"配置项 logging.colorMode 无效: '{Logging.ColorMode}'（仅支持 auto / dark / light / none）。");
        }
        Logging.ColorMode = ConsoleLogFormatter.NormalizeColorMode(Logging.ColorMode);
        if (UpdateCheck.TimeoutSeconds is < 1 or > 60)
        {
            throw new ArgumentException($"配置项 updateCheck.timeoutSeconds 必须为 1..=60 的整数（当前: {UpdateCheck.TimeoutSeconds}）。");
        }
        if ((UpdateCheck.Enabled || CheckUpdateOnly) && !UpdateCheckConfig.IsValidRepository(UpdateCheck.Repository))
        {
            throw new ArgumentException($"配置项 updateCheck.repository 无效: '{UpdateCheck.Repository}'（须为 owner/repo 格式）。");
        }
    }

    /// <summary>
    /// 将最终合并后的有效运行配置写入快照 JSON（供 SMAPI 桥接 Mod 直接读取，确保 CLI 与环境变量覆盖完全生效）。
    /// </summary>
    public void WriteSnapshotToFile(string snapshotPath)
    {
        var dir = Path.GetDirectoryName(snapshotPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var dto = new ConfigFileDto
        {
            GameDir = GameDir,
            Port = Port,
            FarmName = FarmName,
            HostName = HostName,
            FarmType = FarmType,
            ModFarmId = ModFarmId,
            StartingCabins = StartingCabins,
            CabinsSeparate = CabinsSeparate,
            SaveDir = SaveDir,
            SaveName = SaveName,
            MaxPlayers = MaxPlayers,
            MaxBackups = MaxBackups,
            Admins = new AdminsSectionDto
            {
                Ids = new List<long>(AdminIds),
                Names = new List<string>(AdminNames)
            },
            Whitelist = new WhitelistSectionDto
            {
                Enabled = WhitelistEnabled,
                Ids = new List<long>(WhitelistIds),
                Names = new List<string>(WhitelistNames)
            },
            SteamCmd = new SteamCmdSectionDto
            {
                Enabled = SteamCmd.Enabled,
                AutoUpdateOnStart = SteamCmd.AutoUpdateOnStart,
                AutoBootstrap = SteamCmd.AutoBootstrap,
                Backend = SteamCmd.Backend,
                DepotDownloaderPath = SteamCmd.DepotDownloaderPath,
                DepotDownloaderVersion = SteamCmd.DepotDownloaderVersion,
                DepotDownloaderDownloadUrl = SteamCmd.DepotDownloaderDownloadUrl,
                UseQrLogin = SteamCmd.UseQrLogin,
                NoMobileConfirmation = SteamCmd.NoMobileConfirmation,
                ExecutablePath = SteamCmd.ExecutablePath,
                ToolDir = SteamCmd.ToolDir,
                InstallDir = SteamCmd.InstallDir,
                AppId = SteamCmd.AppId,
                Username = SteamCmd.Username,
                Validate = SteamCmd.Validate,
                Platform = SteamCmd.Platform
            },
            Mods = new ModsSectionDto
            {
                Enabled = Mods.Enabled,
                ModsDir = Mods.ModsDir,
                AutoInstallSmapi = Mods.AutoInstallSmapi,
                SmapiVersion = Mods.SmapiVersion,
                SmapiZipPath = Mods.SmapiZipPath,
                SmapiDownloadUrl = Mods.SmapiDownloadUrl,
                SkipDraw = Mods.SkipDraw,
                InstallConsoleCommandsMod = Mods.InstallConsoleCommandsMod,
                AllowMenus = new List<string>(Mods.AllowMenus),
                ExtraSmapiArgs = new List<string>(Mods.ExtraSmapiArgs)
            },
            Logging = new LoggingSectionDto
            {
                Enabled = Logging.Enabled,
                Dir = Logging.Dir,
                MaxFileSizeMb = Logging.MaxFileSizeMb,
                MaxFiles = Logging.MaxFiles,
                Compress = Logging.Compress,
                ColorMode = Logging.ColorMode
            },
            UpdateCheck = new UpdateCheckSectionDto
            {
                Enabled = UpdateCheck.Enabled,
                Repository = UpdateCheck.Repository,
                TimeoutSeconds = UpdateCheck.TimeoutSeconds,
                IncludePrerelease = UpdateCheck.IncludePrerelease
            },
            Verbose = Verbose
        };

        var json = JsonSerializer.Serialize(dto, WriteJsonOptions);
        var tmp = snapshotPath + ".tmp";
        File.WriteAllText(tmp, json + Environment.NewLine);
        File.Move(tmp, snapshotPath, overwrite: true);
    }

    private static void ApplyEnvironmentOverrides(ServerConfig cfg)
    {
        var enabled = Environment.GetEnvironmentVariable("STEAMCMD_ENABLED");
        if (!string.IsNullOrWhiteSpace(enabled))
        {
            cfg.SteamCmd.Enabled = ParseBoolEnv("STEAMCMD_ENABLED", enabled);
        }
        var autoUpdate = Environment.GetEnvironmentVariable("STEAMCMD_AUTO_UPDATE");
        if (!string.IsNullOrWhiteSpace(autoUpdate))
        {
            cfg.SteamCmd.AutoUpdateOnStart = ParseBoolEnv("STEAMCMD_AUTO_UPDATE", autoUpdate);
        }
        var steamCmdPath = Environment.GetEnvironmentVariable("STEAMCMD_PATH");
        if (!string.IsNullOrWhiteSpace(steamCmdPath))
        {
            cfg.SteamCmd.ExecutablePath = steamCmdPath.Trim();
        }
        var steamBackend = Environment.GetEnvironmentVariable("STEAMCMD_BACKEND");
        if (!string.IsNullOrWhiteSpace(steamBackend))
        {
            cfg.SteamCmd.Backend = steamBackend.Trim();
        }
        var ddPath = Environment.GetEnvironmentVariable("DEPOTDOWNLOADER_PATH");
        if (!string.IsNullOrWhiteSpace(ddPath))
        {
            cfg.SteamCmd.DepotDownloaderPath = ddPath.Trim();
        }
        var ddVersion = Environment.GetEnvironmentVariable("DEPOTDOWNLOADER_VERSION");
        if (!string.IsNullOrWhiteSpace(ddVersion))
        {
            cfg.SteamCmd.DepotDownloaderVersion = ddVersion.Trim();
        }
        var ddUrl = Environment.GetEnvironmentVariable("DEPOTDOWNLOADER_DOWNLOAD_URL");
        if (!string.IsNullOrWhiteSpace(ddUrl))
        {
            cfg.SteamCmd.DepotDownloaderDownloadUrl = ddUrl.Trim();
        }
        var steamQr = Environment.GetEnvironmentVariable("STEAM_QR");
        if (!string.IsNullOrWhiteSpace(steamQr))
        {
            cfg.SteamCmd.UseQrLogin = ParseBoolEnv("STEAM_QR", steamQr);
        }
        var steamNoMobile = Environment.GetEnvironmentVariable("STEAM_NO_MOBILE");
        if (!string.IsNullOrWhiteSpace(steamNoMobile))
        {
            cfg.SteamCmd.NoMobileConfirmation = ParseBoolEnv("STEAM_NO_MOBILE", steamNoMobile);
        }
        var steamCmdDir = Environment.GetEnvironmentVariable("STEAMCMD_DIR");
        if (!string.IsNullOrWhiteSpace(steamCmdDir))
        {
            cfg.SteamCmd.ToolDir = steamCmdDir.Trim();
        }
        var installDir = Environment.GetEnvironmentVariable("STEAM_INSTALL_DIR");
        if (!string.IsNullOrWhiteSpace(installDir))
        {
            cfg.SteamCmd.InstallDir = installDir.Trim();
        }
        var username = Environment.GetEnvironmentVariable("STEAM_USERNAME");
        if (!string.IsNullOrWhiteSpace(username))
        {
            cfg.SteamCmd.Username = username.Trim();
        }

        // SMAPI / Mod 环境变量覆盖
        var modsEnabled = Environment.GetEnvironmentVariable("MODS_ENABLED");
        if (!string.IsNullOrWhiteSpace(modsEnabled))
        {
            cfg.Mods.Enabled = ParseBoolEnv("MODS_ENABLED", modsEnabled);
        }
        var modsDir = Environment.GetEnvironmentVariable("MODS_DIR");
        if (!string.IsNullOrWhiteSpace(modsDir))
        {
            cfg.Mods.ModsDir = modsDir.Trim();
        }
        var smapiAutoInstall = Environment.GetEnvironmentVariable("SMAPI_AUTO_INSTALL");
        if (!string.IsNullOrWhiteSpace(smapiAutoInstall))
        {
            cfg.Mods.AutoInstallSmapi = ParseBoolEnv("SMAPI_AUTO_INSTALL", smapiAutoInstall);
        }
        var smapiVersion = Environment.GetEnvironmentVariable("SMAPI_VERSION");
        if (!string.IsNullOrWhiteSpace(smapiVersion))
        {
            cfg.Mods.SmapiVersion = smapiVersion.Trim();
        }
        var smapiZipPath = Environment.GetEnvironmentVariable("SMAPI_ZIP_PATH");
        if (!string.IsNullOrWhiteSpace(smapiZipPath))
        {
            cfg.Mods.SmapiZipPath = smapiZipPath.Trim();
        }
        var smapiDownloadUrl = Environment.GetEnvironmentVariable("SMAPI_DOWNLOAD_URL");
        if (!string.IsNullOrWhiteSpace(smapiDownloadUrl))
        {
            cfg.Mods.SmapiDownloadUrl = smapiDownloadUrl.Trim();
        }
        var modsSkipDraw = Environment.GetEnvironmentVariable("MODS_SKIP_DRAW");
        if (!string.IsNullOrWhiteSpace(modsSkipDraw))
        {
            cfg.Mods.SkipDraw = ParseBoolEnv("MODS_SKIP_DRAW", modsSkipDraw);
        }
        // 文件日志环境变量覆盖
        var logToFile = Environment.GetEnvironmentVariable("LOG_TO_FILE");
        if (!string.IsNullOrWhiteSpace(logToFile))
        {
            cfg.Logging.Enabled = ParseBoolEnv("LOG_TO_FILE", logToFile);
        }
        var logDir = Environment.GetEnvironmentVariable("LOG_DIR");
        if (!string.IsNullOrWhiteSpace(logDir))
        {
            cfg.Logging.Dir = logDir.Trim();
        }
        var logMaxSizeMb = Environment.GetEnvironmentVariable("LOG_MAX_SIZE_MB");
        if (!string.IsNullOrWhiteSpace(logMaxSizeMb))
        {
            cfg.Logging.MaxFileSizeMb = ParseNonNegativeIntEnv("LOG_MAX_SIZE_MB", logMaxSizeMb);
        }
        var logMaxFiles = Environment.GetEnvironmentVariable("LOG_MAX_FILES");
        if (!string.IsNullOrWhiteSpace(logMaxFiles))
        {
            cfg.Logging.MaxFiles = ParseNonNegativeIntEnv("LOG_MAX_FILES", logMaxFiles);
        }
        var logCompress = Environment.GetEnvironmentVariable("LOG_COMPRESS");
        if (!string.IsNullOrWhiteSpace(logCompress))
        {
            cfg.Logging.Compress = ParseBoolEnv("LOG_COMPRESS", logCompress);
        }
        var logColor = Environment.GetEnvironmentVariable("LOG_COLOR");
        if (!string.IsNullOrWhiteSpace(logColor))
        {
            cfg.Logging.ColorMode = logColor.Trim();
        }

        // 启动自动检查更新环境变量覆盖
        var updateCheckEnabled = Environment.GetEnvironmentVariable("UPDATE_CHECK_ENABLED");
        if (!string.IsNullOrWhiteSpace(updateCheckEnabled))
        {
            cfg.UpdateCheck.Enabled = ParseBoolEnv("UPDATE_CHECK_ENABLED", updateCheckEnabled);
        }
        var updateCheckRepo = Environment.GetEnvironmentVariable("UPDATE_CHECK_REPO");
        if (!string.IsNullOrWhiteSpace(updateCheckRepo))
        {
            cfg.UpdateCheck.Repository = updateCheckRepo.Trim();
        }
        var updateCheckTimeout = Environment.GetEnvironmentVariable("UPDATE_CHECK_TIMEOUT_SECONDS");
        if (!string.IsNullOrWhiteSpace(updateCheckTimeout))
        {
            cfg.UpdateCheck.TimeoutSeconds = ParseNonNegativeIntEnv("UPDATE_CHECK_TIMEOUT_SECONDS", updateCheckTimeout);
        }
        var updateCheckPrerelease = Environment.GetEnvironmentVariable("UPDATE_CHECK_PRERELEASE");
        if (!string.IsNullOrWhiteSpace(updateCheckPrerelease))
        {
            cfg.UpdateCheck.IncludePrerelease = ParseBoolEnv("UPDATE_CHECK_PRERELEASE", updateCheckPrerelease);
        }
    }

    private static int ParseNonNegativeIntEnv(string name, string raw)
    {
        if (!int.TryParse(raw.Trim(), out var value) || value < 0)
        {
            throw new ArgumentException($"环境变量 {name} 的整数值无效: '{raw}'（必须为非负整数）。");
        }
        return value;
    }

    private static bool ParseBoolEnv(string name, string raw)
    {
        return raw.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => throw new ArgumentException($"环境变量 {name} 的布尔值无效: '{raw}'（支持 true/false/1/0）。")
        };
    }

    private static void LoadDtoIntoConfig(string configPath, ServerConfig cfg)
    {
        ConfigFileDto dto;
        try
        {
            var raw = File.ReadAllText(configPath);
            dto = JsonSerializer.Deserialize<ConfigFileDto>(raw, ReadJsonOptions)
                ?? throw new InvalidOperationException("配置文件内容为空。");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            throw new InvalidOperationException($"读取配置文件失败 ({configPath}): {ex.Message}", ex);
        }

        cfg.GameDir = dto.GameDir?.Trim() ?? string.Empty;
        if (dto.Port.HasValue) cfg.Port = dto.Port.Value;
        if (dto.FarmName != null) cfg.FarmName = dto.FarmName.Trim();
        if (dto.HostName != null) cfg.HostName = dto.HostName.Trim();
        if (dto.FarmType.HasValue) cfg.FarmType = dto.FarmType.Value;
        cfg.ModFarmId = string.IsNullOrWhiteSpace(dto.ModFarmId) ? null : dto.ModFarmId.Trim();
        if (dto.StartingCabins.HasValue) cfg.StartingCabins = dto.StartingCabins.Value;
        if (dto.CabinsSeparate.HasValue) cfg.CabinsSeparate = dto.CabinsSeparate.Value;
        if (dto.SaveDir != null) cfg.SaveDir = dto.SaveDir.Trim();
        cfg.SaveName = string.IsNullOrWhiteSpace(dto.SaveName) ? null : dto.SaveName.Trim();
        if (dto.MaxPlayers.HasValue) cfg.MaxPlayers = dto.MaxPlayers.Value;
        if (dto.MaxBackups.HasValue) cfg.MaxBackups = dto.MaxBackups.Value;
        if (dto.Verbose.HasValue) cfg.Verbose = dto.Verbose.Value;

        if (dto.Admins != null)
        {
            if (dto.Admins.Ids != null)
            {
                foreach (var id in dto.Admins.Ids)
                {
                    if (!cfg.AdminIds.Contains(id)) cfg.AdminIds.Add(id);
                }
            }
            if (dto.Admins.Names != null)
            {
                foreach (var name in dto.Admins.Names.Where(n => !string.IsNullOrWhiteSpace(n)))
                {
                    var trimmed = name.Trim();
                    if (!cfg.AdminNames.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    {
                        cfg.AdminNames.Add(trimmed);
                    }
                }
            }
        }

        if (dto.Whitelist != null)
        {
            cfg.WhitelistEnabled = dto.Whitelist.Enabled;
            if (dto.Whitelist.Ids != null)
            {
                foreach (var id in dto.Whitelist.Ids)
                {
                    if (!cfg.WhitelistIds.Contains(id)) cfg.WhitelistIds.Add(id);
                }
            }
            if (dto.Whitelist.Names != null)
            {
                foreach (var name in dto.Whitelist.Names.Where(n => !string.IsNullOrWhiteSpace(n)))
                {
                    var trimmed = name.Trim();
                    if (!cfg.WhitelistNames.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    {
                        cfg.WhitelistNames.Add(trimmed);
                    }
                }
            }
        }

        if (dto.SteamCmd != null)
        {
            if (dto.SteamCmd.Enabled.HasValue) cfg.SteamCmd.Enabled = dto.SteamCmd.Enabled.Value;
            if (dto.SteamCmd.AutoUpdateOnStart.HasValue) cfg.SteamCmd.AutoUpdateOnStart = dto.SteamCmd.AutoUpdateOnStart.Value;
            if (dto.SteamCmd.AutoBootstrap.HasValue) cfg.SteamCmd.AutoBootstrap = dto.SteamCmd.AutoBootstrap.Value;
            if (!string.IsNullOrWhiteSpace(dto.SteamCmd.Backend)) cfg.SteamCmd.Backend = dto.SteamCmd.Backend.Trim();
            if (dto.SteamCmd.DepotDownloaderPath != null) cfg.SteamCmd.DepotDownloaderPath = dto.SteamCmd.DepotDownloaderPath.Trim();
            if (!string.IsNullOrWhiteSpace(dto.SteamCmd.DepotDownloaderVersion)) cfg.SteamCmd.DepotDownloaderVersion = dto.SteamCmd.DepotDownloaderVersion.Trim();
            if (dto.SteamCmd.DepotDownloaderDownloadUrl != null) cfg.SteamCmd.DepotDownloaderDownloadUrl = dto.SteamCmd.DepotDownloaderDownloadUrl.Trim();
            if (dto.SteamCmd.UseQrLogin.HasValue) cfg.SteamCmd.UseQrLogin = dto.SteamCmd.UseQrLogin.Value;
            if (dto.SteamCmd.NoMobileConfirmation.HasValue) cfg.SteamCmd.NoMobileConfirmation = dto.SteamCmd.NoMobileConfirmation.Value;
            if (dto.SteamCmd.ExecutablePath != null) cfg.SteamCmd.ExecutablePath = dto.SteamCmd.ExecutablePath.Trim();
            if (dto.SteamCmd.ToolDir != null) cfg.SteamCmd.ToolDir = dto.SteamCmd.ToolDir.Trim();
            if (dto.SteamCmd.InstallDir != null) cfg.SteamCmd.InstallDir = dto.SteamCmd.InstallDir.Trim();
            if (dto.SteamCmd.AppId.HasValue) cfg.SteamCmd.AppId = dto.SteamCmd.AppId.Value;
            if (dto.SteamCmd.Username != null) cfg.SteamCmd.Username = dto.SteamCmd.Username.Trim();
            if (dto.SteamCmd.Validate.HasValue) cfg.SteamCmd.Validate = dto.SteamCmd.Validate.Value;
            if (dto.SteamCmd.Platform != null) cfg.SteamCmd.Platform = dto.SteamCmd.Platform.Trim();
        }

        if (dto.Mods != null)
        {
            if (dto.Mods.Enabled.HasValue) cfg.Mods.Enabled = dto.Mods.Enabled.Value;
            if (dto.Mods.ModsDir != null) cfg.Mods.ModsDir = dto.Mods.ModsDir.Trim();
            if (dto.Mods.AutoInstallSmapi.HasValue) cfg.Mods.AutoInstallSmapi = dto.Mods.AutoInstallSmapi.Value;
            if (!string.IsNullOrWhiteSpace(dto.Mods.SmapiVersion)) cfg.Mods.SmapiVersion = dto.Mods.SmapiVersion.Trim();
            if (dto.Mods.SmapiZipPath != null) cfg.Mods.SmapiZipPath = dto.Mods.SmapiZipPath.Trim();
            if (dto.Mods.SmapiDownloadUrl != null) cfg.Mods.SmapiDownloadUrl = dto.Mods.SmapiDownloadUrl.Trim();
            if (dto.Mods.SkipDraw.HasValue) cfg.Mods.SkipDraw = dto.Mods.SkipDraw.Value;
            if (dto.Mods.InstallConsoleCommandsMod.HasValue) cfg.Mods.InstallConsoleCommandsMod = dto.Mods.InstallConsoleCommandsMod.Value;
            if (dto.Mods.AllowMenus != null)
            {
                foreach (var menu in dto.Mods.AllowMenus.Where(m => !string.IsNullOrWhiteSpace(m)))
                {
                    var trimmed = menu.Trim();
                    if (!cfg.Mods.AllowMenus.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    {
                        cfg.Mods.AllowMenus.Add(trimmed);
                    }
                }
            }
            if (dto.Mods.ExtraSmapiArgs != null)
            {
                foreach (var extra in dto.Mods.ExtraSmapiArgs.Where(a => !string.IsNullOrWhiteSpace(a)))
                {
                    cfg.Mods.ExtraSmapiArgs.Add(extra);
                }
            }
        }

        if (dto.Logging != null)
        {
            if (dto.Logging.Enabled.HasValue) cfg.Logging.Enabled = dto.Logging.Enabled.Value;
            if (dto.Logging.Dir != null) cfg.Logging.Dir = dto.Logging.Dir.Trim();
            if (dto.Logging.MaxFileSizeMb.HasValue) cfg.Logging.MaxFileSizeMb = dto.Logging.MaxFileSizeMb.Value;
            if (dto.Logging.MaxFiles.HasValue) cfg.Logging.MaxFiles = dto.Logging.MaxFiles.Value;
            if (dto.Logging.Compress.HasValue) cfg.Logging.Compress = dto.Logging.Compress.Value;
            if (dto.Logging.ColorMode != null) cfg.Logging.ColorMode = dto.Logging.ColorMode.Trim();
        }

        if (dto.UpdateCheck != null)
        {
            if (dto.UpdateCheck.Enabled.HasValue) cfg.UpdateCheck.Enabled = dto.UpdateCheck.Enabled.Value;
            if (!string.IsNullOrWhiteSpace(dto.UpdateCheck.Repository)) cfg.UpdateCheck.Repository = dto.UpdateCheck.Repository.Trim();
            if (dto.UpdateCheck.TimeoutSeconds.HasValue) cfg.UpdateCheck.TimeoutSeconds = dto.UpdateCheck.TimeoutSeconds.Value;
            if (dto.UpdateCheck.IncludePrerelease.HasValue) cfg.UpdateCheck.IncludePrerelease = dto.UpdateCheck.IncludePrerelease.Value;
        }
    }

    private static bool OptionTakesValue(string option) => option switch
    {
        "-c" or "--config"
            or "--game-dir"
            or "--port"
            or "--farm-name"
            or "--host-name"
            or "--farm-type"
            or "--cabins"
            or "--save-dir"
            or "--save-name"
            or "--admin"
            or "--admin-name"
            or "--whitelist-id"
            or "--whitelist-name"
            or "--max-backups"
            or "--max-players"
            or "--steam-user"
            or "--steam-backend"
            or "--mods-dir"
            or "--smapi-version"
            or "--smapi-zip"
            or "--mod-farm"
            or "--log-dir"
            or "--log-color" => true,
        _ => false
    };

    private static void ApplyCliArgs(ServerConfig cfg, string[] args, out bool hasCliGameDir)
    {
        hasCliGameDir = false;
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h":
                case "--help":
                    cfg.ShowHelp = true;
                    break;
                case "-v":
                case "--version":
                    cfg.ShowVersion = true;
                    break;
                case "--init-config":
                    cfg.InitConfigOnly = true;
                    break;
                case "--game-dir":
                    cfg.GameDir = RequireValue(args, ref i, arg);
                    hasCliGameDir = true;
                    break;
                case "--port":
                    if (!int.TryParse(RequireValue(args, ref i, arg), out var port) || port is < 1 or > 65535)
                    {
                        throw new ArgumentException("参数 --port 必须为 1..=65535 的整数。");
                    }
                    cfg.Port = port;
                    break;
                case "--farm-name":
                    cfg.FarmName = RequireValue(args, ref i, arg).Trim();
                    if (string.IsNullOrEmpty(cfg.FarmName))
                    {
                        throw new ArgumentException("参数 --farm-name 不能为空。");
                    }
                    break;
                case "--host-name":
                    cfg.HostName = RequireValue(args, ref i, arg).Trim();
                    if (string.IsNullOrEmpty(cfg.HostName))
                    {
                        throw new ArgumentException("参数 --host-name 不能为空。");
                    }
                    break;
                case "--farm-type":
                    if (!int.TryParse(RequireValue(args, ref i, arg), out var farmType) || farmType is < 0 or > 6)
                    {
                        throw new ArgumentException("参数 --farm-type 必须为 0..=6 的整数。");
                    }
                    cfg.FarmType = farmType;
                    break;
                case "--cabins":
                    if (!int.TryParse(RequireValue(args, ref i, arg), out var cabins) || cabins is < 1 or > 64)
                    {
                        throw new ArgumentException("参数 --cabins 必须为 1..=64 的整数（原版模式上限 7）。");
                    }
                    cfg.StartingCabins = cabins;
                    break;
                case "--cabins-separate":
                    cfg.CabinsSeparate = true;
                    break;
                case "--save-dir":
                    cfg.SaveDir = RequireValue(args, ref i, arg);
                    break;
                case "--save-name":
                    cfg.SaveName = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--admin":
                    foreach (var part in RequireValue(args, ref i, arg).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!long.TryParse(part, out var id))
                        {
                            throw new ArgumentException($"参数 --admin 包含无效的玩家 ID: {part}");
                        }
                        if (!cfg.AdminIds.Contains(id))
                        {
                            cfg.AdminIds.Add(id);
                        }
                    }
                    break;
                case "--admin-name":
                    foreach (var part in RequireValue(args, ref i, arg).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!cfg.AdminNames.Contains(part, StringComparer.OrdinalIgnoreCase))
                        {
                            cfg.AdminNames.Add(part);
                        }
                    }
                    break;
                case "--whitelist":
                    cfg.WhitelistEnabled = true;
                    break;
                case "--no-whitelist":
                    cfg.WhitelistEnabled = false;
                    break;
                case "--whitelist-id":
                    foreach (var part in RequireValue(args, ref i, arg).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!long.TryParse(part, out var id))
                        {
                            throw new ArgumentException($"参数 --whitelist-id 包含无效的玩家 ID: {part}");
                        }
                        if (!cfg.WhitelistIds.Contains(id))
                        {
                            cfg.WhitelistIds.Add(id);
                        }
                    }
                    break;
                case "--whitelist-name":
                    foreach (var part in RequireValue(args, ref i, arg).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!cfg.WhitelistNames.Contains(part, StringComparer.OrdinalIgnoreCase))
                        {
                            cfg.WhitelistNames.Add(part);
                        }
                    }
                    break;
                case "--max-backups":
                    if (!int.TryParse(RequireValue(args, ref i, arg), out var maxBackups) || maxBackups is < 0 or > 365)
                    {
                        throw new ArgumentException("参数 --max-backups 必须为 0..=365 的整数（0 表示关闭自动备份）。");
                    }
                    cfg.MaxBackups = maxBackups;
                    break;
                case "--max-players":
                    if (!int.TryParse(RequireValue(args, ref i, arg), out var maxPlayers) || maxPlayers is < 2 or > 64)
                    {
                        throw new ArgumentException("参数 --max-players 必须为 2..=64 的整数（原版模式上限 16）。");
                    }
                    cfg.MaxPlayers = maxPlayers;
                    break;
                case "--mod-farm":
                    var modFarm = RequireValue(args, ref i, arg).Trim();
                    cfg.ModFarmId = string.IsNullOrEmpty(modFarm) ? null : modFarm;
                    break;
                case "--mods":
                    cfg.Mods.Enabled = true;
                    break;
                case "--no-mods":
                    cfg.Mods.Enabled = false;
                    break;
                case "--mods-dir":
                    cfg.Mods.ModsDir = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--install-smapi":
                    cfg.InstallSmapiOnly = true;
                    cfg.Mods.Enabled = true;
                    break;
                case "--smapi-version":
                    cfg.Mods.SmapiVersion = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--smapi-zip":
                    cfg.Mods.SmapiZipPath = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--log-dir":
                    cfg.Logging.Dir = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--no-log-file":
                    cfg.Logging.Enabled = false;
                    break;
                case "--log-color":
                    cfg.Logging.ColorMode = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--no-log-color":
                    cfg.Logging.ColorMode = "none";
                    break;
                case "--check-update":
                    cfg.CheckUpdateOnly = true;
                    cfg.UpdateCheck.Enabled = true;
                    break;
                case "--no-update-check":
                    cfg.UpdateCheck.Enabled = false;
                    break;
                case "--verbose":
                    cfg.Verbose = true;
                    break;
                case "--install-game":
                    cfg.InstallGameOnly = true;
                    cfg.SteamCmd.Enabled = true;
                    break;
                case "--update-game":
                    cfg.ForceUpdateGame = true;
                    cfg.SteamCmd.Enabled = true;
                    break;
                case "--steam-user":
                    cfg.SteamCmd.Username = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--steam-backend":
                    cfg.SteamCmd.Backend = RequireValue(args, ref i, arg).Trim();
                    break;
                case "--steam-qr":
                    cfg.SteamCmd.UseQrLogin = true;
                    break;
                case "--steam-no-mobile":
                    cfg.SteamCmd.NoMobileConfirmation = true;
                    break;
                default:
                    throw new ArgumentException($"未知参数: {arg}（使用 --help 查看用法）");
            }
        }
    }

    private static string[] GetSteamLibraryVdfCandidates()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            return string.IsNullOrWhiteSpace(home)
                ? Array.Empty<string>()
                : new[] { Path.Combine(home, "Library", "Application Support", "Steam", "steamapps", "libraryfolders.vdf") };
        }
        if (OperatingSystem.IsLinux())
        {
            return string.IsNullOrWhiteSpace(home)
                ? Array.Empty<string>()
                : new[]
                {
                    Path.Combine(home, ".local", "share", "Steam", "steamapps", "libraryfolders.vdf"),
                    Path.Combine(home, ".steam", "steam", "steamapps", "libraryfolders.vdf"),
                    Path.Combine(home, ".steam", "root", "steamapps", "libraryfolders.vdf")
                };
        }
        if (OperatingSystem.IsWindows())
        {
            return new[]
            {
                @"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf",
                @"C:\Program Files\Steam\steamapps\libraryfolders.vdf"
            };
        }
        return Array.Empty<string>();
    }

    private static IEnumerable<string> ParseSteamLibraryPaths(string vdfPath)
    {
        if (!File.Exists(vdfPath))
        {
            yield break;
        }
        string content;
        try
        {
            content = File.ReadAllText(vdfPath);
        }
        catch
        {
            yield break;
        }
        foreach (Match match in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
        {
            var raw = match.Groups[1].Value.Replace(@"\\", @"\").Trim();
            if (!string.IsNullOrEmpty(raw))
            {
                yield return raw;
            }
        }
    }

    private static string[] GetDefaultGameDirCandidates()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            return new[]
            {
                Path.Combine(home, "Library", "Application Support", "Steam", "steamapps", "common", "Stardew Valley", "Contents", "MacOS"),
                "/Applications/Stardew Valley.app/Contents/MacOS"
            };
        }
        if (OperatingSystem.IsLinux())
        {
            return new[]
            {
                Path.Combine(home, ".local", "share", "Steam", "steamapps", "common", "Stardew Valley"),
                Path.Combine(home, ".steam", "steam", "steamapps", "common", "Stardew Valley"),
                Path.Combine(home, ".steam", "root", "steamapps", "common", "Stardew Valley"),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps", "common", "Stardew Valley")
            };
        }
        if (OperatingSystem.IsWindows())
        {
            return new[]
            {
                @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley",
                @"C:\Program Files\Steam\steamapps\common\Stardew Valley",
                @"D:\SteamLibrary\steamapps\common\Stardew Valley",
                @"C:\GOG Games\Stardew Valley"
            };
        }
        return new[] { Path.Combine(home, "Stardew Valley") };
    }

    private static string RequireValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"参数 {option} 缺少值。");
        }
        return args[++index];
    }

    /// <summary>
    /// 返回 CLI 使用说明文本。
    /// </summary>
    public static string FormatUsage() =>
        """
        StardewHeadlessServer — 纯 C# 跨平台《星露谷物语》1.6.15 独立无头服务器

        用法:
          stardew-headless                         # 自动读取同目录 server.json（不存在时自动生成）
          stardew-headless <config.json>           # 使用指定配置文件启动
          stardew-headless -c, --config <path>     # 使用指定配置文件启动
          stardew-headless --init-config           # 仅生成默认配置文件后退出
          stardew-headless --install-game          # 仅通过 SteamCMD 拉取/校验正版游戏文件后退出
          stardew-headless --update-game           # 启动前强制通过 SteamCMD 更新游戏文件
          stardew-headless --install-smapi         # 仅安装/校验 SMAPI 后退出
          stardew-headless --check-update          # 仅检查服务端是否有新版本后退出
          stardew-headless -v, --version           # 显示当前服务端版本号
          stardew-headless -h, --help              # 显示帮助信息

        可选覆盖参数（优先级高于 server.json，适合临时调试）:
          --game-dir <dir>       覆盖游戏程序集目录（也支持环境变量 STARDEW_GAME_DIR）
          --steam-user <name>    指定 Steam 登录账户名称（密码建议交互输入或经 STEAM_PASSWORD 传入）
          --steam-backend <mode> 指定 Steam 下载后端（auto / depotdownloader / steamcmd，默认 auto 优先 DepotDownloader）
          --steam-qr             使用手机 Steam App 扫码登录（仅 DepotDownloader 后端支持）
          --steam-no-mobile      跳过手机 App 推送批准，优先输入 5 位 Steam Guard 动态码
          --mods                 启用 SMAPI 托管模式（支持加载第三方 Mod）
          --no-mods              强制关闭 SMAPI 模式，使用纯原版无头引擎
          --mods-dir <dir>       覆盖第三方 Mod 目录（默认 ./mods）
          --smapi-version <ver>  指定 SMAPI 版本（默认 latest）
          --smapi-zip <path>     指定本地离线 SMAPI installer.zip 安装包路径
          --mod-farm <id>        指定 1.6 扩展或 Mod 农场 ID（如 MeadowlandsFarm）
          --port <1..65535>      覆盖 UDP 监听端口
          --farm-name <name>     覆盖农场名称
          --host-name <name>     覆盖虚拟主机名
          --farm-type <0..6>     覆盖农场类型（0=标准..6=海滩）
          --cabins <1..7|64>     覆盖起始/最少联机小屋数量（SMAPI 模式可放宽至 64）
          --cabins-separate      将联机小屋分散放置
          --save-dir <dir>       覆盖独立存档与配置目录
          --save-name <folder>   指定要加载的存档目录名
          --admin <id[,id...]>   追加管理员 UniqueMultiplayerID
          --admin-name <n[,n..]> 追加预设管理员角色名
          --whitelist            强制启用白名单模式
          --no-whitelist         强制关闭白名单模式
          --whitelist-id <id,..> 追加白名单玩家 ID
          --whitelist-name <n..> 追加预设白名单角色名
          --max-backups <0..365> 覆盖每日自动存档备份保留份数（0 关闭）
          --max-players <2..16|64> 覆盖最大玩家数（SMAPI 模式可放宽至 64）
          --log-dir <dir>        覆盖日志文件目录（默认 <saveDir>/logs）
          --no-log-file          禁用日志文件持久化，仅输出到终端
          --log-color <mode>     设置终端日志着色模式（auto / dark / light / none）
          --no-log-color         禁用终端日志着色（等价于 --log-color none）
          --no-update-check      启动时不检查服务端更新
          --verbose              输出详细调试日志

        常用环境变量（适合 Docker / CI 部署）:
          UPDATE_CHECK_ENABLED=true|false 启动时是否后台检查更新（默认 true）
          UPDATE_CHECK_REPO               检查更新的 GitHub 仓库（owner/repo）
          UPDATE_CHECK_TIMEOUT_SECONDS    检查更新超时秒数（1..60，默认 5）
          UPDATE_CHECK_PRERELEASE         是否包含预发布版本（默认 false）
          LOG_TO_FILE=true|false          启用或关闭日志文件持久化（默认 true）
          LOG_DIR                         日志文件目录（默认 <saveDir>/logs）
          LOG_MAX_SIZE_MB                 单个日志文件最大 MB（默认 20，0 仅按天滚动）
          LOG_MAX_FILES                   保留历史归档日志文件上限（默认 30，0 不自动清理）
          LOG_COMPRESS=true|false         是否将历史归档日志压缩为 .log.gz（默认 true）
          LOG_COLOR=auto|dark|light|none  终端日志着色模式（默认 auto，同时同步至 SMAPI）
          MODS_ENABLED=true|false         启用或关闭 SMAPI 托管模式
          MODS_DIR                        第三方 Mod 目录（默认 ./mods）
          SMAPI_AUTO_INSTALL=true|false   缺失 SMAPI 时是否自动下载安装
          SMAPI_VERSION                   SMAPI 版本（latest 或具体版本号）
          SMAPI_ZIP_PATH                  本地离线 SMAPI 安装包路径
          SMAPI_DOWNLOAD_URL              自定义 SMAPI 下载镜像/直链
          MODS_SKIP_DRAW=true|false       SMAPI 模式下是否跳过渲染绘制
          STEAMCMD_ENABLED=true|false     启用或关闭 Steam 自动拉取
          STEAMCMD_AUTO_UPDATE=true|false 每次启动是否检查更新
          STEAMCMD_BACKEND                下载后端（auto / depotdownloader / steamcmd）
          DEPOTDOWNLOADER_PATH            自定义 DepotDownloader 可执行文件路径
          DEPOTDOWNLOADER_VERSION         自动引导的 DepotDownloader 版本标签（或 latest）
          DEPOTDOWNLOADER_DOWNLOAD_URL    自定义 DepotDownloader 下载镜像/直链
          STEAM_QR=true|false             使用手机 Steam App 扫码登录
          STEAM_NO_MOBILE=true|false      跳过手机推送批准，改用 5 位令牌动态码
          STEAMCMD_PATH / STEAMCMD_DIR    自定义 steamcmd 可执行文件路径或安装目录
          STEAM_INSTALL_DIR               游戏文件安装目录（默认 ./game）
          STEAM_USERNAME                  正版 Steam 登录账户名称
          STEAM_PASSWORD                  仅在内存中读取用于登录（支持特殊字符，切勿写入配置文件）
          STEAM_GUARD_CODE                可选 Steam Guard 一次性验证码（仅 SteamCMD 兼容后端）
          GITHUB_MIRROR                   GitHub 加速镜像前缀（如 https://gh-proxy.org/；设为 off 禁用内置备用镜像回退）
        """;
}
