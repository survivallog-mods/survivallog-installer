using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Scan;
using SurvivalLog.Installer.Core.Steam;

namespace SurvivalLog.Installer.Core.Workshop
{
    public static class WorkshopScanner
    {
        public const string DefaultAppId = "4164790";
        private const string PluginsPrefix = "BepInEx/plugins/";
        private const string DisabledSuffix = ".disabled";

        private sealed class DiscoveredCandidate
        {
            public string WorkshopId, ItemDir;
            public AcfWorkshopItem AcfItem;
            public DateTime LastWriteUtc;
        }

        private sealed class ExistingPluginDll
        {
            public string RelPath, BaseRelPath;
            public bool IsDisabled;
        }

        public static WorkshopScanResult Scan(
            string gameDir, IEnumerable<string> steamLibraries, string appId = DefaultAppId,
            Func<string, bool> isRunningOverride = null, IEnumerable<string> extraWorkshopAppDirs = null)
        {
            var baseScan = LocalScanner.ScanBaseOnly(gameDir, isRunningOverride);
            var result = new WorkshopScanResult
            {
                GameDir = baseScan.GameDir, ValidGameDir = baseScan.ValidGameDir, GameRunning = baseScan.GameRunning,
                BaseState = baseScan.BaseState, BaseVersion = baseScan.BaseVersion,
                BaseMissingParts = baseScan.BaseMissingParts ?? new List<string>(),
                WorkshopAppDirs = CollectAllWorkshopAppDirs(baseScan.GameDir, steamLibraries, appId, extraWorkshopAppDirs)
            };

            var candidates = DiscoverWorkshopCandidates(result.WorkshopAppDirs, result.Warnings);
            var ledger = WorkshopLedger.Load(baseScan.GameDir, result.Warnings);
            var discoveredIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var candidate in candidates.Values)
            {
                discoveredIds.Add(candidate.WorkshopId);
                result.Items.Add(BuildDiscoveredItem(baseScan.GameDir, candidate, ledger, result.Warnings));
            }

            AppendOrphanedItems(baseScan.GameDir, ledger, discoveredIds, result.Items);
            result.Items.Sort((a, b) => string.CompareOrdinal(a.WorkshopId, b.WorkshopId));
            return result;
        }

        public static WorkshopSyncPlan PreviewSync(WorkshopScanResult scan, bool includeBase, IEnumerable<string> workshopIds)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            var requested = ToCaseInsensitiveSet(workshopIds);
            var selectedItems = (scan.Items ?? new List<WorkshopItemInfo>())
                .Where(i => i != null && IsDeployable(i.Kind) && requested.Contains(i.WorkshopId)).ToList();
            var plan = new WorkshopSyncPlan
            {
                IncludeBase = includeBase, BaseAlreadyInstalled = scan.BaseState == BaseInstallState.Installed,
                HasMissingBaseRisk = scan.BaseState != BaseInstallState.Installed && !includeBase && selectedItems.Count > 0,
                HasPatcherRisk = selectedItems.Any(i => i.HasPatchers)
            };
            var ledger = WorkshopLedger.Load(scan.GameDir);
            var ownerByRelPath = BuildOwnerMap(ledger);
            var existingPluginDlls = IndexExistingPluginDlls(scan.GameDir);
            foreach (var item in selectedItems)
                plan.Items.Add(BuildSyncItemPlan(scan.GameDir, item, ledger, ownerByRelPath, existingPluginDlls));
            plan.IntraBatchCollisions = DetectIntraBatchCollisions(selectedItems);
            return plan;
        }

        public static WorkshopUninstallPlan PreviewUninstall(WorkshopScanResult scan, IEnumerable<string> workshopIds)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            var plan = new WorkshopUninstallPlan();
            var ledger = WorkshopLedger.Load(scan.GameDir);
            var itemsById = new Dictionary<string, WorkshopItemInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in scan.Items ?? Enumerable.Empty<WorkshopItemInfo>())
                if (item != null && !string.IsNullOrWhiteSpace(item.WorkshopId)) itemsById[item.WorkshopId] = item;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawId in workshopIds ?? Enumerable.Empty<string>())
            {
                var id = rawId?.Trim();
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id) || !ledger.Entries.TryGetValue(id, out var entry)) continue;
                itemsById.TryGetValue(entry.WorkshopId, out var scanItem);
                var itemPlan = new WorkshopUninstallItemPlan
                {
                    WorkshopId = entry.WorkshopId,
                    Title = !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title : (scanItem?.Title ?? entry.WorkshopId),
                    IsOrphaned = scanItem == null || scanItem.Kind == WorkshopItemKind.Orphaned
                };
                foreach (var file in GetNonConfigLedgerFiles(entry))
                {
                    var rel = WorkshopLedger.NormalizeRelPath(file.RelPath);
                    var dest = ResolveGameRelPath(scan.GameDir, rel);
                    var activeExists = dest != null && File.Exists(dest);
                    var disabledExists = !activeExists && dest != null && File.Exists(dest + DisabledSuffix);
                    var exists = activeExists || disabledExists;
                    var actualSha = exists ? WorkshopLedger.ComputeFileSha256(activeExists ? dest : dest + DisabledSuffix) : null;
                    var isModified = exists && !string.IsNullOrEmpty(file.Sha256)
                        && !string.Equals(actualSha, file.Sha256, StringComparison.OrdinalIgnoreCase);
                    itemPlan.Files.Add(new WorkshopUninstallFileCheck
                    {
                        RelPath = rel, ExistsOnDisk = exists, ExpectedSha256 = file.Sha256,
                        ActualSha256 = actualSha, IsExternallyModified = isModified, IsDisabledCopy = disabledExists
                    });
                }
                itemPlan.HasExternallyModifiedFiles = itemPlan.Files.Any(f => f.IsExternallyModified);
                plan.Items.Add(itemPlan);
            }
            return plan;
        }

        private static List<string> CollectAllWorkshopAppDirs(
            string gameDir, IEnumerable<string> steamLibraries, string appId, IEnumerable<string> extraWorkshopAppDirs)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in SteamLocator.CollectWorkshopAppDirs(gameDir, steamLibraries, appId))
                if (seen.Add(dir)) result.Add(dir);
            foreach (var extra in extraWorkshopAppDirs ?? Enumerable.Empty<string>())
                if (SteamLocator.TryNormalizePath(extra, out var normalized) && seen.Add(normalized) && Directory.Exists(normalized))
                    result.Add(normalized);
            return result;
        }

        private static Dictionary<string, DiscoveredCandidate> DiscoverWorkshopCandidates(
            IReadOnlyList<string> workshopAppDirs, IList<string> warnings)
        {
            var chosen = new Dictionary<string, DiscoveredCandidate>(StringComparer.OrdinalIgnoreCase);
            foreach (var appDir in workshopAppDirs)
            {
                var acfMap = AcfParser.TryReadFromWorkshopContentDir(appDir, warnings);
                foreach (var itemDir in EnumerateDirectoriesSafe(appDir, warnings))
                {
                    var folderName = Path.GetFileName(itemDir);
                    if (!IsNumericId(folderName)) continue;
                    acfMap.TryGetValue(folderName, out var acfItem);
                    var candidate = new DiscoveredCandidate
                    {
                        WorkshopId = folderName, ItemDir = itemDir, AcfItem = acfItem,
                        LastWriteUtc = GetLastWriteTimeUtcSafe(itemDir)
                    };
                    if (!chosen.TryGetValue(folderName, out var existing) ||
                        ((candidate.AcfItem != null) != (existing.AcfItem != null)
                            ? candidate.AcfItem != null
                            : candidate.LastWriteUtc > existing.LastWriteUtc))
                        chosen[folderName] = candidate;
                }
            }
            return chosen;
        }

        private static WorkshopItemInfo BuildDiscoveredItem(
            string gameDir, DiscoveredCandidate candidate, WorkshopLedgerDocument ledger, IList<string> warnings)
        {
            var cls = WorkshopArchiveClassifier.Classify(candidate.ItemDir, candidate.WorkshopId, warnings);
            var item = new WorkshopItemInfo
            {
                WorkshopId = candidate.WorkshopId, ItemDir = candidate.ItemDir,
                Kind = cls.Kind, UnsupportedReason = cls.UnsupportedReason, UnsupportedMessage = cls.UnsupportedMessage,
                FallbackTitle = cls.FallbackTitle, Title = cls.FallbackTitle, ReadmeText = cls.ReadmeText,
                TotalSizeBytes = cls.TotalSizeBytes, AcfManifest = candidate.AcfItem?.Manifest,
                AcfTimeUpdated = candidate.AcfItem?.TimeUpdated ?? 0,
                ContentFingerprint = WorkshopLedger.ComputeDirectoryContentFingerprint(candidate.ItemDir, warnings),
                HasPatchers = cls.HasPatchers,
                Files = cls.Files ?? new List<PlannedFileEntry>(),
                StrippedBaseFiles = cls.StrippedBaseFiles ?? new List<string>(),
                IgnoredFiles = cls.IgnoredFiles ?? new List<string>()
            };

            item.Status = DeriveItemStatus(gameDir, item, ledger);
            return item;
        }

        private static WorkshopItemStatus DeriveItemStatus(string gameDir, WorkshopItemInfo item, WorkshopLedgerDocument ledger)
        {
            if (item.Kind == WorkshopItemKind.OfficialNative) return WorkshopItemStatus.Official;
            if (item.Kind == WorkshopItemKind.Unsupported) return WorkshopItemStatus.Unsupported;
            if (!ledger.Entries.TryGetValue(item.WorkshopId, out var entry)) return WorkshopItemStatus.NotInstalled;

            var nonConfigFiles = GetNonConfigLedgerFiles(entry);
            item.InstalledAtUtc = entry.InstalledAtUtc;
            item.LedgerFiles = nonConfigFiles.Select(f => WorkshopLedger.NormalizeRelPath(f.RelPath)).ToList();

            var presentActive = 0;
            var presentDisabled = 0;
            foreach (var file in nonConfigFiles)
            {
                var dest = ResolveGameRelPath(gameDir, file.RelPath);
                if (dest != null && File.Exists(dest)) presentActive++;
                else if (dest != null && File.Exists(dest + DisabledSuffix)) presentDisabled++;
            }

            if (nonConfigFiles.Count == 0 || presentActive + presentDisabled == 0) return WorkshopItemStatus.NotInstalled;
            if (presentActive + presentDisabled < nonConfigFiles.Count) return WorkshopItemStatus.UpdateAvailable;

            item.HasDisabledNotice = presentDisabled > 0;
            return HasWorkshopContentChanged(item, entry) ? WorkshopItemStatus.UpdateAvailable : WorkshopItemStatus.Installed;
        }

        private static bool HasWorkshopContentChanged(WorkshopItemInfo item, WorkshopLedgerEntry entry)
        {
            var currentHasAcf = !string.IsNullOrEmpty(item.AcfManifest) || item.AcfTimeUpdated > 0;
            var ledgerHasAcf = !string.IsNullOrEmpty(entry.AcfManifest) || entry.AcfTimeUpdated > 0;
            if (currentHasAcf && ledgerHasAcf)
                return !string.Equals(item.AcfManifest ?? string.Empty, entry.AcfManifest ?? string.Empty, StringComparison.Ordinal)
                    || item.AcfTimeUpdated != entry.AcfTimeUpdated;

            return !string.Equals(item.ContentFingerprint ?? string.Empty, entry.ContentFingerprint ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        private static void AppendOrphanedItems(
            string gameDir, WorkshopLedgerDocument ledger, HashSet<string> discoveredIds, List<WorkshopItemInfo> items)
        {
            foreach (var entry in ledger.Entries.Values)
            {
                if (discoveredIds.Contains(entry.WorkshopId)) continue;

                var existing = new List<string>();
                var hasDisabled = false;
                foreach (var file in GetNonConfigLedgerFiles(entry))
                {
                    var dest = ResolveGameRelPath(gameDir, file.RelPath);
                    if (dest == null) continue;
                    var norm = WorkshopLedger.NormalizeRelPath(file.RelPath);
                    if (File.Exists(dest)) existing.Add(norm);
                    else if (File.Exists(dest + DisabledSuffix)) { existing.Add(norm); hasDisabled = true; }
                }

                if (existing.Count == 0) continue;
                var label = string.IsNullOrWhiteSpace(entry.Title) ? entry.WorkshopId : entry.Title;
                items.Add(new WorkshopItemInfo
                {
                    WorkshopId = entry.WorkshopId, Kind = WorkshopItemKind.Orphaned, Status = WorkshopItemStatus.Orphaned,
                    Title = label, FallbackTitle = label, InstalledAtUtc = entry.InstalledAtUtc,
                    HasDisabledNotice = hasDisabled, LedgerFiles = existing
                });
            }
        }

        private static WorkshopSyncItemPlan BuildSyncItemPlan(
            string gameDir, WorkshopItemInfo item, WorkshopLedgerDocument ledger,
            Dictionary<string, string> ownerByRelPath, Dictionary<string, List<ExistingPluginDll>> existingPluginDlls)
        {
            ledger.Entries.TryGetValue(item.WorkshopId, out var xLedger);
            var itemPlan = new WorkshopSyncItemPlan
            {
                WorkshopId = item.WorkshopId, Title = item.Title, IsUpdate = xLedger != null, HasPatchers = item.HasPatchers,
                Files = (item.Files ?? new List<PlannedFileEntry>()).ToList(),
                StrippedBaseFiles = (item.StrippedBaseFiles ?? new List<string>()).ToList()
            };

            var xLedgerFiles = new Dictionary<string, WorkshopLedgerFile>(StringComparer.OrdinalIgnoreCase);
            if (xLedger != null)
                foreach (var f in GetNonConfigLedgerFiles(xLedger)) xLedgerFiles[WorkshopLedger.NormalizeRelPath(f.RelPath)] = f;

            var plannedNonConfig = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in item.Files ?? Enumerable.Empty<PlannedFileEntry>())
            {
                if (f == null || f.IsConfig || string.IsNullOrWhiteSpace(f.TargetRelPath)) continue;
                var targetRel = WorkshopLedger.NormalizeRelPath(f.TargetRelPath);
                plannedNonConfig.Add(targetRel);
                CheckLayer1Conflict(gameDir, item.WorkshopId, targetRel, ownerByRelPath, xLedgerFiles, itemPlan.Conflicts);
                CheckLayer2DuplicateDll(item.WorkshopId, targetRel, ownerByRelPath, existingPluginDlls, itemPlan.Conflicts);
            }

            foreach (var oldKv in xLedgerFiles)
            {
                if (!plannedNonConfig.Contains(oldKv.Key))
                    FlagExternallyModifiedIfChanged(gameDir, item.WorkshopId, oldKv.Key, oldKv.Value.Sha256,
                        "旧版本文件 '{0}' 已被外部（如 ModCenter 或手动操作）修改，更新清理将移除该改动。", itemPlan.Conflicts);
            }

            return itemPlan;
        }

        private static void CheckLayer1Conflict(
            string gameDir, string workshopId, string targetRel,
            Dictionary<string, string> ownerByRelPath, Dictionary<string, WorkshopLedgerFile> xLedgerFiles, List<WorkshopConflict> conflicts)
        {
            ownerByRelPath.TryGetValue(targetRel, out var owner);
            if (string.Equals(owner, workshopId, StringComparison.OrdinalIgnoreCase))
            {
                if (xLedgerFiles.TryGetValue(targetRel, out var ledgerFile))
                    FlagExternallyModifiedIfChanged(gameDir, workshopId, targetRel, ledgerFile.Sha256,
                        "文件 '{0}' 已被外部（如 ModCenter 或手动操作）修改，更新将覆盖该改动。", conflicts);
                return;
            }

            var dest = ResolveGameRelPath(gameDir, targetRel);
            if (dest == null) return;

            if (File.Exists(dest))
                conflicts.Add(new WorkshopConflict
                {
                    Kind = WorkshopConflictKind.SamePathExisting, TargetRelPath = targetRel, ExistingRelPath = targetRel,
                    ExistingOwnerWorkshopId = owner,
                    Reason = owner != null ? $"目标路径 '{targetRel}' 已被工坊条目 {owner} 占用。" : $"目标路径 '{targetRel}' 已存在未受管文件。"
                });
            if (File.Exists(dest + DisabledSuffix))
                conflicts.Add(new WorkshopConflict
                {
                    Kind = WorkshopConflictKind.SamePathDisabled, TargetRelPath = targetRel, ExistingRelPath = targetRel + DisabledSuffix,
                    ExistingOwnerWorkshopId = owner,
                    Reason = owner != null ? $"目标路径 '{targetRel}' 存在工坊条目 {owner} 的禁用副本 '{targetRel}{DisabledSuffix}'。" : $"目标路径 '{targetRel}' 存在未受管的禁用副本 '{targetRel}{DisabledSuffix}'。"
                });
        }

        private static void FlagExternallyModifiedIfChanged(
            string gameDir, string workshopId, string relPath, string expectedSha256, string reasonFormat, List<WorkshopConflict> conflicts)
        {
            if (string.IsNullOrEmpty(expectedSha256)) return;
            var dest = ResolveGameRelPath(gameDir, relPath);
            if (dest == null) return;

            var activeExists = File.Exists(dest);
            var disabledExists = !activeExists && File.Exists(dest + DisabledSuffix);
            if (!activeExists && !disabledExists) return;

            var actualRel = activeExists ? relPath : relPath + DisabledSuffix;
            var actualSha = WorkshopLedger.ComputeFileSha256(activeExists ? dest : dest + DisabledSuffix);
            if (!string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                conflicts.Add(new WorkshopConflict
                {
                    Kind = WorkshopConflictKind.ExternallyModifiedOnUpdate, TargetRelPath = relPath,
                    ExistingRelPath = actualRel, ExistingOwnerWorkshopId = workshopId, Reason = string.Format(reasonFormat, actualRel)
                });
        }

        private static void CheckLayer2DuplicateDll(
            string workshopId, string targetRel, Dictionary<string, string> ownerByRelPath,
            Dictionary<string, List<ExistingPluginDll>> existingPluginDlls, List<WorkshopConflict> conflicts)
        {
            if (!IsPluginDllRelPath(targetRel)) return;
            var dllName = Path.GetFileName(targetRel).ToLowerInvariant();
            if (!existingPluginDlls.TryGetValue(dllName, out var matches)) return;

            var disabledTargetRel = targetRel + DisabledSuffix;
            foreach (var match in matches)
            {
                if (string.Equals(match.RelPath, targetRel, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(match.RelPath, disabledTargetRel, StringComparison.OrdinalIgnoreCase)) continue;

                ownerByRelPath.TryGetValue(match.BaseRelPath, out var otherOwner);
                if (string.Equals(otherOwner, workshopId, StringComparison.OrdinalIgnoreCase)) continue;

                conflicts.Add(new WorkshopConflict
                {
                    Kind = match.IsDisabled ? WorkshopConflictKind.DuplicateDllDisabledElsewhere : WorkshopConflictKind.DuplicateDllElsewhere,
                    TargetRelPath = targetRel, ExistingRelPath = match.RelPath, ExistingOwnerWorkshopId = otherOwner,
                    Reason = match.IsDisabled ? $"plugins 目录其他位置存在同名禁用插件 '{match.RelPath}'。" : $"plugins 目录其他位置已存在同名插件 '{match.RelPath}'，可能引发重复加载。"
                });
            }
        }

        private static List<IntraBatchCollision> DetectIntraBatchCollisions(List<WorkshopItemInfo> selectedItems)
        {
            var byPath = new Dictionary<string, (string DisplayPath, HashSet<string> Ids)>(StringComparer.OrdinalIgnoreCase);
            var byDllName = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in selectedItems)
                foreach (var f in item.Files ?? Enumerable.Empty<PlannedFileEntry>())
                {
                    if (f == null || f.IsConfig || string.IsNullOrWhiteSpace(f.TargetRelPath)) continue;
                    var rel = WorkshopLedger.NormalizeRelPath(f.TargetRelPath);
                    if (!byPath.TryGetValue(rel, out var pathEntry)) byPath[rel] = pathEntry = (rel, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    pathEntry.Ids.Add(item.WorkshopId);
                    if (!IsPluginDllRelPath(rel)) continue;
                    var dllName = Path.GetFileName(rel).ToLowerInvariant();
                    if (!byDllName.TryGetValue(dllName, out var dllIds)) byDllName[dllName] = dllIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    dllIds.Add(item.WorkshopId);
                }

            var collisions = new List<IntraBatchCollision>();
            var exactSetsByDll = new Dictionary<string, List<HashSet<string>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in byPath.Where(k => k.Value.Ids.Count > 1).OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                collisions.Add(new IntraBatchCollision
                {
                    CollisionKey = kv.Value.DisplayPath, WorkshopIds = kv.Value.Ids.OrderBy(id => id, StringComparer.Ordinal).ToList(),
                    Reason = $"同批所选条目均包含相同目标路径 '{kv.Value.DisplayPath}'。"
                });
                if (!IsPluginDllRelPath(kv.Value.DisplayPath)) continue;
                var dllName = Path.GetFileName(kv.Value.DisplayPath).ToLowerInvariant();
                if (!exactSetsByDll.TryGetValue(dllName, out var sets)) exactSetsByDll[dllName] = sets = new List<HashSet<string>>();
                sets.Add(kv.Value.Ids);
            }
            foreach (var kv in byDllName.Where(k => k.Value.Count > 1).OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                if (!exactSetsByDll.TryGetValue(kv.Key, out var sets) || !sets.Any(s => s.SetEquals(kv.Value)))
                    collisions.Add(new IntraBatchCollision
                    {
                        CollisionKey = "dll:" + kv.Key, WorkshopIds = kv.Value.OrderBy(id => id, StringComparer.Ordinal).ToList(),
                        Reason = $"同批所选条目在 plugins 目录下部署了同名插件 '{kv.Key}'。"
                    });
            return collisions;
        }

        private static Dictionary<string, string> BuildOwnerMap(WorkshopLedgerDocument ledger)
        {
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in ledger.Entries.Values)
                foreach (var file in GetNonConfigLedgerFiles(entry)) owners[WorkshopLedger.NormalizeRelPath(file.RelPath)] = entry.WorkshopId;
            return owners;
        }

        private static Dictionary<string, List<ExistingPluginDll>> IndexExistingPluginDlls(string gameDir)
        {
            var index = new Dictionary<string, List<ExistingPluginDll>>(StringComparer.OrdinalIgnoreCase);
            var pluginsDir = string.IsNullOrWhiteSpace(gameDir) ? null : Path.Combine(gameDir, "BepInEx", "plugins");
            if (pluginsDir == null || !Directory.Exists(pluginsDir)) return index;

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(pluginsDir, "*", SearchOption.AllDirectories).ToList(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException) { return index; }

            var gameRoot = Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var fullPath in files)
            {
                var relPath = Path.GetFullPath(fullPath).Substring(gameRoot.Length).Replace('\\', '/');
                var isDisabled = relPath.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase);
                if (!isDisabled && !relPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;

                var baseRel = isDisabled ? relPath.Substring(0, relPath.Length - DisabledSuffix.Length) : relPath;
                var dllName = Path.GetFileName(baseRel).ToLowerInvariant();
                if (!index.TryGetValue(dllName, out var list)) index[dllName] = list = new List<ExistingPluginDll>();
                list.Add(new ExistingPluginDll { RelPath = relPath, BaseRelPath = baseRel, IsDisabled = isDisabled });
            }

            return index;
        }

        private static List<WorkshopLedgerFile> GetNonConfigLedgerFiles(WorkshopLedgerEntry entry) =>
            (entry?.Files ?? new List<WorkshopLedgerFile>()).Where(f => f != null && !f.IsConfig && !string.IsNullOrWhiteSpace(f.RelPath)).ToList();

        private static string ResolveGameRelPath(string gameDir, string relPath)
        {
            if (string.IsNullOrWhiteSpace(gameDir) || string.IsNullOrWhiteSpace(relPath)) return null;
            try
            {
                var normalized = WorkshopLedger.NormalizeRelPath(relPath);
                var full = Path.GetFullPath(Path.Combine(gameDir, normalized.Replace('/', Path.DirectorySeparatorChar)));
                return FileOps.IsPathUnderDirectory(gameDir, full) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return null; }
        }

        private static HashSet<string> ToCaseInsensitiveSet(IEnumerable<string> values)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in values ?? Enumerable.Empty<string>())
                if (!string.IsNullOrWhiteSpace(v)) set.Add(v.Trim());
            return set;
        }

        private static bool IsDeployable(WorkshopItemKind kind) =>
            kind == WorkshopItemKind.BepInExZip || kind == WorkshopItemKind.BepInExDirectory || kind == WorkshopItemKind.LooseDll;

        private static bool IsPluginDllRelPath(string relPath) =>
            relPath.StartsWith(PluginsPrefix, StringComparison.OrdinalIgnoreCase) && relPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

        private static bool IsNumericId(string name) => !string.IsNullOrEmpty(name) && name.All(c => c >= '0' && c <= '9');

        private static DateTime GetLastWriteTimeUtcSafe(string dirPath)
        {
            try { return Directory.GetLastWriteTimeUtc(dirPath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return DateTime.MinValue; }
        }

        private static IEnumerable<string> EnumerateDirectoriesSafe(string dir, IList<string> warnings)
        {
            try { return Directory.EnumerateDirectories(dir).ToList(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                warnings?.Add($"读取工坊目录失败 '{dir}': {ex.Message}");
                return Array.Empty<string>();
            }
        }
    }
}
