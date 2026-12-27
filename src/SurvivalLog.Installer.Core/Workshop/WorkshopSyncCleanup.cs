using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;

namespace SurvivalLog.Installer.Core.Workshop
{
    internal static class WorkshopSyncCleanup
    {
        internal static void CleanDuplicateDllConflicts(
            string gameDir,
            WorkshopSyncItemPlan itemPlan,
            WorkshopLedgerDocument ledger,
            HashSet<string> affectedOwners,
            IList<string> warnings)
        {
            foreach (var conflict in itemPlan.Conflicts ?? Enumerable.Empty<WorkshopConflict>())
            {
                if (conflict == null || string.IsNullOrWhiteSpace(conflict.ExistingRelPath) ||
                    (conflict.Kind != WorkshopConflictKind.DuplicateDllElsewhere &&
                     conflict.Kind != WorkshopConflictKind.DuplicateDllDisabledElsewhere))
                {
                    continue;
                }

                var existingRel = WorkshopLedger.NormalizeRelPath(conflict.ExistingRelPath);
                var baseRel = WorkshopSyncHelpers.StripDisabledSuffix(existingRel);
                if (FileOps.IsCfgPath(existingRel) ||
                    !WorkshopSyncHelpers.IsRemovableWorkshopPath(WorkshopSyncHelpers.StripDisabledSuffix(conflict.ExistingRelPath)) ||
                    !WorkshopSyncHelpers.IsRemovableWorkshopPath(baseRel))
                {
                    throw new InvalidDataException($"冲突清理路径不在允许范围内：{conflict.ExistingRelPath}");
                }

                var dest = SafeZipExtractor.ResolveSafeDestPath(gameDir, existingRel);
                if (FileOps.DeleteFileIfExists(dest, forbidCfg: true))
                {
                    WorkshopSyncHelpers.PruneEmptyParentDirs(gameDir, dest);
                }

                WorkshopSyncHelpers.TransferOwnershipFromOtherEntries(ledger, itemPlan.WorkshopId, existingRel, affectedOwners);
                if (!string.Equals(existingRel, baseRel, StringComparison.OrdinalIgnoreCase))
                {
                    WorkshopSyncHelpers.TransferOwnershipFromOtherEntries(ledger, itemPlan.WorkshopId, baseRel, affectedOwners);
                }

                WorkshopSyncHelpers.CoordinateModCenterForPluginRelPath(gameDir, existingRel, warnings);
            }
        }

        internal static void CleanObsoleteFilesOnUpdate(
            string gameDir,
            WorkshopSyncItemPlan itemPlan,
            List<WorkshopLedgerFile> oldFiles,
            List<WorkshopLedgerFile> newFiles,
            WorkshopLedgerDocument ledger,
            IList<string> warnings,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            var newPaths = new HashSet<string>(
                newFiles.Select(f => WorkshopLedger.NormalizeRelPath(f.RelPath)),
                StringComparer.OrdinalIgnoreCase);

            foreach (var oldFile in oldFiles)
            {
                if (oldFile == null || oldFile.IsConfig || string.IsNullOrWhiteSpace(oldFile.RelPath))
                {
                    continue;
                }

                var oldRel = WorkshopLedger.NormalizeRelPath(oldFile.RelPath);
                if (newPaths.Contains(oldRel) || FileOps.IsCfgPath(oldRel) ||
                    !WorkshopSyncHelpers.IsRemovableWorkshopPath(oldRel) ||
                    WorkshopSyncHelpers.IsClaimedByOtherEntry(ledger, itemPlan.WorkshopId, oldRel))
                {
                    continue;
                }

                var approved = WorkshopSyncHelpers.HasApprovedExternalOverwrite(itemPlan, oldRel);
                var oldDest = SafeZipExtractor.ResolveSafeDestPath(gameDir, oldRel);
                var deletedAny = false;
                foreach (var candidatePath in new[] { oldDest, oldDest + WorkshopSyncHelpers.DisabledSuffix })
                {
                    if (!File.Exists(candidatePath))
                    {
                        continue;
                    }

                    var unmodified = string.IsNullOrEmpty(oldFile.Sha256) ||
                        string.Equals(WorkshopLedger.ComputeFileSha256(candidatePath), oldFile.Sha256, StringComparison.OrdinalIgnoreCase);
                    if (!unmodified && !approved)
                    {
                        var warning = $"旧版本文件已被外部修改，已跳过自动清理：{oldRel}";
                        warnings?.Add(warning);
                        WorkshopSyncHelpers.Emit(onProgress, percent, "保留旧件", "warn", warning);
                        continue;
                    }

                    if (FileOps.DeleteFileIfExists(candidatePath, forbidCfg: true))
                    {
                        WorkshopSyncHelpers.PruneEmptyParentDirs(gameDir, candidatePath);
                        deletedAny = true;
                    }
                }

                if (deletedAny)
                {
                    WorkshopSyncHelpers.CoordinateModCenterForPluginRelPath(gameDir, oldRel, warnings);
                }
            }
        }

        internal static bool HasExternallyModifiedFiles(string gameDir, WorkshopLedgerEntry entry)
        {
            foreach (var lf in entry.Files ?? Enumerable.Empty<WorkshopLedgerFile>())
            {
                if (lf == null || lf.IsConfig || string.IsNullOrWhiteSpace(lf.RelPath))
                {
                    continue;
                }

                var rel = WorkshopLedger.NormalizeRelPath(lf.RelPath);
                if (WorkshopSyncHelpers.IsRemovableWorkshopPath(rel) &&
                    WorkshopSyncHelpers.IsAnyCopyModified(SafeZipExtractor.ResolveSafeDestPath(gameDir, rel), lf.Sha256))
                {
                    return true;
                }
            }

            return false;
        }

        internal static void DeleteEntryNonConfigFiles(
            string gameDir,
            string ownerId,
            WorkshopLedgerEntry entry,
            WorkshopLedgerDocument ledger,
            IList<string> warnings)
        {
            foreach (var lf in entry.Files ?? Enumerable.Empty<WorkshopLedgerFile>())
            {
                if (lf == null || lf.IsConfig || string.IsNullOrWhiteSpace(lf.RelPath))
                {
                    continue;
                }

                var rel = WorkshopLedger.NormalizeRelPath(lf.RelPath);
                if (FileOps.IsCfgPath(rel) || !WorkshopSyncHelpers.IsRemovableWorkshopPath(rel) ||
                    WorkshopSyncHelpers.IsClaimedByOtherEntry(ledger, ownerId, rel))
                {
                    continue;
                }

                var dest = SafeZipExtractor.ResolveSafeDestPath(gameDir, rel);
                var deletedActive = FileOps.DeleteFileIfExists(dest, forbidCfg: true);
                var deletedDisabled = FileOps.DeleteFileIfExists(dest + WorkshopSyncHelpers.DisabledSuffix, forbidCfg: true);
                if (deletedActive || deletedDisabled)
                {
                    WorkshopSyncHelpers.PruneEmptyParentDirs(gameDir, dest);
                    WorkshopSyncHelpers.CoordinateModCenterForPluginRelPath(gameDir, rel, warnings);
                }
            }
        }
    }
}
