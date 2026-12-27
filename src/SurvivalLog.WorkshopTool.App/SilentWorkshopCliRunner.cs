using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Steam;
using SurvivalLog.Installer.Core.Workshop;

namespace SurvivalLog.WorkshopTool.App
{
    internal static class SilentWorkshopCliRunner
    {
        private const int ExitOk = 0;
        private const int ExitRuntimeError = 1;
        private const int ExitInvalidArgs = 2;
        private const int ExitGameRunning = 3;
        private const int ExitUnresolvedConflict = 4;

        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver
            {
                NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false, OverrideSpecifiedNames = false }
            },
            Converters = { new StringEnumConverter() },
            Formatting = Formatting.Indented
        };

        private sealed class CliOptions
        {
            public string DevPayloadDir { get; set; }
            public string GameDir { get; set; }
            public List<string> WorkshopDirs { get; } = new List<string>();
            public bool Offline { get; set; }
            public bool SkipProcessCheck { get; set; }
            public bool Scan { get; set; }
            public bool InstallBase { get; set; }
            public bool HasSyncArg { get; set; }
            public List<string> SyncIds { get; } = new List<string>();
            public bool HasUninstallArg { get; set; }
            public List<string> UninstallIds { get; } = new List<string>();
            public string ConflictMode { get; set; }
            public string ModifiedUninstallMode { get; set; }
        }

        public static int Run(string[] args)
        {
            TryEnableUtf8Console();

            if (!TryParseArgs(args, out var opts, out var argError))
            {
                return WriteFailure(ExitInvalidArgs, argError);
            }

            try
            {
                var discovery = SteamLocator.DiscoverGameAndLibraries();
                var effectiveGameDir = !string.IsNullOrWhiteSpace(opts.GameDir)
                    ? opts.GameDir
                    : (discovery.IsValid ? discovery.DetectedGameDir : null);

                if (string.IsNullOrWhiteSpace(effectiveGameDir))
                {
                    return WriteFailure(ExitInvalidArgs, "未自动检测到《生存日志》游戏目录，请通过 --game-dir <目录> 指定。");
                }

                Func<string, bool> runningOverride = opts.SkipProcessCheck ? _ => false : (Func<string, bool>)null;
                var scan = WorkshopScanner.Scan(
                    effectiveGameDir,
                    discovery.SteamLibraries,
                    WorkshopScanner.DefaultAppId,
                    runningOverride,
                    opts.WorkshopDirs);

                if (opts.Scan)
                {
                    var (bundledBaseVersion, baseWarning) = TryReadBundledBaseVersion(opts.DevPayloadDir, out var explicitDevPayloadFailed, out var devErr);
                    if (explicitDevPayloadFailed)
                    {
                        return WriteFailure(ExitRuntimeError, devErr);
                    }

                    if (!string.IsNullOrWhiteSpace(baseWarning))
                    {
                        scan.Warnings.Add(baseWarning);
                    }

                    WriteJson(new
                    {
                        ok = true,
                        exitCode = ExitOk,
                        action = "scan",
                        offline = opts.Offline,
                        bundledBaseVersion,
                        scan
                    });
                    return ExitOk;
                }

                if (!opts.SkipProcessCheck && scan.GameRunning)
                {
                    return WriteFailure(ExitGameRunning, "检测到 SurvivalLog.exe 正在运行，请关闭游戏后重试。");
                }

                return opts.HasUninstallArg
                    ? RunUninstall(opts, scan)
                    : RunSync(opts, scan);
            }
            catch (Exception ex)
            {
                return WriteFailure(ExitRuntimeError, "执行异常：" + ex.Message);
            }
        }

        private static int RunSync(CliOptions opts, WorkshopScanResult scan)
        {
            var uniqueIds = opts.SyncIds.Distinct(StringComparer.Ordinal).ToList();
            var plan = WorkshopScanner.PreviewSync(scan, opts.InstallBase, uniqueIds);

            if (uniqueIds.Count > 0)
            {
                var plannedSet = new HashSet<string>(plan.Items.Select(i => i.WorkshopId), StringComparer.OrdinalIgnoreCase);
                var missing = uniqueIds.Where(id => !plannedSet.Contains(id)).ToList();
                if (missing.Count > 0)
                {
                    return WriteFailure(ExitRuntimeError, "未找到可同步的工坊条目：" + string.Join("、", missing));
                }
            }

            if (plan.IntraBatchCollisions != null && plan.IntraBatchCollisions.Count > 0)
            {
                WriteJson(new
                {
                    ok = false,
                    exitCode = ExitUnresolvedConflict,
                    action = "sync",
                    error = "检测到同批选中条目存在不可自动裁决的冲突。",
                    collisions = plan.IntraBatchCollisions,
                    plan
                });
                Console.Error.WriteLine("[ERROR] 检测到同批冲突，已拒绝执行。");
                return ExitUnresolvedConflict;
            }

            var conflictingItems = plan.Items.Where(i => i.Conflicts != null && i.Conflicts.Count > 0).ToList();
            if (conflictingItems.Count > 0 && string.IsNullOrEmpty(opts.ConflictMode))
            {
                WriteJson(new
                {
                    ok = false,
                    exitCode = ExitUnresolvedConflict,
                    action = "sync",
                    error = "检测到磁盘文件冲突，请通过 --conflict overwrite|skip 指定处理方式。",
                    plan
                });
                Console.Error.WriteLine("[ERROR] 检测到未裁决的冲突，请指定 --conflict overwrite 或 --conflict skip。");
                return ExitUnresolvedConflict;
            }

            var options = new WorkshopSyncOptions { SkipProcessCheckForTest = opts.SkipProcessCheck };
            if (!string.IsNullOrEmpty(opts.ConflictMode))
            {
                var decision = opts.ConflictMode == "overwrite"
                    ? WorkshopItemDecision.Overwrite
                    : WorkshopItemDecision.Skip;
                foreach (var item in conflictingItems)
                {
                    options.ItemDecisions[item.WorkshopId] = decision;
                }
            }

            IPayloadSource payload = null;
            try
            {
                if (opts.InstallBase)
                {
                    payload = PayloadSource.OpenAuto(Assembly.GetExecutingAssembly().Location, opts.DevPayloadDir);
                }

                var summary = WorkshopSyncEngine.ExecuteSync(payload, scan, plan, options);
                var exitCode = summary.Success ? ExitOk : ExitRuntimeError;
                WriteJson(new
                {
                    ok = summary.Success,
                    exitCode,
                    action = "sync",
                    offline = opts.Offline,
                    summary
                });
                if (!summary.Success)
                {
                    Console.Error.WriteLine("[ERROR] " + (summary.ErrorMessage ?? "同步失败。"));
                }

                return exitCode;
            }
            finally
            {
                payload?.Dispose();
            }
        }

        private static int RunUninstall(CliOptions opts, WorkshopScanResult scan)
        {
            var uniqueIds = opts.UninstallIds.Distinct(StringComparer.Ordinal).ToList();
            var plan = WorkshopScanner.PreviewUninstall(scan, uniqueIds);
            var options = new WorkshopUninstallOptions { SkipProcessCheckForTest = opts.SkipProcessCheck };
            var modifiedDecision = opts.ModifiedUninstallMode == "delete"
                ? ModifiedUninstallDecision.Delete
                : ModifiedUninstallDecision.KeepFileDetachLedger;

            foreach (var item in plan.Items.Where(i => i.HasExternallyModifiedFiles))
            {
                options.ModifiedDecisions[item.WorkshopId] = modifiedDecision;
            }

            var summary = WorkshopSyncEngine.ExecuteUninstall(scan, plan, options);
            var exitCode = summary.Success ? ExitOk : ExitRuntimeError;
            WriteJson(new
            {
                ok = summary.Success,
                exitCode,
                action = "uninstall",
                offline = opts.Offline,
                summary
            });
            if (!summary.Success)
            {
                Console.Error.WriteLine("[ERROR] " + (summary.ErrorMessage ?? "卸载失败。"));
            }

            return exitCode;
        }

        private static (string Version, string Warning) TryReadBundledBaseVersion(
            string devPayloadDir, out bool explicitFailed, out string explicitError)
        {
            explicitFailed = false;
            explicitError = null;
            try
            {
                using (var payload = PayloadSource.OpenAuto(Assembly.GetExecutingAssembly().Location, devPayloadDir))
                {
                    return (CatalogLoader.LoadFromJson(payload.ReadCatalogJson()).BaseVersion, null);
                }
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrWhiteSpace(devPayloadDir))
                {
                    explicitFailed = true;
                    explicitError = "加载 --dev-payload 失败：" + ex.Message;
                    return (null, null);
                }

                return (null, "未加载内置 BepInEx 基座载荷：" + ex.Message);
            }
        }

        private static bool TryParseArgs(string[] args, out CliOptions opts, out string error)
        {
            opts = new CliOptions();
            error = null;

            for (var i = 0; i < args.Length; i++)
            {
                var token = args[i];
                if (Eq(token, "--silent")) continue;
                if (Eq(token, "--offline")) { opts.Offline = true; continue; }
                if (Eq(token, "--skip-process-check")) { opts.SkipProcessCheck = true; continue; }
                if (Eq(token, "--scan")) { opts.Scan = true; continue; }
                if (Eq(token, "--install-base")) { opts.InstallBase = true; continue; }

                if (Eq(token, "--dev-payload"))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error, rejectWhitespace: true)) return false;
                    opts.DevPayloadDir = val;
                    continue;
                }

                if (Eq(token, "--game-dir"))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error, rejectWhitespace: true)) return false;
                    opts.GameDir = val;
                    continue;
                }

                if (Eq(token, "--workshop-dir"))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error, rejectWhitespace: true)) return false;
                    opts.WorkshopDirs.Add(val);
                    continue;
                }

                if (Eq(token, "--sync"))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    opts.HasSyncArg = true;
                    if (!AddNumericCsvIds(opts.SyncIds, val, token, out error)) return false;
                    continue;
                }

                if (Eq(token, "--uninstall"))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    opts.HasUninstallArg = true;
                    if (!AddNumericCsvIds(opts.UninstallIds, val, token, out error)) return false;
                    continue;
                }

                if (Eq(token, "--conflict"))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    var norm = val.ToLowerInvariant();
                    if (norm != "overwrite" && norm != "skip")
                    {
                        error = $"无效的 --conflict 值：{val}（仅支持 overwrite 或 skip）。";
                        return false;
                    }
                    opts.ConflictMode = norm;
                    continue;
                }

                if (Eq(token, "--modified-uninstall"))
                {
                    if (!TryReadValue(args, ref i, token, out var val, out error)) return false;
                    var norm = val.ToLowerInvariant();
                    if (norm != "delete" && norm != "keep")
                    {
                        error = $"无效的 --modified-uninstall 值：{val}（仅支持 delete 或 keep）。";
                        return false;
                    }
                    opts.ModifiedUninstallMode = norm;
                    continue;
                }

                error = $"未知参数：{token}";
                return false;
            }

            if (opts.HasSyncArg && opts.SyncIds.Count == 0)
            {
                error = "--sync 至少需要指定一个工坊 ID。";
                return false;
            }

            if (opts.HasUninstallArg && opts.UninstallIds.Count == 0)
            {
                error = "--uninstall 至少需要指定一个工坊 ID。";
                return false;
            }

            var isSync = opts.InstallBase || opts.HasSyncArg;
            if (!opts.Scan && !isSync && !opts.HasUninstallArg)
            {
                error = "请至少指定 --scan、--install-base、--sync 或 --uninstall。";
                return false;
            }

            if (opts.Scan && (isSync || opts.HasUninstallArg))
            {
                error = "--scan 不能与写入或卸载参数同时使用。";
                return false;
            }

            if (opts.HasUninstallArg && (isSync || opts.ConflictMode != null))
            {
                error = "--uninstall 不能与同步参数或 --conflict 同时使用。";
                return false;
            }

            if (opts.ModifiedUninstallMode != null && !opts.HasUninstallArg)
            {
                error = "--modified-uninstall 仅适用于 --uninstall。";
                return false;
            }

            if (opts.ConflictMode != null && !isSync)
            {
                error = "--conflict 仅适用于 --install-base / --sync。";
                return false;
            }

            return true;
        }

        private static bool AddNumericCsvIds(List<string> target, string raw, string flag, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(raw)) return true;
            foreach (var part in raw.Split(','))
            {
                var trimmed = part.Trim();
                if (trimmed.Length == 0) continue;
                if (!trimmed.All(c => c >= '0' && c <= '9'))
                {
                    error = $"参数 {flag} 包含无效的工坊 ID：{trimmed}";
                    return false;
                }

                target.Add(trimmed);
            }

            return true;
        }

        private static bool TryReadValue(string[] args, ref int index, string flag, out string value, out string error, bool rejectWhitespace = false)
        {
            value = null;
            error = null;
            if (index + 1 >= args.Length)
            {
                error = $"参数 {flag} 缺少取值。";
                return false;
            }

            value = args[++index];
            if (rejectWhitespace && string.IsNullOrWhiteSpace(value))
            {
                error = $"参数 {flag} 的取值不能为空或纯空白。";
                return false;
            }

            return true;
        }

        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static int WriteFailure(int exitCode, string error)
        {
            WriteJson(new { ok = false, exitCode, error });
            Console.Error.WriteLine("[ERROR] " + error);
            return exitCode;
        }

        private static void WriteJson(object payload) => Console.Out.WriteLine(JsonConvert.SerializeObject(payload, JsonSettings));

        private static void TryEnableUtf8Console()
        {
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            try
            {
                Console.OutputEncoding = utf8NoBom;
            }
            catch (IOException)
            {
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8NoBom) { AutoFlush = true });
                Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8NoBom) { AutoFlush = true });
            }
        }
    }
}
