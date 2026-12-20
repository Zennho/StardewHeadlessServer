using System;

namespace StardewModdingAPI;

/// <summary>
/// SMAPI 语义化版本接口编译期存根（与 SMAPI 4.x 运行时程序集签名一致）。
/// </summary>
public interface ISemanticVersion : IComparable<ISemanticVersion>, IEquatable<ISemanticVersion>
{
    int MajorVersion { get; }
    int MinorVersion { get; }
    int PatchVersion { get; }
    string PrereleaseTag { get; }
    string BuildMetadata { get; }
    string ToString();
}

/// <summary>
/// SMAPI Mod 清单接口编译期存根（与 SMAPI 4.x 运行时程序集签名一致）。
/// </summary>
public interface IManifest
{
    string Name { get; }
    string Description { get; }
    string Author { get; }
    ISemanticVersion Version { get; }
    ISemanticVersion? MinimumApiVersion { get; }
    ISemanticVersion? MinimumGameVersion { get; }
    string UniqueID { get; }
    string? EntryDll { get; }
}
