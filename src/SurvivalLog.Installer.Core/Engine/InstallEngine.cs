using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Plan;
using SurvivalLog.Installer.Core.Scan;

namespace SurvivalLog.Installer.Core.Engine
{
    public static class InstallEngine
    {
        public static ExecutionSummary Execute(
            CatalogDocument catalog,
            IPayloadSource payload,
            LocalScanResult scan,
            InstallPlan plan,
            InstallExecutionOptions options,
            Action<ProgressEvent> onProgress = null)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            var effectiveOptions = options ?? new InstallExecutionOptions();
            var summary = new ExecutionSummary();

            if (!FileOps.EnsureWritableGameDir(scan.GameDir, effectiveOptions.SkipProcessCheckForTest, out var preflightError))
            {
                summary.ErrorMessage = preflightError;
                Emit(onProgress, 0, "检查环境", "error", preflightError);
                return summary;
            }

            var gameDir = scan.GameDir;
            var unselectedToRemove = plan.UnselectedInstalled
                .Where(u => u != null && u.Mod != null && u.Action == UnselectedAction.Uninstall)
                .ToList();
            var totalSteps = plan.FreshInstalls.Count + plan.Conflicts.Count + unselectedToRemove.Count;
            var completed = 0;

            try
            {
                Emit(onProgress, 0, "准备安装", "info", "环境检查通过，开始执行安装计划。");

                foreach (var item in plan.FreshInstalls)
                {
                    DeployItem(gameDir, catalog, payload, scan, item, effectiveOptions, summary, onProgress, NextPercent(completed, totalSteps));
                    summary.Added++;
                    completed++;
                }

                foreach (var conflict in plan.Conflicts)
                {
                    var item = conflict.Mod;
                    var pct = NextPercent(completed, totalSteps);
                    if (conflict.Action == ConflictAction.Skip)
                    {
                        summary.Skipped++;
                        Emit(onProgress, pct, "跳过冲突", "info", $"已跳过：{item.Name}");
                    }
                    else if (conflict.Action == ConflictAction.RemoveLocalUseWorkshop)
                    {
                        if (UninstallEngine.RemoveOfficialMod(gameDir, item, scan))
                        {
                            summary.Uninstalled++;
                            Emit(onProgress, pct, "切换工坊版", "ok", $"已移除本地副本以启用工坊版：{item.Name}");
                        }
                        else
                        {
                            Emit(onProgress, pct, "切换工坊版", "warn", $"未找到可移除的本地副本：{item.Name}");
                        }
                    }
                    else
                    {
                        DeployItem(gameDir, catalog, payload, scan, item, effectiveOptions, summary, onProgress, pct);
                        summary.Overwritten++;
                    }

                    completed++;
                }

                foreach (var entry in unselectedToRemove)
                {
                    var warnings = new List<string>();
                    var removed = UninstallEngine.RemoveSingleItem(
                        gameDir,
                        entry.Mod,
                        scan,
                        removePendingOpsIfMissing: true,
                        warnings);
                    EmitWarnings(onProgress, NextPercent(completed, totalSteps), "顺带卸载", warnings);

                    if (removed)
                    {
                        summary.Uninstalled++;
                        Emit(onProgress, NextPercent(completed, totalSteps), "顺带卸载", "ok", $"已卸载：{entry.Mod.Name}");
                    }

                    completed++;
                }

                summary.Success = true;
                Emit(onProgress, 100, "安装完成", "ok", "全部操作已完成。");
            }
            catch (Exception ex)
            {
                summary.Success = false;
                summary.ErrorMessage = ex.Message;
                Emit(onProgress, NextPercent(completed, totalSteps), "安装失败", "error", ex.Message);
            }

            return summary;
        }

        private static void DeployItem(
            string gameDir,
            CatalogDocument catalog,
            IPayloadSource payload,
            LocalScanResult scan,
            CatalogItem item,
            InstallExecutionOptions options,
            ExecutionSummary summary,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            if (string.Equals(item.Format, "base", StringComparison.OrdinalIgnoreCase))
            {
                DeployBase(gameDir, catalog, payload, item, onProgress, percent);
                summary.WroteBepInEx = true;
                return;
            }

            if (string.Equals(item.Format, "bepinex", StringComparison.OrdinalIgnoreCase))
            {
                DeployBepInEx(gameDir, payload, scan, item, options, onProgress, percent);
                summary.WroteBepInEx = true;
                return;
            }

            if (string.Equals(item.Format, "official", StringComparison.OrdinalIgnoreCase))
            {
                DeployOfficial(gameDir, payload, scan, item, onProgress, percent);
                summary.WroteOfficial = true;
                return;
            }

            throw new InvalidDataException($"不支持的 MOD 格式：{item.Format}（{item.Id}）");
        }

        private static void DeployBase(
            string gameDir,
            CatalogDocument catalog,
            IPayloadSource payload,
            CatalogItem item,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            Emit(onProgress, percent, "部署基座", "info", $"正在部署 {item.Name}...");
            ExtractZipToGame(gameDir, payload, item, readmeDestName: null, ignoreTopLevelReadme: true, onProgress, percent);

            var versionToWrite = !string.IsNullOrWhiteSpace(catalog.BaseVersion) ? catalog.BaseVersion : item.Version;
            var markerPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, LocalScanner.BaseVersionMarkerRelPath);
            FileOps.WriteUtf8NoBomAtomic(markerPath, versionToWrite);
            Emit(onProgress, percent, "部署基座", "ok", $"已部署基座并写入版本标记：{versionToWrite}");
        }

        private static void DeployBepInEx(
            string gameDir,
            IPayloadSource payload,
            LocalScanResult scan,
            CatalogItem item,
            InstallExecutionOptions options,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            Emit(onProgress, percent, "部署插件", "info", $"正在部署 {item.Name}...");

            var disabledPath = SafeZipExtractor.ResolveSafeDestPath(
                Path.Combine(gameDir, "BepInEx", "plugins"),
                item.DllName + ".disabled");
            FileOps.DeleteFileIfExists(disabledPath, forbidCfg: true);

            ModCenterCoordinator.ClearDisabledMarker(gameDir, item.DllName);
            var warnings = new List<string>();
            ModCenterCoordinator.RemoveConflictingPendingOps(gameDir, item.DllName, warnings);
            EmitWarnings(onProgress, percent, "协调管理中心", warnings);

            ExtractZipToGame(gameDir, payload, item, item.ReadmeDestName, ignoreTopLevelReadme: false, onProgress, percent);

            foreach (var legacyRel in item.LegacyCleanup)
            {
                if (string.IsNullOrWhiteSpace(legacyRel))
                {
                    continue;
                }

                var legacyPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, legacyRel);
                if (FileOps.DeleteFileIfExists(legacyPath, forbidCfg: false))
                {
                    Emit(onProgress, percent, "清理旧件", "info", $"已清理旧文件：{legacyRel}");
                }
            }

            if (string.Equals(item.Id, "QuickAction", StringComparison.OrdinalIgnoreCase) &&
                (!scan.HasQuickActionCfg || options.QuickActionSubModified))
            {
                var qaCfgPath = Path.Combine(gameDir, QuickActionCfgKeys.CfgRelativePath);
                QuickActionCfgEditor.ApplyFiveKeys(qaCfgPath, options.QuickActionSubs);
                Emit(onProgress, percent, "写入配置", "info", "已更新动作加速 5 项子配置。");
            }

            Emit(onProgress, percent, "部署插件", "ok", $"已部署：{item.Name}");
        }

        private static void DeployOfficial(
            string gameDir,
            IPayloadSource payload,
            LocalScanResult scan,
            CatalogItem item,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            Emit(onProgress, percent, "部署官方 MOD", "info", $"正在部署 {item.Name}...");

            var modsDir = Path.Combine(gameDir, "Mods");
            var targetDir = SafeZipExtractor.ResolveSafeDestPath(modsDir, item.FolderName);
            var stageDir = Path.Combine(modsDir, ".sl_stage_" + Guid.NewGuid().ToString("N"));
            var backupDir = Path.Combine(modsDir, ".sl_bak_" + Guid.NewGuid().ToString("N"));
            var movedOldToBackup = false;
            try
            {
                using (var zipStream = payload.OpenEntryStream(item.PayloadPath))
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false))
                {
                    Directory.CreateDirectory(stageDir);
                    foreach (var entry in archive.Entries)
                    {
                        if (IsDirectoryEntry(entry))
                        {
                            continue;
                        }

                        var destPath = SafeZipExtractor.ResolveSafeDestPath(stageDir, entry.FullName);
                        using (var entryStream = entry.Open())
                        {
                            FileOps.WriteStreamAtomic(destPath, entryStream, onlyIfDoesntExist: false, out _);
                        }
                    }
                }

                if (Directory.Exists(targetDir))
                {
                    Directory.Move(targetDir, backupDir);
                    movedOldToBackup = true;
                }

                try
                {
                    Directory.Move(stageDir, targetDir);
                }
                catch
                {
                    if (movedOldToBackup && !Directory.Exists(targetDir) && Directory.Exists(backupDir))
                    {
                        try
                        {
                            Directory.Move(backupDir, targetDir);
                            movedOldToBackup = false;
                        }
                        catch
                        {
                        }
                    }

                    throw;
                }

                if (movedOldToBackup)
                {
                    FileOps.BestEffortDeleteDirectory(backupDir);
                    movedOldToBackup = false;
                }

                if (scan.InstalledMods.TryGetValue(item.Id, out var localInfo) &&
                    !string.IsNullOrWhiteSpace(localInfo.ActualPath) &&
                    FileOps.IsPathUnderDirectory(modsDir, localInfo.ActualPath) &&
                    !string.Equals(Path.GetFullPath(localInfo.ActualPath), targetDir, StringComparison.OrdinalIgnoreCase))
                {
                    FileOps.TryDeleteDirectory(localInfo.ActualPath);
                }
            }
            finally
            {
                FileOps.BestEffortDeleteDirectory(stageDir);
            }

            Emit(onProgress, percent, "部署官方 MOD", "ok", $"已部署：{item.Name}");
        }

        private static void ExtractZipToGame(
            string gameDir,
            IPayloadSource payload,
            CatalogItem item,
            string readmeDestName,
            bool ignoreTopLevelReadme,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            using (var zipStream = payload.OpenEntryStream(item.PayloadPath))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false))
            {
                foreach (var entry in archive.Entries)
                {
                    if (IsDirectoryEntry(entry))
                    {
                        continue;
                    }

                    var relNormalized = SafeZipExtractor.NormalizeRelativePath(entry.FullName);
                    var destPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, entry.FullName);

                    if (string.Equals(relNormalized, "README.md", StringComparison.OrdinalIgnoreCase))
                    {
                        if (ignoreTopLevelReadme || string.IsNullOrWhiteSpace(readmeDestName))
                        {
                            continue;
                        }

                        var readmePath = SafeZipExtractor.ResolveSafeDestPath(
                            Path.Combine(gameDir, "MOD说明"),
                            readmeDestName);
                        using (var entryStream = entry.Open())
                        {
                            FileOps.WriteStreamAtomic(readmePath, entryStream, onlyIfDoesntExist: false, out _);
                        }

                        continue;
                    }

                    var onlyIfDoesntExist = FileOps.IsBepInExConfigCfg(relNormalized);
                    using (var entryStream = entry.Open())
                    {
                        FileOps.WriteStreamAtomic(destPath, entryStream, onlyIfDoesntExist, out var skipped);
                        if (skipped)
                        {
                            Emit(onProgress, percent, "保留配置", "info", $"已保留玩家配置：{relNormalized}");
                        }
                    }
                }
            }
        }

        private static bool IsDirectoryEntry(ZipArchiveEntry entry)
        {
            return string.IsNullOrEmpty(entry.Name) ||
                   entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                   entry.FullName.EndsWith("\\", StringComparison.Ordinal);
        }

        private static int NextPercent(int completed, int total)
        {
            if (total <= 0)
            {
                return 100;
            }

            return Math.Min(99, (int)Math.Round(completed * 95.0 / total));
        }

        private static void EmitWarnings(Action<ProgressEvent> onProgress, int percent, string stage, IList<string> warnings)
        {
            foreach (var warning in warnings)
            {
                Emit(onProgress, percent, stage, "warn", warning);
            }
        }

        private static void Emit(Action<ProgressEvent> onProgress, int percent, string stage, string level, string message)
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
