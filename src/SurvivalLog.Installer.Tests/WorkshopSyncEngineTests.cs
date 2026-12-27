using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Workshop;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class WorkshopSyncEngineTests : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly byte[] PeStubV1 = { 0x4D, 0x5A, 0x01, 0x00 };
        private static readonly byte[] PeStubV2 = { 0x4D, 0x5A, 0x02, 0x00 };
        private static readonly byte[] PeStubV3 = { 0x4D, 0x5A, 0x03, 0x00 };
        private static readonly byte[] PeStubTampered = { 0x4D, 0x5A, 0xFE, 0xFF };

        private readonly string _rootDir;
        private readonly string _gameDir;
        private readonly string _steamLibDir;
        private readonly string _payloadDir;

        public WorkshopSyncEngineTests()
        {
            _rootDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.WorkshopSyncEngineTests." + Guid.NewGuid().ToString("N"));
            _gameDir = Path.Combine(_rootDir, "steamapps", "common", "Survival Log");
            _steamLibDir = _rootDir;
            _payloadDir = Path.Combine(_rootDir, "payload");

            Directory.CreateDirectory(_gameDir);
            Directory.CreateDirectory(_payloadDir);
            File.WriteAllBytes(Path.Combine(_gameDir, "SurvivalLog.exe"), PeStubV1);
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
        public void ExecuteSync_InstallsBundledBaseFirstThenWorkshopPlugins_AndPreservesExistingBepInExCfg()
        {
            PrepareBasePayload();
            WriteGameFile("BepInEx/config/BepInEx.cfg", Utf8NoBom.GetBytes("[Logging.Disk]\nEnabled = custom\n"));

            CreateBepInExZipWorkshopItem("100001", "CoolMod.zip", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/CoolMod.dll"] = PeStubV1,
                ["BepInEx/config/CoolMod.cfg"] = Utf8NoBom.GetBytes("Key = default\n")
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: true, new[] { "100001" });
            var events = new List<ProgressEvent>();

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = WorkshopSyncEngine.ExecuteSync(
                    payload,
                    scan,
                    plan,
                    new WorkshopSyncOptions { SkipProcessCheckForTest = true },
                    events.Add);

                Assert.True(summary.Success, summary.ErrorMessage);
                Assert.True(summary.BaseInstalled);
                Assert.Equal(1, summary.InstalledCount);
                Assert.Equal(0, summary.UpdatedCount);
                Assert.Equal(0, summary.SkippedCount);
            }

            Assert.Equal("3.0.0", File.ReadAllText(FullGamePath("BepInEx/.sl_base_version"), Encoding.UTF8).Trim());
            Assert.Equal("[Logging.Disk]\nEnabled = custom\n", File.ReadAllText(FullGamePath("BepInEx/config/BepInEx.cfg"), Encoding.UTF8));
            Assert.Equal(PeStubV1, File.ReadAllBytes(FullGamePath("BepInEx/plugins/CoolMod.dll")));
            Assert.Equal("Key = default\n", File.ReadAllText(FullGamePath("BepInEx/config/CoolMod.cfg"), Encoding.UTF8));

            var baseIdx = events.FindIndex(e => e.Stage == "部署基座");
            var pluginIdx = events.FindIndex(e => e.Stage == "同步工坊" && e.Message.Contains("CoolMod"));
            Assert.True(baseIdx >= 0 && pluginIdx > baseIdx, "Bundled base must be deployed before workshop plugins.");

            var ledger = WorkshopLedger.Load(_gameDir);
            Assert.True(ledger.Entries.ContainsKey("100001"));
            var dllEntry = ledger.Entries["100001"].Files.Single(f => f.RelPath == "BepInEx/plugins/CoolMod.dll");
            Assert.False(dllEntry.IsConfig);
            Assert.Equal(WorkshopLedger.ComputeFileSha256(FullGamePath("BepInEx/plugins/CoolMod.dll")), dllEntry.Sha256);
            var cfgEntry = ledger.Entries["100001"].Files.Single(f => f.RelPath == "BepInEx/config/CoolMod.cfg");
            Assert.True(cfgEntry.IsConfig);
            Assert.True(string.IsNullOrEmpty(cfgEntry.Sha256));
        }

        [Fact]
        public void ExecuteSync_ReadOnlyExistingDll_ClearsReadOnlyAndOverwritesCleanly()
        {
            var targetPath = WriteGameFile("BepInEx/plugins/LockedAttr.dll", PeStubV1);
            File.SetAttributes(targetPath, FileAttributes.ReadOnly);

            CreateBepInExDirectoryWorkshopItem("100002", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/LockedAttr.dll"] = PeStubV2
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "100002" });
            Assert.NotEmpty(plan.Items.Single().Conflicts);

            var summary = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions
                {
                    SkipProcessCheckForTest = true,
                    ItemDecisions = new Dictionary<string, WorkshopItemDecision>
                    {
                        ["100002"] = WorkshopItemDecision.Overwrite
                    }
                });

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.Equal(1, summary.InstalledCount);
            Assert.Equal(PeStubV2, File.ReadAllBytes(targetPath));
            var ledger = WorkshopLedger.Load(_gameDir);
            Assert.Equal(
                WorkshopLedger.ComputeFileSha256(targetPath),
                ledger.Entries["100002"].Files.Single().Sha256);
        }

        [Fact]
        public void ExecuteSync_SkipConflictingMultiFileItem_WritesNothingAndLeavesLedgerUntouched()
        {
            var existingDll = WriteGameFile("BepInEx/plugins/MultiMod.dll", PeStubV1);
            CreateBepInExZipWorkshopItem("100003", "MultiMod.zip", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/MultiMod.dll"] = PeStubV2,
                ["BepInEx/plugins/MultiMod.assets"] = new byte[] { 1, 2, 3, 4 },
                ["BepInEx/config/MultiMod.cfg"] = Utf8NoBom.GetBytes("Fresh = 1\n")
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "100003" });
            Assert.NotEmpty(plan.Items.Single().Conflicts);

            // Missing explicit decision must reject batch without modifying disk.
            var rejected = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions { SkipProcessCheckForTest = true });
            Assert.False(rejected.Success);
            Assert.Contains("100003", rejected.ErrorMessage);
            Assert.Equal(PeStubV1, File.ReadAllBytes(existingDll));
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/MultiMod.assets")));
            Assert.False(File.Exists(FullGamePath("BepInEx/config/MultiMod.cfg")));

            // Explicit Skip must remain completely atomic: zero files written, ledger untouched.
            var skipped = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions
                {
                    SkipProcessCheckForTest = true,
                    ItemDecisions = new Dictionary<string, WorkshopItemDecision>
                    {
                        ["100003"] = WorkshopItemDecision.Skip
                    }
                });
            Assert.True(skipped.Success, skipped.ErrorMessage);
            Assert.Equal(0, skipped.InstalledCount);
            Assert.Equal(1, skipped.SkippedCount);
            Assert.Equal(PeStubV1, File.ReadAllBytes(existingDll));
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/MultiMod.assets")));
            Assert.False(File.Exists(FullGamePath("BepInEx/config/MultiMod.cfg")));
            Assert.False(File.Exists(FullGamePath(WorkshopLedger.LedgerRelPath)));
        }

        [Fact]
        public void ExecuteSync_IntraBatchCollisionWithTwoOverwriteDecisions_RejectsBatch()
        {
            CreateBepInExDirectoryWorkshopItem("200001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/SubA/Shared.dll"] = PeStubV1
            });
            CreateBepInExDirectoryWorkshopItem("200002", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/SubB/Shared.dll"] = PeStubV2
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "200001", "200002" });
            Assert.NotEmpty(plan.IntraBatchCollisions);

            var rejected = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions
                {
                    SkipProcessCheckForTest = true,
                    ItemDecisions = new Dictionary<string, WorkshopItemDecision>
                    {
                        ["200001"] = WorkshopItemDecision.Overwrite,
                        ["200002"] = WorkshopItemDecision.Overwrite
                    }
                });

            Assert.False(rejected.Success);
            Assert.False(string.IsNullOrEmpty(rejected.ErrorMessage));
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/SubA/Shared.dll")));
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/SubB/Shared.dll")));
            Assert.False(File.Exists(FullGamePath(WorkshopLedger.LedgerRelPath)));

            var resolved = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions
                {
                    SkipProcessCheckForTest = true,
                    ItemDecisions = new Dictionary<string, WorkshopItemDecision>
                    {
                        ["200001"] = WorkshopItemDecision.Skip,
                        ["200002"] = WorkshopItemDecision.Overwrite
                    }
                });

            Assert.True(resolved.Success, resolved.ErrorMessage);
            Assert.Equal(1, resolved.InstalledCount);
            Assert.Equal(1, resolved.SkippedCount);
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/SubA/Shared.dll")));
            Assert.True(File.Exists(FullGamePath("BepInEx/plugins/SubB/Shared.dll")));
        }

        [Fact]
        public void ExecuteSync_OverwriteTakesOwnershipFromOtherLedgerEntryAndCleansDuplicateDllAndDisabledAndModCenter()
        {
            var sharedPath = WriteGameFile("BepInEx/plugins/Shared.dll", PeStubV1);
            WriteGameFile("BepInEx/plugins/Shared.dll.disabled", PeStubV1);
            var keepAPath = WriteGameFile("BepInEx/plugins/KeepA.dll", PeStubV1);
            var dupDisabledPath = WriteGameFile("BepInEx/plugins/OtherSub/Dup.dll.disabled", PeStubV1);
            var solePath = WriteGameFile("BepInEx/plugins/Sole.dll", PeStubV1);

            WriteGameFile(
                ModCenterCoordinator.ModCenterCfgRelPath,
                Utf8NoBom.GetBytes("[DisabledTp]\r\nShared.dll = true\r\nOtherSub/Dup.dll = true\r\nKeepA.dll = true\r\n"));
            WriteGameFile(
                ModCenterCoordinator.PendingJsonRelPath,
                Utf8NoBom.GetBytes("{\"ops\":[{\"op\":\"disable\",\"target\":\"plugins/Shared.dll\"},{\"op\":\"disable\",\"target\":\"plugins/OtherSub/Dup.dll.disabled\"},{\"op\":\"disable\",\"target\":\"plugins/KeepA.dll\"}]}"));

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["300001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "300001",
                Title = "OwnerA",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-1),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Shared.dll", Sha256 = WorkshopLedger.ComputeFileSha256(sharedPath) },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/KeepA.dll", Sha256 = WorkshopLedger.ComputeFileSha256(keepAPath) }
                }
            };
            ledger.Entries["300003"] = new WorkshopLedgerEntry
            {
                WorkshopId = "300003",
                Title = "SoleOwner",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-1),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Sole.dll", Sha256 = WorkshopLedger.ComputeFileSha256(solePath) }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            CreateBepInExDirectoryWorkshopItem("300002", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/Shared.dll"] = PeStubV2,
                ["BepInEx/plugins/Dup.dll"] = PeStubV2,
                ["BepInEx/plugins/Sole.dll"] = PeStubV2
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "300002" });
            Assert.Contains(plan.Items.Single().Conflicts, c => c.Kind == WorkshopConflictKind.SamePathExisting);
            Assert.Contains(plan.Items.Single().Conflicts, c => c.Kind == WorkshopConflictKind.SamePathDisabled);
            Assert.Contains(plan.Items.Single().Conflicts, c => c.Kind == WorkshopConflictKind.DuplicateDllDisabledElsewhere);

            var summary = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions
                {
                    SkipProcessCheckForTest = true,
                    ItemDecisions = new Dictionary<string, WorkshopItemDecision>
                    {
                        ["300002"] = WorkshopItemDecision.Overwrite
                    }
                });

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.Equal(PeStubV2, File.ReadAllBytes(sharedPath));
            Assert.Equal(PeStubV2, File.ReadAllBytes(FullGamePath("BepInEx/plugins/Dup.dll")));
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/Shared.dll.disabled")));
            Assert.False(File.Exists(dupDisabledPath));

            var mcCfg = File.ReadAllText(FullGamePath(ModCenterCoordinator.ModCenterCfgRelPath), Encoding.UTF8);
            Assert.Contains("Shared.dll = false", mcCfg);
            Assert.Contains("OtherSub/Dup.dll = false", mcCfg);
            Assert.Contains("KeepA.dll = true", mcCfg);

            var pending = File.ReadAllText(FullGamePath(ModCenterCoordinator.PendingJsonRelPath), Encoding.UTF8);
            Assert.DoesNotContain("Shared.dll", pending);
            Assert.DoesNotContain("Dup.dll", pending);
            Assert.Contains("KeepA.dll", pending);

            var updatedLedger = WorkshopLedger.Load(_gameDir);
            Assert.DoesNotContain(updatedLedger.Entries["300001"].Files, f => f.RelPath == "BepInEx/plugins/Shared.dll");
            Assert.Contains(updatedLedger.Entries["300001"].Files, f => f.RelPath == "BepInEx/plugins/KeepA.dll");
            Assert.False(updatedLedger.Entries.ContainsKey("300003"));
            Assert.Contains(updatedLedger.Entries["300002"].Files, f => f.RelPath == "BepInEx/plugins/Shared.dll");
            Assert.Contains(updatedLedger.Entries["300002"].Files, f => f.RelPath == "BepInEx/plugins/Sole.dll");

            // Uninstalling 300001 afterwards must not delete Shared.dll now owned by 300002.
            var uninstallScan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var uninstallPlan = WorkshopScanner.PreviewUninstall(uninstallScan, new[] { "300001" });
            var uninstallSummary = WorkshopSyncEngine.ExecuteUninstall(
                uninstallScan,
                uninstallPlan,
                new WorkshopUninstallOptions { SkipProcessCheckForTest = true });
            Assert.True(uninstallSummary.Success, uninstallSummary.ErrorMessage);
            Assert.False(File.Exists(keepAPath));
            Assert.True(File.Exists(sharedPath));
        }

        [Fact]
        public void ExecuteSync_UpdateWithRenamedDll_CleansOldUnmodifiedDllAndPreservesWorkshopCfg()
        {
            var oldDll = WriteGameFile("BepInEx/plugins/OldName.dll", PeStubV1);
            var oldAsset = WriteGameFile("BepInEx/plugins/RenameSub/old.bin", new byte[] { 9, 8, 7 });
            var cfgPath = WriteGameFile("BepInEx/config/MyMod.cfg", Utf8NoBom.GetBytes("PlayerSetting = keep\n"));

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["400001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "400001",
                Title = "RenameMod",
                AcfManifest = "1",
                AcfTimeUpdated = 100,
                InstalledAtUtc = DateTime.UtcNow.AddDays(-2),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/OldName.dll", Sha256 = WorkshopLedger.ComputeFileSha256(oldDll) },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/RenameSub/old.bin", Sha256 = WorkshopLedger.ComputeFileSha256(oldAsset) },
                    new WorkshopLedgerFile { RelPath = "BepInEx/config/MyMod.cfg", IsConfig = true }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            CreateBepInExZipWorkshopItem("400001", "RenameMod.zip", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/NewName.dll"] = PeStubV2,
                ["BepInEx/config/MyMod.cfg"] = Utf8NoBom.GetBytes("PlayerSetting = default\n")
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "400001" });
            Assert.True(plan.Items.Single().IsUpdate);

            var summary = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions { SkipProcessCheckForTest = true });

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.Equal(0, summary.InstalledCount);
            Assert.Equal(1, summary.UpdatedCount);
            Assert.False(File.Exists(oldDll));
            Assert.False(File.Exists(oldAsset));
            Assert.False(Directory.Exists(FullGamePath("BepInEx/plugins/RenameSub")));
            Assert.True(Directory.Exists(FullGamePath("BepInEx/plugins")));
            Assert.Equal(PeStubV2, File.ReadAllBytes(FullGamePath("BepInEx/plugins/NewName.dll")));
            Assert.Equal("PlayerSetting = keep\n", File.ReadAllText(cfgPath, Encoding.UTF8));

            var updatedLedger = WorkshopLedger.Load(_gameDir);
            var files = updatedLedger.Entries["400001"].Files;
            Assert.DoesNotContain(files, f => f.RelPath == "BepInEx/plugins/OldName.dll");
            Assert.Contains(files, f => f.RelPath == "BepInEx/plugins/NewName.dll");
            Assert.Contains(files, f => f.RelPath == "BepInEx/config/MyMod.cfg" && f.IsConfig);
        }

        [Fact]
        public void ExecuteSync_UpdateWithRenamedDll_CoordinatesModCenterForObsoleteDll()
        {
            var oldDll = WriteGameFile("BepInEx/plugins/OldMod.dll", PeStubV1);
            var oldAsset = WriteGameFile("BepInEx/plugins/OldMod.assets", new byte[] { 1, 2, 3 });
            WriteGameFile(
                ModCenterCoordinator.ModCenterCfgRelPath,
                Utf8NoBom.GetBytes("[DisabledTp]\r\nOldMod.dll = true\r\nKeepOther.dll = true\r\n"));
            WriteGameFile(
                ModCenterCoordinator.PendingJsonRelPath,
                Utf8NoBom.GetBytes("{\"ops\":[{\"op\":\"disable\",\"target\":\"plugins/OldMod.dll\"},{\"op\":\"disable\",\"target\":\"plugins/KeepOther.dll\"}]}"));

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["400002"] = new WorkshopLedgerEntry
            {
                WorkshopId = "400002",
                Title = "RenameMcMod",
                AcfManifest = "1",
                AcfTimeUpdated = 100,
                InstalledAtUtc = DateTime.UtcNow.AddDays(-2),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/OldMod.dll", Sha256 = WorkshopLedger.ComputeFileSha256(oldDll) },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/OldMod.assets", Sha256 = WorkshopLedger.ComputeFileSha256(oldAsset) }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            CreateBepInExZipWorkshopItem("400002", "RenameMcMod.zip", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/NewMod.dll"] = PeStubV2
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "400002" });
            var summary = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions { SkipProcessCheckForTest = true });

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.False(File.Exists(oldDll));
            Assert.False(File.Exists(oldAsset));
            Assert.Equal(PeStubV2, File.ReadAllBytes(FullGamePath("BepInEx/plugins/NewMod.dll")));

            var mcCfg = File.ReadAllText(FullGamePath(ModCenterCoordinator.ModCenterCfgRelPath), Encoding.UTF8);
            Assert.Contains("OldMod.dll = false", mcCfg);
            Assert.Contains("KeepOther.dll = true", mcCfg);

            var pending = File.ReadAllText(FullGamePath(ModCenterCoordinator.PendingJsonRelPath), Encoding.UTF8);
            Assert.DoesNotContain("OldMod.dll", pending);
            Assert.Contains("KeepOther.dll", pending);
        }

        [Fact]
        public void ExecuteSync_SameOwnerModifiedAfterPreview_RefusesSilentOverwriteAndPreservesObsoleteFile()
        {
            var keepPath = WriteGameFile("BepInEx/plugins/Keep.dll", PeStubV1);
            var oldPath = WriteGameFile("BepInEx/plugins/OldRemoved.dll", PeStubV1);
            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["410001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "410001",
                Title = "TamperSyncMod",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-1),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Keep.dll", Sha256 = WorkshopLedger.ComputeFileSha256(keepPath) },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/OldRemoved.dll", Sha256 = WorkshopLedger.ComputeFileSha256(oldPath) }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            CreateBepInExDirectoryWorkshopItem("410001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/Keep.dll"] = PeStubV2
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "410001" });
            Assert.Empty(plan.Items.Single().Conflicts);

            // Modify Keep.dll after preview -> ExecuteSync must refuse silent overwrite.
            File.WriteAllBytes(keepPath, PeStubTampered);
            var refused = WorkshopSyncEngine.ExecuteSync(
                null, scan, plan, new WorkshopSyncOptions { SkipProcessCheckForTest = true });
            Assert.False(refused.Success);
            Assert.Equal(PeStubTampered, File.ReadAllBytes(keepPath));

            // Restore Keep.dll and tamper only OldRemoved.dll -> Keep.dll updates, OldRemoved.dll kept with warning.
            File.WriteAllBytes(keepPath, PeStubV1);
            File.WriteAllBytes(oldPath, PeStubTampered);
            var updated = WorkshopSyncEngine.ExecuteSync(
                null, scan, plan, new WorkshopSyncOptions { SkipProcessCheckForTest = true });
            Assert.True(updated.Success, updated.ErrorMessage);
            Assert.Equal(PeStubV2, File.ReadAllBytes(keepPath));
            Assert.Equal(PeStubTampered, File.ReadAllBytes(oldPath));
            Assert.NotEmpty(updated.Warnings);
        }

        [Fact]
        public void ExecuteSync_MultiFileItemWithSecondFileModifiedAfterPreview_LeavesFirstFileAndLedgerUntouched()
        {
            var firstPath = WriteGameFile("BepInEx/plugins/First.dll", PeStubV1);
            var firstDisabledPath = WriteGameFile("BepInEx/plugins/First.dll.disabled", PeStubV1);
            var secondPath = WriteGameFile("BepInEx/plugins/Second.dll", PeStubV1);
            var originalSha1 = WorkshopLedger.ComputeFileSha256(firstPath);
            var originalSha2 = WorkshopLedger.ComputeFileSha256(secondPath);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["420001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "420001",
                Title = "MultiPrepassMod",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-1),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/First.dll", Sha256 = originalSha1 },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Second.dll", Sha256 = originalSha2 }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            CreateBepInExDirectoryWorkshopItem("420001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/First.dll"] = PeStubV2,
                ["BepInEx/plugins/Second.dll"] = PeStubV2
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "420001" });
            Assert.Empty(plan.Items.Single().Conflicts);

            // Modify file #2 after preview; pre-pass must fail before file #1 is written or disabled copy deleted.
            File.WriteAllBytes(secondPath, PeStubTampered);
            var summary = WorkshopSyncEngine.ExecuteSync(
                null, scan, plan, new WorkshopSyncOptions { SkipProcessCheckForTest = true });

            Assert.False(summary.Success);
            Assert.Equal(PeStubV1, File.ReadAllBytes(firstPath));
            Assert.True(File.Exists(firstDisabledPath));
            Assert.Equal(PeStubTampered, File.ReadAllBytes(secondPath));
            var afterLedger = WorkshopLedger.Load(_gameDir);
            Assert.Equal(originalSha1, afterLedger.Entries["420001"].Files.Single(f => f.RelPath == "BepInEx/plugins/First.dll").Sha256);
            Assert.Equal(originalSha2, afterLedger.Entries["420001"].Files.Single(f => f.RelPath == "BepInEx/plugins/Second.dll").Sha256);
        }

        [Fact]
        public void ExecuteSync_FailedWrite_PreservesExistingDisabledCopy()
        {
            var disabledPath = WriteGameFile("BepInEx/plugins/BrokenWrite.dll.disabled", PeStubV1);
            var itemDir = CreateBepInExDirectoryWorkshopItem("430001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/BrokenWrite.dll"] = PeStubV2
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "430001" });

            // Delete source file before ExecuteSync so source opening fails.
            File.Delete(Path.Combine(itemDir, "BepInEx", "plugins", "BrokenWrite.dll"));
            var summary = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions
                {
                    SkipProcessCheckForTest = true,
                    ItemDecisions = new Dictionary<string, WorkshopItemDecision>
                    {
                        ["430001"] = WorkshopItemDecision.Overwrite
                    }
                });

            Assert.False(summary.Success);
            Assert.True(File.Exists(disabledPath));
            Assert.Equal(PeStubV1, File.ReadAllBytes(disabledPath));
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/BrokenWrite.dll")));
        }

        [Fact]
        public void ExecuteSync_CfgPathWithIsConfigFalse_PreservesExistingCfgAndMarksLedgerAsConfig()
        {
            var cfgPath = WriteGameFile("BepInEx/plugins/Sidecar.cfg", Utf8NoBom.GetBytes("UserValue = keep\n"));
            var itemDir = CreateBepInExDirectoryWorkshopItem("440001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/CfgMod.dll"] = PeStubV1,
                ["BepInEx/plugins/Sidecar.cfg"] = Utf8NoBom.GetBytes("UserValue = default\n")
            });
            Assert.NotNull(itemDir);

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "440001" });
            var cfgPlanned = plan.Items.Single().Files.Single(f => f.TargetRelPath.EndsWith("Sidecar.cfg", StringComparison.OrdinalIgnoreCase));
            cfgPlanned.IsConfig = false; // Simulate a caller/plan failing to mark a .cfg path as IsConfig.

            var summary = WorkshopSyncEngine.ExecuteSync(
                null,
                scan,
                plan,
                new WorkshopSyncOptions
                {
                    SkipProcessCheckForTest = true,
                    ItemDecisions = new Dictionary<string, WorkshopItemDecision>
                    {
                        ["440001"] = WorkshopItemDecision.Overwrite
                    }
                });

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.Equal("UserValue = keep\n", File.ReadAllText(cfgPath, Encoding.UTF8));
            var ledgerCfg = WorkshopLedger.Load(_gameDir).Entries["440001"].Files
                .Single(f => f.RelPath == "BepInEx/plugins/Sidecar.cfg");
            Assert.True(ledgerCfg.IsConfig);
            Assert.True(string.IsNullOrEmpty(ledgerCfg.Sha256));
        }

        [Fact]
        public void ExecuteSync_BasePlusWorkshopPlugin_NeverEmitsHundredPercentOrInstallCompleteMidSync()
        {
            PrepareBasePayload();
            CreateBepInExZipWorkshopItem("450001", "ProgressMod.zip", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/ProgressMod.dll"] = PeStubV1
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: true, new[] { "450001" });
            var events = new List<ProgressEvent>();

            using (var payload = PayloadSource.OpenAuto(null, _payloadDir))
            {
                var summary = WorkshopSyncEngine.ExecuteSync(
                    payload,
                    scan,
                    plan,
                    new WorkshopSyncOptions { SkipProcessCheckForTest = true },
                    events.Add);

                Assert.True(summary.Success, summary.ErrorMessage);
                Assert.True(summary.BaseInstalled);
            }

            Assert.NotEmpty(events);
            Assert.DoesNotContain(events, e => e.Stage == "安装完成");
            Assert.DoesNotContain(events.Take(events.Count - 1), e => e.Percent >= 100);
            Assert.Equal(100, events.Last().Percent);
            Assert.Equal("同步完成", events.Last().Stage);

            var baseEvents = events.Where(e => e.Stage == "部署基座").ToList();
            Assert.NotEmpty(baseEvents);
            Assert.All(baseEvents, e => Assert.InRange(e.Percent, 0, 48));
        }

        [Fact]
        public void ExecuteUninstall_ExternallyModifiedFile_RespectsKeepFileDetachLedgerAndDeleteDecisions()
        {
            var keepPath = WriteGameFile("BepInEx/plugins/TamperedKeep.dll", PeStubV1);
            var defaultKeepPath = WriteGameFile("BepInEx/plugins/TamperedDefault.dll", PeStubV1);
            var deletePath = WriteGameFile("BepInEx/plugins/TamperedDelete.dll", PeStubV1);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["500001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "500001",
                Title = "KeepExplicit",
                InstalledAtUtc = DateTime.UtcNow,
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/TamperedKeep.dll", Sha256 = WorkshopLedger.ComputeFileSha256(keepPath) } }
            };
            ledger.Entries["500002"] = new WorkshopLedgerEntry
            {
                WorkshopId = "500002",
                Title = "KeepDefault",
                InstalledAtUtc = DateTime.UtcNow,
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/TamperedDefault.dll", Sha256 = WorkshopLedger.ComputeFileSha256(defaultKeepPath) } }
            };
            ledger.Entries["500003"] = new WorkshopLedgerEntry
            {
                WorkshopId = "500003",
                Title = "DeleteExplicit",
                InstalledAtUtc = DateTime.UtcNow,
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/TamperedDelete.dll", Sha256 = WorkshopLedger.ComputeFileSha256(deletePath) } }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            // Modify all three on disk AFTER preview to also verify real-time SHA-256 check at execute time.
            var scan = WorkshopScanner.Scan(_gameDir, Array.Empty<string>(), isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewUninstall(scan, new[] { "500001", "500002", "500003" });
            Assert.All(plan.Items, item => Assert.False(item.HasExternallyModifiedFiles));

            File.WriteAllBytes(keepPath, PeStubTampered);
            File.WriteAllBytes(defaultKeepPath, PeStubTampered);
            File.WriteAllBytes(deletePath, PeStubTampered);

            var summary = WorkshopSyncEngine.ExecuteUninstall(
                scan,
                plan,
                new WorkshopUninstallOptions
                {
                    SkipProcessCheckForTest = true,
                    ModifiedDecisions = new Dictionary<string, ModifiedUninstallDecision>
                    {
                        ["500001"] = ModifiedUninstallDecision.KeepFileDetachLedger,
                        ["500003"] = ModifiedUninstallDecision.Delete
                    }
                });

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.Equal(2, summary.DetachedCount);
            Assert.Equal(1, summary.UninstalledCount);
            Assert.True(File.Exists(keepPath));
            Assert.True(File.Exists(defaultKeepPath));
            Assert.False(File.Exists(deletePath));

            var remainingLedger = WorkshopLedger.Load(_gameDir);
            Assert.Empty(remainingLedger.Entries);
        }

        [Fact]
        public void ExecuteUninstall_OrphanCleanup_RemovesOnlyLedgerNonConfigFilesAndPrunesEmptySubdir()
        {
            var orphanDll = WriteGameFile("BepInEx/plugins/OrphanSub/Nested/Orphan.dll", PeStubV1);
            var orphanPatcher = WriteGameFile("BepInEx/patchers/OrphanPatch/Patch.dll", PeStubV1);
            var cfgPath = WriteGameFile("BepInEx/config/orphan.cfg", Utf8NoBom.GetBytes("keep = yes\n"));
            var thirdPartyPath = WriteGameFile("BepInEx/plugins/ThirdParty.dll", PeStubV3);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["600001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "600001",
                Title = "OrphanedItem",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-5),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/OrphanSub/Nested/Orphan.dll", Sha256 = WorkshopLedger.ComputeFileSha256(orphanDll) },
                    new WorkshopLedgerFile { RelPath = "BepInEx/patchers/OrphanPatch/Patch.dll", Sha256 = WorkshopLedger.ComputeFileSha256(orphanPatcher) },
                    new WorkshopLedgerFile { RelPath = "BepInEx/config/orphan.cfg", IsConfig = true }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            var scan = WorkshopScanner.Scan(_gameDir, Array.Empty<string>(), isRunningOverride: _ => false);
            var orphan = Assert.Single(scan.Items);
            Assert.Equal(WorkshopItemStatus.Orphaned, orphan.Status);

            var plan = WorkshopScanner.PreviewUninstall(scan, new[] { "600001" });
            var summary = WorkshopSyncEngine.ExecuteUninstall(
                scan,
                plan,
                new WorkshopUninstallOptions { SkipProcessCheckForTest = true });

            Assert.True(summary.Success, summary.ErrorMessage);
            Assert.Equal(1, summary.UninstalledCount);
            Assert.Equal(0, summary.DetachedCount);
            Assert.False(File.Exists(orphanDll));
            Assert.False(File.Exists(orphanPatcher));
            Assert.False(Directory.Exists(FullGamePath("BepInEx/plugins/OrphanSub")));
            Assert.False(Directory.Exists(FullGamePath("BepInEx/patchers/OrphanPatch")));
            Assert.True(Directory.Exists(FullGamePath("BepInEx/plugins")));
            Assert.True(Directory.Exists(FullGamePath("BepInEx/patchers")));
            Assert.Equal("keep = yes\n", File.ReadAllText(cfgPath, Encoding.UTF8));
            Assert.Equal(PeStubV3, File.ReadAllBytes(thirdPartyPath));
            Assert.Empty(WorkshopLedger.Load(_gameDir).Entries);
        }

        [Fact]
        public void ExecuteSyncAndUninstall_HybridWithCompanionModsFolder_InstallsAndCleansModsSubdirLeavingModsRootIntact()
        {
            CreateBepInExDirectoryWorkshopItem("700001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/HusbandryMod.dll"] = PeStubV1,
                ["Mods/local.survlog.husbandry.model/mod.json"] = Utf8NoBom.GetBytes("{\"id\":\"local.survlog.husbandry.model\"}"),
                ["Mods/local.survlog.husbandry.model/models/sheep.glb"] = new byte[] { 0x67, 0x6C, 0x54, 0x46 },
                ["Install.bat"] = Utf8NoBom.GetBytes("@echo off\r\n")
            });

            var scan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            var item = Assert.Single(scan.Items);
            Assert.Equal(WorkshopItemKind.BepInExDirectory, item.Kind);
            Assert.True(item.HasCompanionOfficialMod);
            Assert.False(item.HasOfficialManifest);

            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "700001" });
            Assert.True(plan.Items.Single().HasCompanionOfficialMod);
            var syncSummary = WorkshopSyncEngine.ExecuteSync(
                null, scan, plan, new WorkshopSyncOptions { SkipProcessCheckForTest = true });

            Assert.True(syncSummary.Success, syncSummary.ErrorMessage);
            Assert.Equal(1, syncSummary.InstalledCount);
            Assert.True(File.Exists(FullGamePath("BepInEx/plugins/HusbandryMod.dll")));
            Assert.True(File.Exists(FullGamePath("Mods/local.survlog.husbandry.model/mod.json")));
            Assert.True(File.Exists(FullGamePath("Mods/local.survlog.husbandry.model/models/sheep.glb")));
            Assert.False(File.Exists(FullGamePath("Install.bat")));

            var uninstallScan = WorkshopScanner.Scan(_gameDir, new[] { _steamLibDir }, isRunningOverride: _ => false);
            Assert.Equal(WorkshopItemStatus.Installed, Assert.Single(uninstallScan.Items).Status);
            var uninstallPlan = WorkshopScanner.PreviewUninstall(uninstallScan, new[] { "700001" });
            var uninstallSummary = WorkshopSyncEngine.ExecuteUninstall(
                uninstallScan, uninstallPlan, new WorkshopUninstallOptions { SkipProcessCheckForTest = true });

            Assert.True(uninstallSummary.Success, uninstallSummary.ErrorMessage);
            Assert.Equal(1, uninstallSummary.UninstalledCount);
            Assert.False(File.Exists(FullGamePath("BepInEx/plugins/HusbandryMod.dll")));
            Assert.False(Directory.Exists(FullGamePath("Mods/local.survlog.husbandry.model")));
            Assert.True(Directory.Exists(FullGamePath("Mods")));
            Assert.Empty(WorkshopLedger.Load(_gameDir).Entries);
        }

        private void PrepareBasePayload()
        {
            var baseZipPath = Path.Combine(_payloadDir, "base", "SurvivalLog.Base.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(baseZipPath));
            using (var fs = new FileStream(baseZipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                AddZipEntry(archive, "winhttp.dll", PeStubV1);
                AddZipEntry(archive, "doorstop_config.ini", Utf8NoBom.GetBytes("enabled=true\n"));
                AddZipEntry(archive, ".doorstop_version", Utf8NoBom.GetBytes("4.0.0"));
                AddZipEntry(archive, "dotnet/coreclr.dll", PeStubV1);
                AddZipEntry(archive, "BepInEx/core/BepInEx.Core.dll", PeStubV1);
                AddZipEntry(archive, "BepInEx/unity-libs/UnityEngine.dll", PeStubV1);
                AddZipEntry(archive, "BepInEx/config/BepInEx.cfg", Utf8NoBom.GetBytes("[Logging.Disk]\nEnabled = default\n"));
            }

            const string catalogJson = @"{
  ""suiteVersion"": ""3.0.0"",
  ""baseVersion"": ""3.0.0"",
  ""gameAppId"": ""4164790"",
  ""douyinUrl"": ""https://example.invalid"",
  ""categories"": [ { ""id"": ""core"", ""title"": ""core"" } ],
  ""items"": [
    {
      ""id"": ""base"",
      ""category"": ""core"",
      ""format"": ""base"",
      ""name"": ""BepInEx 基座"",
      ""version"": ""3.0.0"",
      ""payloadPath"": ""base/SurvivalLog.Base.zip""
    }
  ]
}";
            File.WriteAllText(Path.Combine(_payloadDir, "catalog.json"), catalogJson, Utf8NoBom);
        }

        private string CreateBepInExZipWorkshopItem(string workshopId, string zipName, Dictionary<string, byte[]> entries)
        {
            var itemDir = Path.Combine(_steamLibDir, "steamapps", "workshop", "content", WorkshopScanner.DefaultAppId, workshopId);
            Directory.CreateDirectory(itemDir);
            var zipPath = Path.Combine(itemDir, zipName);
            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var kv in entries)
                {
                    AddZipEntry(archive, kv.Key, kv.Value);
                }
            }
            return itemDir;
        }

        private string CreateBepInExDirectoryWorkshopItem(string workshopId, Dictionary<string, byte[]> relFiles)
        {
            var itemDir = Path.Combine(_steamLibDir, "steamapps", "workshop", "content", WorkshopScanner.DefaultAppId, workshopId);
            foreach (var kv in relFiles)
            {
                var full = Path.Combine(itemDir, kv.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllBytes(full, kv.Value);
            }
            return itemDir;
        }

        private static void AddZipEntry(ZipArchive archive, string name, byte[] bytes)
        {
            var entry = archive.CreateEntry(name);
            using (var stream = entry.Open())
            {
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        private string WriteGameFile(string relPath, byte[] bytes)
        {
            var full = FullGamePath(relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, bytes);
            return full;
        }

        private string FullGamePath(string relPath) =>
            Path.Combine(_gameDir, relPath.Replace('/', Path.DirectorySeparatorChar));

        private static void ClearAllReadOnly(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                var attrs = File.GetAttributes(file);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }
            }
        }
    }
}
