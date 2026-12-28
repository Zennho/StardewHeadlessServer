namespace StardewHeadlessServer.Core;

/// <summary>
/// 文件日志持久化与终端日志显示配置（对应 server.json 中的 logging 节点）。
/// </summary>
public sealed class LoggingConfig
{
    /// <summary>是否启用日志文件持久化（默认开启）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>日志文件目录（留空则默认 &lt;saveDir&gt;/logs；相对路径锚定至 server.json 所在目录）。</summary>
    public string Dir { get; set; } = string.Empty;

    /// <summary>单个日志文件最大体积（MB，0 表示仅按天滚动，允许范围 0..=1024）。</summary>
    public int MaxFileSizeMb { get; set; } = 20;

    /// <summary>保留的历史归档日志文件上限（0 表示不自动清理，允许范围 0..=365）。</summary>
    public int MaxFiles { get; set; } = 30;

    /// <summary>是否将历史归档日志自动 GZip 压缩为 .log.gz（类似 Minecraft，默认开启）。</summary>
    public bool Compress { get; set; } = true;

    /// <summary>终端日志着色模式：auto / dark / light / none（默认 auto，同时同步至 SMAPI 配色）。</summary>
    public string ColorMode { get; set; } = "auto";
}
