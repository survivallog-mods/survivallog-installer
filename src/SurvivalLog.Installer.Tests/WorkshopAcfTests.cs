using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Scan;
using SurvivalLog.Installer.Core.Workshop;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class WorkshopAcfTests : IDisposable
    {
        private readonly string _tempDir;

        public WorkshopAcfTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.WorkshopAcfTests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        [Fact]
        public void ParseInstalledItems_ExtractsManifestTimeUpdatedAndSize()
        {
            const string acf = @"
// Steam workshop state
""AppWorkshop""
{
    ""appid"" ""4164790""
    ""SizeOnDisk"" ""99999""
    ""WorkshopItemsInstalled""
    {
        ""3863419151""
        {
            ""size"" ""123456""
            ""timeupdated"" ""1735000100""
            ""manifest"" ""9876543210123456789""
            ""note"" ""escaped \""quote\"" and https://example.com""
            ""nested""
            {
                ""ignored"" ""value""
            }
        }
        ""3863419152""
        {
            ""size"" ""4096""
            ""timeupdated"" ""1735000200""
            ""manifest"" ""112233445566778899""
        }
    }
    ""WorkshopItemDetails""
    {
        ""3863419151""
        {
            ""size"" ""999999""
            ""timeupdated"" ""1999999999""
            ""manifest"" ""0000000000000000000""
        }
        ""9999999999""
        {
            ""size"" ""777""
            ""timeupdated"" ""1735000999""
            ""manifest"" ""5555555555555555555""
        }
    }
}
";
            var warnings = new List<string>();
            var items = AcfParser.ParseInstalledItems(acf, warnings);

            Assert.Empty(warnings);
            Assert.Equal(2, items.Count);
            Assert.False(items.ContainsKey("9999999999"));

            var first = items["3863419151"];
            Assert.Equal("3863419151", first.WorkshopId);
            Assert.Equal("9876543210123456789", first.Manifest);
            Assert.Equal(1735000100L, first.TimeUpdated);
            Assert.Equal(123456L, first.Size);

            var second = items["3863419152"];
            Assert.Equal("3863419152", second.WorkshopId);
            Assert.Equal("112233445566778899", second.Manifest);
            Assert.Equal(1735000200L, second.TimeUpdated);
            Assert.Equal(4096L, second.Size);
        }

        [Fact]
        public void ParseInstalledItems_HandlesTruncatedOrCorruptAcfWithoutThrowing()
        {
            const string truncated = @"
""AppWorkshop""
{
    ""WorkshopItemsInstalled""
    {
        ""1001""
        {
            ""manifest"" ""111""
            ""timeupdated"" ""1700000001""
            ""size"" ""512""
        }
        ""1002""
        {
            ""manifest"" ""222
";
            var truncatedWarnings = new List<string>();
            var truncatedItems = AcfParser.ParseInstalledItems(truncated, truncatedWarnings);

            Assert.NotEmpty(truncatedWarnings);
            Assert.Single(truncatedItems);
            Assert.Equal("111", truncatedItems["1001"].Manifest);
            Assert.Equal(1700000001L, truncatedItems["1001"].TimeUpdated);
            Assert.Equal(512L, truncatedItems["1001"].Size);

            var corruptWarnings = new List<string>();
            var corruptItems = AcfParser.ParseInstalledItems("not valid { { acf \"oops", corruptWarnings);

            Assert.NotEmpty(corruptWarnings);
            Assert.Empty(corruptItems);
        }

        [Fact]
        public void TryReadFromWorkshopContentDir_ReadsSiblingAppWorkshopAcf()
        {
            var workshopDir = Path.Combine(_tempDir, "steamapps", "workshop");
            var contentDir = Path.Combine(workshopDir, "content", "4164790");
            Directory.CreateDirectory(contentDir);

            var acfPath = Path.Combine(workshopDir, "appworkshop_4164790.acf");
            File.WriteAllText(acfPath, @"
""AppWorkshop""
{
    ""WorkshopItemsInstalled""
    {
        ""424242""
        {
            ""manifest"" ""888888""
            ""timeupdated"" ""1735111222""
            ""size"" ""2048""
        }
    }
}
", new UTF8Encoding(false));

            var warnings = new List<string>();
            var items = AcfParser.TryReadFromWorkshopContentDir(contentDir + Path.DirectorySeparatorChar, warnings);

            Assert.Empty(warnings);
            Assert.Single(items);
            Assert.Equal("888888", items["424242"].Manifest);
            Assert.Equal(1735111222L, items["424242"].TimeUpdated);
            Assert.Equal(2048L, items["424242"].Size);

            var missingDir = Path.Combine(workshopDir, "content", "999999");
            var missingItems = AcfParser.TryReadFromWorkshopContentDir(missingDir, warnings);
            Assert.Empty(missingItems);
        }

        [Fact]
        public void ScanBaseOnly_DetectsNotInstalledBrokenAndInstalled()
        {
            var gameDir = Path.Combine(_tempDir, "Survival Log");
            Directory.CreateDirectory(gameDir);
            File.WriteAllBytes(Path.Combine(gameDir, "SurvivalLog.exe"), new byte[] { 0x4D, 0x5A });

            var notInstalled = LocalScanner.ScanBaseOnly(gameDir, _ => false);
            Assert.True(notInstalled.ValidGameDir);
            Assert.False(notInstalled.GameRunning);
            Assert.Equal(BaseInstallState.NotInstalled, notInstalled.BaseState);

            File.WriteAllBytes(Path.Combine(gameDir, "winhttp.dll"), new byte[] { 0x4D, 0x5A });
            var broken = LocalScanner.ScanBaseOnly(gameDir, _ => true);
            Assert.True(broken.GameRunning);
            Assert.Equal(BaseInstallState.Broken, broken.BaseState);
            Assert.Contains("doorstop_config.ini", broken.BaseMissingParts);

            File.WriteAllText(Path.Combine(gameDir, "doorstop_config.ini"), "enabled=true");
            Directory.CreateDirectory(Path.Combine(gameDir, "dotnet"));
            File.WriteAllBytes(Path.Combine(gameDir, "dotnet", "coreclr.dll"), new byte[] { 0x4D, 0x5A });
            Directory.CreateDirectory(Path.Combine(gameDir, "BepInEx", "core"));
            File.WriteAllBytes(Path.Combine(gameDir, "BepInEx", "core", "BepInEx.Core.dll"), new byte[] { 0x4D, 0x5A });
            Directory.CreateDirectory(Path.Combine(gameDir, "BepInEx", "unity-libs"));
            File.WriteAllBytes(Path.Combine(gameDir, "BepInEx", "unity-libs", "libs.zip"), new byte[] { 0x50, 0x4B });
            File.WriteAllText(Path.Combine(gameDir, LocalScanner.BaseVersionMarkerRelPath), "3.2.0", new UTF8Encoding(false));

            var installed = LocalScanner.ScanBaseOnly(gameDir, _ => false);
            Assert.Equal(BaseInstallState.Installed, installed.BaseState);
            Assert.Equal("3.2.0", installed.BaseVersion);
            Assert.Empty(installed.BaseMissingParts);
        }

        [Fact]
        public void ModCenterCoordinator_HandlesSubfolderPluginSeparators()
        {
            var gameDir = Path.Combine(_tempDir, "Game");
            var cfgPath = Path.Combine(gameDir, ModCenterCoordinator.ModCenterCfgRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));
            File.WriteAllText(
                cfgPath,
                "[DisabledTp]\r\nSub\\Foo.dll = true\r\nOther\\Bar.dll = true\r\n",
                new UTF8Encoding(false));

            var pendingPath = Path.Combine(gameDir, ModCenterCoordinator.PendingJsonRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(pendingPath));
            File.WriteAllText(
                pendingPath,
                @"{
  ""ops"": [
    { ""op"": ""enable"", ""target"": ""plugins\\Sub\\Foo.dll.disabled"" },
    { ""op"": ""disable"", ""target"": ""plugins/sub/foo.dll"" },
    { ""op"": ""delete"", ""target"": ""plugins/Other/Bar.dll"" }
  ]
}",
                new UTF8Encoding(false));

            var cleared = ModCenterCoordinator.ClearDisabledMarker(gameDir, "Sub/Foo.dll");
            Assert.True(cleared);

            var cfgText = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("Sub/Foo.dll = false", cfgText);
            Assert.Contains("Other\\Bar.dll = true", cfgText);

            var warnings = new List<string>();
            var removed = ModCenterCoordinator.RemoveConflictingPendingOps(gameDir, @"Sub\Foo.dll", warnings);
            Assert.Equal(2, removed);
            Assert.Empty(warnings);

            var ops = (JArray)JObject.Parse(File.ReadAllText(pendingPath, Encoding.UTF8))["ops"];
            Assert.Single(ops);
            Assert.Equal("plugins/Other/Bar.dll", ops[0]["target"].Value<string>());
        }
    }
}
