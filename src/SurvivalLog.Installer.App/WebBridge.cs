using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Engine;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Plan;
using SurvivalLog.Installer.Core.Scan;
using SurvivalLog.Installer.Core.Steam;

namespace SurvivalLog.Installer.App
{
    internal sealed class WebBridge : IDisposable
    {
        private const string DouyinPrefix = "https://v.douyin.com/";
        private const string LaunchGameUrl = "steam://rungameid/4164790";

        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver
            {
                NamingStrategy = new CamelCaseNamingStrategy
                {
                    ProcessDictionaryKeys = false,
                    OverrideSpecifiedNames = false
                }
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
        private CatalogDocument _catalog;
        private SteamDiscoveryResult _discovery;
        private LocalScanResult _currentScan;
        private bool _isExecuting;
        private bool _disposeRequested;

        public bool IsExecuting
        {
            get
            {
                lock (_lifecycleLock)
                {
                    return _isExecuting;
                }
            }
        }

        public WebBridge(
            string devPayloadDir,
            bool isDevMode,
            Action<string> postJson,
            Func<string, string> browseFolder,
            Action onUiReady = null)
        {
            _devPayloadDir = devPayloadDir;
            _isDevMode = isDevMode;
            _postJson = postJson ?? throw new ArgumentNullException(nameof(postJson));
            _browseFolder = browseFolder ?? throw new ArgumentNullException(nameof(browseFolder));
            _onUiReady = onUiReady;
        }

        public void HandleMessage(string rawJson)
        {
            JToken id = null;
            try
            {
                var request = JObject.Parse(rawJson);
                id = request["id"];
                var method = request.Value<string>("method");
                var p = request["params"] as JObject ?? new JObject();

                if (string.IsNullOrWhiteSpace(method))
                {
                    SendError(id, "缺少 RPC method。");
                    return;
                }

                Dispatch(id, method, p);
            }
            catch (Exception ex)
            {
                SendError(id, ex.Message);
            }
        }

        private void Dispatch(JToken id, string method, JObject p)
        {
            switch (method)
            {
                case "init":
                    HandleInit(id);
                    break;
                case "scanDir":
                    HandleScanDir(id, p);
                    break;
                case "browseDir":
                    HandleBrowseDir(id, p);
                    break;
                case "buildPlan":
                    HandleBuildPlan(id, p);
                    break;
                case "runInstall":
                    HandleRunInstall(id, p);
                    break;
                case "previewUninstall":
                    HandlePreviewUninstall(id, p);
                    break;
                case "runUninstall":
                    HandleRunUninstall(id, p);
                    break;
                case "openUrl":
                    HandleOpenUrl(id, p);
                    break;
                case "uiReady":
                    _onUiReady?.Invoke();
                    SendOk(id, new { ready = true });
                    break;
                default:
                    SendError(id, $"未知的 RPC 方法：{method}");
                    break;
            }
        }

        private void HandleInit(JToken id)
        {
            var closing = false;
            lock (_lifecycleLock)
            {
                if (_disposeRequested)
                {
                    closing = true;
                }
                else if (_payload == null)
                {
                    var exePath = Assembly.GetExecutingAssembly().Location;
                    IPayloadSource localPayload = null;
                    try
                    {
                        localPayload = PayloadSource.OpenAuto(exePath, _devPayloadDir);
                        var localCatalog = CatalogLoader.LoadFromJson(localPayload.ReadCatalogJson());
                        _payload = localPayload;
                        _catalog = localCatalog;
                        localPayload = null;
                    }
                    catch
                    {
                        localPayload?.Dispose();
                        throw;
                    }
                }
            }

            if (closing)
            {
                SendError(id, "安装器正在关闭。");
                return;
            }

            _discovery = SteamLocator.DiscoverGameAndLibraries();
            _currentScan = LocalScanner.Scan(_discovery.DetectedGameDir, _catalog, _discovery.SteamLibraries);

            SendOk(id, new
            {
                catalog = _catalog,
                discovery = _discovery,
                scan = _currentScan,
                devMode = _isDevMode
            });
        }

        private void HandleScanDir(JToken id, JObject p)
        {
            EnsureInitialized();
            if (IsExecuting)
            {
                SendError(id, "正在执行安装或卸载任务，请等待完成后再切换目录。");
                return;
            }

            var gameDir = p.Value<string>("gameDir") ?? string.Empty;
            _currentScan = LocalScanner.Scan(gameDir, _catalog, _discovery.SteamLibraries);
            SendOk(id, new { scan = _currentScan });
        }

        private void HandleBrowseDir(JToken id, JObject p)
        {
            EnsureInitialized();
            if (IsExecuting)
            {
                SendError(id, "正在执行安装或卸载任务，请等待完成后再切换目录。");
                return;
            }

            var initialDir = p.Value<string>("initialDir");
            if (string.IsNullOrWhiteSpace(initialDir))
            {
                initialDir = _currentScan?.GameDir;
            }

            var selected = _browseFolder(initialDir);
            if (string.IsNullOrWhiteSpace(selected))
            {
                SendOk(id, new { cancelled = true, gameDir = (string)null, scan = (LocalScanResult)null });
                return;
            }

            _currentScan = LocalScanner.Scan(selected, _catalog, _discovery.SteamLibraries);
            SendOk(id, new { cancelled = false, gameDir = selected, scan = _currentScan });
        }

        private void HandleBuildPlan(JToken id, JObject p)
        {
            EnsureInitialized();
            var input = ParsePlanInput(p);
            var plan = InstallPlanner.Build(_catalog, _currentScan, input);
            SendOk(id, new { plan });
        }

        private void HandleRunInstall(JToken id, JObject p)
        {
            EnsureInitialized();
            var scanSnapshot = _currentScan;
            var catalog = _catalog;
            var libraries = _discovery.SteamLibraries;
            var input = ParsePlanInput(p);
            var plan = InstallPlanner.Build(catalog, scanSnapshot, input);
            var qaSubs = p["qaSubs"]?.ToObject<Dictionary<string, bool>>(Serializer);
            var qaSubModified = p.Value<bool?>("qaSubModified") ?? false;
            var options = new InstallExecutionOptions
            {
                QuickActionSubs = qaSubs,
                QuickActionSubModified = qaSubModified
            };

            if (!TryBeginExecution(id, out var payload))
            {
                return;
            }

            try
            {
                Task.Run(() =>
                {
                    try
                    {
                        var summary = InstallEngine.Execute(catalog, payload, scanSnapshot, plan, options, SendProgress);
                        var refreshed = LocalScanner.Scan(scanSnapshot.GameDir, catalog, libraries);
                        _currentScan = refreshed;
                        SendOk(id, new { summary, scan = refreshed });
                    }
                    catch (Exception ex)
                    {
                        SendError(id, ex.Message);
                    }
                    finally
                    {
                        EndExecution();
                    }
                });
            }
            catch
            {
                EndExecution();
                throw;
            }
        }

        private void HandlePreviewUninstall(JToken id, JObject p)
        {
            EnsureInitialized();
            var itemIds = p["itemIds"]?.ToObject<List<string>>(Serializer) ?? new List<string>();
            var purgeAll = p.Value<bool?>("purgeAll") ?? false;
            var risks = InstallPlanner.CollectUninstallRisks(_catalog, _currentScan, itemIds, purgeAll);
            SendOk(id, new { risks });
        }

        private void HandleRunUninstall(JToken id, JObject p)
        {
            EnsureInitialized();
            var scanSnapshot = _currentScan;
            var catalog = _catalog;
            var libraries = _discovery.SteamLibraries;
            var itemIds = p["itemIds"]?.ToObject<List<string>>(Serializer) ?? new List<string>();
            var purgeAll = p.Value<bool?>("purgeAll") ?? false;

            if (!TryBeginExecution(id, out _))
            {
                return;
            }

            try
            {
                Task.Run(() =>
                {
                    try
                    {
                        var summary = UninstallEngine.UninstallItems(catalog, scanSnapshot, itemIds, purgeAll, SendProgress);
                        var refreshed = LocalScanner.Scan(scanSnapshot.GameDir, catalog, libraries);
                        _currentScan = refreshed;
                        SendOk(id, new { summary, scan = refreshed });
                    }
                    catch (Exception ex)
                    {
                        SendError(id, ex.Message);
                    }
                    finally
                    {
                        EndExecution();
                    }
                });
            }
            catch
            {
                EndExecution();
                throw;
            }
        }

        private void HandleOpenUrl(JToken id, JObject p)
        {
            var url = p.Value<string>("url") ?? string.Empty;
            if (!IsAllowedUrl(url))
            {
                SendError(id, "不允许打开未授权的链接。");
                return;
            }

            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            SendOk(id, new { opened = true });
        }

        private static bool IsAllowedUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            if (string.Equals(url, LaunchGameUrl, StringComparison.Ordinal))
            {
                return true;
            }

            return url.StartsWith(DouyinPrefix, StringComparison.Ordinal) &&
                   Uri.TryCreate(url, UriKind.Absolute, out _);
        }

        private static PlanInput ParsePlanInput(JObject p)
        {
            var selected = p["selectedIds"]?.ToObject<List<string>>(Serializer) ?? new List<string>();
            var conflicts = p["conflictDecisions"]?.ToObject<Dictionary<string, ConflictAction>>(Serializer);
            var unselected = p["unselectedDecisions"]?.ToObject<Dictionary<string, UnselectedAction>>(Serializer);

            return new PlanInput
            {
                SelectedIds = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase),
                ConflictDecisions = conflicts ?? new Dictionary<string, ConflictAction>(StringComparer.OrdinalIgnoreCase),
                UnselectedDecisions = unselected ?? new Dictionary<string, UnselectedAction>(StringComparer.OrdinalIgnoreCase)
            };
        }

        private void EnsureInitialized()
        {
            if (_catalog == null || _payload == null || _discovery == null || _currentScan == null)
            {
                throw new InvalidOperationException("安装器尚未完成初始化。");
            }
        }

        private bool TryBeginExecution(JToken id, out IPayloadSource payload)
        {
            string error = null;
            lock (_lifecycleLock)
            {
                if (_disposeRequested || _payload == null)
                {
                    payload = null;
                    error = "安装器正在关闭或尚未完成初始化。";
                }
                else if (_isExecuting)
                {
                    payload = null;
                    error = "已有安装或卸载任务正在执行中。";
                }
                else
                {
                    _isExecuting = true;
                    payload = _payload;
                }
            }

            if (error != null)
            {
                SendError(id, error);
                return false;
            }

            return true;
        }

        private void EndExecution()
        {
            IPayloadSource toDispose = null;
            lock (_lifecycleLock)
            {
                _isExecuting = false;
                if (_disposeRequested)
                {
                    toDispose = _payload;
                    _payload = null;
                }
            }

            toDispose?.Dispose();
        }

        private void SendProgress(ProgressEvent evt)
        {
            var payload = new { @event = "progress", data = evt };
            _postJson(JsonConvert.SerializeObject(payload, JsonSettings));
        }

        private void SendOk(JToken id, object data)
        {
            var payload = new { id, ok = true, data };
            _postJson(JsonConvert.SerializeObject(payload, JsonSettings));
        }

        private void SendError(JToken id, string error)
        {
            var payload = new { id, ok = false, error };
            _postJson(JsonConvert.SerializeObject(payload, JsonSettings));
        }

        public void Dispose()
        {
            IPayloadSource toDispose = null;
            lock (_lifecycleLock)
            {
                _disposeRequested = true;
                if (!_isExecuting)
                {
                    toDispose = _payload;
                    _payload = null;
                }
            }

            toDispose?.Dispose();
        }
    }
}
