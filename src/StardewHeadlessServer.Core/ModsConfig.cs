using System.Collections.Generic;

namespace StardewHeadlessServer.Core;

/// <summary>
/// SMAPI 与 Mod 托管运行配置（对应 server.json 中的 mods 节点）。
/// </summary>
public sealed class ModsConfig
{
    /// <summary>是否启用 SMAPI 托管模式（默认 false，保持纯原版无头直启）。</summary>
    public bool Enabled { get; set; }

    /// <summary>第三方 Mod 存放目录（相对路径锚定至 server.json 所在目录）。</summary>
    public string ModsDir { get; set; } = "./mods";

    /// <summary>缺失 SMAPI 时是否自动下载并静默安装。</summary>
    public bool AutoInstallSmapi { get; set; } = true;

    /// <summary>要安装的 SMAPI 版本（"latest" 或具体版本号如 "4.5.2"）。</summary>
    public string SmapiVersion { get; set; } = "latest";

    /// <summary>可选：本地离线 SMAPI 安装包 ZIP（或 install.dat）路径。</summary>
    public string SmapiZipPath { get; set; } = string.Empty;

    /// <summary>可选：自定义 SMAPI 安装包下载镜像或直链 URL。</summary>
    public string SmapiDownloadUrl { get; set; } = string.Empty;

    /// <summary>是否跳过渲染绘制（BeginDraw 返回 false，降低 CPU 占用）。</summary>
    public bool SkipDraw { get; set; } = true;

    /// <summary>是否在安装 SMAPI 时自动补充 ConsoleCommands 控制台命令 Mod 到 modsDir。</summary>
    public bool InstallConsoleCommandsMod { get; set; } = true;

    /// <summary>允许在虚拟主机上保留、不被无头主循环自动关闭的菜单类型名（简单名或完整名）。</summary>
    public List<string> AllowMenus { get; } = new();

    /// <summary>启动 StardewModdingAPI 时额外透传的命令行参数。</summary>
    public List<string> ExtraSmapiArgs { get; } = new();
}
