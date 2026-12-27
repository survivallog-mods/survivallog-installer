using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;

namespace SurvivalLog.Installer.Core.Workshop
{
    internal static class WorkshopSyncHelpers
    {
        internal const string PluginsPrefix = "BepInEx/plugins/";
        internal const string PatchersPrefix = "BepInEx/patchers/";
        internal const string ModsPrefix = "Mods/";
        internal const string DisabledSuffix = ".disabled";

        internal static (bool Exists, bool IsModified, bool IsDisabledCopy, string ActualRelPath, string ActualSha256)
            InspectFileCopies(string destPath, string relPath, string expectedSha256)
        {
            var disabledPath = destPath + DisabledSuffix;
            var activeExists = File.Exists(destPath);
            var disabledExists = File.Exists(disabledPath);
            if (!activeExists && !disabledExists)
            {
                return (false, false, false, null, null);
            }

            var hasExpected = !string.IsNullOrEmpty(expectedSha256);
            string activeSha = null;
            if (activeExists)
            {
                activeSha = WorkshopLedger.ComputeFileSha256(destPath);
                if (hasExpected && !string.Equals(activeSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return (true, true, false, relPath, activeSha);
                }
            }

            if (disabledExists)
            {
                var disabledSha = WorkshopLedger.ComputeFileSha256(disabledPath);
                if (hasExpected && !string.Equals(disabledSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return (true, true, true, relPath + DisabledSuffix, disabledSha);
                }

                if (!activeExists)
                {
                    return (true, false, true, relPath + DisabledSuffix, disabledSha);
                }
            }

            return (true, false, false, relPath, activeSha);
        }

        internal static bool IsAnyCopyModified(string destPath, string expectedSha256)
        {
            if (string.IsNullOrEmpty(expectedSha256))
            {
                return false;
            }

            foreach (var candidate in new[] { destPath, destPath + DisabledSuffix })
            {
                if (File.Exists(candidate) &&
                    !string.Equals(WorkshopLedger.ComputeFileSha256(candidate), expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool HasApprovedExternalOverwrite(WorkshopSyncItemPlan itemPlan, string relPath)
        {
            return itemPlan.Conflicts != null && itemPlan.Conflicts.Any(c =>
                c != null &&
                c.Kind == WorkshopConflictKind.ExternallyModifiedOnUpdate &&
                string.Equals(WorkshopLedger.NormalizeRelPath(c.TargetRelPath), relPath, StringComparison.OrdinalIgnoreCase));
        }

        internal static void TransferOwnershipFromOtherEntries(
            WorkshopLedgerDocument ledger,
            string newOwnerId,
            string relPath,
            HashSet<string> affectedOwners)
        {
            foreach (var kv in ledger.Entries)
            {
                if (string.Equals(kv.Key, newOwnerId, StringComparison.OrdinalIgnoreCase) || kv.Value?.Files == null)
                {
                    continue;
                }

                var removed = kv.Value.Files.RemoveAll(f =>
                    f != null &&
                    !f.IsConfig &&
                    string.Equals(WorkshopLedger.NormalizeRelPath(f.RelPath), relPath, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    affectedOwners.Add(kv.Key);
                }
            }
        }

        internal static bool IsClaimedByOtherEntry(WorkshopLedgerDocument ledger, string ownerId, string relPath)
        {
            return ledger.Entries.Any(kv =>
                !string.Equals(kv.Key, ownerId, StringComparison.OrdinalIgnoreCase) &&
                kv.Value?.Files != null &&
                kv.Value.Files.Any(f =>
                    f != null &&
                    !f.IsConfig &&
                    string.Equals(WorkshopLedger.NormalizeRelPath(f.RelPath), relPath, StringComparison.OrdinalIgnoreCase)));
        }

        internal static void CoordinateModCenterForPluginRelPath(string gameDir, string relPath, IList<string> warnings)
        {
            var normalized = WorkshopLedger.NormalizeRelPath(relPath);
            if (!normalized.StartsWith(PluginsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var pluginRel = StripDisabledSuffix(normalized.Substring(PluginsPrefix.Length));
            if (string.IsNullOrWhiteSpace(pluginRel) || !pluginRel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ModCenterCoordinator.ClearDisabledMarker(gameDir, pluginRel);
            ModCenterCoordinator.RemoveConflictingPendingOps(gameDir, pluginRel, warnings);
        }

        internal static bool IsRemovableWorkshopPath(string relPath)
        {
            if (!WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(relPath))
            {
                return false;
            }

            var normalized = WorkshopLedger.NormalizeRelPath(relPath);
            return normalized.StartsWith(PluginsPrefix, StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith(PatchersPrefix, StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith(ModsPrefix, StringComparison.OrdinalIgnoreCase);
        }

        internal static void PruneEmptyParentDirs(string gameDir, string deletedFileFullPath)
        {
            var pluginsRoot = Path.GetFullPath(Path.Combine(gameDir, "BepInEx", "plugins"));
            var patchersRoot = Path.GetFullPath(Path.Combine(gameDir, "BepInEx", "patchers"));
            var modsRoot = Path.GetFullPath(Path.Combine(gameDir, "Mods"));
            var root = FileOps.IsPathUnderDirectory(pluginsRoot, deletedFileFullPath)
                ? pluginsRoot
                : (FileOps.IsPathUnderDirectory(patchersRoot, deletedFileFullPath)
                    ? patchersRoot
                    : (FileOps.IsPathUnderDirectory(modsRoot, deletedFileFullPath) ? modsRoot : null));
            if (root == null)
            {
                return;
            }

            var dir = Path.GetDirectoryName(Path.GetFullPath(deletedFileFullPath));
            while (!string.IsNullOrEmpty(dir) &&
                   FileOps.IsPathUnderDirectory(root, dir) &&
                   FileOps.TryDeleteDirectoryIfEmpty(dir))
            {
                dir = Path.GetDirectoryName(dir);
            }
        }

        internal static Stream OpenSourceStream(ZipArchive archive, PlannedFileEntry fileEntry)
        {
            if (archive != null)
            {
                var zipEntry = string.IsNullOrEmpty(fileEntry.SourceEntryName)
                    ? null
                    : archive.GetEntry(fileEntry.SourceEntryName);
                if (zipEntry == null)
                {
                    throw new InvalidDataException($"压缩包内未找到预期文件：{fileEntry.SourceEntryName}");
                }

                return zipEntry.Open();
            }

            if (string.IsNullOrWhiteSpace(fileEntry.SourceDiskPath) || !File.Exists(fileEntry.SourceDiskPath))
            {
                throw new FileNotFoundException($"未找到工坊源文件：{fileEntry.SourceDiskPath}", fileEntry.SourceDiskPath);
            }

            return new FileStream(fileEntry.SourceDiskPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        internal static void UpsertLedgerFile(List<WorkshopLedgerFile> files, WorkshopLedgerFile file)
        {
            var idx = files.FindIndex(f => string.Equals(f.RelPath, file.RelPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                files[idx] = file;
            }
            else
            {
                files.Add(file);
            }
        }

        internal static string StripDisabledSuffix(string relPath)
        {
            return relPath.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
                ? relPath.Substring(0, relPath.Length - DisabledSuffix.Length)
                : relPath;
        }

        internal static string Label(string title, string workshopId)
        {
            return string.IsNullOrWhiteSpace(title) ? workshopId : title;
        }

        internal static int NextPercent(int completed, int total)
        {
            if (total <= 0)
            {
                return 100;
            }

            return Math.Min(99, (int)Math.Round(completed * 95.0 / total));
        }

        internal static WorkshopExecutionSummary Fail(
            WorkshopExecutionSummary summary,
            string errorMessage,
            Action<ProgressEvent> onProgress,
            int percent,
            string stage)
        {
            summary.Success = false;
            summary.ErrorMessage = errorMessage;
            Emit(onProgress, percent, stage, "error", errorMessage);
            return summary;
        }

        internal static void Emit(
            Action<ProgressEvent> onProgress,
            int percent,
            string stage,
            string level,
            string message)
        {
            onProgress?.Invoke(new ProgressEvent
            {
                Percent = Math.Max(0, Math.Min(100, percent)),
                Stage = stage,
                LogLevel = level,
                Message = message
            });
        }
    }
}
