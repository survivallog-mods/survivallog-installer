using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Plan;
using SurvivalLog.Installer.Core.Scan;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class EngineIntegrationTests : IDisposable
    {
        private readonly string _rootDir;
        private readonly string _gameDir;
        private readonly string _payloadDir;
        private readonly string _steamLibDir;

        public EngineIntegrationTests()
        {
            _rootDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.EngineTests." + Guid.NewGuid().ToString("N"));
            _gameDir = Path.Combine(_rootDir, "steamapps", "common", "Survival Log");
            _payloadDir = Path.Combine(_rootDir, "payload");
            _steamLibDir = _rootDir;

            Directory.CreateDirectory(_gameDir);
            Directory.CreateDirectory(_payloadDir);
            File.WriteAllText(Path.Combine(_gameDir, "SurvivalLog.exe"), "exe");
        }

        public void Dispose()
        {
            ClearAllReadOnly(_rootDir);
            try
            {
                if (Directory.Exists(_rootDir))
                {
                    Directory.Delete(_rootDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        [Fact]
        public void InstallEngine_FreshAndUpgrade_AtomicWriteProtectsCfgAndCleansLegacy()
        {
            var catalog = BuildTestCatalog();
            WriteZip("base/SurvivalLog.Base.zip", new Dictionary<string, string>
            {
                ["README.md"] = "base readme ignored",
                ["winhttp.dll"] = "new-winhttp",
                ["doorstop_config.ini"] = "new-doorstop",
                [".doorstop_version"] = "4.0.0",
                ["dotnet/coreclr.dll"] = "new-coreclr",
                ["BepInEx/core/BepInEx.Core.dll"] = "new-bepinex-core",
                ["BepInEx/unity-libs/UnityEngine.dll"] = "new-unity-lib",
                ["BepInEx/config/BepInEx.cfg"] = "[Logging.Disk]\nEnabled = true\n"
            });
            WriteZip("bepinex/SurvivalLog.ModCenter.zip", new Dictionary<string, string>
            {
                ["README.md"] = "# ModCenter",
                ["BepInEx/plugins/SurvivalLog.ModCenter.dll"] = "new-modcenter-dll",
                ["BepInEx/patchers/MCShell.dll"] = "new-mcshell-dll",
                ["BepInEx/config/com.local.survivallog.modcenter.cfg"] = "[General]\nDefault = true\n"
            });
            WriteZip("bepinex/SurvivalLog.CabinetEverywhere.zip", new Dictionary<string, string>
            {
                ["README.md"] = "# CabinetEverywhere",
                ["BepInEx/plugins/SurvivalLog.CabinetEverywhere.dll"] = "new-cabinet-dll",
                ["BepInEx/config/com.local.survivallog.cabineteverywhere.cfg"] = "[General]\nRadius = 10\n"
            });
            WriteZip("bepinex/SurvivalLog.QuickAction.zip", new Dictionary<string, string>
            {
                ["README.md"] = "# QuickAction",
                ["BepInEx/plugins/SurvivalLog.QuickAction.dll"] = "new-quickaction-dll",
                ["BepInEx/config/com.local.survivallog.quickaction.cfg"] =
                    "[分类修改]\r\n物品使用Ms = 500\r\n家具功能Ms = 500\r\n房屋维护Ms = 500\r\n杂项交互Ms = 500\r\n娱乐锻炼Ms = 500\r\n"
            });
            WritePayloadCatalog(catalog);

            // Seed legacy/old read-only files, player cfgs, retired artifacts, and third-party files
            var oldCabinetPath = WriteFile("BepInEx/plugins/SurvivalLog.CabinetEverywhere.dll", "old-cabinet-dll");
            File.SetAttributes(oldCabinetPath, FileAttributes.ReadOnly);
            var oldWinhttp = WriteFile("winhttp.dll", "old-winhttp");
            File.SetAttributes(oldWinhttp, FileAttributes.ReadOnly);
            WriteFile("doorstop_config.ini", "old-doorstop");
            WriteFile("dotnet/coreclr.dll", "old-coreclr");
            WriteFile("BepInEx/core/BepInEx.Core.dll", "old-bepinex-core");
            WriteFile("BepInEx/unity-libs/old.dll", "old-unity");

            WriteFile("BepInEx/config/BepInEx.cfg", "[Custom]\nKeep = yes\n");
            var qaCfgContent =
                "[分类修改]\r\n" +
                "物品使用Ms = 200\r\n" +
                "家具功能Ms = 500\r\n" +
                "房屋维护Ms = 500\r\n" +
                "杂项交互Ms = 500\r\n" +
                "娱乐锻炼Ms = 500\r\n" +
                "\r\n[其他]\r\nOverrides = 999:123\r\n";
            WriteFile(QuickActionCfgKeys.CfgRelativePath, qaCfgContent);
            WriteFile("BepInEx/plugins/SurvivalLog.BackpackExpand.dll", "legacy-backpack");
            WriteFile("BepInEx/config/com.local.survivallog.backpackexpand.cfg", "legacy-backpack-cfg");
            WriteFile("MOD说明/背包扩容.md", "legacy-doc");
            WriteFile("BepInEx/patchers/MCCleaner.dll", "legacy-cleaner");
            WriteFile("BepInEx/ModCenter/selfupdate.flag", "1");
            WriteFile("BepInEx/config/quickaction.boot.ini", "legacy-boot");

            WriteFile("BepInEx/plugins/ThirdParty.Mod.dll", "third-party-dll");
            WriteFile("BepInEx/config/third.party.cfg", "third-party-cfg");

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            Assert.True(scan.HasQuickActionCfg);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "base", "ModCenter", "CabinetEverywhere", "QuickAction" }
            });
            var events = new List<ProgressEvent>();

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions
                    {
                        QuickActionSubModified = false,
                        QuickActionSubs = new Dictionary<string, bool> { ["qa_item"] = false },
                        SkipProcessCheckForTest = true
                    },
                    events.Add);

                Assert.True(summary.Success, summary.ErrorMessage);
                Assert.True(summary.WroteBepInEx);
                Assert.False(summary.WroteOfficial);
                Assert.Equal(2, summary.Added); // ModCenter + QuickAction
                Assert.Equal(2, summary.Overwritten); // base + CabinetEverywhere
                Assert.Equal(0, summary.Skipped);
                Assert.Equal(0, summary.Uninstalled);
            }

            Assert.Equal("new-winhttp", ReadFile("winhttp.dll"));
            Assert.Equal("new-cabinet-dll", ReadFile("BepInEx/plugins/SurvivalLog.CabinetEverywhere.dll"));
            Assert.Equal("new-modcenter-dll", ReadFile("BepInEx/plugins/SurvivalLog.ModCenter.dll"));
            Assert.Equal("new-mcshell-dll", ReadFile("BepInEx/patchers/MCShell.dll"));
            Assert.Equal("# ModCenter", ReadFile("MOD说明/MOD管理中心.md"));
            Assert.Equal("# CabinetEverywhere", ReadFile("MOD说明/储藏柜直达.md"));
            Assert.Equal("# QuickAction", ReadFile("MOD说明/动作提速.md"));
            Assert.Equal("3.0.0", ReadFile(LocalScanner.BaseVersionMarkerRelPath).Trim());

            // Player configs protected
            Assert.Equal("[Custom]\nKeep = yes\n", ReadFile("BepInEx/config/BepInEx.cfg"));
            Assert.Equal(qaCfgContent, ReadFile(QuickActionCfgKeys.CfgRelativePath));

            // Retired legacy files cleaned
            Assert.False(File.Exists(FullPath("BepInEx/plugins/SurvivalLog.BackpackExpand.dll")));
            Assert.False(File.Exists(FullPath("BepInEx/config/com.local.survivallog.backpackexpand.cfg")));
            Assert.False(File.Exists(FullPath("MOD说明/背包扩容.md")));
            Assert.False(File.Exists(FullPath("BepInEx/patchers/MCCleaner.dll")));
            Assert.False(File.Exists(FullPath("BepInEx/ModCenter/selfupdate.flag")));
            Assert.False(File.Exists(FullPath("BepInEx/config/quickaction.boot.ini")));

            // Third-party files intact, no .sltmp leftovers, readme from base ignored
            Assert.Equal("third-party-dll", ReadFile("BepInEx/plugins/ThirdParty.Mod.dll"));
            Assert.Equal("third-party-cfg", ReadFile("BepInEx/config/third.party.cfg"));
            Assert.False(File.Exists(FullPath("README.md")));
            Assert.Empty(Directory.GetFiles(_gameDir, "*.sltmp", SearchOption.AllDirectories));
            Assert.NotEmpty(events);
            Assert.Equal(100, events.Last().Percent);
        }

        [Fact]
        public void InstallEngine_QuickActionSubModified_WritesFiveKeysPreservingOverrides()
        {
            var catalog = BuildTestCatalog();
            WriteZip("bepinex/SurvivalLog.QuickAction.zip", new Dictionary<string, string>
            {
                ["BepInEx/plugins/SurvivalLog.QuickAction.dll"] = "qa-dll"
            });
            WritePayloadCatalog(catalog);

            var existingCfg =
                "# 玩家注释\r\n" +
                "[分类修改]\r\n" +
                "物品使用Ms = 200\r\n" +
                "家具功能Ms = 200\r\n" +
                "房屋维护Ms = 200\r\n" +
                "杂项交互Ms = 200\r\n" +
                "娱乐锻炼Ms = 200\r\n" +
                "\r\n[其他]\r\n" +
                "Overrides = 1001:250\r\n";
            WriteFile(QuickActionCfgKeys.CfgRelativePath, existingCfg);

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "QuickAction" }
            });

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions
                    {
                        QuickActionSubModified = true,
                        QuickActionSubs = new Dictionary<string, bool>
                        {
                            ["qa_item"] = true,
                            ["qa_furn"] = false,
                            ["qa_maint"] = true,
                            ["qa_misc"] = false,
                            ["qa_fun"] = true
                        },
                        SkipProcessCheckForTest = true
                    });

                Assert.True(summary.Success, summary.ErrorMessage);
            }

            var cfgPath = FullPath(QuickActionCfgKeys.CfgRelativePath);
            var text = File.ReadAllText(cfgPath, Encoding.UTF8);
            Assert.Contains("# 玩家注释", text);
            Assert.Contains("[其他]\r\nOverrides = 1001:250", text);
            var parsed = QuickActionCfgEditor.ReadFiveKeys(cfgPath);
            Assert.Equal(500, parsed["qa_item"]);
            Assert.Equal(0, parsed["qa_furn"]);
            Assert.Equal(500, parsed["qa_maint"]);
            Assert.Equal(0, parsed["qa_misc"]);
            Assert.Equal(500, parsed["qa_fun"]);
        }

        [Fact]
        public void InstallEngine_DualOfficialMod_RemoveLocalAndOverwriteRenamedFolder()
        {
            var catalog = BuildTestCatalog();
            WriteZip("official/challenge_pact.zip", new Dictionary<string, string>
            {
                ["mod.json"] = "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.1.0\" }",
                ["content/data.txt"] = "pkg-data"
            });
            WritePayloadCatalog(catalog);

            // Workshop version exists
            var wsDir = Path.Combine(_steamLibDir, "steamapps", "workshop", "content", "4164790", "333444555");
            Directory.CreateDirectory(wsDir);
            File.WriteAllText(
                Path.Combine(wsDir, "mod.json"),
                "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.2.0\" }");

            // Local copy lives under a renamed directory
            WriteFile("Mods/custom_name/mod.json", "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.0.0\" }");
            WriteFile("Mods/custom_name/stale.txt", "stale");
            WriteFile("Mods/third_party_mod/mod.json", "{ \"id\": \"third.party\", \"version\": \"1.0.0\" }");

            // Case 1: RemoveLocalUseWorkshop
            var scan1 = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan1 = InstallPlanner.Build(catalog, scan1, new PlanInput
            {
                SelectedIds = new HashSet<string> { "challenge_pact" },
                ConflictDecisions = new Dictionary<string, ConflictAction>
                {
                    ["challenge_pact"] = ConflictAction.RemoveLocalUseWorkshop
                }
            });

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary1 = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan1,
                    plan1,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.True(summary1.Success, summary1.ErrorMessage);
                Assert.Equal(1, summary1.Uninstalled);
                Assert.Equal(0, summary1.Overwritten);
                Assert.False(summary1.WroteOfficial);
            }

            Assert.False(Directory.Exists(FullPath("Mods/custom_name")));
            Assert.False(Directory.Exists(FullPath("Mods/challenge_pact")));
            Assert.True(Directory.Exists(FullPath("Mods/third_party_mod")));

            // Case 2: Re-seed renamed folder and choose Overwrite
            WriteFile("Mods/custom_name/mod.json", "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.0.0\" }");
            WriteFile("Mods/custom_name/stale.txt", "stale");

            var scan2 = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan2 = InstallPlanner.Build(catalog, scan2, new PlanInput
            {
                SelectedIds = new HashSet<string> { "challenge_pact" },
                ConflictDecisions = new Dictionary<string, ConflictAction>
                {
                    ["challenge_pact"] = ConflictAction.Overwrite
                }
            });

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary2 = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan2,
                    plan2,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.True(summary2.Success, summary2.ErrorMessage);
                Assert.Equal(1, summary2.Overwritten);
                Assert.True(summary2.WroteOfficial);
            }

            Assert.False(Directory.Exists(FullPath("Mods/custom_name")));
            Assert.Equal("pkg-data", ReadFile("Mods/challenge_pact/content/data.txt"));
            Assert.True(Directory.Exists(FullPath("Mods/third_party_mod")));
        }

        [Fact]
        public void InstallEngine_DisabledModOverwrite_ReEnablesAndSyncsModCenter()
        {
            var catalog = BuildTestCatalog();
            WriteZip("bepinex/SurvivalLog.QuickAction.zip", new Dictionary<string, string>
            {
                ["BepInEx/plugins/SurvivalLog.QuickAction.dll"] = "enabled-qa-dll"
            });
            WritePayloadCatalog(catalog);

            WriteFile("BepInEx/plugins/SurvivalLog.QuickAction.dll.disabled", "disabled-qa-dll");
            WriteFile(
                ModCenterCoordinator.ModCenterCfgRelPath,
                "[DisabledTp]\r\nSurvivalLog.QuickAction.dll = true\r\nSurvivalLog.Other.dll = true\r\n");
            WriteFile(
                ModCenterCoordinator.PendingJsonRelPath,
                "{\"ops\":[{\"op\":\"disable\",\"target\":\"plugins/SurvivalLog.QuickAction.dll\"},{\"op\":\"disable\",\"target\":\"plugins/SurvivalLog.Other.dll\"}]}");

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            Assert.True(scan.InstalledMods["QuickAction"].IsDisabled);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "QuickAction" },
                ConflictDecisions = new Dictionary<string, ConflictAction>
                {
                    ["QuickAction"] = ConflictAction.Overwrite
                }
            });

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.True(summary.Success, summary.ErrorMessage);
                Assert.Equal(1, summary.Overwritten);
            }

            Assert.False(File.Exists(FullPath("BepInEx/plugins/SurvivalLog.QuickAction.dll.disabled")));
            Assert.Equal("enabled-qa-dll", ReadFile("BepInEx/plugins/SurvivalLog.QuickAction.dll"));
            var mcCfg = ReadFile(ModCenterCoordinator.ModCenterCfgRelPath);
            Assert.Contains("SurvivalLog.QuickAction.dll = false", mcCfg);
            Assert.Contains("SurvivalLog.Other.dll = true", mcCfg);
            var pending = ReadFile(ModCenterCoordinator.PendingJsonRelPath);
            Assert.DoesNotContain("SurvivalLog.QuickAction.dll", pending);
            Assert.Contains("SurvivalLog.Other.dll", pending);
        }

        [Fact]
        public void InstallEngine_UnselectedItemMarkedUninstall_RemovesOnlyChosenItem()
        {
            var catalog = BuildTestCatalog();
            WriteZip("bepinex/SurvivalLog.QuickAction.zip", new Dictionary<string, string>
            {
                ["BepInEx/plugins/SurvivalLog.QuickAction.dll"] = "qa-dll"
            });
            WritePayloadCatalog(catalog);

            WriteFile("BepInEx/plugins/SurvivalLog.CabinetEverywhere.dll", "cab-dll");
            WriteFile("MOD说明/储藏柜直达.md", "cab-doc");
            WriteFile("BepInEx/config/com.local.survivallog.cabineteverywhere.cfg", "cab-cfg");
            WriteFile("BepInEx/plugins-data/CabinetEverywhere/state.json", "{}");
            WriteFile("BepInEx/plugins/SurvivalLog.ModCenter.dll", "mc-dll");
            WriteFile("BepInEx/patchers/MCShell.dll", "mc-shell");

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "QuickAction" },
                UnselectedDecisions = new Dictionary<string, UnselectedAction>
                {
                    ["CabinetEverywhere"] = UnselectedAction.Uninstall,
                    ["ModCenter"] = UnselectedAction.Keep
                }
            });

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.True(summary.Success, summary.ErrorMessage);
                Assert.Equal(1, summary.Added);
                Assert.Equal(1, summary.Uninstalled);
            }

            Assert.False(File.Exists(FullPath("BepInEx/plugins/SurvivalLog.CabinetEverywhere.dll")));
            Assert.False(File.Exists(FullPath("MOD说明/储藏柜直达.md")));
            Assert.True(File.Exists(FullPath("BepInEx/config/com.local.survivallog.cabineteverywhere.cfg")));
            Assert.True(File.Exists(FullPath("BepInEx/plugins-data/CabinetEverywhere/state.json")));
            Assert.True(File.Exists(FullPath("BepInEx/plugins/SurvivalLog.ModCenter.dll")));
            Assert.True(File.Exists(FullPath("BepInEx/patchers/MCShell.dll")));
        }

        [Fact]
        public void UninstallEngine_PurgeAll_CleansBaseSuiteAndRetiredButPreservesCfgSavesAndThirdParty()
        {
            var catalog = BuildTestCatalog();
            // Even if a retired list were forged to include a .cfg, UninstallEngine must refuse to delete it.
            catalog.RetiredSuiteFiles.Add("BepInEx/config/should_never_delete.cfg");

            // Broken base (missing unity-libs)
            WriteFile("winhttp.dll", "winhttp");
            WriteFile("doorstop_config.ini", "doorstop");
            WriteFile(".doorstop_version", "4.0.0");
            WriteFile("dotnet/coreclr.dll", "coreclr");
            WriteFile("BepInEx/core/BepInEx.Core.dll", "core");
            WriteFile("BepInEx/interop/Assembly-CSharp.dll", "interop");
            WriteFile(LocalScanner.BaseVersionMarkerRelPath, "3.0.0");

            // Suite mods + docs
            WriteFile("BepInEx/plugins/SurvivalLog.ModCenter.dll", "mc");
            WriteFile("BepInEx/patchers/MCShell.dll", "shell");
            WriteFile("MOD说明/MOD管理中心.md", "doc");
            WriteFile("Mods/renamed_pact/mod.json", "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.1.0\" }");

            // Retired files
            WriteFile("BepInEx/plugins/SurvivalLog.RoleUnlock.dll", "role");
            WriteFile("BepInEx/patchers/MCCleaner.dll", "cleaner");

            // Must preserve
            WriteFile("BepInEx/config/should_never_delete.cfg", "keep-forged");
            WriteFile("BepInEx/config/com.local.survivallog.modcenter.cfg", "keep-mc-cfg");
            WriteFile("BepInEx/plugins-data/data.bin", "keep-data");
            WriteFile("BepInEx/plugins/ThirdParty.dll", "keep-tp");
            WriteFile("Mods/ThirdPartyOfficial/mod.json", "{ \"id\": \"tp.official\", \"version\": \"1.0.0\" }");
            WriteFile("Saves/slot1.sav", "keep-save");
            WriteFile("unins000.exe", "keep-inno-exe");
            WriteFile("unins000.dat", "keep-inno-dat");

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            Assert.Equal(BaseInstallState.Broken, scan.BaseState);

            var summary = UninstallEngine.UninstallItems(
                catalog,
                scan,
                Array.Empty<string>(),
                purgeAll: true,
                onProgress: null,
                skipProcessCheckForTest: true);

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.Equal(3, summary.Uninstalled); // base + ModCenter + challenge_pact

            // Base, suite, retired, and empty MOD说明 removed
            Assert.False(File.Exists(FullPath("winhttp.dll")));
            Assert.False(File.Exists(FullPath("doorstop_config.ini")));
            Assert.False(File.Exists(FullPath(".doorstop_version")));
            Assert.False(Directory.Exists(FullPath("dotnet")));
            Assert.False(Directory.Exists(FullPath("BepInEx/core")));
            Assert.False(Directory.Exists(FullPath("BepInEx/interop")));
            Assert.False(File.Exists(FullPath(LocalScanner.BaseVersionMarkerRelPath)));
            Assert.False(File.Exists(FullPath("BepInEx/plugins/SurvivalLog.ModCenter.dll")));
            Assert.False(File.Exists(FullPath("BepInEx/patchers/MCShell.dll")));
            Assert.False(Directory.Exists(FullPath("Mods/renamed_pact")));
            Assert.False(File.Exists(FullPath("BepInEx/plugins/SurvivalLog.RoleUnlock.dll")));
            Assert.False(File.Exists(FullPath("BepInEx/patchers/MCCleaner.dll")));
            Assert.False(Directory.Exists(FullPath("MOD说明")));

            // Preserved assets
            Assert.True(File.Exists(FullPath("BepInEx/config/should_never_delete.cfg")));
            Assert.True(File.Exists(FullPath("BepInEx/config/com.local.survivallog.modcenter.cfg")));
            Assert.True(File.Exists(FullPath("BepInEx/plugins-data/data.bin")));
            Assert.True(File.Exists(FullPath("BepInEx/plugins/ThirdParty.dll")));
            Assert.True(Directory.Exists(FullPath("Mods/ThirdPartyOfficial")));
            Assert.True(File.Exists(FullPath("Saves/slot1.sav")));
            Assert.True(File.Exists(FullPath("unins000.exe")));
            Assert.True(File.Exists(FullPath("unins000.dat")));
        }

        [Fact]
        public void InstallEngine_ZipSlipEntry_IsRejectedAndLeavesNoTempFiles()
        {
            var catalog = BuildTestCatalog();
            WriteZip("bepinex/SurvivalLog.QuickAction.zip", new Dictionary<string, string>
            {
                ["../escaped.txt"] = "evil"
            });
            WritePayloadCatalog(catalog);

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "QuickAction" }
            });

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.False(summary.Success);
                Assert.NotEmpty(summary.ErrorMessage);
            }

            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_gameDir), "escaped.txt")));
            Assert.Empty(Directory.GetFiles(_gameDir, "*.sltmp", SearchOption.AllDirectories));
        }

        [Theory]
        [InlineData("zipslip")]
        [InlineData("corrupt")]
        public void InstallEngine_OfficialOverwriteWithBadZip_PreservesExistingModAndCleansStage(string mode)
        {
            var catalog = BuildTestCatalog();
            if (mode == "zipslip")
            {
                WriteZip("official/challenge_pact.zip", new Dictionary<string, string>
                {
                    ["mod.json"] = "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.1.0\" }",
                    ["../escaped_official.txt"] = "evil"
                });
            }
            else
            {
                var badZipPath = Path.Combine(_payloadDir, "official", "challenge_pact.zip");
                Directory.CreateDirectory(Path.GetDirectoryName(badZipPath));
                File.WriteAllText(badZipPath, "not-a-valid-zip-archive", new UTF8Encoding(false));
            }
            WritePayloadCatalog(catalog);

            WriteFile("Mods/custom_name/mod.json", "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.0.0\" }");
            WriteFile("Mods/custom_name/keep.txt", "original");

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "challenge_pact" },
                ConflictDecisions = new Dictionary<string, ConflictAction>
                {
                    ["challenge_pact"] = ConflictAction.Overwrite
                }
            });

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.False(summary.Success);
                Assert.False(string.IsNullOrEmpty(summary.ErrorMessage));
            }

            Assert.Equal("original", ReadFile("Mods/custom_name/keep.txt"));
            Assert.False(Directory.Exists(FullPath("Mods/challenge_pact")));
            Assert.False(File.Exists(FullPath("Mods/escaped_official.txt")));
            Assert.Empty(Directory.GetDirectories(FullPath("Mods"), ".sl_stage_*"));
        }

        [Fact]
        public void InstallEngine_LockedDisabledFile_FailsCleanlyWithoutCoexistence()
        {
            var catalog = BuildTestCatalog();
            WriteZip("bepinex/SurvivalLog.QuickAction.zip", new Dictionary<string, string>
            {
                ["BepInEx/plugins/SurvivalLog.QuickAction.dll"] = "enabled-qa-dll"
            });
            WritePayloadCatalog(catalog);

            var disabledPath = WriteFile("BepInEx/plugins/SurvivalLog.QuickAction.dll.disabled", "disabled-qa-dll");
            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "QuickAction" },
                ConflictDecisions = new Dictionary<string, ConflictAction>
                {
                    ["QuickAction"] = ConflictAction.Overwrite
                }
            });

            using (var lockStream = new FileStream(disabledPath, FileMode.Open, FileAccess.Read, FileShare.None))
            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.False(summary.Success);
                Assert.False(string.IsNullOrEmpty(summary.ErrorMessage));
            }

            Assert.True(File.Exists(disabledPath));
            Assert.False(File.Exists(FullPath("BepInEx/plugins/SurvivalLog.QuickAction.dll")));
        }

        [Fact]
        public void UninstallEngine_LockedPluginFile_FailsCleanlyWithoutFalseSuccess()
        {
            var catalog = BuildTestCatalog();
            var dllPath = WriteFile("BepInEx/plugins/SurvivalLog.ModCenter.dll", "locked-mc-dll");
            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);

            using (var lockStream = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var summary = UninstallEngine.UninstallItems(
                    catalog,
                    scan,
                    new[] { "ModCenter" },
                    purgeAll: false,
                    onProgress: null,
                    skipProcessCheckForTest: true);

                Assert.False(summary.Success);
                Assert.False(string.IsNullOrEmpty(summary.ErrorMessage));
            }

            Assert.True(File.Exists(dllPath));
        }

        [Fact]
        public void FileOps_IsPathUnderDirectory_RejectsParentDirWithTrailingSlash()
        {
            var modsDir = FullPath("Mods");
            Directory.CreateDirectory(modsDir);
            var childDir = Path.Combine(modsDir, "challenge_pact");
            var method = typeof(InstallEngine).Assembly
                .GetType("SurvivalLog.Installer.Core.Engine.FileOps", throwOnError: true)
                .GetMethod("IsPathUnderDirectory");

            Assert.False((bool)method.Invoke(null, new object[] { modsDir, modsDir }));
            Assert.False((bool)method.Invoke(null, new object[] { modsDir, modsDir + Path.DirectorySeparatorChar }));
            Assert.True((bool)method.Invoke(null, new object[] { modsDir, childDir }));
        }

        [Fact]
        public void InstallEngine_OfficialOverwriteWithLockedTargetFile_PreservesExistingMod()
        {
            var catalog = BuildTestCatalog();
            WriteZip("official/challenge_pact.zip", new Dictionary<string, string>
            {
                ["mod.json"] = "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.2.0\" }",
                ["content/data.txt"] = "new-data"
            });
            WritePayloadCatalog(catalog);

            var lockedPath = WriteFile("Mods/challenge_pact/mod.json", "{ \"id\": \"com.local.survivallog.challenge_pact\", \"version\": \"1.0.0\" }");
            WriteFile("Mods/challenge_pact/content/data.txt", "old-data");

            var scan = LocalScanner.Scan(_gameDir, catalog, new[] { _steamLibDir }, _ => false);
            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string> { "challenge_pact" },
                ConflictDecisions = new Dictionary<string, ConflictAction>
                {
                    ["challenge_pact"] = ConflictAction.Overwrite
                }
            });

            using (var lockStream = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = InstallEngine.Execute(
                    catalog,
                    payload,
                    scan,
                    plan,
                    new InstallExecutionOptions { SkipProcessCheckForTest = true });

                Assert.False(summary.Success);
                Assert.False(string.IsNullOrEmpty(summary.ErrorMessage));
            }

            Assert.Equal("old-data", ReadFile("Mods/challenge_pact/content/data.txt"));
            Assert.Empty(Directory.GetDirectories(FullPath("Mods"), ".sl_stage_*"));
            Assert.Empty(Directory.GetDirectories(FullPath("Mods"), ".sl_bak_*"));
        }

        private static CatalogDocument BuildTestCatalog()
        {
            return new CatalogDocument
            {
                SuiteVersion = "3.0.0",
                BaseVersion = "3.0.0",
                GameAppId = "4164790",
                DouyinUrl = "https://example.invalid",
                RetiredSuiteFiles = new List<string>
                {
                    "BepInEx/plugins/SurvivalLog.RoleUnlock.dll",
                    "BepInEx/patchers/MCCleaner.dll",
                    "BepInEx/ModCenter/selfupdate.flag"
                },
                Categories = new List<CatalogCategory>
                {
                    new CatalogCategory { Id = "core", Title = "core" },
                    new CatalogCategory { Id = "qol", Title = "qol" },
                    new CatalogCategory { Id = "balance", Title = "balance" },
                    new CatalogCategory { Id = "content", Title = "content" }
                },
                Items = new List<CatalogItem>
                {
                    new CatalogItem
                    {
                        Id = "base",
                        Category = "core",
                        Format = "base",
                        Name = "Base",
                        Version = "3.0.0",
                        PayloadPath = "base/SurvivalLog.Base.zip"
                    },
                    new CatalogItem
                    {
                        Id = "ModCenter",
                        Category = "core",
                        Format = "bepinex",
                        Name = "ModCenter",
                        Version = "2.6.1",
                        PayloadPath = "bepinex/SurvivalLog.ModCenter.zip",
                        DllName = "SurvivalLog.ModCenter.dll",
                        ExtraDeployFiles = new List<string> { "BepInEx/patchers/MCShell.dll" },
                        ReadmeDestName = "MOD管理中心.md",
                        LegacyCleanup = new List<string>
                        {
                            "BepInEx/patchers/MCCleaner.dll",
                            "BepInEx/ModCenter/selfupdate.flag"
                        }
                    },
                    new CatalogItem
                    {
                        Id = "CabinetEverywhere",
                        Category = "qol",
                        Format = "bepinex",
                        Name = "CabinetEverywhere",
                        Version = "2.5.5",
                        PayloadPath = "bepinex/SurvivalLog.CabinetEverywhere.zip",
                        DllName = "SurvivalLog.CabinetEverywhere.dll",
                        ReadmeDestName = "储藏柜直达.md",
                        LegacyCleanup = new List<string>
                        {
                            "BepInEx/plugins/SurvivalLog.BackpackExpand.dll",
                            "BepInEx/config/com.local.survivallog.backpackexpand.cfg",
                            "MOD说明/背包扩容.md"
                        }
                    },
                    new CatalogItem
                    {
                        Id = "QuickAction",
                        Category = "balance",
                        Format = "bepinex",
                        Name = "QuickAction",
                        Version = "1.9.0",
                        PayloadPath = "bepinex/SurvivalLog.QuickAction.zip",
                        DllName = "SurvivalLog.QuickAction.dll",
                        ReadmeDestName = "动作提速.md",
                        LegacyCleanup = new List<string>
                        {
                            "BepInEx/config/quickaction.boot.ini"
                        }
                    },
                    new CatalogItem
                    {
                        Id = "challenge_pact",
                        Category = "content",
                        Format = "official",
                        OfficialId = "com.local.survivallog.challenge_pact",
                        FolderName = "challenge_pact",
                        Name = "Challenge Pact",
                        Version = "1.1.0",
                        PayloadPath = "official/challenge_pact.zip"
                    }
                }
            };
        }

        private void WritePayloadCatalog(CatalogDocument catalog)
        {
            // Minimal catalog.json required by PayloadSource.OpenAuto(..., _payloadDir)
            File.WriteAllText(Path.Combine(_payloadDir, "catalog.json"), "{}", new UTF8Encoding(false));
        }

        private void WriteZip(string relPath, Dictionary<string, string> entries)
        {
            var fullPath = Path.Combine(_payloadDir, relPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            using (var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var kv in entries)
                {
                    var entry = zip.CreateEntry(kv.Key);
                    using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                    {
                        writer.Write(kv.Value);
                    }
                }
            }
        }

        private string FullPath(string relPath)
        {
            return Path.Combine(_gameDir, relPath.Replace('/', Path.DirectorySeparatorChar));
        }

        private string WriteFile(string relPath, string content)
        {
            var fullPath = FullPath(relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            File.WriteAllText(fullPath, content, new UTF8Encoding(false));
            return fullPath;
        }

        private string ReadFile(string relPath)
        {
            return File.ReadAllText(FullPath(relPath), Encoding.UTF8);
        }

        private static void ClearAllReadOnly(string dir)
        {
            if (!Directory.Exists(dir))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                }
                catch
                {
                }
            }
        }
    }
}
