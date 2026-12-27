using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Plan;
using SurvivalLog.Installer.Core.Scan;
using SurvivalLog.Installer.Core.Steam;

namespace SurvivalLog.Installer.App
{
    internal static class SilentCliRunner
    {
        private sealed class CliOptions
        {
            public string GameDir { get; set; }
            public string PayloadDir { get; set; }
            public string Preset { get; set; }
            public List<string> Components { get; } = new List<string>();
            public bool HasComponentsArg { get; set; }
            public bool QaSubModified { get; set; }
            public List<string> QaSubs { get; } = new List<string>();
            public string ConflictMode { get; set; }
            public bool UnselectedUninstall { get; set; }
            public bool UninstallAll { get; set; }
            public bool HasUninstallArg { get; set; }
            public List<string> UninstallIds { get; } = new List<string>();
            public bool SkipProcessCheck { get; set; }
        }

        public static int Run(string[] args)
        {
            if (!TryParseArgs(args, out var opts, out var argError))
            {
                Console.Error.WriteLine("[ERROR] " + argError);
                return 1;
            }

            IPayloadSource payload;
            CatalogDocument catalog;
            try
            {
                var exePath = Assembly.GetExecutingAssembly().Location;
                payload = PayloadSource.OpenAuto(exePath, opts.PayloadDir);
                catalog = CatalogLoader.LoadFromJson(payload.ReadCatalogJson());
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[ERROR] 载荷或清单加载失败：" + ex.Message);
                return 2;
            }

            using (payload)
            {
                if (!ValidateCatalogArgs(opts, catalog, out var qaSubs, out var selectedIds, out var validationError))
                {
                    Console.Error.WriteLine("[ERROR] " + validationError);
                    return 1;
                }

                try
                {
                    var discovery = SteamLocator.DiscoverGameAndLibraries();
                    Func<string, bool> runningOverride = opts.SkipProcessCheck ? _ => false : (Func<string, bool>)null;
                    var scan = LocalScanner.Scan(opts.GameDir, catalog, discovery.SteamLibraries, runningOverride);

                    ExecutionSummary summary;
                    if (opts.UninstallAll || opts.HasUninstallArg)
                    {
                        var ids = opts.UninstallAll ? Enumerable.Empty<string>() : opts.UninstallIds;
                        summary = UninstallEngine.UninstallItems(
                            catalog,
                            scan,
                            ids,
                            opts.UninstallAll,
                            WriteProgress,
                            opts.SkipProcessCheck);
                    }
                    else
                    {
                        var plan = BuildPlan(catalog, scan, selectedIds, opts);
                        var execOptions = new InstallExecutionOptions
                        {
                            QuickActionSubs = opts.QaSubModified ? qaSubs : null,
                            QuickActionSubModified = opts.QaSubModified,
                            SkipProcessCheckForTest = opts.SkipProcessCheck
                        };
                        summary = InstallEngine.Execute(catalog, payload, scan, plan, execOptions, WriteProgress);
                    }

                    if (!summary.Success)
                    {
                        Console.Error.WriteLine("[ERROR] " + (summary.ErrorMessage ?? "执行失败。"));
                        return 3;
                    }

                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[ERROR] 执行异常：" + ex.Message);
                    return 3;
                }
            }
        }

        private static bool TryParseArgs(string[] args, out CliOptions opts, out string error)
        {
            opts = new CliOptions();
            error = null;

            for (var i = 0; i < args.Length; i++)
            {
                var token = args[i];
                if (string.Equals(token, "--silent", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(token, "--unselected-uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    opts.UnselectedUninstall = true;
                    continue;
                }

                if (string.Equals(token, "--uninstall-all", StringComparison.OrdinalIgnoreCase))
                {
                    opts.UninstallAll = true;
                    continue;
                }

                if (string.Equals(token, "--skip-process-check", StringComparison.OrdinalIgnoreCase))
                {
                    opts.SkipProcessCheck = true;
                    continue;
                }

                if (string.Equals(token, "--dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    opts.GameDir = val;
                    continue;
                }

                if (string.Equals(token, "--payload-dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    opts.PayloadDir = val;
                    continue;
                }

                if (string.Equals(token, "--preset", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    if (!string.Equals(val, "recommended", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(val, "full", StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"无效的 --preset 值：{val}（仅支持 recommended 或 full）。";
                        return false;
                    }

                    opts.Preset = val.ToLowerInvariant();
                    continue;
                }

                if (string.Equals(token, "--components", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    opts.HasComponentsArg = true;
                    AddCsvItems(opts.Components, val);
                    continue;
                }

                if (string.Equals(token, "--qa-subs", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    opts.QaSubModified = true;
                    AddCsvItems(opts.QaSubs, val);
                    continue;
                }

                if (string.Equals(token, "--conflict", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    var normalized = val.ToLowerInvariant();
                    if (normalized != "overwrite" && normalized != "skip" && normalized != "remove-local")
                    {
                        error = $"无效的 --conflict 值：{val}（仅支持 overwrite / skip / remove-local）。";
                        return false;
                    }

                    opts.ConflictMode = normalized;
                    continue;
                }

                if (string.Equals(token, "--uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    opts.HasUninstallArg = true;
                    AddCsvItems(opts.UninstallIds, val);
                    continue;
                }

                error = $"未知参数：{token}";
                return false;
            }

            if (string.IsNullOrWhiteSpace(opts.GameDir))
            {
                error = "缺少必需参数 --dir <游戏目录>。";
                return false;
            }

            var isUninstall = opts.UninstallAll || opts.HasUninstallArg;
            if (opts.UninstallAll && opts.HasUninstallArg)
            {
                error = "--uninstall-all 与 --uninstall 不能同时使用。";
                return false;
            }

            if (opts.HasUninstallArg && opts.UninstallIds.Count == 0)
            {
                error = "--uninstall 至少需要指定一个 MOD ID。";
                return false;
            }

            var hasInstallFlags = opts.Preset != null || opts.HasComponentsArg || opts.QaSubModified ||
                                  opts.ConflictMode != null || opts.UnselectedUninstall;
            if (isUninstall && hasInstallFlags)
            {
                error = "卸载参数不能与安装参数同时使用。";
                return false;
            }

            if (!isUninstall && opts.Preset == null && !opts.HasComponentsArg)
            {
                error = "请至少指定 --preset、--components、--uninstall 或 --uninstall-all。";
                return false;
            }

            return true;
        }

        private static bool ValidateCatalogArgs(
            CliOptions opts,
            CatalogDocument catalog,
            out Dictionary<string, bool> qaSubs,
            out HashSet<string> selectedIds,
            out string error)
        {
            qaSubs = null;
            selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            error = null;

            var validItemIds = new HashSet<string>(
                catalog.Items.Select(item => item.Id),
                StringComparer.OrdinalIgnoreCase);

            foreach (var id in opts.UninstallIds)
            {
                if (!validItemIds.Contains(id))
                {
                    error = $"清单中不存在指定的卸载项：{id}";
                    return false;
                }
            }

            if (opts.Preset != null)
            {
                foreach (var item in catalog.Items)
                {
                    if (item.Presets != null && item.Presets.Any(p => string.Equals(p, opts.Preset, StringComparison.OrdinalIgnoreCase)))
                    {
                        selectedIds.Add(item.Id);
                    }
                }
            }

            foreach (var id in opts.Components)
            {
                if (!validItemIds.Contains(id))
                {
                    error = $"清单中不存在指定的组件：{id}";
                    return false;
                }

                selectedIds.Add(id);
            }

            if (!opts.UninstallAll && !opts.HasUninstallArg && selectedIds.Count == 0)
            {
                error = "未选中任何有效组件。";
                return false;
            }

            if (opts.QaSubModified)
            {
                var validSubs = new HashSet<string>(
                    QuickActionCfgKeys.Entries.Select(e => e.SubId),
                    StringComparer.OrdinalIgnoreCase);
                qaSubs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in QuickActionCfgKeys.Entries)
                {
                    qaSubs[entry.SubId] = false;
                }

                foreach (var sub in opts.QaSubs)
                {
                    if (!validSubs.Contains(sub))
                    {
                        error = $"无效的 --qa-subs 子项：{sub}";
                        return false;
                    }

                    qaSubs[sub] = true;
                }
            }

            return true;
        }

        private static InstallPlan BuildPlan(
            CatalogDocument catalog,
            LocalScanResult scan,
            HashSet<string> selectedIds,
            CliOptions opts)
        {
            var input = new PlanInput { SelectedIds = selectedIds };
            if (opts.ConflictMode != null || opts.UnselectedUninstall)
            {
                var initial = InstallPlanner.Build(catalog, scan, input);
                if (opts.ConflictMode != null)
                {
                    foreach (var conflict in initial.Conflicts)
                    {
                        input.ConflictDecisions[conflict.Mod.Id] = ResolveConflictDecision(opts.ConflictMode, conflict);
                    }
                }

                if (opts.UnselectedUninstall)
                {
                    foreach (var unselected in initial.UnselectedInstalled)
                    {
                        input.UnselectedDecisions[unselected.Mod.Id] = UnselectedAction.Uninstall;
                    }
                }
            }

            return InstallPlanner.Build(catalog, scan, input);
        }

        private static ConflictAction ResolveConflictDecision(string mode, ConflictItem conflict)
        {
            if (mode == "overwrite")
            {
                return ConflictAction.Overwrite;
            }

            if (mode == "skip")
            {
                return ConflictAction.Skip;
            }

            return conflict.Kind == ConflictKind.DualLocalAndWorkshop
                ? ConflictAction.RemoveLocalUseWorkshop
                : conflict.DefaultAction;
        }

        private static bool TryReadValue(string[] args, ref int index, string flag, out string value, out string error)
        {
            value = null;
            error = null;
            if (index + 1 >= args.Length)
            {
                error = $"参数 {flag} 缺少取值。";
                return false;
            }

            value = args[++index];
            return true;
        }

        private static void AddCsvItems(List<string> target, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            foreach (var part in raw.Split(','))
            {
                var trimmed = part.Trim();
                if (trimmed.Length > 0)
                {
                    target.Add(trimmed);
                }
            }
        }

        private static void WriteProgress(ProgressEvent evt)
        {
            var line = $"[{evt.Percent,3}%] [{evt.LogLevel}] {evt.Stage}: {evt.Message}";
            if (string.Equals(evt.LogLevel, "error", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine(line);
            }
            else
            {
                Console.Out.WriteLine(line);
            }
        }
    }
}
