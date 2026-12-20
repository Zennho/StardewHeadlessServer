using System.IO;
using System.IO.Compression;
using System.Linq;
using StardewHeadlessServer.Core;
using Xunit;

namespace StardewHeadlessServer.Tests;

/// <summary>
/// ServerConfig、AdminStore 与 CommandParser 纯逻辑单元测试。
/// </summary>
public class CoreTests
{
    [Fact]
    public void ServerConfig_ParseArgs_SupportsMultipleAdminsAndOptions()
    {
        var cfg = ServerConfig.ParseArgs(new[]
        {
            "--port", "25000",
            "--farm-name", "DemoFarm",
            "--host-name", "HostBot",
            "--farm-type", "5",
            "--cabins", "4",
            "--cabins-separate",
            "--save-dir", "/tmp/sd_saves",
            "--save-name", "DemoFarm_12345",
            "--admin", "1001,1002",
            "--admin", "1003",
            "--admin-name", "Alice,Bob",
            "--max-players", "6",
            "--verbose"
        });

        Assert.Equal(25000, cfg.Port);
        Assert.Equal("DemoFarm", cfg.FarmName);
        Assert.Equal("HostBot", cfg.HostName);
        Assert.Equal(5, cfg.FarmType);
        Assert.Equal(4, cfg.StartingCabins);
        Assert.True(cfg.CabinsSeparate);
        Assert.Equal("/tmp/sd_saves", cfg.SaveDir);
        Assert.Equal("DemoFarm_12345", cfg.SaveName);
        Assert.Equal(new long[] { 1001, 1002, 1003 }, cfg.AdminIds);
        Assert.Equal(new[] { "Alice", "Bob" }, cfg.AdminNames);
        Assert.Equal(6, cfg.MaxPlayers);
        Assert.True(cfg.Verbose);
    }

    [Fact]
    public void ServerConfig_ParseArgs_RejectsInvalidPortOrCabins()
    {
        Assert.Throws<ArgumentException>(() => ServerConfig.ParseArgs(new[] { "--port", "99999" }));
        Assert.Throws<ArgumentException>(() => ServerConfig.ParseArgs(new[] { "--cabins", "0" }));
        Assert.Throws<ArgumentException>(() => ServerConfig.ParseArgs(new[] { "--admin", "abc" }));
    }

    [Fact]
    public void AdminStore_PersistsIdsAndPromotesByName()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_admin_test_{Guid.NewGuid():N}");
        try
        {
            var store = AdminStore.LoadAndMerge(tmp, new long[] { 42 }, new[] { "Tester" });
            Assert.True(store.IsAdmin(42, "Someone"));
            Assert.False(store.IsAdmin(99, "Guest"));
            // 首次通过角色名提权后自动持久化其 ID
            Assert.True(store.IsAdmin(777, "tester"));
            Assert.Contains(777L, store.GetAdminIds());

            var reloaded = AdminStore.LoadAndMerge(tmp, Array.Empty<long>(), Array.Empty<string>());
            Assert.True(reloaded.IsAdmin(42, null));
            Assert.True(reloaded.IsAdmin(777, null));
            Assert.True(reloaded.RemoveId(42));
            Assert.False(reloaded.IsAdmin(42, null));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void CommandParser_ExtractsChatAndConsoleCommands()
    {
        Assert.True(CommandParser.TryExtractChatCommand("!Pause", out var c1));
        Assert.Equal("pause", c1.Verb);
        Assert.Empty(c1.Args);
        Assert.True(CommandParser.IsAdminVerb(c1.Verb));

        Assert.True(CommandParser.TryExtractChatCommand("/settime 1200", out var c2));
        Assert.Equal("settime", c2.Verb);
        Assert.Equal(new[] { "1200" }, c2.Args);

        Assert.False(CommandParser.TryExtractChatCommand("hello world", out _));
        Assert.False(CommandParser.TryExtractChatCommand("!", out _));

        Assert.True(CommandParser.TryParseConsoleLine("admin add 12345", out var c3));
        Assert.Equal("admin", c3.Verb);
        Assert.Equal(new[] { "add", "12345" }, c3.Args);

        Assert.True(CommandParser.IsPublicVerb("whoami"));
        Assert.False(CommandParser.IsAdminVerb("whoami"));

        Assert.True(CommandParser.TryParseTimeOfDay("600", out var t1) && t1 == 600);
        Assert.True(CommandParser.TryParseTimeOfDay("2350", out var t2) && t2 == 2350);
        Assert.False(CommandParser.TryParseTimeOfDay("1260", out _));
        Assert.False(CommandParser.TryParseTimeOfDay("1215", out _));
        Assert.False(CommandParser.TryParseTimeOfDay("500", out _));

        Assert.True(CommandParser.IsPublicVerb("status"));
        Assert.True(CommandParser.IsAdminVerb("backup"));
        Assert.True(CommandParser.IsAdminVerb("backups"));
        Assert.True(CommandParser.IsAdminVerb("bans"));
        Assert.True(CommandParser.IsAdminVerb("unban"));
        Assert.True(CommandParser.IsAdminVerb("whitelist"));
        Assert.True(CommandParser.IsAdminVerb("upgradehouse"));
    }

    [Fact]
    public void ServerConfig_ParseArgs_SupportsWhitelistAndBackupOptions()
    {
        var cfg = ServerConfig.ParseArgs(new[]
        {
            "--whitelist",
            "--whitelist-id", "2001,2002",
            "--whitelist-name", "FriendA,FriendB",
            "--max-backups", "14"
        });

        Assert.Equal(true, cfg.WhitelistEnabled);
        Assert.Equal(new long[] { 2001, 2002 }, cfg.WhitelistIds);
        Assert.Equal(new[] { "FriendA", "FriendB" }, cfg.WhitelistNames);
        Assert.Equal(14, cfg.MaxBackups);

        Assert.Throws<ArgumentException>(() => ServerConfig.ParseArgs(new[] { "--max-backups", "-1" }));
        Assert.Throws<ArgumentException>(() => ServerConfig.ParseArgs(new[] { "--max-backups", "500" }));
        Assert.Throws<ArgumentException>(() => ServerConfig.ParseArgs(new[] { "--whitelist-id", "bad" }));
    }

    [Fact]
    public void WhitelistStore_PersistsToggleIdsAndAutoBindsNames()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_wl_test_{Guid.NewGuid():N}");
        try
        {
            var wl = WhitelistStore.LoadAndMerge(tmp, true, new long[] { 101 }, new[] { "Charlie" });
            Assert.True(wl.Enabled);
            Assert.True(wl.IsAllowed(101, "Any"));
            Assert.False(wl.IsAllowed(202, "Stranger"));
            // 按角色名放行并自动绑定 ID
            Assert.True(wl.IsAllowed(303, "charlie"));
            Assert.Contains(303L, wl.GetAllowedIds());

            var reloaded = WhitelistStore.LoadAndMerge(tmp, null, Array.Empty<long>(), Array.Empty<string>());
            Assert.True(reloaded.Enabled);
            Assert.True(reloaded.IsAllowed(303, null));
            Assert.False(reloaded.IsAllowed(999, "Nobody"));

            reloaded.SetEnabled(false);
            Assert.True(reloaded.IsAllowed(999, "Nobody"));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void BackupManager_CreatesValidZipAndPrunesOldBackups()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_bk_test_{Guid.NewGuid():N}");
        try
        {
            var savesDir = Path.Combine(tmp, "Saves");
            var saveFolder = "TestFarm_12345";
            var farmDir = Path.Combine(savesDir, saveFolder);
            var backupsDir = Path.Combine(tmp, "backups");
            Directory.CreateDirectory(farmDir);
            File.WriteAllText(Path.Combine(farmDir, saveFolder), "<SaveGame>v1</SaveGame>");
            File.WriteAllText(Path.Combine(farmDir, "SaveGameInfo"), "<Farmer>info</Farmer>");

            var r1 = BackupManager.CreateBackup(savesDir, saveFolder, backupsDir, "Y1_spring_D1", maxBackups: 2);
            Assert.True(File.Exists(r1.Backup.FullPath));
            Assert.Equal(1, r1.TotalKept);
            Assert.Equal(0, r1.PrunedCount);

            // 校验 ZIP 内部包含完整目录与存档文件
            using (var zip = ZipFile.OpenRead(r1.Backup.FullPath))
            {
                Assert.Contains(zip.Entries, e => e.FullName.EndsWith(saveFolder));
                Assert.Contains(zip.Entries, e => e.FullName.EndsWith("SaveGameInfo"));
            }

            Thread.Sleep(25);
            var r2 = BackupManager.CreateBackup(savesDir, saveFolder, backupsDir, "Y1_spring_D2", maxBackups: 2);
            Assert.Equal(2, r2.TotalKept);
            Assert.Equal(0, r2.PrunedCount);

            Thread.Sleep(25);
            var r3 = BackupManager.CreateBackup(savesDir, saveFolder, backupsDir, "Y1_spring_D3", maxBackups: 2);
            Assert.Equal(2, r3.TotalKept);
            Assert.Equal(1, r3.PrunedCount);
            Assert.False(File.Exists(r1.Backup.FullPath));
            Assert.True(File.Exists(r2.Backup.FullPath));
            Assert.True(File.Exists(r3.Backup.FullPath));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerConfig_LoadFromConfigAndArgs_AutoCreatesDefaultConfigFile()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_cfg_create_{Guid.NewGuid():N}");
        try
        {
            var created = ServerConfig.LoadFromConfigAndArgs(Array.Empty<string>(), tmp);
            var expectedPath = Path.GetFullPath(Path.Combine(tmp, ServerConfig.DefaultConfigFileName));

            Assert.True(created.ConfigAutoCreated);
            Assert.Equal(expectedPath, created.ConfigPath);
            Assert.True(File.Exists(expectedPath));
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "saves")), created.SaveDir);

            // 二次加载应直接读取已生成文件且不再标记 ConfigAutoCreated
            var reloaded = ServerConfig.LoadFromConfigAndArgs(Array.Empty<string>(), tmp);
            Assert.False(reloaded.ConfigAutoCreated);
            Assert.Equal(24642, reloaded.Port);
            Assert.Equal("Stardew", reloaded.FarmName);
            Assert.Equal(3, reloaded.StartingCabins);
            Assert.Equal(28, reloaded.MaxBackups);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "saves")), reloaded.SaveDir);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerConfig_LoadFromConfigAndArgs_SupportsCommentsAndCliOverride()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_cfg_override_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            var cfgFile = Path.Combine(tmp, "custom.json");
            File.WriteAllText(cfgFile, """
                {
                  // 支持注释与尾随逗号
                  "port": 25100,
                  "farmName": "ConfigFarm",
                  "hostName": "ConfigHost",
                  "farmType": 2,
                  "startingCabins": 4,
                  "cabinsSeparate": true,
                  "saveDir": "./my-saves",
                  "maxPlayers": 10,
                  "maxBackups": 12,
                  "admins": { "ids": [101], "names": ["Owner"], },
                  "whitelist": { "enabled": true, "ids": [202], "names": ["Friend"], },
                  "verbose": true,
                }
                """);

            // CLI 参数优先级高于配置文件，且支持直接传位置参数作为配置路径
            var cfg = ServerConfig.LoadFromConfigAndArgs(
                new[] { cfgFile, "--port", "25200", "--admin", "303", "--no-whitelist" },
                tmp);

            Assert.Equal(25200, cfg.Port);
            Assert.Equal("ConfigFarm", cfg.FarmName);
            Assert.Equal("ConfigHost", cfg.HostName);
            Assert.Equal(2, cfg.FarmType);
            Assert.Equal(4, cfg.StartingCabins);
            Assert.True(cfg.CabinsSeparate);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "my-saves")), cfg.SaveDir);
            Assert.Equal(10, cfg.MaxPlayers);
            Assert.Equal(12, cfg.MaxBackups);
            Assert.Equal(new long[] { 101, 303 }, cfg.AdminIds);
            Assert.Equal(new[] { "Owner" }, cfg.AdminNames);
            Assert.Equal(false, cfg.WhitelistEnabled);
            Assert.Equal(new long[] { 202 }, cfg.WhitelistIds);
            Assert.Equal(new[] { "Friend" }, cfg.WhitelistNames);
            Assert.True(cfg.Verbose);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerConfig_LoadFromConfigAndArgs_RejectsInvalidConfigValues()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_cfg_invalid_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            void AssertBadJson(string json)
            {
                var path = Path.Combine(tmp, $"{Guid.NewGuid():N}.json");
                File.WriteAllText(path, json);
                Assert.Throws<ArgumentException>(() =>
                    ServerConfig.LoadFromConfigAndArgs(new[] { "-c", path }, tmp));
            }

            AssertBadJson("""{ "port": 70000 }""");
            AssertBadJson("""{ "startingCabins": 9 }""");
            AssertBadJson("""{ "maxBackups": -2 }""");
            AssertBadJson("""{ "farmType": 7 }""");
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerConfig_NormalizeGameDir_ResolvesMacOsAppLayout()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_norm_game_{Guid.NewGuid():N}");
        try
        {
            var macOsDir = Path.Combine(tmp, "Contents", "MacOS");
            Directory.CreateDirectory(macOsDir);
            File.WriteAllText(Path.Combine(macOsDir, "Stardew Valley.dll"), string.Empty);

            Assert.Equal(Path.GetFullPath(macOsDir), ServerConfig.NormalizeGameDir(tmp));
            Assert.Equal(Path.GetFullPath(macOsDir), ServerConfig.NormalizeGameDir(macOsDir));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerConfig_SteamCmd_AutoCreatesAndLoadsWithEnvOverrides()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_steam_env_{Guid.NewGuid():N}");
        var prevEnabled = Environment.GetEnvironmentVariable("STEAMCMD_ENABLED");
        var prevInstall = Environment.GetEnvironmentVariable("STEAM_INSTALL_DIR");
        var prevUser = Environment.GetEnvironmentVariable("STEAM_USERNAME");
        try
        {
            // 先验证默认生成的 server.json 包含 steamCmd 节点
            var initCfg = ServerConfig.LoadFromConfigAndArgs(new[] { "--init-config" }, tmp);
            var json = File.ReadAllText(initCfg.ConfigPath);
            Assert.Contains("\"steamCmd\"", json);
            Assert.Contains("\"appId\": 413150", json);

            // 再验证环境变量覆盖及相对路径锚定
            Environment.SetEnvironmentVariable("STEAMCMD_ENABLED", "true");
            Environment.SetEnvironmentVariable("STEAM_INSTALL_DIR", "./custom-game");
            Environment.SetEnvironmentVariable("STEAM_USERNAME", "SteamTester");

            var cfg = ServerConfig.LoadFromConfigAndArgs(Array.Empty<string>(), tmp);
            Assert.True(cfg.SteamCmd.Enabled);
            Assert.Equal("SteamTester", cfg.SteamCmd.Username);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "custom-game")), cfg.SteamCmd.InstallDir);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "steamcmd")), cfg.SteamCmd.ToolDir);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STEAMCMD_ENABLED", prevEnabled);
            Environment.SetEnvironmentVariable("STEAM_INSTALL_DIR", prevInstall);
            Environment.SetEnvironmentVariable("STEAM_USERNAME", prevUser);
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerConfig_SteamCmd_CliFlagsAndLocalGameDirAutoDiscovery()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_steam_cli_{Guid.NewGuid():N}");
        try
        {
            var gameDir = Path.Combine(tmp, "game");
            Directory.CreateDirectory(gameDir);
            File.WriteAllText(Path.Combine(gameDir, "Stardew Valley.dll"), string.Empty);

            var cfgInstall = ServerConfig.LoadFromConfigAndArgs(
                new[] { "--install-game", "--steam-user", "OwnerAcc" },
                tmp);
            Assert.True(cfgInstall.InstallGameOnly);
            Assert.True(cfgInstall.SteamCmd.Enabled);
            Assert.Equal("OwnerAcc", cfgInstall.SteamCmd.Username);
            Assert.Equal(Path.GetFullPath(gameDir), cfgInstall.GameDir);

            var cfgUpdate = ServerConfig.LoadFromConfigAndArgs(new[] { "--update-game" }, tmp);
            Assert.True(cfgUpdate.ForceUpdateGame);
            Assert.True(cfgUpdate.SteamCmd.Enabled);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void SteamCmdInstaller_BuildArguments_AndSanitizedLog()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"sd_steam_args_{Guid.NewGuid():N}");
        var cfg = new SteamCmdConfig
        {
            AppId = 413150,
            Platform = "linux",
            Validate = true
        };
        var args = SteamCmdInstaller.BuildArguments(cfg, tmpDir, "my_user", "s3cr3tPass!", "G9X7K");

        Assert.Equal(new[]
        {
            "+@sSteamCmdForcePlatformType", "linux",
            "+force_install_dir", Path.GetFullPath(tmpDir),
            "+login", "my_user", "s3cr3tPass!", "G9X7K",
            "+app_update", "413150", "validate",
            "+quit"
        }, args);

        var safeLog = SteamCmdInstaller.FormatSafeCommandForLog("/opt/steamcmd/steamcmd.sh", args);
        Assert.Contains("+login my_user *** ***", safeLog);
        Assert.DoesNotContain("s3cr3tPass!", safeLog);
        Assert.DoesNotContain("G9X7K", safeLog);
    }

    [Fact]
    public void SteamCmdInstaller_ResolvePlatformType_ValidatesValues()
    {
        Assert.Equal("linux", SteamCmdInstaller.ResolvePlatformType("linux"));
        Assert.Equal("windows", SteamCmdInstaller.ResolvePlatformType("WINDOWS"));
        Assert.Equal("macos", SteamCmdInstaller.ResolvePlatformType("MacOS"));
        Assert.Null(SteamCmdInstaller.ResolvePlatformType("native"));
        var auto = SteamCmdInstaller.ResolvePlatformType("auto");
        Assert.True(auto is "linux" or "windows" or "macos");
        Assert.Throws<ArgumentException>(() => SteamCmdInstaller.ResolvePlatformType("freebsd"));
    }

    [Fact]
    public void ServerConfig_SteamCmd_RejectsInvalidAppIdOrPlatform()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_steam_bad_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            var badAppId = Path.Combine(tmp, "bad_app.json");
            File.WriteAllText(badAppId, """{ "steamCmd": { "appId": 0 } }""");
            Assert.Throws<ArgumentException>(() =>
                ServerConfig.LoadFromConfigAndArgs(new[] { "-c", badAppId }, tmp));

            var badPlat = Path.Combine(tmp, "bad_plat.json");
            File.WriteAllText(badPlat, """{ "steamCmd": { "platform": "solaris" } }""");
            Assert.Throws<ArgumentException>(() =>
                ServerConfig.LoadFromConfigAndArgs(new[] { "-c", badPlat }, tmp));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void LinuxDisplayHelper_FindFreeDisplayNumber_SkipsOccupiedLockFiles()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_xvfb_lock_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllText(Path.Combine(tmp, ".X99-lock"), "1234\n");
            Assert.Equal(100, LinuxDisplayHelper.FindFreeDisplayNumber(99, 110, tmp));

            var unixDir = Path.Combine(tmp, ".X11-unix");
            Directory.CreateDirectory(unixDir);
            File.WriteAllText(Path.Combine(unixDir, "X100"), string.Empty);
            Assert.Equal(101, LinuxDisplayHelper.FindFreeDisplayNumber(99, 110, tmp));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void LinuxDisplayHelper_EnsureLinuxDisplay_NoOpWhenDisplayAlreadySet()
    {
        var prevDisplay = Environment.GetEnvironmentVariable("DISPLAY");
        try
        {
            Environment.SetEnvironmentVariable("DISPLAY", ":42");
            using var session = LinuxDisplayHelper.EnsureLinuxDisplay(_ => { }, _ => { });
            Assert.Null(session.DisplayNumber);
            Assert.False(session.UsedOffscreenFallback);
            Assert.Equal(":42", Environment.GetEnvironmentVariable("DISPLAY"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DISPLAY", prevDisplay);
        }
    }

    [Fact]
    public void LinuxDisplayHelper_FormatHelpMessage_ContainsDistroCommands()
    {
        var help = LinuxDisplayHelper.FormatLinuxGraphicsHelpMessage();
        Assert.Contains("xvfb", help);
        Assert.Contains("apt-get", help);
        Assert.Contains("dnf", help);
        Assert.Contains("pacman", help);
    }

    [Fact]
    public void CommandParser_ModsVerb_IsPublic()
    {
        Assert.True(CommandParser.IsPublicVerb("mods"));
        Assert.False(CommandParser.IsAdminVerb("mods"));
        Assert.True(CommandParser.TryExtractChatCommand("!mods", out var cmd));
        Assert.Equal("mods", cmd.Verb);
    }

    [Fact]
    public void ServerConfig_Mods_AutoCreatesLoadsEnvAndCliOverrides()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_mods_cfg_{Guid.NewGuid():N}");
        var prevEnabled = Environment.GetEnvironmentVariable("MODS_ENABLED");
        var prevDir = Environment.GetEnvironmentVariable("MODS_DIR");
        var prevVer = Environment.GetEnvironmentVariable("SMAPI_VERSION");
        var prevSkipDraw = Environment.GetEnvironmentVariable("MODS_SKIP_DRAW");
        try
        {
            var initCfg = ServerConfig.LoadFromConfigAndArgs(new[] { "--init-config" }, tmp);
            var json = File.ReadAllText(initCfg.ConfigPath);
            Assert.Contains("\"mods\"", json);
            Assert.Contains("\"modFarmId\"", json);

            Environment.SetEnvironmentVariable("MODS_ENABLED", "true");
            Environment.SetEnvironmentVariable("MODS_DIR", "./custom-mods");
            Environment.SetEnvironmentVariable("SMAPI_VERSION", "4.5.2");
            Environment.SetEnvironmentVariable("MODS_SKIP_DRAW", "false");

            var envCfg = ServerConfig.LoadFromConfigAndArgs(Array.Empty<string>(), tmp);
            Assert.True(envCfg.Mods.Enabled);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "custom-mods")), envCfg.Mods.ModsDir);
            Assert.Equal("4.5.2", envCfg.Mods.SmapiVersion);
            Assert.False(envCfg.Mods.SkipDraw);

            // CLI 覆盖与 SMAPI 模式容量放宽（maxPlayers=32, startingCabins=12）
            var cliCfg = ServerConfig.LoadFromConfigAndArgs(
                new[]
                {
                    "--mods",
                    "--mods-dir", Path.Combine(tmp, "cli-mods"),
                    "--mod-farm", "MeadowlandsFarm",
                    "--max-players", "32",
                    "--cabins", "12",
                    "--install-smapi"
                },
                tmp);
            Assert.True(cliCfg.Mods.Enabled);
            Assert.True(cliCfg.InstallSmapiOnly);
            Assert.Equal("MeadowlandsFarm", cliCfg.ModFarmId);
            Assert.Equal(32, cliCfg.MaxPlayers);
            Assert.Equal(12, cliCfg.StartingCabins);
            Assert.Equal(Path.GetFullPath(Path.Combine(tmp, "cli-mods")), cliCfg.Mods.ModsDir);

            // 原版模式下 --no-mods 恢复上限校验
            Environment.SetEnvironmentVariable("MODS_ENABLED", null);
            Assert.Throws<ArgumentException>(() =>
                ServerConfig.LoadFromConfigAndArgs(new[] { "--no-mods", "--max-players", "32" }, tmp));
            Assert.Throws<ArgumentException>(() =>
                ServerConfig.LoadFromConfigAndArgs(new[] { "--no-mods", "--cabins", "12" }, tmp));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MODS_ENABLED", prevEnabled);
            Environment.SetEnvironmentVariable("MODS_DIR", prevDir);
            Environment.SetEnvironmentVariable("SMAPI_VERSION", prevVer);
            Environment.SetEnvironmentVariable("MODS_SKIP_DRAW", prevSkipDraw);
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void SmapiInstaller_InstallFromZip_SupportsAllPlatformsAndProtectsExistingFiles()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"sd_smapi_inst_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            var zipPath = Path.Combine(tmp, "SMAPI-4.5.2-installer.zip");
            CreateSyntheticSmapiInstallerZip(zipPath);

            foreach (var platform in new[] { "linux", "macos", "windows" })
            {
                var gameDir = Path.Combine(tmp, $"game-{platform}");
                var modsDir = Path.Combine(tmp, $"mods-{platform}");
                Directory.CreateDirectory(gameDir);

                File.WriteAllText(Path.Combine(gameDir, "Stardew Valley.dll"), "game-stub");
                File.WriteAllText(Path.Combine(gameDir, "Stardew Valley.deps.json"), "{\"targets\":{\"net6.0\":{}}}");
                File.WriteAllText(Path.Combine(gameDir, "steam_appid.txt"), "EXISTING_413150");
                File.WriteAllText(Path.Combine(gameDir, "unix-launcher.sh"), "ORIGINAL_LAUNCHER");

                Assert.False(SmapiInstaller.IsSmapiInstalled(gameDir, platform));

                SmapiInstaller.InstallFromZip(
                    zipPath,
                    gameDir,
                    modsDir,
                    installConsoleCommandsMod: true,
                    _ => { },
                    _ => { },
                    platformOverride: platform);

                Assert.True(SmapiInstaller.IsSmapiInstalled(gameDir, platform));
                Assert.True(File.Exists(Path.Combine(gameDir, "StardewModdingAPI.deps.json")));
                Assert.Equal(
                    File.ReadAllText(Path.Combine(gameDir, "Stardew Valley.deps.json")),
                    File.ReadAllText(Path.Combine(gameDir, "StardewModdingAPI.deps.json")));

                // 不得覆盖已有 steam_appid.txt 与 unix-launcher.sh
                Assert.Equal("EXISTING_413150", File.ReadAllText(Path.Combine(gameDir, "steam_appid.txt")));
                Assert.Equal("ORIGINAL_LAUNCHER", File.ReadAllText(Path.Combine(gameDir, "unix-launcher.sh")));

                // ConsoleCommands 已补充，SaveBackup 已跳过
                Assert.True(File.Exists(Path.Combine(modsDir, "ConsoleCommands", "ConsoleCommands.dll")));
                Assert.False(Directory.Exists(Path.Combine(modsDir, "SaveBackup")));

                // 模拟 SteamCMD 更新原版 deps.json 后，自动同步修复
                File.WriteAllText(Path.Combine(gameDir, "Stardew Valley.deps.json"), "{\"updated\":true}");
                Assert.True(SmapiInstaller.EnsureDepsJsonSynced(gameDir, _ => { }));
                Assert.Equal("{\"updated\":true}", File.ReadAllText(Path.Combine(gameDir, "StardewModdingAPI.deps.json")));
                Assert.False(SmapiInstaller.EnsureDepsJsonSynced(gameDir, _ => { }));
            }
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    private static void CreateSyntheticSmapiInstallerZip(string zipPath)
    {
        using var outerFs = File.Create(zipPath);
        using var outerZip = new ZipArchive(outerFs, ZipArchiveMode.Create);

        foreach (var (folder, exeName) in new[]
        {
            ("linux", "StardewModdingAPI"),
            ("macOS", "StardewModdingAPI"),
            ("windows", "StardewModdingAPI.exe")
        })
        {
            using var datMs = new MemoryStream();
            using (var payloadZip = new ZipArchive(datMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                AddTextEntry(payloadZip, exeName, "exe-stub");
                AddTextEntry(payloadZip, "StardewModdingAPI.dll", "smapi-dll");
                AddTextEntry(payloadZip, "StardewModdingAPI.runtimeconfig.json", "{}");
                AddTextEntry(payloadZip, "smapi-internal/0Harmony.dll", "harmony-dll");
                AddTextEntry(payloadZip, "steam_appid.txt", "413150");
                AddTextEntry(payloadZip, "unix-launcher.sh", "SMAPI_LAUNCHER");
                AddTextEntry(payloadZip, "Mods/ConsoleCommands/ConsoleCommands.dll", "cc-dll");
                AddTextEntry(payloadZip, "Mods/ConsoleCommands/manifest.json", "{}");
                AddTextEntry(payloadZip, "Mods/SaveBackup/SaveBackup.dll", "sb-dll");
            }

            var datEntry = outerZip.CreateEntry($"SMAPI 4.5.2 installer/internal/{folder}/install.dat");
            using var datOut = datEntry.Open();
            datMs.Position = 0;
            datMs.CopyTo(datOut);
        }
    }

    private static void AddTextEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}
