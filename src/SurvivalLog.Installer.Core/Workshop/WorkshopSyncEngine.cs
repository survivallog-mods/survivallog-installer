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

        public Dictionary<string, WorkshopItemDecision> ItemDecisions { get; set; } =
            new Dictionary<string, WorkshopItemDecision>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class WorkshopUninstallOptions
    {
        public bool SkipProcessCheckForTest { get; set; }

        public Dictionary<string, ModifiedUninstallDecision> ModifiedDecisions { get; set; } =
            new Dictionary<string, ModifiedUninstallDecision>(StringComparer.OrdinalIgnoreCase);
    }

    public static class WorkshopSyncEngine
    {
        public static WorkshopExecutionSummary ExecuteSync(
            IPayloadSource basePayload,
            WorkshopScanResult scan,
            WorkshopSyncPlan plan,
            WorkshopSyncOptions options,
            Action<ProgressEvent> onProgress = null)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            var effectiveOptions = options ?? new WorkshopSyncOptions();
            var summary = new WorkshopExecutionSummary();
            if (!FileOps.EnsureWritableGameDir(scan.GameDir, effectiveOptions.SkipProcessCheckForTest, out var preflightError))
            {
                return WorkshopSyncHelpers.Fail(summary, preflightError, onProgress, 0, "检查环境");
            }

            if (!TryResolveDecisions(plan, effectiveOptions, out var decisions, out var gateError))
            {
                return WorkshopSyncHelpers.Fail(summary, gateError, onProgress, 0, "冲突检查");
            }

            if (plan.IncludeBase && basePayload == null)
            {
                return WorkshopSyncHelpers.Fail(summary, "已勾选安装内置 BepInEx 基座，但未提供基座安装包载荷。", onProgress, 0, "部署基座");
            }

            var items = plan.Items ?? new List<WorkshopSyncItemPlan>();
            var totalSteps = items.Count + (plan.IncludeBase ? 1 : 0);
            var completed = 0;

            try
            {
                WorkshopSyncHelpers.Emit(onProgress, 0, "准备同步", "info", "环境与冲突检查通过，开始执行工坊同步计划。");

                if (plan.IncludeBase)
                {
                    var baseEndPercent = WorkshopSyncHelpers.NextPercent(1, totalSteps);
                    if (!DeployBundledBase(basePayload, scan, effectiveOptions, baseEndPercent, onProgress, out var baseError))
                    {
                        return WorkshopSyncHelpers.Fail(summary, baseError, onProgress, 0, "部署基座");
                    }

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
                    var pct = WorkshopSyncHelpers.NextPercent(completed, totalSteps);
                    if (itemPlan == null || string.IsNullOrWhiteSpace(itemPlan.WorkshopId))
                    {
                        completed++;
                        continue;
                    }

                    if (decisions[itemPlan.WorkshopId] == WorkshopItemDecision.Skip)
                    {
                        summary.SkippedCount++;
                        WorkshopSyncHelpers.Emit(onProgress, pct, "跳过冲突", "info",
                            $"已跳过工坊条目：{WorkshopSyncHelpers.Label(itemPlan.Title, itemPlan.WorkshopId)}");
                        completed++;
                        continue;
                    }

                    if (!scanItemsById.TryGetValue(itemPlan.WorkshopId, out var itemInfo))
                    {
                        throw new InvalidDataException($"扫描结果中未找到工坊条目：{itemPlan.WorkshopId}");
                    }

                    var label = WorkshopSyncHelpers.Label(itemInfo.Title, itemPlan.WorkshopId);
                    WorkshopSyncHelpers.Emit(onProgress, pct, "同步工坊", "info", $"正在同步：{label}");
                    DeployWorkshopItem(scan.GameDir, itemPlan, itemInfo, ledger, summary, onProgress, pct);

                    if (itemPlan.IsUpdate) summary.UpdatedCount++;
                    else summary.InstalledCount++;

                    WorkshopSyncHelpers.Emit(onProgress, pct, "同步工坊", "ok", $"已完成：{label}");
                    completed++;
                }

                summary.Success = true;
                WorkshopSyncHelpers.Emit(onProgress, 100, "同步完成", "ok", "全部工坊同步操作已完成。");
            }
            catch (Exception ex)
            {
                return WorkshopSyncHelpers.Fail(summary, ex.Message, onProgress,
                    WorkshopSyncHelpers.NextPercent(completed, totalSteps), "同步失败");
            }

            return summary;
        }

        public static WorkshopExecutionSummary ExecuteUninstall(
            WorkshopScanResult scan,
            WorkshopUninstallPlan plan,
            WorkshopUninstallOptions options,
            Action<ProgressEvent> onProgress = null)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            var effectiveOptions = options ?? new WorkshopUninstallOptions();
            var summary = new WorkshopExecutionSummary();
            if (!FileOps.EnsureWritableGameDir(scan.GameDir, effectiveOptions.SkipProcessCheckForTest, out var preflightError))
            {
                return WorkshopSyncHelpers.Fail(summary, preflightError, onProgress, 0, "检查环境");
            }

            var items = plan.Items ?? new List<WorkshopUninstallItemPlan>();
            var completed = 0;

            try
            {
                WorkshopSyncHelpers.Emit(onProgress, 0, "准备卸载", "info", "环境检查通过，开始核对台账与文件哈希。");
                var ledger = WorkshopLedger.Load(scan.GameDir, summary.Warnings);

                foreach (var itemPlan in items)
                {
                    var pct = WorkshopSyncHelpers.NextPercent(completed, items.Count);
                    if (itemPlan == null || string.IsNullOrWhiteSpace(itemPlan.WorkshopId) ||
                        !ledger.Entries.TryGetValue(itemPlan.WorkshopId, out var entry))
                    {
                        completed++;
                        continue;
                    }

                    var title = WorkshopSyncHelpers.Label(
                        !string.IsNullOrWhiteSpace(itemPlan.Title) ? itemPlan.Title : entry.Title,
                        itemPlan.WorkshopId);

                    if (WorkshopSyncCleanup.HasExternallyModifiedFiles(scan.GameDir, entry))
                    {
                        var decision = ModifiedUninstallDecision.KeepFileDetachLedger;
                        if (effectiveOptions.ModifiedDecisions != null &&
                            effectiveOptions.ModifiedDecisions.TryGetValue(itemPlan.WorkshopId, out var explicitDecision))
                        {
                            if (!Enum.IsDefined(typeof(ModifiedUninstallDecision), explicitDecision))
                            {
                                throw new InvalidDataException($"工坊条目 {itemPlan.WorkshopId} 的卸载决策无效：{explicitDecision}");
                            }

                            decision = explicitDecision;
                        }

                        if (decision == ModifiedUninstallDecision.KeepFileDetachLedger)
                        {
                            ledger.Entries.Remove(itemPlan.WorkshopId);
                            WorkshopLedger.Save(scan.GameDir, ledger);
                            summary.DetachedCount++;
                            WorkshopSyncHelpers.Emit(onProgress, pct, "保留文件", "warn", $"检测到外部修改，已保留磁盘文件并移除台账：{title}");
                            completed++;
                            continue;
                        }
                    }

                    WorkshopSyncCleanup.DeleteEntryNonConfigFiles(scan.GameDir, itemPlan.WorkshopId, entry, ledger, summary.Warnings);
                    ledger.Entries.Remove(itemPlan.WorkshopId);
                    WorkshopLedger.Save(scan.GameDir, ledger);
                    summary.UninstalledCount++;
                    WorkshopSyncHelpers.Emit(onProgress, pct, "卸载完成", "ok", $"已卸载：{title}");
                    completed++;
                }

                summary.Success = true;
                WorkshopSyncHelpers.Emit(onProgress, 100, "卸载完成", "ok", "全部工坊卸载操作已完成，个人配置已保留。");
            }
            catch (Exception ex)
            {
                return WorkshopSyncHelpers.Fail(summary, ex.Message, onProgress,
                    WorkshopSyncHelpers.NextPercent(completed, items.Count), "卸载失败");
            }

            return summary;
        }

        private static bool TryResolveDecisions(
            WorkshopSyncPlan plan,
            WorkshopSyncOptions options,
            out Dictionary<string, WorkshopItemDecision> decisions,
            out string errorMessage)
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
                    decisions = resolved;
                    errorMessage = $"工坊条目 {item.WorkshopId} 的冲突决策无效：{decision}";
                    return false;
                }

                if (hasConflicts && !hasExplicit)
                {
                    unresolved.Add(item.WorkshopId);
                    continue;
                }

                resolved[item.WorkshopId] = hasExplicit ? decision : WorkshopItemDecision.Overwrite;
            }

            decisions = resolved;
            if (unresolved.Count > 0)
            {
                errorMessage = "以下冲突条目缺少明确处理决策（覆盖或跳过），已取消同步：" + string.Join("、", unresolved);
                return false;
            }

            foreach (var collision in plan.IntraBatchCollisions ?? Enumerable.Empty<IntraBatchCollision>())
            {
                if (collision?.WorkshopIds == null) continue;
                var ids = collision.WorkshopIds
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var overwriteCount = 0;
                foreach (var id in ids)
                {
                    if (resolved.TryGetValue(id, out var d) && d == WorkshopItemDecision.Overwrite)
                    {
                        overwriteCount++;
                    }
                }

                if (overwriteCount > 1)
                {
                    errorMessage = $"同批冲突未解决（{collision.CollisionKey}）：{string.Join("、", ids)} 同时设置为覆盖，已取消同步。";
                    return false;
                }
            }

            errorMessage = null;
            return true;
        }

        private static bool DeployBundledBase(
            IPayloadSource basePayload,
            WorkshopScanResult scan,
            WorkshopSyncOptions options,
            int baseEndPercent,
            Action<ProgressEvent> onProgress,
            out string errorMessage)
        {
            var catalog = CatalogLoader.LoadFromJson(basePayload.ReadCatalogJson());
            var baseItem = catalog.Items.FirstOrDefault(i =>
                i != null && string.Equals(i.Format, "base", StringComparison.OrdinalIgnoreCase));
            if (baseItem == null)
            {
                errorMessage = "内置载荷清单中未找到 base 基座条目。";
                return false;
            }

            Action<ProgressEvent> baseProgress = onProgress == null ? null : (ProgressEvent ev) =>
            {
                if (ev == null ||
                    string.Equals(ev.Stage, "安装完成", StringComparison.Ordinal) ||
                    (ev.Percent >= 100 && string.Equals(ev.LogLevel, "ok", StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                var clamped = Math.Max(0, Math.Min(100, ev.Percent));
                var mapped = Math.Min(baseEndPercent, (int)Math.Round(clamped * baseEndPercent / 100.0));
                WorkshopSyncHelpers.Emit(onProgress, mapped, ev.Stage, ev.LogLevel, ev.Message);
            };

            var installPlan = new InstallPlan { FreshInstalls = { baseItem } };
            var baseScan = new LocalScanResult
            {
                GameDir = scan.GameDir,
                ValidGameDir = true,
                BaseState = scan.BaseState,
                BaseVersion = scan.BaseVersion
            };
            var res = InstallEngine.Execute(
                catalog,
                basePayload,
                baseScan,
                installPlan,
                new InstallExecutionOptions { SkipProcessCheckForTest = options.SkipProcessCheckForTest },
                baseProgress);
            errorMessage = res.Success
                ? null
                : (string.IsNullOrWhiteSpace(res.ErrorMessage) ? "部署内置 BepInEx 基座失败。" : res.ErrorMessage);
            return res.Success;
        }

        private static void DeployWorkshopItem(
            string gameDir,
            WorkshopSyncItemPlan itemPlan,
            WorkshopItemInfo itemInfo,
            WorkshopLedgerDocument ledger,
            WorkshopExecutionSummary summary,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            var plannedFiles = itemPlan.Files ?? new List<PlannedFileEntry>();
            ledger.Entries.TryGetValue(itemPlan.WorkshopId, out var oldEntry);
            var oldFiles = oldEntry?.Files?.ToList() ?? new List<WorkshopLedgerFile>();
            var oldByRel = oldFiles
                .Where(f => f != null && !f.IsConfig && !string.IsNullOrWhiteSpace(f.RelPath))
                .GroupBy(f => WorkshopLedger.NormalizeRelPath(f.RelPath), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

            // Pre-pass: enforce whitelist and stale-preview SHA-256 protection before touching disk.
            foreach (var f in plannedFiles)
            {
                if (f == null || !WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(f.TargetRelPath))
                {
                    throw new InvalidDataException($"目标路径不在 BepInEx 白名单内：{f?.TargetRelPath}");
                }

                var targetRel = WorkshopLedger.NormalizeRelPath(f.TargetRelPath);
                if (f.IsConfig || FileOps.IsCfgPath(targetRel))
                {
                    continue;
                }

                var destPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, targetRel);
                if (oldByRel.TryGetValue(targetRel, out var oldFile) &&
                    WorkshopSyncHelpers.IsAnyCopyModified(destPath, oldFile.Sha256) &&
                    !WorkshopSyncHelpers.HasApprovedExternalOverwrite(itemPlan, targetRel))
                {
                    throw new InvalidDataException($"文件已被外部修改且未获覆盖授权：{targetRel}");
                }
            }

            var shouldSyncMc = itemInfo.HasDisabledNotice || (itemPlan.Conflicts != null && itemPlan.Conflicts.Any(c =>
                c != null &&
                (c.Kind == WorkshopConflictKind.SamePathDisabled ||
                 c.Kind == WorkshopConflictKind.DuplicateDllDisabledElsewhere)));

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
                    {
                        throw new InvalidDataException(
                            $"无法读取工坊压缩包：{itemPlan.WorkshopId}（{cls.UnsupportedMessage ?? cls.UnsupportedReason.ToString()}）");
                    }

                    archiveStream = new FileStream(cls.SourceArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);
                }

                foreach (var f in plannedFiles)
                {
                    WritePlannedFile(gameDir, itemPlan.WorkshopId, archive, f, shouldSyncMc,
                        ledger, affectedOwners, newLedgerFiles, summary.Warnings, onProgress, percent);
                }
            }
            finally
            {
                archive?.Dispose();
                if (archive == null) archiveStream?.Dispose();
            }

            WorkshopSyncCleanup.CleanDuplicateDllConflicts(gameDir, itemPlan, ledger, affectedOwners, summary.Warnings);
            if (oldEntry != null)
            {
                WorkshopSyncCleanup.CleanObsoleteFilesOnUpdate(gameDir, itemPlan, oldFiles, newLedgerFiles, ledger, summary.Warnings, onProgress, percent);
            }

            ledger.Entries[itemPlan.WorkshopId] = new WorkshopLedgerEntry
            {
                WorkshopId = itemPlan.WorkshopId,
                Title = !string.IsNullOrWhiteSpace(itemInfo.Title) ? itemInfo.Title : itemPlan.Title,
                AcfManifest = itemInfo.AcfManifest,
                AcfTimeUpdated = itemInfo.AcfTimeUpdated,
                ContentFingerprint = itemInfo.ContentFingerprint,
                InstalledAtUtc = DateTime.UtcNow,
                Files = newLedgerFiles
            };
            foreach (var ownerId in affectedOwners)
            {
                if (ledger.Entries.TryGetValue(ownerId, out var ownerEntry) &&
                    (ownerEntry?.Files == null || ownerEntry.Files.All(f => f == null || f.IsConfig)))
                {
                    ledger.Entries.Remove(ownerId);
                }
            }

            WorkshopLedger.Save(gameDir, ledger);
        }

        private static void WritePlannedFile(
            string gameDir,
            string workshopId,
            ZipArchive archive,
            PlannedFileEntry fileEntry,
            bool shouldSyncMc,
            WorkshopLedgerDocument ledger,
            HashSet<string> affectedOwners,
            List<WorkshopLedgerFile> newLedgerFiles,
            IList<string> warnings,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            var targetRel = WorkshopLedger.NormalizeRelPath(fileEntry.TargetRelPath);
            var destPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, targetRel);
            if (fileEntry.IsConfig || FileOps.IsCfgPath(targetRel))
            {
                if (File.Exists(destPath))
                {
                    WorkshopSyncHelpers.Emit(onProgress, percent, "保留配置", "info", $"已保留玩家配置：{targetRel}");
                }
                else
                {
                    using (var source = WorkshopSyncHelpers.OpenSourceStream(archive, fileEntry))
                    {
                        FileOps.WriteStreamAtomic(destPath, source, onlyIfDoesntExist: true, out _);
                    }
                }

                WorkshopSyncHelpers.UpsertLedgerFile(newLedgerFiles, new WorkshopLedgerFile { RelPath = targetRel, Sha256 = null, IsConfig = true });
                return;
            }

            using (var source = WorkshopSyncHelpers.OpenSourceStream(archive, fileEntry))
            {
                FileOps.WriteStreamAtomic(destPath, source, onlyIfDoesntExist: false, out _);
            }

            var sha = WorkshopLedger.ComputeFileSha256(destPath);
            var disabledPath = destPath + WorkshopSyncHelpers.DisabledSuffix;
            var hadDisabledCopy = File.Exists(disabledPath);
            if (hadDisabledCopy)
            {
                FileOps.DeleteFileIfExists(disabledPath, forbidCfg: true);
            }

            WorkshopSyncHelpers.UpsertLedgerFile(newLedgerFiles, new WorkshopLedgerFile { RelPath = targetRel, Sha256 = sha, IsConfig = false });
            WorkshopSyncHelpers.TransferOwnershipFromOtherEntries(ledger, workshopId, targetRel, affectedOwners);
            if (hadDisabledCopy || shouldSyncMc)
            {
                WorkshopSyncHelpers.CoordinateModCenterForPluginRelPath(gameDir, targetRel, warnings);
            }
        }
    }
}
