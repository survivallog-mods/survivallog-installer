using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using SurvivalLog.Installer.Core.Scan;
using SurvivalLog.Installer.Core.Workshop;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class WorkshopScannerTests : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly byte[] PeStub = { 0x4D, 0x5A, 0x90, 0x00 };

        private readonly string _tempDir;
        private readonly string _gameDir;

        public WorkshopScannerTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.WorkshopScannerTests." + Guid.NewGuid().ToString("N"));
            _gameDir = Path.Combine(_tempDir, "Survival Log");
            Directory.CreateDirectory(_gameDir);
            File.WriteAllBytes(Path.Combine(_gameDir, "SurvivalLog.exe"), PeStub);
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
        public void Ledger_LoadCorruptJson_ReturnsEmptyDocumentWithWarning()
        {
            var ledgerPath = Path.Combine(_gameDir, WorkshopLedger.LedgerRelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(ledgerPath));

            foreach (var badPayload in new[] { "{ truncated json", "[\"not\", \"an\", \"object\"]", "null", "12345" })
            {
                File.WriteAllText(ledgerPath, badPayload, Utf8NoBom);
                var warnings = new List<string>();

                var doc = WorkshopLedger.Load(_gameDir, warnings);

                Assert.NotNull(doc);
                Assert.Equal(1, doc.SchemaVersion);
                Assert.NotNull(doc.Entries);
                Assert.Empty(doc.Entries);
                Assert.NotEmpty(warnings);
            }

            File.Delete(ledgerPath);
            var missingWarnings = new List<string>();
            var emptyDoc = WorkshopLedger.Load(_gameDir, missingWarnings);
            Assert.Equal(1, emptyDoc.SchemaVersion);
            Assert.Empty(emptyDoc.Entries);
            Assert.Empty(missingWarnings);
        }

        [Fact]
        public void Scan_MultiLibraryDuplicateWorkshopId_PrefersLibraryWithAcfEntry()
        {
            var libA = Path.Combine(_tempDir, "SteamLibA");
            var libB = Path.Combine(_tempDir, "SteamLibB");
            var itemA = CreateLooseDllWorkshopItem(libA, "100001", "ModA.dll", new byte[] { 0x4D, 0x5A, 0x01, 0x00 });
            var itemB = CreateLooseDllWorkshopItem(libB, "100001", "ModB.dll", new byte[] { 0x4D, 0x5A, 0x02, 0x00 });

            // Make libA appear newer on disk, but only libB has the ACF entry.
            Directory.SetLastWriteTimeUtc(itemB, DateTime.UtcNow.AddHours(-2));
            Directory.SetLastWriteTimeUtc(itemA, DateTime.UtcNow);
            WriteAcf(libB, new Dictionary<string, (string manifest, long timeUpdated, long size)>
            {
                ["100001"] = ("555666", 1735000100L, 4)
            });

            var result = WorkshopScanner.Scan(_gameDir, new[] { libA, libB }, isRunningOverride: _ => false);

            Assert.Single(result.Items);
            var item = result.Items[0];
            Assert.Equal("100001", item.WorkshopId);
            Assert.Equal(Path.GetFullPath(itemB), Path.GetFullPath(item.ItemDir));
            Assert.Equal("555666", item.AcfManifest);
            Assert.Equal(1735000100L, item.AcfTimeUpdated);
            Assert.Contains(item.Files, f => f.TargetRelPath == "BepInEx/plugins/ModB.dll");
        }

        [Fact]
        public void Scan_UpdateDetection_UsesAcfStampWhenPresentAndFallsBackToFingerprint()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            var acfItemDir = CreateLooseDllWorkshopItem(lib, "200001", "AcfMod.dll", new byte[] { 0x4D, 0x5A, 0x10, 0x00 });
            var fpItemDir = CreateLooseDllWorkshopItem(lib, "200002", "FpMod.dll", new byte[] { 0x4D, 0x5A, 0x20, 0x00 });

            WriteAcf(lib, new Dictionary<string, (string manifest, long timeUpdated, long size)>
            {
                ["200001"] = ("111", 1735000001L, 4)
            });

            var acfDest = WriteGameFile(@"BepInEx\plugins\AcfMod.dll", new byte[] { 0x4D, 0x5A, 0x10, 0x00 });
            var fpDest = WriteGameFile(@"BepInEx\plugins\FpMod.dll", new byte[] { 0x4D, 0x5A, 0x20, 0x00 });

            var acfFp = WorkshopLedger.ComputeDirectoryContentFingerprint(acfItemDir);
            var fpFp = WorkshopLedger.ComputeDirectoryContentFingerprint(fpItemDir);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["200001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "200001",
                Title = "AcfMod",
                AcfManifest = "111",
                AcfTimeUpdated = 1735000001L,
                ContentFingerprint = "different_fp_ignored_when_acf_present",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-1),
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/AcfMod.dll", Sha256 = WorkshopLedger.ComputeFileSha256(acfDest), IsConfig = false } }
            };
            ledger.Entries["200002"] = new WorkshopLedgerEntry
            {
                WorkshopId = "200002",
                Title = "FpMod",
                AcfManifest = string.Empty,
                AcfTimeUpdated = 0,
                ContentFingerprint = fpFp,
                InstalledAtUtc = DateTime.UtcNow.AddDays(-1),
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/FpMod.dll", Sha256 = WorkshopLedger.ComputeFileSha256(fpDest), IsConfig = false } }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            // Both unchanged -> Installed (even though acfFp differs from ledger ContentFingerprint).
            Assert.NotEqual(acfFp, ledger.Entries["200001"].ContentFingerprint);
            var scan1 = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);
            Assert.Equal(WorkshopItemStatus.Installed, scan1.Items.Single(i => i.WorkshopId == "200001").Status);
            Assert.Equal(WorkshopItemStatus.Installed, scan1.Items.Single(i => i.WorkshopId == "200002").Status);

            // Update ACF stamp on 200001 and modify file length on 200002.
            WriteAcf(lib, new Dictionary<string, (string manifest, long timeUpdated, long size)>
            {
                ["200001"] = ("222", 1735000002L, 4)
            });
            File.WriteAllBytes(Path.Combine(fpItemDir, "FpMod.dll"), new byte[] { 0x4D, 0x5A, 0x20, 0x00, 0xFF });

            var scan2 = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);
            Assert.Equal(WorkshopItemStatus.UpdateAvailable, scan2.Items.Single(i => i.WorkshopId == "200001").Status);
            Assert.Equal(WorkshopItemStatus.UpdateAvailable, scan2.Items.Single(i => i.WorkshopId == "200002").Status);
        }

        [Fact]
        public void Scan_UnsubscribedItemWithRemainingFile_MarkedOrphaned_AndAutoHiddenWhenFilesGone()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            Directory.CreateDirectory(Path.Combine(lib, "steamapps", "workshop", "content", WorkshopScanner.DefaultAppId));

            var remainingFile = WriteGameFile(@"BepInEx\plugins\Leftover.dll.disabled", PeStub);
            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["300001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "300001",
                Title = "Orphan Mod",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-2),
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Leftover.dll", Sha256 = WorkshopLedger.ComputeFileSha256(remainingFile), IsConfig = false } }
            };
            ledger.Entries["300002"] = new WorkshopLedgerEntry
            {
                WorkshopId = "300002",
                Title = "Gone Mod",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-3),
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/AlreadyDeleted.dll", Sha256 = "abcd", IsConfig = false } }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            var scan = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);

            var orphan = Assert.Single(scan.Items);
            Assert.Equal("300001", orphan.WorkshopId);
            Assert.Equal(WorkshopItemKind.Orphaned, orphan.Kind);
            Assert.Equal(WorkshopItemStatus.Orphaned, orphan.Status);
            Assert.Equal("Orphan Mod", orphan.Title);
            Assert.Contains("BepInEx/plugins/Leftover.dll", orphan.LedgerFiles);
        }

        [Fact]
        public void Scan_MissingAllLedgerFiles_RevertsToNotInstalled_PartialMissingMarksUpdateAvailable()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            CreateLooseDllWorkshopItem(lib, "400001", "AllGone.dll", PeStub);
            var partialDir = CreateLooseDllWorkshopItem(lib, "400002", "PartA.dll", PeStub);
            File.WriteAllBytes(Path.Combine(partialDir, "PartB.dll"), PeStub);

            var partADest = WriteGameFile(@"BepInEx\plugins\PartA.dll", PeStub);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["400001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "400001",
                Title = "AllGone",
                ContentFingerprint = WorkshopLedger.ComputeDirectoryContentFingerprint(Path.Combine(lib, "steamapps", "workshop", "content", WorkshopScanner.DefaultAppId, "400001")),
                InstalledAtUtc = DateTime.UtcNow,
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/AllGone.dll", Sha256 = "deadbeef", IsConfig = false } }
            };
            ledger.Entries["400002"] = new WorkshopLedgerEntry
            {
                WorkshopId = "400002",
                Title = "Partial",
                ContentFingerprint = WorkshopLedger.ComputeDirectoryContentFingerprint(partialDir),
                InstalledAtUtc = DateTime.UtcNow,
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/PartA.dll", Sha256 = WorkshopLedger.ComputeFileSha256(partADest), IsConfig = false },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/PartB.dll", Sha256 = WorkshopLedger.ComputeFileSha256(partADest), IsConfig = false }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            var scan = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);

            Assert.Equal(WorkshopItemStatus.NotInstalled, scan.Items.Single(i => i.WorkshopId == "400001").Status);
            Assert.Equal(WorkshopItemStatus.UpdateAvailable, scan.Items.Single(i => i.WorkshopId == "400002").Status);
        }

        [Fact]
        public void PreviewSync_DetectsSamePathAndDisabledAndDuplicateDllElsewhereAndIntraBatchCollisions()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            // 500001 targets: Same.dll (active exists untracked), Off.dll (disabled exists untracked), Dup.dll (active exists in Sub/), DupOff.dll (disabled exists in Sub2/)
            var d1 = CreateBepInExWorkshopItem(lib, "500001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/Same.dll"] = PeStub,
                ["BepInEx/plugins/Off.dll"] = PeStub,
                ["BepInEx/plugins/Dup.dll"] = PeStub,
                ["BepInEx/plugins/DupOff.dll"] = PeStub,
                ["BepInEx/plugins/SubA/Shared.dll"] = PeStub,
                ["BepInEx/plugins/ExactShared.dll"] = PeStub
            });
            Assert.NotNull(d1);

            // 500002 collides intra-batch on Shared.dll (different subfolder) and ExactShared.dll (same path)
            CreateBepInExWorkshopItem(lib, "500002", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/SubB/Shared.dll"] = PeStub,
                ["BepInEx/plugins/ExactShared.dll"] = PeStub
            });

            WriteGameFile(@"BepInEx\plugins\Same.dll", PeStub);
            WriteGameFile(@"BepInEx\plugins\Off.dll.disabled", PeStub);
            WriteGameFile(@"BepInEx\plugins\Sub\Dup.dll", PeStub);
            WriteGameFile(@"BepInEx\plugins\Sub2\DupOff.dll.disabled", PeStub);

            var scan = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: false, new[] { "500001", "500002" });

            Assert.True(plan.HasMissingBaseRisk);
            Assert.False(plan.BaseAlreadyInstalled);
            Assert.False(plan.HasPatcherRisk);

            var item1 = plan.Items.Single(i => i.WorkshopId == "500001");
            Assert.Contains(item1.Conflicts, c => c.Kind == WorkshopConflictKind.SamePathExisting && c.TargetRelPath == "BepInEx/plugins/Same.dll");
            Assert.Contains(item1.Conflicts, c => c.Kind == WorkshopConflictKind.SamePathDisabled && c.TargetRelPath == "BepInEx/plugins/Off.dll" && c.ExistingRelPath == "BepInEx/plugins/Off.dll.disabled");
            Assert.Contains(item1.Conflicts, c => c.Kind == WorkshopConflictKind.DuplicateDllElsewhere && c.TargetRelPath == "BepInEx/plugins/Dup.dll" && c.ExistingRelPath == "BepInEx/plugins/Sub/Dup.dll");
            Assert.Contains(item1.Conflicts, c => c.Kind == WorkshopConflictKind.DuplicateDllDisabledElsewhere && c.TargetRelPath == "BepInEx/plugins/DupOff.dll" && c.ExistingRelPath == "BepInEx/plugins/Sub2/DupOff.dll.disabled");

            Assert.Contains(plan.IntraBatchCollisions, col =>
                col.WorkshopIds.Contains("500001") && col.WorkshopIds.Contains("500002")
                && col.CollisionKey.IndexOf("ExactShared.dll", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.Contains(plan.IntraBatchCollisions, col =>
                col.WorkshopIds.Contains("500001") && col.WorkshopIds.Contains("500002")
                && col.CollisionKey.IndexOf("Shared.dll", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.Equal(2, plan.IntraBatchCollisions.Count);
        }

        [Fact]
        public void PreviewSync_ExternallyModifiedLedgerFileOnUpdate_FlagsConflict()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            CreateBepInExWorkshopItem(lib, "600001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/Keep.dll"] = new byte[] { 0x4D, 0x5A, 0x01, 0x01 }
            });

            var origBytes = new byte[] { 0x4D, 0x5A, 0x00, 0x00 };
            var modifiedBytes = new byte[] { 0x4D, 0x5A, 0x99, 0x99 };
            var keepPath = WriteGameFile(@"BepInEx\plugins\Keep.dll", origBytes);
            var oldOnlyPath = WriteGameFile(@"BepInEx\plugins\OldRemoved.dll", origBytes);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["600001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "600001",
                Title = "Mod600",
                InstalledAtUtc = DateTime.UtcNow.AddDays(-1),
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Keep.dll", Sha256 = WorkshopLedger.ComputeFileSha256(keepPath), IsConfig = false },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/OldRemoved.dll", Sha256 = WorkshopLedger.ComputeFileSha256(oldOnlyPath), IsConfig = false }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            // Externally modify both files after ledger was recorded.
            File.WriteAllBytes(keepPath, modifiedBytes);
            File.WriteAllBytes(oldOnlyPath, modifiedBytes);

            var scan = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewSync(scan, includeBase: true, new[] { "600001" });

            var itemPlan = Assert.Single(plan.Items);
            Assert.True(itemPlan.IsUpdate);
            Assert.Contains(itemPlan.Conflicts, c =>
                c.Kind == WorkshopConflictKind.ExternallyModifiedOnUpdate && c.TargetRelPath == "BepInEx/plugins/Keep.dll");
            Assert.Contains(itemPlan.Conflicts, c =>
                c.Kind == WorkshopConflictKind.ExternallyModifiedOnUpdate && c.TargetRelPath == "BepInEx/plugins/OldRemoved.dll");
        }

        [Fact]
        public void PreviewUninstall_ChecksSha256_FlagsExternallyModifiedWithoutTouchingConfig()
        {
            var cleanBytes = new byte[] { 0x4D, 0x5A, 0x11, 0x22 };
            var tamperedBytes = new byte[] { 0x4D, 0x5A, 0xAA, 0xBB };
            var cleanPath = WriteGameFile(@"BepInEx\plugins\Clean.dll", cleanBytes);
            var tamperedPath = WriteGameFile(@"BepInEx\plugins\Tampered.dll.disabled", cleanBytes);
            var cfgPath = WriteGameFile(@"BepInEx\config\Mod700.cfg", Utf8NoBom.GetBytes("key = uservalue"));

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["700001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "700001",
                Title = "Mod700",
                InstalledAtUtc = DateTime.UtcNow,
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Clean.dll", Sha256 = WorkshopLedger.ComputeFileSha256(cleanPath), IsConfig = false },
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Tampered.dll", Sha256 = WorkshopLedger.ComputeFileSha256(tamperedPath), IsConfig = false },
                    new WorkshopLedgerFile { RelPath = "BepInEx/config/Mod700.cfg", Sha256 = WorkshopLedger.ComputeFileSha256(cfgPath), IsConfig = true }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            File.WriteAllBytes(tamperedPath, tamperedBytes);
            var cfgBefore = File.ReadAllText(cfgPath, Encoding.UTF8);

            var scan = WorkshopScanner.Scan(_gameDir, Array.Empty<string>(), isRunningOverride: _ => false);
            var plan = WorkshopScanner.PreviewUninstall(scan, new[] { "700001" });

            var item = Assert.Single(plan.Items);
            Assert.Equal("700001", item.WorkshopId);
            Assert.True(item.IsOrphaned);
            Assert.True(item.HasExternallyModifiedFiles);
            Assert.Equal(2, item.Files.Count);
            Assert.DoesNotContain(item.Files, f => f.RelPath.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase));

            var cleanCheck = item.Files.Single(f => f.RelPath == "BepInEx/plugins/Clean.dll");
            Assert.True(cleanCheck.ExistsOnDisk);
            Assert.False(cleanCheck.IsDisabledCopy);
            Assert.False(cleanCheck.IsExternallyModified);
            Assert.Equal(cleanCheck.ExpectedSha256, cleanCheck.ActualSha256);

            var tamperedCheck = item.Files.Single(f => f.RelPath == "BepInEx/plugins/Tampered.dll");
            Assert.True(tamperedCheck.ExistsOnDisk);
            Assert.True(tamperedCheck.IsDisabledCopy);
            Assert.True(tamperedCheck.IsExternallyModified);
            Assert.NotEqual(tamperedCheck.ExpectedSha256, tamperedCheck.ActualSha256);

            Assert.Equal(cfgBefore, File.ReadAllText(cfgPath, Encoding.UTF8));
        }

        [Fact]
        public void PreviewUninstall_AndPreviewSync_DetectModifiedDisabledCopyWhenActiveCopyMatchesLedger()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            CreateBepInExWorkshopItem(lib, "710001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/Foo.dll"] = new byte[] { 0x4D, 0x5A, 0x02, 0x02 }
            });
            var origBytes = new byte[] { 0x4D, 0x5A, 0x11, 0x11 };
            var tamperedBytes = new byte[] { 0x4D, 0x5A, 0xEE, 0xEE };
            var activePath = WriteGameFile(@"BepInEx\plugins\Foo.dll", origBytes);
            var disabledPath = WriteGameFile(@"BepInEx\plugins\Foo.dll.disabled", tamperedBytes);
            var expectedSha = WorkshopLedger.ComputeFileSha256(activePath);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["710001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "710001", Title = "DualCopyMod", InstalledAtUtc = DateTime.UtcNow,
                Files = { new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Foo.dll", Sha256 = expectedSha, IsConfig = false } }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            var scan = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);
            var uninstallItem = Assert.Single(WorkshopScanner.PreviewUninstall(scan, new[] { "710001" }).Items);
            Assert.True(uninstallItem.HasExternallyModifiedFiles);
            var fileCheck = Assert.Single(uninstallItem.Files);
            Assert.True(fileCheck.IsExternallyModified);
            Assert.True(fileCheck.IsDisabledCopy);
            Assert.Equal(WorkshopLedger.ComputeFileSha256(disabledPath), fileCheck.ActualSha256);

            var syncItem = Assert.Single(WorkshopScanner.PreviewSync(scan, includeBase: true, new[] { "710001" }).Items);
            Assert.Contains(syncItem.Conflicts, c =>
                c.Kind == WorkshopConflictKind.ExternallyModifiedOnUpdate
                && c.TargetRelPath == "BepInEx/plugins/Foo.dll"
                && c.ExistingRelPath == "BepInEx/plugins/Foo.dll.disabled");
        }

        [Fact]
        public void PreviewUninstall_AndPreviewSync_ExcludeNonRemovableNonCfgUnderConfig()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            CreateBepInExWorkshopItem(lib, "720001", new Dictionary<string, byte[]>
            {
                ["BepInEx/plugins/Real.dll"] = PeStub
            });
            var dllPath = WriteGameFile(@"BepInEx\plugins\Real.dll", PeStub);
            var jsonPath = WriteGameFile(@"BepInEx\config\MyMod.json", Utf8NoBom.GetBytes("{\"v\":1}"));
            var jsonSha = WorkshopLedger.ComputeFileSha256(jsonPath);
            File.WriteAllText(jsonPath, "{\"v\":2}", Utf8NoBom);

            var ledger = new WorkshopLedgerDocument();
            ledger.Entries["720001"] = new WorkshopLedgerEntry
            {
                WorkshopId = "720001", Title = "ConfigJsonMod", InstalledAtUtc = DateTime.UtcNow,
                Files =
                {
                    new WorkshopLedgerFile { RelPath = "BepInEx/plugins/Real.dll", Sha256 = WorkshopLedger.ComputeFileSha256(dllPath), IsConfig = false },
                    new WorkshopLedgerFile { RelPath = "BepInEx/config/MyMod.json", Sha256 = jsonSha, IsConfig = false }
                }
            };
            WorkshopLedger.Save(_gameDir, ledger);

            var scan = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);
            var uninstallItem = Assert.Single(WorkshopScanner.PreviewUninstall(scan, new[] { "720001" }).Items);
            Assert.False(uninstallItem.HasExternallyModifiedFiles);
            Assert.Single(uninstallItem.Files, f => f.RelPath == "BepInEx/plugins/Real.dll");
            Assert.DoesNotContain(uninstallItem.Files, f => f.RelPath == "BepInEx/config/MyMod.json");

            var syncItem = Assert.Single(WorkshopScanner.PreviewSync(scan, includeBase: true, new[] { "720001" }).Items);
            Assert.DoesNotContain(syncItem.Conflicts, c =>
                c.Kind == WorkshopConflictKind.ExternallyModifiedOnUpdate && c.TargetRelPath == "BepInEx/config/MyMod.json");
        }

        [Fact]
        public void ComputeDirectoryContentFingerprint_AndScan_TolerateUnreadableSubdirectory()
        {
            var lib = Path.Combine(_tempDir, "SteamLib");
            CreateLooseDllWorkshopItem(lib, "800001", "Healthy.dll", PeStub);
            var itemDir = CreateLooseDllWorkshopItem(lib, "800002", "Readable.dll", PeStub);

            var baselineFp = WorkshopLedger.ComputeDirectoryContentFingerprint(itemDir);
            Assert.Equal(16, baselineFp.Length);

            var lockedDir = Path.Combine(itemDir, "Locked");
            Directory.CreateDirectory(lockedDir);
            File.WriteAllBytes(Path.Combine(lockedDir, "Secret.dll"), PeStub);

            var currentUser = WindowsIdentity.GetCurrent().User;
            var denyRule = new FileSystemAccessRule(
                currentUser,
                FileSystemRights.ListDirectory | FileSystemRights.ReadData,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Deny);

            var security = Directory.GetAccessControl(lockedDir);
            security.AddAccessRule(denyRule);
            Directory.SetAccessControl(lockedDir, security);

            try
            {
                var fpWarnings = new List<string>();
                var actualFp = WorkshopLedger.ComputeDirectoryContentFingerprint(itemDir, fpWarnings);
                Assert.Equal(baselineFp, actualFp);
                Assert.NotEmpty(fpWarnings);

                var scan = WorkshopScanner.Scan(_gameDir, new[] { lib }, isRunningOverride: _ => false);
                Assert.NotEmpty(scan.Warnings);
                Assert.Equal(2, scan.Items.Count);
                Assert.Contains(scan.Items, i => i.WorkshopId == "800001");
                Assert.Equal(baselineFp, scan.Items.Single(i => i.WorkshopId == "800002").ContentFingerprint);
            }
            finally
            {
                var restore = Directory.GetAccessControl(lockedDir);
                restore.RemoveAccessRule(denyRule);
                Directory.SetAccessControl(lockedDir, restore);
            }
        }

        private string CreateLooseDllWorkshopItem(string steamLib, string workshopId, string dllName, byte[] content)
        {
            var itemDir = Path.Combine(steamLib, "steamapps", "workshop", "content", WorkshopScanner.DefaultAppId, workshopId);
            Directory.CreateDirectory(itemDir);
            File.WriteAllBytes(Path.Combine(itemDir, dllName), content);
            return itemDir;
        }

        private string CreateBepInExWorkshopItem(string steamLib, string workshopId, Dictionary<string, byte[]> relFiles)
        {
            var itemDir = Path.Combine(steamLib, "steamapps", "workshop", "content", WorkshopScanner.DefaultAppId, workshopId);
            foreach (var kv in relFiles)
            {
                var full = Path.Combine(itemDir, kv.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllBytes(full, kv.Value);
            }
            return itemDir;
        }

        private string WriteGameFile(string relPath, byte[] bytes)
        {
            var full = Path.Combine(_gameDir, relPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, bytes);
            return full;
        }

        private static void WriteAcf(string steamLib, Dictionary<string, (string manifest, long timeUpdated, long size)> items)
        {
            var workshopDir = Path.Combine(steamLib, "steamapps", "workshop");
            Directory.CreateDirectory(workshopDir);
            var sb = new StringBuilder();
            sb.AppendLine("\"AppWorkshop\"");
            sb.AppendLine("{");
            sb.AppendLine("    \"WorkshopItemsInstalled\"");
            sb.AppendLine("    {");
            foreach (var kv in items)
            {
                sb.AppendLine($"        \"{kv.Key}\"");
                sb.AppendLine("        {");
                sb.AppendLine($"            \"manifest\" \"{kv.Value.manifest}\"");
                sb.AppendLine($"            \"timeupdated\" \"{kv.Value.timeUpdated}\"");
                sb.AppendLine($"            \"size\" \"{kv.Value.size}\"");
                sb.AppendLine("        }");
            }
            sb.AppendLine("    }");
            sb.AppendLine("}");
            File.WriteAllText(Path.Combine(workshopDir, $"appworkshop_{WorkshopScanner.DefaultAppId}.acf"), sb.ToString(), Utf8NoBom);
        }
    }
}
