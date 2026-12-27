using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Scan;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class LocalScannerTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly string _gameDir;
        private readonly CatalogDocument _catalog;

        public LocalScannerTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.ScanTests." + Guid.NewGuid().ToString("N"));
            _gameDir = Path.Combine(_tempDir, "steamapps", "common", "Survival Log");
            Directory.CreateDirectory(_gameDir);
            File.WriteAllBytes(Path.Combine(_gameDir, "SurvivalLog.exe"), new byte[] { 0x4D, 0x5A });
            _catalog = CreateSampleCatalog();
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
        public void Scan_LegacyBaseWithoutMarker_ReturnsInstalledLegacyNotCoreDll6()
        {
            CreateCompleteBase(_gameDir, includeMarker: null);

            var result = LocalScanner.Scan(_gameDir, _catalog, Array.Empty<string>(), _ => false);

            Assert.True(result.ValidGameDir);
            Assert.False(result.GameRunning);
            Assert.Equal(BaseInstallState.Installed, result.BaseState);
            Assert.Equal("legacy", result.BaseVersion);
            Assert.Empty(result.BaseMissingParts);
            Assert.False(result.InstalledMods.ContainsKey("base"));
        }

        [Fact]
        public void Scan_BaseWithMarkerFile_ReadsMarkerVersion()
        {
            CreateCompleteBase(_gameDir, includeMarker: "  3.0.1 \r\n");

            var result = LocalScanner.Scan(_gameDir, _catalog, Array.Empty<string>(), _ => true);

            Assert.True(result.GameRunning);
            Assert.Equal(BaseInstallState.Installed, result.BaseState);
            Assert.Equal("3.0.1", result.BaseVersion);
            Assert.Empty(result.BaseMissingParts);
            Assert.False(result.InstalledMods.ContainsKey("base"));
        }

        [Fact]
        public void Scan_BrokenBase_ReportsMissingParts()
        {
            File.WriteAllBytes(Path.Combine(_gameDir, "doorstop_config.ini"), Encoding.UTF8.GetBytes("enabled=true"));
            var unityLibsDir = Path.Combine(_gameDir, "BepInEx", "unity-libs");
            Directory.CreateDirectory(unityLibsDir);
            File.WriteAllText(Path.Combine(unityLibsDir, "readme.txt"), "not a dll or zip");

            var result = LocalScanner.Scan(_gameDir, _catalog, Array.Empty<string>(), _ => false);

            Assert.Equal(BaseInstallState.Broken, result.BaseState);
            Assert.Equal(string.Empty, result.BaseVersion);
            Assert.Contains("winhttp.dll", result.BaseMissingParts);
            Assert.Contains(@"dotnet\coreclr.dll", result.BaseMissingParts);
            Assert.Contains(@"BepInEx\core\BepInEx.Core.dll", result.BaseMissingParts);
            Assert.Contains(@"BepInEx\unity-libs\", result.BaseMissingParts);
            Assert.DoesNotContain("doorstop_config.ini", result.BaseMissingParts);
            Assert.False(result.InstalledMods.ContainsKey("base"));
        }

        [Fact]
        public void Scan_DetectsDisabledBepInExDllAndReadsProductVersion()
        {
            var pluginsDir = Path.Combine(_gameDir, "BepInEx", "plugins");
            Directory.CreateDirectory(pluginsDir);

            var sourceDll = typeof(CatalogDocument).Assembly.Location;
            var disabledPath = Path.Combine(pluginsDir, "SurvivalLog.RedAlertTowers.dll.disabled");
            File.Copy(sourceDll, disabledPath, overwrite: true);

            var vi = FileVersionInfo.GetVersionInfo(disabledPath);
            var expectedVersion = SemVer.Normalize(vi.ProductVersion);
            if (string.IsNullOrEmpty(expectedVersion))
            {
                expectedVersion = SemVer.Normalize(vi.FileVersion);
            }

            Assert.False(string.IsNullOrEmpty(expectedVersion));

            var result = LocalScanner.Scan(_gameDir, _catalog, Array.Empty<string>(), _ => false);

            Assert.True(result.InstalledMods.TryGetValue("RedAlertTowers", out var info));
            Assert.Equal("RedAlertTowers", info.ItemId);
            Assert.True(info.IsDisabled);
            Assert.Equal(expectedVersion, info.Version);
            Assert.Equal(Path.GetFullPath(disabledPath), info.ActualPath, ignoreCase: true);
        }

        [Fact]
        public void Scan_OfficialModRenamedFolderAndWorkshopOverlap_DetectedIndependently()
        {
            var renamedLocalDir = Path.Combine(_gameDir, "Mods", "custom_renamed_dir");
            Directory.CreateDirectory(renamedLocalDir);
            File.WriteAllText(
                Path.Combine(renamedLocalDir, "mod.json"),
                JsonConvert.SerializeObject(new
                {
                    id = "com.local.survivallog.lucky_slots",
                    version = "0.9.5"
                }),
                new UTF8Encoding(false));

            var workshopRoot = Path.Combine(_tempDir, "steamapps", "workshop", "content", _catalog.GameAppId);
            var workshopItemDir = Path.Combine(workshopRoot, "3863419151");
            Directory.CreateDirectory(workshopItemDir);
            File.WriteAllText(
                Path.Combine(workshopItemDir, "mod.json"),
                JsonConvert.SerializeObject(new
                {
                    id = "com.local.survivallog.lucky_slots",
                    version = "1.0.0"
                }),
                new UTF8Encoding(false));

            var workshopBepInExDir = Path.Combine(workshopRoot, "9999999999");
            Directory.CreateDirectory(workshopBepInExDir);
            File.WriteAllBytes(Path.Combine(workshopBepInExDir, "SomePlugin.dll"), new byte[] { 0x4D, 0x5A });

            var result = LocalScanner.Scan(_gameDir, _catalog, new[] { _tempDir }, _ => false);

            Assert.True(result.InstalledMods.TryGetValue("lucky_slots", out var localInfo));
            Assert.Equal("0.9.5", localInfo.Version);
            Assert.False(localInfo.IsDisabled);
            Assert.Equal(Path.GetFullPath(renamedLocalDir), localInfo.ActualPath, ignoreCase: true);

            Assert.True(result.WorkshopOfficialMods.TryGetValue("com.local.survivallog.lucky_slots", out var wsInfo));
            Assert.Equal("3863419151", wsInfo.WorkshopItemId);
            Assert.Equal("1.0.0", wsInfo.Version);
            Assert.Equal(Path.GetFullPath(workshopItemDir), wsInfo.DirectoryPath, ignoreCase: true);
            Assert.Single(result.WorkshopOfficialMods);
            Assert.Empty(result.ScanWarnings);
        }

        [Fact]
        public void Scan_SkipsUnderscoreFoldersAndCorruptModJsonWithoutCrashing()
        {
            var modsDir = Path.Combine(_gameDir, "Mods");
            var guideDir = Path.Combine(modsDir, "_Guide");
            var hiddenDir = Path.Combine(modsDir, ".hidden");
            var brokenDir = Path.Combine(modsDir, "broken_mod");
            var validDir = Path.Combine(modsDir, "challenge_pact");

            Directory.CreateDirectory(guideDir);
            File.WriteAllText(Path.Combine(guideDir, "mod.json"), "{bad json");
            Directory.CreateDirectory(hiddenDir);
            File.WriteAllText(Path.Combine(hiddenDir, "mod.json"), "{\"id\":\"com.local.survivallog.lucky_slots\",\"version\":\"1.0.0\"}");
            Directory.CreateDirectory(brokenDir);
            File.WriteAllText(Path.Combine(brokenDir, "mod.json"), "{bad json");
            Directory.CreateDirectory(validDir);
            File.WriteAllText(
                Path.Combine(validDir, "mod.json"),
                "{\"id\":\"com.local.survivallog.challenge_pact\",\"version\":\"1.1.0\"}");

            var wsBrokenDir = Path.Combine(_tempDir, "steamapps", "workshop", "content", _catalog.GameAppId, "123456");
            Directory.CreateDirectory(wsBrokenDir);
            File.WriteAllText(Path.Combine(wsBrokenDir, "mod.json"), "{oops");

            var result = LocalScanner.Scan(_gameDir, _catalog, new[] { _tempDir }, _ => false);

            Assert.Single(result.InstalledMods);
            Assert.True(result.InstalledMods.ContainsKey("challenge_pact"));
            Assert.False(result.InstalledMods.ContainsKey("lucky_slots"));
            Assert.Empty(result.WorkshopOfficialMods);
            Assert.Equal(2, result.ScanWarnings.Count);
        }

        [Fact]
        public void Scan_ParsesExistingQuickActionCfgFiveKeysWithBom()
        {
            var cfgPath = Path.Combine(_gameDir, QuickActionCfgKeys.CfgRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));

            var cfgContent =
                "# comment header\r\n" +
                "[分类修改]\r\n" +
                "物品使用Ms = 200\r\n" +
                "家具功能Ms = 0\r\n" +
                "房屋维护Ms = not_a_number\r\n" +
                "杂项交互Ms = 500\r\n" +
                "\r\n" +
                "[其他]\r\n" +
                "Overrides = 1001:250\r\n" +
                "娱乐锻炼Ms = 0\r\n";

            File.WriteAllText(cfgPath, cfgContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var parsed = QuickActionCfgKeys.ParseFiveKeys(cfgPath);
            Assert.Equal(200, parsed["qa_item"]);
            Assert.Equal(0, parsed["qa_furn"]);
            Assert.Equal(500, parsed["qa_misc"]);
            Assert.False(parsed.ContainsKey("qa_maint"));
            Assert.False(parsed.ContainsKey("qa_fun"));

            var result = LocalScanner.Scan(_gameDir, _catalog, Array.Empty<string>(), _ => false);

            Assert.True(result.HasQuickActionCfg);
            Assert.True(result.QuickActionSubStates["qa_item"]);
            Assert.False(result.QuickActionSubStates["qa_furn"]);
            Assert.True(result.QuickActionSubStates["qa_maint"]);
            Assert.True(result.QuickActionSubStates["qa_misc"]);
            Assert.True(result.QuickActionSubStates["qa_fun"]);
        }

        private static void CreateCompleteBase(string gameDir, string includeMarker)
        {
            File.WriteAllBytes(Path.Combine(gameDir, "winhttp.dll"), new byte[] { 0x4D, 0x5A });
            File.WriteAllText(Path.Combine(gameDir, "doorstop_config.ini"), "enabled=true");

            var dotnetDir = Path.Combine(gameDir, "dotnet");
            Directory.CreateDirectory(dotnetDir);
            File.WriteAllBytes(Path.Combine(dotnetDir, "coreclr.dll"), new byte[] { 0x4D, 0x5A });

            var coreDir = Path.Combine(gameDir, "BepInEx", "core");
            Directory.CreateDirectory(coreDir);
            File.Copy(
                typeof(CatalogDocument).Assembly.Location,
                Path.Combine(coreDir, "BepInEx.Core.dll"),
                overwrite: true);

            var unityLibsDir = Path.Combine(gameDir, "BepInEx", "unity-libs");
            Directory.CreateDirectory(unityLibsDir);
            File.WriteAllBytes(Path.Combine(unityLibsDir, "libs.zip"), new byte[] { 0x50, 0x4B });

            if (includeMarker != null)
            {
                File.WriteAllText(
                    Path.Combine(gameDir, LocalScanner.BaseVersionMarkerRelPath),
                    includeMarker,
                    new UTF8Encoding(false));
            }
        }

        private static CatalogDocument CreateSampleCatalog()
        {
            return new CatalogDocument
            {
                SuiteVersion = "3.0.0",
                BaseVersion = "3.0.0",
                GameAppId = "4164790",
                DouyinUrl = "https://v.douyin.com/z99n5ZQfkyw/",
                Items = new List<CatalogItem>
                {
                    new CatalogItem
                    {
                        Id = "base",
                        Format = "base",
                        Category = "core",
                        Name = "Base",
                        Version = "3.0.0",
                        PayloadPath = "base/SurvivalLog.Base.zip"
                    },
                    new CatalogItem
                    {
                        Id = "RedAlertTowers",
                        Format = "bepinex",
                        Category = "content",
                        Name = "RedAlertTowers",
                        Version = "1.3.8",
                        DllName = "SurvivalLog.RedAlertTowers.dll",
                        PayloadPath = "bepinex/SurvivalLog.RedAlertTowers.zip"
                    },
                    new CatalogItem
                    {
                        Id = "lucky_slots",
                        Format = "official",
                        Category = "content",
                        Name = "Lucky Slots",
                        Version = "1.0.0",
                        OfficialId = "com.local.survivallog.lucky_slots",
                        FolderName = "lucky_slots",
                        PayloadPath = "official/lucky_slots.zip"
                    },
                    new CatalogItem
                    {
                        Id = "challenge_pact",
                        Format = "official",
                        Category = "content",
                        Name = "Challenge Pact",
                        Version = "1.1.0",
                        OfficialId = "com.local.survivallog.challenge_pact",
                        FolderName = "challenge_pact",
                        PayloadPath = "official/challenge_pact.zip"
                    }
                }
            };
        }
    }
}
