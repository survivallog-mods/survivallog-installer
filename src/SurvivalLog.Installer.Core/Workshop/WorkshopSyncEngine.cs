using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Plan;
using SurvivalLog.Installer.Core.Scan;

namespace SurvivalLog.Installer.Core.Workshop
{
    public sealed class WorkshopSyncOptions
    {
        public bool SkipProcessCheckForTest { get; set; }
        public Dictionary<string, WorkshopItemDecision> ItemDecisions { get; set; } = new Dictionary<string, WorkshopItemDecision>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class WorkshopUninstallOptions
    {
        public bool SkipProcessCheckForTest { get; set; }
        public Dictionary<string, ModifiedUninstallDecision> ModifiedDecisions { get; set; } = new Dictionary<string, ModifiedUninstallDecision>(StringComparer.OrdinalIgnoreCase);
    }

    public static class WorkshopSyncEngine
    {
        private const string PluginsPrefix = "BepInEx/plugins/";
        private const string PatchersPrefix = "BepInEx/patchers/";
        private const string DisabledSuffix = ".disabled";

        public static WorkshopExecutionSummary ExecuteSync(
            IPayloadSource basePayload, WorkshopScanResult scan, WorkshopSyncPlan plan,
            WorkshopSyncOptions options, Action<ProgressEvent> onProgress = null)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            var effectiveOptions = options ?? new WorkshopSyncOptions();
            var summary = new WorkshopExecutionSummary();
            if (!FileOps.EnsureWritableGameDir(scan.GameDir, effectiveOptions.SkipProcessCheckForTest, out var preflightError))
                return Fail(summary, preflightError, onProgress, 0, "检查环境");
            if (!TryResolveDecisions(plan, effectiveOptions, out var decisions, out var gateError))
                return Fail(summary, gateError, onProgress, 0, "冲突检查");
            if (plan.IncludeBase && basePayload == null)
                return Fail(summary, "已勾选安装内置 BepInEx 基座，但未提供基座安装包载荷。", onProgress, 0, "部署基座");

            var items = plan.Items ?? new List<WorkshopSyncItemPlan>();
            var totalSteps = items.Count + (plan.IncludeBase ? 1 : 0);
            var completed = 0;
            try
            {
                Emit(onProgress, 0, "准备同步", "info", "环境与冲突检查通过，开始执行工坊同步计划。");
                if (plan.IncludeBase)
                {
                    if (!DeployBundledBase(basePayload, scan, effectiveOptions, onProgress, out var baseError))
                        return Fail(summary, baseError, onProgress, NextPercent(completed, totalSteps), "部署基座");
                    summary.BaseInstalled = true;
                    completed++;
                }

                var ledger = WorkshopLedger.Load(scan.GameDir, summary.Warnings);
                var scanItemsById = (scan.Items ?? new List<WorkshopItemInfo>())
                    .Where(i => i != null && !string.IsNullOrWhiteSpace(i.WorkshopId))
                    .GroupBy(i => i.WorkshopId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

                foreach (var itemPlan in items)
                {
                    var pct = NextPercent(completed, totalSteps);
                    if (itemPlan == null || string.IsNullOrWhiteSpace(itemPlan.WorkshopId)) { completed++; continue; }
                    if (decisions[itemPlan.WorkshopId] == WorkshopItemDecision.Skip)
                    {
                        summary.SkippedCount++;
                        Emit(onProgress, pct, "跳过冲突", "info", $"已跳过工坊条目：{Label(itemPlan.Title, itemPlan.WorkshopId)}");
                        completed++;
                        continue;
                    }
                    if (!scanItemsById.TryGetValue(itemPlan.WorkshopId, out var itemInfo))
                        throw new InvalidDataException($"扫描结果中未找到工坊条目：{itemPlan.WorkshopId}");

                    var label = Label(itemInfo.Title, itemPlan.WorkshopId);
                    Emit(onProgress, pct, "同步工坊", "info", $"正在同步：{label}");
                    DeployWorkshopItem(scan.GameDir, itemPlan, itemInfo, ledger, summary, onProgress, pct);
                    if (itemPlan.IsUpdate) summary.UpdatedCount++; else summary.InstalledCount++;
                    Emit(onProgress, pct, "同步工坊", "ok", $"已完成：{label}");
                    completed++;
                }

                summary.Success = true;
                Emit(onProgress, 100, "同步完成", "ok", "全部工坊同步操作已完成。");
            }
            catch (Exception ex) { return Fail(summary, ex.Message, onProgress, NextPercent(completed, totalSteps), "同步失败"); }
            return summary;
        }

        public static WorkshopExecutionSummary ExecuteUninstall(
            WorkshopScanResult scan, WorkshopUninstallPlan plan,
            WorkshopUninstallOptions options, Action<ProgressEvent> onProgress = null)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            var effectiveOptions = options ?? new WorkshopUninstallOptions();
            var summary = new WorkshopExecutionSummary();
            if (!FileOps.EnsureWritableGameDir(scan.GameDir, effectiveOptions.SkipProcessCheckForTest, out var preflightError))
                return Fail(summary, preflightError, onProgress, 0, "检查环境");

            var items = plan.Items ?? new List<WorkshopUninstallItemPlan>();
            var completed = 0;
            try
            {
                Emit(onProgress, 0, "准备卸载", "info", "环境检查通过，开始核对台账与文件哈希。");
                var ledger = WorkshopLedger.Load(scan.GameDir, summary.Warnings);
                foreach (var itemPlan in items)
                {
                    var pct = NextPercent(completed, items.Count);
                    if (itemPlan == null || string.IsNullOrWhiteSpace(itemPlan.WorkshopId)
                        || !ledger.Entries.TryGetValue(itemPlan.WorkshopId, out var entry)) { completed++; continue; }

                    var title = Label(!string.IsNullOrWhiteSpace(itemPlan.Title) ? itemPlan.Title : entry.Title, itemPlan.WorkshopId);
                    if (HasExternallyModifiedFiles(scan.GameDir, entry))
                    {
                        var decision = ModifiedUninstallDecision.KeepFileDetachLedger;
                        if (effectiveOptions.ModifiedDecisions != null && effectiveOptions.ModifiedDecisions.TryGetValue(itemPlan.WorkshopId, out var explicitDecision))
                        {
                            if (!Enum.IsDefined(typeof(ModifiedUninstallDecision), explicitDecision))
                                throw new InvalidDataException($"工坊条目 {itemPlan.WorkshopId} 的卸载决策无效：{explicitDecision}");
                            decision = explicitDecision;
                        }
                        if (decision == ModifiedUninstallDecision.KeepFileDetachLedger)
                        {
                            ledger.Entries.Remove(itemPlan.WorkshopId);
                            WorkshopLedger.Save(scan.GameDir, ledger);
                            summary.DetachedCount++;
                            Emit(onProgress, pct, "保留文件", "warn", $"检测到外部修改，已保留磁盘文件并移除台账：{title}");
                            completed++;
                            continue;
                        }
                    }

                    DeleteEntryNonConfigFiles(scan.GameDir, itemPlan.WorkshopId, entry, ledger, summary.Warnings);
                    ledger.Entries.Remove(itemPlan.WorkshopId);
                    WorkshopLedger.Save(scan.GameDir, ledger);
                    summary.UninstalledCount++;
                    Emit(onProgress, pct, "卸载完成", "ok", $"已卸载：{title}");
                    completed++;
                }

                summary.Success = true;
                Emit(onProgress, 100, "卸载完成", "ok", "全部工坊卸载操作已完成，个人配置已保留。");
            }
            catch (Exception ex) { return Fail(summary, ex.Message, onProgress, NextPercent(completed, items.Count), "卸载失败"); }
            return summary;
        }

        private static bool TryResolveDecisions(
            WorkshopSyncPlan plan, WorkshopSyncOptions options,
            out Dictionary<string, WorkshopItemDecision> decisions, out string errorMessage)
        {
            var resolved = new Dictionary<string, WorkshopItemDecision>(StringComparer.OrdinalIgnoreCase);
            var unresolved = new List<string>();
            var map = options.ItemDecisions ?? new Dictionary<string, WorkshopItemDecision>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in plan.Items ?? Enumerable.Empty<WorkshopSyncItemPlan>())
            {
                if (item == null || string.IsNullOrWhiteSpace(item.WorkshopId)) continue;
                var hasConflicts = item.Conflicts != null && item.Conflicts.Count > 0;
                var hasExplicit = map.TryGetValue(item.WorkshopId, out var decision);
                if (hasExplicit && !Enum.IsDefined(typeof(WorkshopItemDecision), decision))
                {
                    decisions = resolved; errorMessage = $"工坊条目 {item.WorkshopId} 的冲突决策无效：{decision}"; return false;
                }
                if (hasConflicts && !hasExplicit) { unresolved.Add(item.WorkshopId); continue; }
                resolved[item.WorkshopId] = hasExplicit ? decision : WorkshopItemDecision.Overwrite;
            }
            decisions = resolved;
            if (unresolved.Count > 0) { errorMessage = "以下冲突条目缺少明确处理决策（覆盖或跳过），已取消同步：" + string.Join("、", unresolved); return false; }
            foreach (var collision in plan.IntraBatchCollisions ?? Enumerable.Empty<IntraBatchCollision>())
            {
                if (collision?.WorkshopIds == null) continue;
                var ids = collision.WorkshopIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var overwriteCount = 0;
                foreach (var id in ids)
                    if (resolved.TryGetValue(id, out var d) && d == WorkshopItemDecision.Overwrite) overwriteCount++;
                if (overwriteCount > 1) { errorMessage = $"同批冲突未解决（{collision.CollisionKey}）：{string.Join("、", ids)} 同时设置为覆盖，已取消同步。"; return false; }
            }
            errorMessage = null; return true;
        }

        private static bool DeployBundledBase(
            IPayloadSource basePayload, WorkshopScanResult scan, WorkshopSyncOptions options,
            Action<ProgressEvent> onProgress, out string errorMessage)
        {
            var catalog = CatalogLoader.LoadFromJson(basePayload.ReadCatalogJson());
            var baseItem = catalog.Items.FirstOrDefault(i => i != null && string.Equals(i.Format, "base", StringComparison.OrdinalIgnoreCase));
            if (baseItem == null) { errorMessage = "内置载荷清单中未找到 base 基座条目。"; return false; }

            var installPlan = new InstallPlan { FreshInstalls = { baseItem } };
            var baseScan = new LocalScanResult { GameDir = scan.GameDir, ValidGameDir = true, BaseState = scan.BaseState, BaseVersion = scan.BaseVersion };
            var res = InstallEngine.Execute(catalog, basePayload, baseScan, installPlan,
                new InstallExecutionOptions { SkipProcessCheckForTest = options.SkipProcessCheckForTest }, onProgress);
            errorMessage = res.Success ? null : (string.IsNullOrWhiteSpace(res.ErrorMessage) ? "部署内置 BepInEx 基座失败。" : res.ErrorMessage);
            return res.Success;
        }

        private static void DeployWorkshopItem(
            string gameDir, WorkshopSyncItemPlan itemPlan, WorkshopItemInfo itemInfo,
            WorkshopLedgerDocument ledger, WorkshopExecutionSummary summary, Action<ProgressEvent> onProgress, int percent)
        {
            var plannedFiles = itemPlan.Files ?? new List<PlannedFileEntry>();
            foreach (var f in plannedFiles)
                if (f == null || !WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(f.TargetRelPath))
                    throw new InvalidDataException($"目标路径不在 BepInEx 白名单内：{f?.TargetRelPath}");

            ledger.Entries.TryGetValue(itemPlan.WorkshopId, out var oldEntry);
            var oldFiles = oldEntry?.Files?.ToList() ?? new List<WorkshopLedgerFile>();
            var oldByRel = oldFiles.Where(f => f != null && !f.IsConfig && !string.IsNullOrWhiteSpace(f.RelPath))
                .GroupBy(f => WorkshopLedger.NormalizeRelPath(f.RelPath), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            var shouldSyncMc = itemInfo.HasDisabledNotice || (itemPlan.Conflicts != null && itemPlan.Conflicts.Any(c =>
                c != null && (c.Kind == WorkshopConflictKind.SamePathDisabled || c.Kind == WorkshopConflictKind.DuplicateDllDisabledElsewhere)));

            var newLedgerFiles = new List<WorkshopLedgerFile>();
            var affectedOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ZipArchive archive = null;
            FileStream archiveStream = null;
            try
            {
                if (itemInfo.Kind == WorkshopItemKind.BepInExZip)
                {
                    var cls = WorkshopArchiveClassifier.Classify(itemInfo.ItemDir, itemInfo.WorkshopId, summary.Warnings);
                    if (cls.Kind != WorkshopItemKind.BepInExZip || string.IsNullOrWhiteSpace(cls.SourceArchivePath))
                        throw new InvalidDataException($"无法读取工坊压缩包：{itemPlan.WorkshopId}（{cls.UnsupportedMessage ?? cls.UnsupportedReason.ToString()}）");
                    archiveStream = new FileStream(cls.SourceArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);
                }

                foreach (var f in plannedFiles)
                    WritePlannedFile(gameDir, itemPlan, archive, f, oldByRel, shouldSyncMc,
                        ledger, affectedOwners, newLedgerFiles, summary.Warnings, onProgress, percent);
            }
            finally
            {
                archive?.Dispose();
                if (archive == null) archiveStream?.Dispose();
            }

            CleanDuplicateDllConflicts(gameDir, itemPlan, ledger, affectedOwners, summary.Warnings);
            if (oldEntry != null)
                CleanObsoleteFilesOnUpdate(gameDir, itemPlan, oldFiles, newLedgerFiles, ledger, summary.Warnings, onProgress, percent);

            ledger.Entries[itemPlan.WorkshopId] = new WorkshopLedgerEntry
            {
                WorkshopId = itemPlan.WorkshopId,
                Title = !string.IsNullOrWhiteSpace(itemInfo.Title) ? itemInfo.Title : itemPlan.Title,
                AcfManifest = itemInfo.AcfManifest, AcfTimeUpdated = itemInfo.AcfTimeUpdated,
                ContentFingerprint = itemInfo.ContentFingerprint, InstalledAtUtc = DateTime.UtcNow, Files = newLedgerFiles
            };
            foreach (var ownerId in affectedOwners)
                if (ledger.Entries.TryGetValue(ownerId, out var ownerEntry) &&
                    (ownerEntry?.Files == null || ownerEntry.Files.All(f => f == null || f.IsConfig)))
                    ledger.Entries.Remove(ownerId);
            WorkshopLedger.Save(gameDir, ledger);
        }

        private static void WritePlannedFile(
            string gameDir, WorkshopSyncItemPlan itemPlan, ZipArchive archive, PlannedFileEntry fileEntry,
            Dictionary<string, WorkshopLedgerFile> oldByRel, bool shouldSyncMc, WorkshopLedgerDocument ledger,
            HashSet<string> affectedOwners, List<WorkshopLedgerFile> newLedgerFiles,
            IList<string> warnings, Action<ProgressEvent> onProgress, int percent)
        {
            var targetRel = WorkshopLedger.NormalizeRelPath(fileEntry.TargetRelPath);
            var destPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, targetRel);
            if (fileEntry.IsConfig)
            {
                if (File.Exists(destPath)) Emit(onProgress, percent, "保留配置", "info", $"已保留玩家配置：{targetRel}");
                else using (var source = OpenSourceStream(archive, fileEntry)) FileOps.WriteStreamAtomic(destPath, source, onlyIfDoesntExist: true, out _);
                UpsertLedgerFile(newLedgerFiles, new WorkshopLedgerFile { RelPath = targetRel, Sha256 = null, IsConfig = true });
                return;
            }

            if (oldByRel.TryGetValue(targetRel, out var oldFile) && IsAnyCopyModified(destPath, oldFile.Sha256)
                && !HasApprovedExternalOverwrite(itemPlan, targetRel))
                throw new InvalidDataException($"文件已被外部修改且未获覆盖授权：{targetRel}");

            using (var source = OpenSourceStream(archive, fileEntry))
            {
                var disabledPath = destPath + DisabledSuffix;
                var hadDisabledCopy = File.Exists(disabledPath);
                if (hadDisabledCopy) FileOps.DeleteFileIfExists(disabledPath, forbidCfg: true);
                FileOps.WriteStreamAtomic(destPath, source, onlyIfDoesntExist: false, out _);
                var sha = WorkshopLedger.ComputeFileSha256(destPath);
                UpsertLedgerFile(newLedgerFiles, new WorkshopLedgerFile { RelPath = targetRel, Sha256 = sha, IsConfig = false });
                TransferOwnershipFromOtherEntries(ledger, itemPlan.WorkshopId, targetRel, affectedOwners);
                if (hadDisabledCopy || shouldSyncMc) CoordinateModCenterForPluginRelPath(gameDir, targetRel, warnings);
            }
        }

        private static void CleanDuplicateDllConflicts(
            string gameDir, WorkshopSyncItemPlan itemPlan, WorkshopLedgerDocument ledger,
            HashSet<string> affectedOwners, IList<string> warnings)
        {
            foreach (var conflict in itemPlan.Conflicts ?? Enumerable.Empty<WorkshopConflict>())
            {
                if (conflict == null || string.IsNullOrWhiteSpace(conflict.ExistingRelPath) ||
                    (conflict.Kind != WorkshopConflictKind.DuplicateDllElsewhere &&
                     conflict.Kind != WorkshopConflictKind.DuplicateDllDisabledElsewhere)) continue;

                var existingRel = WorkshopLedger.NormalizeRelPath(conflict.ExistingRelPath);
                var baseRel = StripDisabledSuffix(existingRel);
                if (FileOps.IsCfgPath(existingRel) || !IsRemovableWorkshopPath(StripDisabledSuffix(conflict.ExistingRelPath)) ||
                    !IsRemovableWorkshopPath(baseRel))
                    throw new InvalidDataException($"冲突清理路径不在允许范围内：{conflict.ExistingRelPath}");

                var dest = SafeZipExtractor.ResolveSafeDestPath(gameDir, existingRel);
                if (FileOps.DeleteFileIfExists(dest, forbidCfg: true)) PruneEmptyParentDirs(gameDir, dest);
                TransferOwnershipFromOtherEntries(ledger, itemPlan.WorkshopId, existingRel, affectedOwners);
                if (!string.Equals(existingRel, baseRel, StringComparison.OrdinalIgnoreCase))
                    TransferOwnershipFromOtherEntries(ledger, itemPlan.WorkshopId, baseRel, affectedOwners);
                CoordinateModCenterForPluginRelPath(gameDir, existingRel, warnings);
            }
        }

        private static void CleanObsoleteFilesOnUpdate(
            string gameDir, WorkshopSyncItemPlan itemPlan, List<WorkshopLedgerFile> oldFiles, List<WorkshopLedgerFile> newFiles,
            WorkshopLedgerDocument ledger, IList<string> warnings, Action<ProgressEvent> onProgress, int percent)
        {
            var newPaths = new HashSet<string>(newFiles.Select(f => WorkshopLedger.NormalizeRelPath(f.RelPath)), StringComparer.OrdinalIgnoreCase);
            foreach (var oldFile in oldFiles)
            {
                if (oldFile == null || oldFile.IsConfig || string.IsNullOrWhiteSpace(oldFile.RelPath)) continue;
                var oldRel = WorkshopLedger.NormalizeRelPath(oldFile.RelPath);
                if (newPaths.Contains(oldRel) || FileOps.IsCfgPath(oldRel) || !IsRemovableWorkshopPath(oldRel)
                    || IsClaimedByOtherEntry(ledger, itemPlan.WorkshopId, oldRel)) continue;

                var approved = HasApprovedExternalOverwrite(itemPlan, oldRel);
                var oldDest = SafeZipExtractor.ResolveSafeDestPath(gameDir, oldRel);
                foreach (var candidatePath in new[] { oldDest, oldDest + DisabledSuffix })
                {
                    if (!File.Exists(candidatePath)) continue;
                    var unmodified = string.IsNullOrEmpty(oldFile.Sha256) ||
                        string.Equals(WorkshopLedger.ComputeFileSha256(candidatePath), oldFile.Sha256, StringComparison.OrdinalIgnoreCase);
                    if (!unmodified && !approved)
                    {
                        var warning = $"旧版本文件已被外部修改，已跳过自动清理：{oldRel}";
                        warnings?.Add(warning);
                        Emit(onProgress, percent, "保留旧件", "warn", warning);
                        continue;
                    }
                    if (FileOps.DeleteFileIfExists(candidatePath, forbidCfg: true)) PruneEmptyParentDirs(gameDir, candidatePath);
                }
            }
        }

        private static bool HasExternallyModifiedFiles(string gameDir, WorkshopLedgerEntry entry)
        {
            foreach (var lf in entry.Files ?? Enumerable.Empty<WorkshopLedgerFile>())
            {
                if (lf == null || lf.IsConfig || string.IsNullOrWhiteSpace(lf.RelPath)) continue;
                var rel = WorkshopLedger.NormalizeRelPath(lf.RelPath);
                if (IsRemovableWorkshopPath(rel) && IsAnyCopyModified(SafeZipExtractor.ResolveSafeDestPath(gameDir, rel), lf.Sha256))
                    return true;
            }
            return false;
        }

        private static bool IsAnyCopyModified(string destPath, string expectedSha256)
        {
            if (string.IsNullOrEmpty(expectedSha256)) return false;
            foreach (var candidate in new[] { destPath, destPath + DisabledSuffix })
                if (File.Exists(candidate) &&
                    !string.Equals(WorkshopLedger.ComputeFileSha256(candidate), expectedSha256, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static void DeleteEntryNonConfigFiles(
            string gameDir, string ownerId, WorkshopLedgerEntry entry, WorkshopLedgerDocument ledger, IList<string> warnings)
        {
            foreach (var lf in entry.Files ?? Enumerable.Empty<WorkshopLedgerFile>())
            {
                if (lf == null || lf.IsConfig || string.IsNullOrWhiteSpace(lf.RelPath)) continue;
                var rel = WorkshopLedger.NormalizeRelPath(lf.RelPath);
                if (FileOps.IsCfgPath(rel) || !IsRemovableWorkshopPath(rel) || IsClaimedByOtherEntry(ledger, ownerId, rel)) continue;
                var dest = SafeZipExtractor.ResolveSafeDestPath(gameDir, rel);
                if (FileOps.DeleteFileIfExists(dest, forbidCfg: true) | FileOps.DeleteFileIfExists(dest + DisabledSuffix, forbidCfg: true))
                {
                    PruneEmptyParentDirs(gameDir, dest);
                    CoordinateModCenterForPluginRelPath(gameDir, rel, warnings);
                }
            }
        }

        private static void TransferOwnershipFromOtherEntries(
            WorkshopLedgerDocument ledger, string newOwnerId, string relPath, HashSet<string> affectedOwners)
        {
            foreach (var kv in ledger.Entries)
                if (!string.Equals(kv.Key, newOwnerId, StringComparison.OrdinalIgnoreCase) && kv.Value?.Files != null &&
                    kv.Value.Files.RemoveAll(f => f != null && !f.IsConfig &&
                        string.Equals(WorkshopLedger.NormalizeRelPath(f.RelPath), relPath, StringComparison.OrdinalIgnoreCase)) > 0)
                    affectedOwners.Add(kv.Key);
        }

        private static bool IsClaimedByOtherEntry(WorkshopLedgerDocument ledger, string ownerId, string relPath) =>
            ledger.Entries.Any(kv => !string.Equals(kv.Key, ownerId, StringComparison.OrdinalIgnoreCase) && kv.Value?.Files != null &&
                kv.Value.Files.Any(f => f != null && !f.IsConfig &&
                    string.Equals(WorkshopLedger.NormalizeRelPath(f.RelPath), relPath, StringComparison.OrdinalIgnoreCase)));

        private static bool HasApprovedExternalOverwrite(WorkshopSyncItemPlan itemPlan, string relPath) =>
            itemPlan.Conflicts != null && itemPlan.Conflicts.Any(c =>
                c != null && c.Kind == WorkshopConflictKind.ExternallyModifiedOnUpdate &&
                string.Equals(WorkshopLedger.NormalizeRelPath(c.TargetRelPath), relPath, StringComparison.OrdinalIgnoreCase));

        private static void CoordinateModCenterForPluginRelPath(string gameDir, string relPath, IList<string> warnings)
        {
            var normalized = WorkshopLedger.NormalizeRelPath(relPath);
            if (!normalized.StartsWith(PluginsPrefix, StringComparison.OrdinalIgnoreCase)) return;
            var pluginRel = StripDisabledSuffix(normalized.Substring(PluginsPrefix.Length));
            if (string.IsNullOrWhiteSpace(pluginRel)) return;
            ModCenterCoordinator.ClearDisabledMarker(gameDir, pluginRel);
            ModCenterCoordinator.RemoveConflictingPendingOps(gameDir, pluginRel, warnings);
        }

        private static bool IsRemovableWorkshopPath(string relPath)
        {
            if (!WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(relPath)) return false;
            var normalized = WorkshopLedger.NormalizeRelPath(relPath);
            return normalized.StartsWith(PluginsPrefix, StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith(PatchersPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static void PruneEmptyParentDirs(string gameDir, string deletedFileFullPath)
        {
            var pluginsRoot = Path.GetFullPath(Path.Combine(gameDir, "BepInEx", "plugins"));
            var patchersRoot = Path.GetFullPath(Path.Combine(gameDir, "BepInEx", "patchers"));
            var root = FileOps.IsPathUnderDirectory(pluginsRoot, deletedFileFullPath) ? pluginsRoot
                : (FileOps.IsPathUnderDirectory(patchersRoot, deletedFileFullPath) ? patchersRoot : null);
            if (root == null) return;
            var dir = Path.GetDirectoryName(Path.GetFullPath(deletedFileFullPath));
            while (!string.IsNullOrEmpty(dir) && FileOps.IsPathUnderDirectory(root, dir) && FileOps.TryDeleteDirectoryIfEmpty(dir))
                dir = Path.GetDirectoryName(dir);
        }

        private static Stream OpenSourceStream(ZipArchive archive, PlannedFileEntry fileEntry)
        {
            if (archive != null)
            {
                var zipEntry = string.IsNullOrEmpty(fileEntry.SourceEntryName) ? null : archive.GetEntry(fileEntry.SourceEntryName);
                if (zipEntry == null) throw new InvalidDataException($"压缩包内未找到预期文件：{fileEntry.SourceEntryName}");
                return zipEntry.Open();
            }
            if (string.IsNullOrWhiteSpace(fileEntry.SourceDiskPath) || !File.Exists(fileEntry.SourceDiskPath))
                throw new FileNotFoundException($"未找到工坊源文件：{fileEntry.SourceDiskPath}", fileEntry.SourceDiskPath);
            return new FileStream(fileEntry.SourceDiskPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        private static void UpsertLedgerFile(List<WorkshopLedgerFile> files, WorkshopLedgerFile file)
        {
            var idx = files.FindIndex(f => string.Equals(f.RelPath, file.RelPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) files[idx] = file; else files.Add(file);
        }

        private static string StripDisabledSuffix(string relPath) => relPath.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase) ? relPath.Substring(0, relPath.Length - DisabledSuffix.Length) : relPath;
        private static string Label(string title, string workshopId) => string.IsNullOrWhiteSpace(title) ? workshopId : title;
        private static int NextPercent(int completed, int total) => total <= 0 ? 100 : Math.Min(99, (int)Math.Round(completed * 95.0 / total));

        private static WorkshopExecutionSummary Fail(WorkshopExecutionSummary summary, string errorMessage, Action<ProgressEvent> onProgress, int percent, string stage)
        {
            summary.Success = false; summary.ErrorMessage = errorMessage;
            Emit(onProgress, percent, stage, "error", errorMessage);
            return summary;
        }

        private static void Emit(Action<ProgressEvent> onProgress, int percent, string stage, string level, string message) =>
            onProgress?.Invoke(new ProgressEvent { Percent = Math.Max(0, Math.Min(100, percent)), Stage = stage, LogLevel = level, Message = message });
    }
}
