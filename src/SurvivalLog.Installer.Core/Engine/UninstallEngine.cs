using System;
using System.Collections.Generic;
using System.IO;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Scan;

namespace SurvivalLog.Installer.Core.Engine
{
    public static class UninstallEngine
    {
        private static readonly string[] BaseFiles =
        {
            "winhttp.dll",
            "doorstop_config.ini",
            ".doorstop_version",
            LocalScanner.BaseVersionMarkerRelPath
        };

        private static readonly string[] BaseDirectories =
        {
            "dotnet",
            @"BepInEx\core",
            @"BepInEx\unity-libs",
            @"BepInEx\interop"
        };

        public static ExecutionSummary UninstallItems(
            CatalogDocument catalog,
            LocalScanResult scan,
            IEnumerable<string> itemIds,
            bool purgeAll,
            Action<ProgressEvent> onProgress = null,
            bool skipProcessCheckForTest = false)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (scan == null) throw new ArgumentNullException(nameof(scan));

            var summary = new ExecutionSummary();
            if (!FileOps.EnsureWritableGameDir(scan.GameDir, skipProcessCheckForTest, out var preflightError))
            {
                summary.ErrorMessage = preflightError;
                Emit(onProgress, 0, "检查环境", "error", preflightError);
                return summary;
            }

            var gameDir = scan.GameDir;
            var targetIds = ToIgnoreCaseSet(itemIds);
            var itemsToProcess = new List<CatalogItem>();

            foreach (var item in catalog.Items)
            {
                if (item == null || string.Equals(item.Format, "base", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (purgeAll || targetIds.Contains(item.Id))
                {
                    itemsToProcess.Add(item);
                }
            }

            var removeBase = (purgeAll || targetIds.Contains("base")) && scan.BaseState != BaseInstallState.NotInstalled;
            var totalSteps = itemsToProcess.Count + (removeBase ? 1 : 0) + (purgeAll ? 1 : 0);
            var completed = 0;

            try
            {
                Emit(onProgress, 0, "开始卸载", "info", purgeAll ? "正在执行一键恢复纯净游戏..." : "正在卸载所选 MOD...");

                foreach (var item in itemsToProcess)
                {
                    var pct = NextPercent(completed, totalSteps);
                    var warnings = new List<string>();
                    var removePendingIfMissing = !purgeAll || scan.InstalledMods.ContainsKey(item.Id);
                    if (RemoveSingleItem(gameDir, item, scan, removePendingIfMissing, warnings))
                    {
                        summary.Uninstalled++;
                        Emit(onProgress, pct, "卸载 MOD", "ok", $"已卸载：{item.Name}");
                    }

                    foreach (var warning in warnings)
                    {
                        Emit(onProgress, pct, "协调管理中心", "warn", warning);
                    }

                    completed++;
                }

                if (removeBase)
                {
                    var pct = NextPercent(completed, totalSteps);
                    if (RemoveBase(gameDir))
                    {
                        summary.Uninstalled++;
                        Emit(onProgress, pct, "卸载基座", "ok", "已移除 BepInEx 框架基座。");
                    }

                    completed++;
                }

                if (purgeAll)
                {
                    var pct = NextPercent(completed, totalSteps);
                    CleanRetiredSuiteFiles(gameDir, catalog.RetiredSuiteFiles, onProgress, pct);
                    FileOps.TryDeleteDirectoryIfEmpty(Path.Combine(gameDir, "MOD说明"));
                    completed++;
                }

                summary.Success = true;
                Emit(onProgress, 100, "卸载完成", "ok", "卸载完成，个人配置与存档已保留。");
            }
            catch (Exception ex)
            {
                summary.Success = false;
                summary.ErrorMessage = ex.Message;
                Emit(onProgress, NextPercent(completed, totalSteps), "卸载失败", "error", ex.Message);
            }

            return summary;
        }

        internal static bool RemoveSingleItem(
            string gameDir,
            CatalogItem item,
            LocalScanResult scan,
            bool removePendingOpsIfMissing,
            IList<string> warnings)
        {
            if (string.Equals(item.Format, "bepinex", StringComparison.OrdinalIgnoreCase))
            {
                return RemoveBepInExMod(gameDir, item, removePendingOpsIfMissing, warnings);
            }

            if (string.Equals(item.Format, "official", StringComparison.OrdinalIgnoreCase))
            {
                return RemoveOfficialMod(gameDir, item, scan);
            }

            return false;
        }

        internal static bool RemoveOfficialMod(string gameDir, CatalogItem item, LocalScanResult scan)
        {
            var modsDir = Path.Combine(gameDir, "Mods");
            if (scan != null &&
                scan.InstalledMods.TryGetValue(item.Id, out var localInfo) &&
                !string.IsNullOrWhiteSpace(localInfo.ActualPath) &&
                FileOps.IsPathUnderDirectory(modsDir, localInfo.ActualPath) &&
                Directory.Exists(localInfo.ActualPath))
            {
                return FileOps.TryDeleteDirectory(localInfo.ActualPath);
            }

            if (string.IsNullOrWhiteSpace(item.FolderName))
            {
                return false;
            }

            var fallbackDir = SafeZipExtractor.ResolveSafeDestPath(modsDir, item.FolderName);
            if (!Directory.Exists(fallbackDir))
            {
                return false;
            }

            var foundId = FileOps.ReadOfficialModId(fallbackDir);
            if (!string.Equals(foundId, item.OfficialId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return FileOps.TryDeleteDirectory(fallbackDir);
        }

        private static bool RemoveBepInExMod(
            string gameDir,
            CatalogItem item,
            bool removePendingOpsIfMissing,
            IList<string> warnings)
        {
            var removed = false;
            var pluginsDir = Path.Combine(gameDir, "BepInEx", "plugins");
            if (!string.IsNullOrWhiteSpace(item.DllName))
            {
                var dllPath = SafeZipExtractor.ResolveSafeDestPath(pluginsDir, item.DllName);
                var disabledPath = SafeZipExtractor.ResolveSafeDestPath(pluginsDir, item.DllName + ".disabled");
                removed |= FileOps.DeleteFileIfExists(dllPath, forbidCfg: true);
                removed |= FileOps.DeleteFileIfExists(disabledPath, forbidCfg: true);
            }

            if (item.ExtraDeployFiles != null)
            {
                foreach (var extra in item.ExtraDeployFiles)
                {
                    if (string.IsNullOrWhiteSpace(extra) || FileOps.IsCfgPath(extra))
                    {
                        continue;
                    }

                    var extraPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, extra);
                    removed |= FileOps.DeleteFileIfExists(extraPath, forbidCfg: true);
                }
            }

            if (!string.IsNullOrWhiteSpace(item.ReadmeDestName))
            {
                var readmePath = SafeZipExtractor.ResolveSafeDestPath(
                    Path.Combine(gameDir, "MOD说明"),
                    item.ReadmeDestName);
                removed |= FileOps.DeleteFileIfExists(readmePath, forbidCfg: true);
            }

            if (!string.IsNullOrWhiteSpace(item.DllName) && (removed || removePendingOpsIfMissing))
            {
                ModCenterCoordinator.RemoveConflictingPendingOps(gameDir, item.DllName, warnings);
            }

            return removed;
        }

        private static bool RemoveBase(string gameDir)
        {
            var removed = false;
            foreach (var relFile in BaseFiles)
            {
                var fullPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, relFile);
                removed |= FileOps.DeleteFileIfExists(fullPath, forbidCfg: true);
            }

            foreach (var relDir in BaseDirectories)
            {
                var fullDir = SafeZipExtractor.ResolveSafeDestPath(gameDir, relDir);
                removed |= FileOps.TryDeleteDirectory(fullDir);
            }

            return removed;
        }

        private static void CleanRetiredSuiteFiles(
            string gameDir,
            IList<string> retiredSuiteFiles,
            Action<ProgressEvent> onProgress,
            int percent)
        {
            if (retiredSuiteFiles == null)
            {
                return;
            }

            foreach (var rel in retiredSuiteFiles)
            {
                if (string.IsNullOrWhiteSpace(rel))
                {
                    continue;
                }

                if (FileOps.IsCfgPath(rel))
                {
                    Emit(onProgress, percent, "清理退役文件", "warn", $"已防御性跳过配置文件：{rel}");
                    continue;
                }

                var fullPath = SafeZipExtractor.ResolveSafeDestPath(gameDir, rel);
                if (FileOps.DeleteFileIfExists(fullPath, forbidCfg: true))
                {
                    Emit(onProgress, percent, "清理退役文件", "info", $"已清理退役文件：{rel}");
                }
            }
        }

        private static HashSet<string> ToIgnoreCaseSet(IEnumerable<string> values)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (values == null)
            {
                return set;
            }

            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    set.Add(value);
                }
            }

            return set;
        }

        private static int NextPercent(int completed, int total)
        {
            if (total <= 0)
            {
                return 100;
            }

            return Math.Min(99, (int)Math.Round(completed * 95.0 / total));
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
