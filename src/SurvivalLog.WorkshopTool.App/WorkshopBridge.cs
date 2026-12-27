using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Steam;
using SurvivalLog.Installer.Core.Workshop;

namespace SurvivalLog.WorkshopTool.App
{
    internal sealed class WorkshopBridge : IDisposable
    {
        private const string DouyinUrl = "https://v.douyin.com/z99n5ZQfkyw/";
        private const string WorkshopPageUrl = "https://steamcommunity.com/app/4164790/workshop/";
        private const string WorkshopItemPagePrefix = "https://steamcommunity.com/sharedfiles/filedetails/?id=";

        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver
            {
                NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false, OverrideSpecifiedNames = false }
            },
            Converters = { new StringEnumConverter() }
        };

        private static readonly JsonSerializer Serializer = JsonSerializer.Create(JsonSettings);

        private readonly string _devPayloadDir;
        private readonly bool _isDevMode;
        private readonly Action<string> _postJson;
        private readonly Func<string, string> _browseFolder;
        private readonly Action _onUiReady;
        private readonly object _lifecycleLock = new object();

        private IPayloadSource _payload;
        private bool _payloadAttempted;
        private string _bundledBaseVersion;
        private WorkshopMetaClient _metaClient;
        private WorkshopScanResult _lastScan;
        private CancellationTokenSource _metaCts;
        private long _scanGeneration;
        private int _activeWorkCount;
        private bool _isExecuting;
        private bool _disposeRequested;

        public bool IsExecuting
        {
            get { lock (_lifecycleLock) return _isExecuting; }
        }

        public WorkshopBridge(
            string devPayloadDir, bool isDevMode, string cacheDir,
            Action<string> postJson, Func<string, string> browseFolder, Action onUiReady = null)
        {
            if (string.IsNullOrWhiteSpace(cacheDir)) throw new ArgumentNullException(nameof(cacheDir));
            _devPayloadDir = devPayloadDir;
            _isDevMode = isDevMode;
            _postJson = postJson ?? throw new ArgumentNullException(nameof(postJson));
            _browseFolder = browseFolder ?? throw new ArgumentNullException(nameof(browseFolder));
            _onUiReady = onUiReady;
            _metaClient = new WorkshopMetaClient(cacheDir);
        }

        public void HandleMessage(string rawJson)
        {
            JToken id = null;
            try
            {
                var request = JObject.Parse(rawJson);
                id = request["id"];
                var method = request.Value<string>("method");
                if (string.IsNullOrWhiteSpace(method)) { SendError(id, "缺少 RPC method。"); return; }
                Dispatch(id, method, request["params"] as JObject ?? new JObject());
            }
            catch (Exception ex) { SendError(id, ex.Message); }
        }

        public bool TryOpenCoverMemoryStream(string workshopId, out MemoryStream stream, out string contentType)
        {
            stream = null;
            contentType = null;
            if (!TryAcquireMetaClient(out var metaClient)) return false;

            try
            {
                if (!metaClient.TryResolveCoverFile(workshopId, out var fullPath, out contentType)) return false;
                stream = new MemoryStream(File.ReadAllBytes(fullPath), writable: false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                stream = null; contentType = null; return false;
            }
            finally { ReleaseWork(); }
        }

        private void Dispatch(JToken id, string method, JObject p)
        {
            switch (method)
            {
                case "uiReady": _onUiReady?.Invoke(); SendOk(id, new { ready = true }); break;
                case "scan": HandleScan(id, p); break;
                case "browseGameDir": HandleBrowseGameDir(id, p); break;
                case "previewSync": SendOk(id, WorkshopScanner.PreviewSync(GetLastScanOrThrow(), p.Value<bool?>("includeBase") ?? false, ReadStringList(p, "workshopIds"))); break;
                case "executeSync": HandleExecuteSync(id, p); break;
                case "previewUninstall": SendOk(id, WorkshopScanner.PreviewUninstall(GetLastScanOrThrow(), ReadStringList(p, "workshopIds"))); break;
                case "executeUninstall": HandleExecuteUninstall(id, p); break;
                case "openPath": HandleOpenPath(id, p); break;
                default: SendError(id, $"未知的 RPC 方法：{method}"); break;
            }
        }

        private void HandleScan(JToken id, JObject p)
        {
            var requestedGameDir = p.Value<string>("gameDir");
            var refreshMeta = p.Value<bool?>("refreshMeta") ?? false;
            var offline = p.Value<bool?>("offline") ?? false;
            if (!TryBeginScan(out var generation, out var metaCts, out var metaClient, out var error))
            {
                SendError(id, error);
                return;
            }

            try
            {
                Task.Run(() =>
                {
                    var keepMetaWork = false;
                    try
                    {
                        var (bundledBaseVersion, payloadWarning) = EnsurePayloadLoaded();
                        var discovery = SteamLocator.DiscoverGameAndLibraries();
                        var effectiveGameDir = !string.IsNullOrWhiteSpace(requestedGameDir) ? requestedGameDir : discovery.DetectedGameDir;
                        var scan = WorkshopScanner.Scan(effectiveGameDir, discovery.SteamLibraries, WorkshopScanner.DefaultAppId);
                        if (!string.IsNullOrWhiteSpace(payloadWarning)) scan.Warnings.Add(payloadWarning);

                        var itemPayloads = MergeCachedMeta(scan.Items, metaClient.LoadCachedSnapshot(), metaClient);
                        lock (_lifecycleLock) { if (generation == _scanGeneration) _lastScan = scan; }
                        SendOk(id, new
                        {
                            generation, gameDir = scan.GameDir, validGameDir = scan.ValidGameDir, gameRunning = scan.GameRunning,
                            baseState = scan.BaseState, baseVersion = scan.BaseVersion, baseMissingParts = scan.BaseMissingParts,
                            bundledBaseVersion, workshopAppDirs = scan.WorkshopAppDirs, items = itemPayloads,
                            warnings = scan.Warnings, isDevMode = _isDevMode
                        });

                        var numericIds = scan.Items.Select(i => i.WorkshopId).Where(IsAsciiDigits).Distinct(StringComparer.Ordinal).ToList();
                        if (!offline && numericIds.Count > 0 && generation == GetCurrentGeneration() && !IsDisposeRequested())
                        {
                            keepMetaWork = true;
                            _ = FetchMetaBackgroundAsync(generation, metaClient, metaCts, numericIds, refreshMeta);
                        }
                    }
                    catch (Exception ex) { SendError(id, ex.Message); }
                    finally { if (!keepMetaWork) { FinishMetaCts(metaCts); ReleaseWork(); } }
                });
            }
            catch { FinishMetaCts(metaCts); ReleaseWork(); throw; }
        }

        private async Task FetchMetaBackgroundAsync(
            long generation, WorkshopMetaClient metaClient, CancellationTokenSource cts, List<string> ids, bool refreshMeta)
        {
            var ct = cts.Token;
            try
            {
                var fetchResult = await metaClient.FetchAndCacheAsync(ids, refreshMeta, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || IsDisposeRequested() || generation != GetCurrentGeneration()) return;

                var entries = new Dictionary<string, object>(StringComparer.Ordinal);
                var coverStates = new Dictionary<string, (bool HasCover, string Token)>(StringComparer.Ordinal);
                foreach (var kv in fetchResult.Entries)
                {
                    var hasCover = metaClient.TryResolveCoverFile(kv.Key, out var coverPath, out _);
                    var coverToken = hasCover ? ComputeCoverToken(coverPath) : null;
                    coverStates[kv.Key] = (hasCover, coverToken);
                    var obj = JObject.FromObject(kv.Value, Serializer);
                    obj["hasCover"] = hasCover;
                    obj["coverVersionToken"] = coverToken;
                    entries[kv.Key] = obj;
                }

                lock (_lifecycleLock)
                {
                    if (generation == _scanGeneration && _lastScan?.Items != null)
                    {
                        foreach (var item in _lastScan.Items)
                        {
                            if (!fetchResult.Entries.TryGetValue(item.WorkshopId, out var entry)) continue;
                            if (!string.IsNullOrWhiteSpace(entry.Title)) item.Title = entry.Title;
                            if (coverStates.TryGetValue(item.WorkshopId, out var cover))
                            {
                                item.HasCover = cover.HasCover;
                                item.CoverVersionToken = cover.HasCover ? cover.Token : null;
                            }
                        }
                    }
                }

                if (generation == GetCurrentGeneration() && !IsDisposeRequested())
                    SendEvent("metaUpdated", new { generation, offline = fetchResult.Offline, errorMessage = fetchResult.ErrorMessage, entries });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (generation == GetCurrentGeneration() && !IsDisposeRequested())
                    SendEvent("metaUpdated", new { generation, offline = true, errorMessage = ex.Message, entries = new Dictionary<string, object>() });
            }
            finally { FinishMetaCts(cts); ReleaseWork(); }
        }

        private void HandleBrowseGameDir(JToken id, JObject p)
        {
            if (IsExecuting) { SendError(id, "正在执行同步或卸载任务，请等待完成后再切换目录。"); return; }
            var initialDir = p.Value<string>("initialDir");
            if (string.IsNullOrWhiteSpace(initialDir)) lock (_lifecycleLock) initialDir = _lastScan?.GameDir;
            var selected = _browseFolder(initialDir);
            var cancelled = string.IsNullOrWhiteSpace(selected);
            SendOk(id, new { cancelled, selectedDir = cancelled ? null : selected });
        }

        private void HandleExecuteSync(JToken id, JObject p)
        {
            var scanSnapshot = GetLastScanOrThrow();
            var includeBase = p.Value<bool?>("includeBase") ?? false;
            var workshopIds = ReadStringList(p, "workshopIds");
            var itemDecisions = ReadEnumDictionary<WorkshopItemDecision>(p, "itemDecisions");

            RunExecution(id, payloadSnapshot =>
            {
                if (includeBase && payloadSnapshot == null)
                {
                    EnsurePayloadLoaded();
                    lock (_lifecycleLock) payloadSnapshot = _payload;
                }

                var plan = WorkshopScanner.PreviewSync(scanSnapshot, includeBase, workshopIds);
                return WorkshopSyncEngine.ExecuteSync(payloadSnapshot, scanSnapshot, plan, new WorkshopSyncOptions { ItemDecisions = itemDecisions }, SendProgress);
            });
        }

        private void HandleExecuteUninstall(JToken id, JObject p)
        {
            var scanSnapshot = GetLastScanOrThrow();
            var workshopIds = ReadStringList(p, "workshopIds");
            var modifiedDecisions = ReadEnumDictionary<ModifiedUninstallDecision>(p, "modifiedDecisions");

            RunExecution(id, _ =>
            {
                var plan = WorkshopScanner.PreviewUninstall(scanSnapshot, workshopIds);
                return WorkshopSyncEngine.ExecuteUninstall(scanSnapshot, plan, new WorkshopUninstallOptions { ModifiedDecisions = modifiedDecisions }, SendProgress);
            });
        }

        private void RunExecution(JToken id, Func<IPayloadSource, WorkshopExecutionSummary> work)
        {
            if (!TryBeginExecution(id, out var payloadSnapshot)) return;
            try
            {
                Task.Run(() =>
                {
                    try { SendOk(id, work(payloadSnapshot)); }
                    catch (Exception ex) { SendError(id, ex.Message); }
                    finally { EndExecution(); }
                });
            }
            catch { EndExecution(); throw; }
        }

        private void HandleOpenPath(JToken id, JObject p)
        {
            var kind = p.Value<string>("kind") ?? string.Empty;
            var workshopId = p.Value<string>("workshopId");
            switch (kind)
            {
                case "plugins":
                    var gameDir = GetLastScanOrThrow().GameDir;
                    if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) { SendError(id, "尚未定位到有效游戏目录。"); return; }
                    StartExplorer(PickExistingDir(Path.Combine(gameDir, "BepInEx", "plugins"), Path.Combine(gameDir, "BepInEx"), gameDir));
                    break;
                case "workshopItem":
                    if (!IsAsciiDigits(workshopId)) { SendError(id, "无效的工坊条目 ID。"); return; }
                    var item = GetLastScanOrThrow().Items?.FirstOrDefault(i => string.Equals(i.WorkshopId, workshopId, StringComparison.Ordinal));
                    if (item == null || string.IsNullOrWhiteSpace(item.ItemDir) || !Directory.Exists(item.ItemDir)) { SendError(id, "未找到该工坊条目的本地目录。"); return; }
                    StartExplorer(item.ItemDir);
                    break;
                case "douyin": Process.Start(new ProcessStartInfo(DouyinUrl) { UseShellExecute = true }); break;
                case "workshopPage": Process.Start(new ProcessStartInfo(WorkshopPageUrl) { UseShellExecute = true }); break;
                case "workshopItemPage":
                    if (!IsAsciiDigits(workshopId)) { SendError(id, "无效的工坊条目 ID。"); return; }
                    Process.Start(new ProcessStartInfo(WorkshopItemPagePrefix + workshopId) { UseShellExecute = true });
                    break;
                default: SendError(id, $"不允许打开未授权的目标：{kind}"); return;
            }

            SendOk(id, new { opened = true });
        }

        private (string BundledBaseVersion, string Warning) EnsurePayloadLoaded()
        {
            lock (_lifecycleLock)
            {
                if (_payloadAttempted || _disposeRequested) return (_bundledBaseVersion, null);
                _payloadAttempted = true;
            }

            IPayloadSource loaded = null;
            string version = null, warning = null;
            try
            {
                loaded = PayloadSource.OpenAuto(Assembly.GetExecutingAssembly().Location, _devPayloadDir);
                version = CatalogLoader.LoadFromJson(loaded.ReadCatalogJson()).BaseVersion;
            }
            catch (Exception ex)
            {
                loaded?.Dispose();
                loaded = null;
                warning = "未加载内置 BepInEx 基座载荷：" + ex.Message;
            }

            var disposeNow = false;
            lock (_lifecycleLock)
            {
                if (_disposeRequested) disposeNow = true;
                else { _payload = loaded; _bundledBaseVersion = version; }
            }
            if (disposeNow) loaded?.Dispose();
            return (version, warning);
        }

        private static List<JObject> MergeCachedMeta(
            List<WorkshopItemInfo> items, Dictionary<string, WorkshopMetaEntry> cached, WorkshopMetaClient metaClient)
        {
            var result = new List<JObject>(items.Count);
            foreach (var item in items)
            {
                List<string> tags = null;
                if (cached.TryGetValue(item.WorkshopId, out var entry))
                {
                    if (!string.IsNullOrWhiteSpace(entry.Title)) item.Title = entry.Title;
                    tags = entry.Tags;
                }
                if (metaClient.TryResolveCoverFile(item.WorkshopId, out var coverPath, out _))
                {
                    item.HasCover = true;
                    item.CoverVersionToken = ComputeCoverToken(coverPath);
                }
                var obj = JObject.FromObject(item, Serializer);
                obj["tags"] = tags != null ? JArray.FromObject(tags, Serializer) : new JArray();
                result.Add(obj);
            }
            return result;
        }

        private static string ComputeCoverToken(string coverPath)
        {
            try { var info = new FileInfo(coverPath); return info.LastWriteTimeUtc.Ticks.ToString("x") + "-" + info.Length.ToString("x"); }
            catch (IOException) { return null; }
        }

        private bool TryBeginScan(out long generation, out CancellationTokenSource cts, out WorkshopMetaClient metaClient, out string error)
        {
            CancellationTokenSource previousCts;
            lock (_lifecycleLock)
            {
                if (_disposeRequested || _metaClient == null) { generation = 0; cts = null; metaClient = null; error = "工具正在关闭。"; return false; }
                if (_isExecuting) { generation = 0; cts = null; metaClient = null; error = "正在执行同步或卸载任务，请等待完成后再刷新扫描。"; return false; }
                previousCts = _metaCts;
                _metaCts = cts = new CancellationTokenSource();
                generation = ++_scanGeneration;
                metaClient = _metaClient;
                _activeWorkCount++;
                error = null;
            }
            SafeCancel(previousCts);
            return true;
        }

        private bool TryBeginExecution(JToken id, out IPayloadSource payload)
        {
            string error = null;
            lock (_lifecycleLock)
            {
                if (_disposeRequested) { payload = null; error = "工具正在关闭。"; }
                else if (_isExecuting) { payload = null; error = "已有同步或卸载任务正在执行中。"; }
                else { _isExecuting = true; _activeWorkCount++; payload = _payload; }
            }
            if (error != null) { SendError(id, error); return false; }
            return true;
        }

        private void EndExecution() { lock (_lifecycleLock) _isExecuting = false; ReleaseWork(); }

        private bool TryAcquireMetaClient(out WorkshopMetaClient metaClient)
        {
            lock (_lifecycleLock)
            {
                if (_disposeRequested || _metaClient == null) { metaClient = null; return false; }
                _activeWorkCount++;
                metaClient = _metaClient;
                return true;
            }
        }

        private void FinishMetaCts(CancellationTokenSource cts)
        {
            if (cts == null) return;
            lock (_lifecycleLock) { if (ReferenceEquals(_metaCts, cts)) _metaCts = null; }
            cts.Dispose();
        }

        private void ReleaseWork()
        {
            IPayloadSource p = null; WorkshopMetaClient m = null;
            lock (_lifecycleLock)
            {
                _activeWorkCount--;
                if (_disposeRequested && _activeWorkCount == 0)
                {
                    p = _payload; _payload = null;
                    m = _metaClient; _metaClient = null;
                }
            }
            m?.Dispose();
            p?.Dispose();
        }

        public void Dispose()
        {
            IPayloadSource p = null; WorkshopMetaClient m = null; CancellationTokenSource toCancel;
            lock (_lifecycleLock)
            {
                _disposeRequested = true;
                toCancel = _metaCts;
                if (_activeWorkCount == 0)
                {
                    p = _payload; _payload = null;
                    m = _metaClient; _metaClient = null;
                    _metaCts = null;
                }
            }
            SafeCancel(toCancel);
            if (m != null || p != null) toCancel?.Dispose();
            m?.Dispose();
            p?.Dispose();
        }

        private WorkshopScanResult GetLastScanOrThrow() { lock (_lifecycleLock) return _lastScan ?? throw new InvalidOperationException("尚未完成扫描，请先执行 scan。"); }
        private long GetCurrentGeneration() { lock (_lifecycleLock) return _scanGeneration; }
        private bool IsDisposeRequested() { lock (_lifecycleLock) return _disposeRequested; }
        private static void SafeCancel(CancellationTokenSource cts) { try { cts?.Cancel(); } catch (ObjectDisposedException) { } }
        private static List<string> ReadStringList(JObject p, string key) => p[key]?.ToObject<List<string>>(Serializer) ?? new List<string>();
        private static Dictionary<string, T> ReadEnumDictionary<T>(JObject p, string key) where T : struct => p[key]?.ToObject<Dictionary<string, T>>(Serializer) ?? new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        private static string PickExistingDir(params string[] dirs) => dirs.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d));
        private static void StartExplorer(string dir) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        private static bool IsAsciiDigits(string value) => !string.IsNullOrEmpty(value) && value.All(c => c >= '0' && c <= '9');
        private void SendProgress(ProgressEvent evt) => SendEvent("progress", evt);
        private void SendEvent(string name, object payload) => _postJson(JsonConvert.SerializeObject(new { @event = name, payload }, JsonSettings));
        private void SendOk(JToken id, object result) => _postJson(JsonConvert.SerializeObject(new { id, ok = true, result }, JsonSettings));
        private void SendError(JToken id, string error) => _postJson(JsonConvert.SerializeObject(new { id, ok = false, error }, JsonSettings));
    }
}
