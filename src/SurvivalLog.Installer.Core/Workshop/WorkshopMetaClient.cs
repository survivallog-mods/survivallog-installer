using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SurvivalLog.Installer.Core.Engine;

namespace SurvivalLog.Installer.Core.Workshop
{
    public sealed class WorkshopMetaFetchResult
    {
        public Dictionary<string, WorkshopMetaEntry> Entries { get; set; } = new Dictionary<string, WorkshopMetaEntry>(StringComparer.OrdinalIgnoreCase);
        public bool Offline { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class WorkshopMetaClient : IDisposable
    {
        public const string DetailsApiUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
        public const int MaxBatchSize = 50;
        public const int MaxCoverBytes = 5 * 1024 * 1024;
        public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromHours(24);
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(6);

        private const string UserAgentHeader = "SurvivalLogWorkshopTool/1.0";
        private const int MaxCoverConcurrency = 4;
        private const int StreamBufferSize = 16 * 1024;

        private static readonly string[] CoverExtensions = { ".jpg", ".png", ".webp", ".gif" };
        private static readonly Dictionary<string, string> MimeToExtension = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["image/jpeg"] = ".jpg", ["image/png"] = ".png", ["image/webp"] = ".webp", ["image/gif"] = ".gif" };
        private static readonly Dictionary<string, string> ExtensionToMime = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [".jpg"] = "image/jpeg", [".png"] = "image/png", [".webp"] = "image/webp", [".gif"] = "image/gif" };

        private readonly string _metaPath;
        private readonly string _coversDir;
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _cacheTtl;
        private readonly Func<DateTime> _utcNowProvider;
        private readonly HttpClient _httpClient;
        private readonly object _cacheLock = new object();
        private readonly SemaphoreSlim _fetchGate = new SemaphoreSlim(1, 1);

        static WorkshopMetaClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public WorkshopMetaClient(
            string cacheRootDir,
            HttpMessageHandler handler = null,
            TimeSpan? timeout = null,
            TimeSpan? cacheTtl = null,
            Func<DateTime> utcNowProvider = null)
        {
            if (string.IsNullOrWhiteSpace(cacheRootDir))
                throw new ArgumentException("缓存目录不能为空。", nameof(cacheRootDir));

            var rootFull = Path.GetFullPath(cacheRootDir);
            _metaPath = Path.Combine(rootFull, "meta.json");
            _coversDir = Path.Combine(rootFull, "covers");
            _timeout = timeout ?? DefaultTimeout;
            _cacheTtl = cacheTtl ?? DefaultCacheTtl;
            _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
            _httpClient = new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: handler == null) { Timeout = _timeout };
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgentHeader);
        }

        public void Dispose()
        {
            _httpClient.Dispose();
            _fetchGate.Dispose();
        }

        public Dictionary<string, WorkshopMetaEntry> LoadCachedSnapshot()
        {
            lock (_cacheLock) return LoadCacheLocked();
        }

        public async Task<WorkshopMetaFetchResult> FetchAndCacheAsync(
            IEnumerable<string> workshopIds,
            bool forceRefresh,
            CancellationToken ct)
        {
            var result = new WorkshopMetaFetchResult();
            var requestedIds = DeduplicateNumericIds(workshopIds);
            if (requestedIds.Count == 0)
                return result;

            await _fetchGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Dictionary<string, WorkshopMetaEntry> cache;
                lock (_cacheLock) cache = LoadCacheLocked();

                var utcNow = ToUtc(_utcNowProvider());
                var idsToFetchMeta = requestedIds
                    .Where(id => forceRefresh || !cache.TryGetValue(id, out var existing) || (utcNow - ToUtc(existing.FetchedAtUtc)) >= _cacheTtl)
                    .ToList();

                var updatedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var offset = 0; offset < idsToFetchMeta.Count; offset += MaxBatchSize)
                {
                    ct.ThrowIfCancellationRequested();
                    var batch = idsToFetchMeta.GetRange(offset, Math.Min(MaxBatchSize, idsToFetchMeta.Count - offset));
                    var (batchUpdatedIds, errorMessage) = await FetchMetadataBatchAsync(batch, cache, utcNow, ct).ConfigureAwait(false);
                    foreach (var id in batchUpdatedIds) updatedIds.Add(id);
                    if (errorMessage != null)
                    {
                        result.Offline = true;
                        result.ErrorMessage = errorMessage;
                        break;
                    }
                }

                if (!result.Offline)
                {
                    var coverTargets = requestedIds
                        .Where(id => cache.TryGetValue(id, out var e) && !string.IsNullOrWhiteSpace(e.PreviewUrl) && !TryGetValidCoverPath(id, e.CoverFile, out _, out _))
                        .Select(id => (Id: id, cache[id].PreviewUrl))
                        .ToList();

                    if (coverTargets.Count > 0)
                    {
                        using var gate = new SemaphoreSlim(MaxCoverConcurrency, MaxCoverConcurrency);
                        var downloaded = await Task.WhenAll(coverTargets.Select(t => DownloadAndSaveCoverAsync(t.Id, t.PreviewUrl, gate, ct))).ConfigureAwait(false);
                        for (var i = 0; i < coverTargets.Count; i++)
                        {
                            if (downloaded[i] != null && cache.TryGetValue(coverTargets[i].Id, out var e))
                            {
                                e.CoverFile = downloaded[i];
                                updatedIds.Add(coverTargets[i].Id);
                            }
                        }
                    }
                }

                lock (_cacheLock)
                {
                    if (updatedIds.Count > 0)
                    {
                        var merged = LoadCacheLocked();
                        foreach (var id in updatedIds)
                            if (cache.TryGetValue(id, out var updated)) merged[id] = updated;
                        FileOps.WriteUtf8NoBomAtomic(_metaPath, JsonConvert.SerializeObject(merged, Formatting.Indented));
                        cache = merged;
                    }
                    foreach (var id in requestedIds)
                        if (cache.TryGetValue(id, out var entry)) result.Entries[id] = CloneEntry(entry);
                }

                return result;
            }
            finally { _fetchGate.Release(); }
        }

        public bool TryResolveCoverFile(string workshopId, out string fullPath, out string contentType)
        {
            fullPath = null;
            contentType = null;
            if (!IsNumericWorkshopId(workshopId))
                return false;

            string cachedCoverFile = null;
            lock (_cacheLock)
            {
                var cache = LoadCacheLocked();
                if (cache.TryGetValue(workshopId, out var entry))
                    cachedCoverFile = entry.CoverFile;
            }

            if (TryGetValidCoverPath(workshopId, cachedCoverFile, out fullPath, out contentType))
                return true;

            foreach (var ext in CoverExtensions)
                if (TryGetValidCoverPath(workshopId, workshopId + ext, out fullPath, out contentType)) return true;

            return false;
        }

        private async Task<(List<string> UpdatedIds, string ErrorMessage)> FetchMetadataBatchAsync(
            List<string> batch,
            Dictionary<string, WorkshopMetaEntry> cache,
            DateTime utcNow,
            CancellationToken ct)
        {
            var updatedIds = new List<string>();
            var formFields = new List<KeyValuePair<string, string>>(batch.Count + 1)
            {
                new KeyValuePair<string, string>("itemcount", batch.Count.ToString(CultureInfo.InvariantCulture))
            };
            for (var i = 0; i < batch.Count; i++)
                formFields.Add(new KeyValuePair<string, string>($"publishedfileids[{i}]", batch[i]));

            try
            {
                using var content = new FormUrlEncodedContent(formFields);
                using var response = await _httpClient.PostAsync(DetailsApiUrl, content, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return (updatedIds, $"Steam 元数据接口返回 HTTP {(int)response.StatusCode}。");

                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var details = (JObject.Parse(body)["response"] as JObject)?["publishedfiledetails"] as JArray;
                if (details == null)
                    return (updatedIds, "Steam 元数据接口返回格式无效。");

                foreach (var item in details.OfType<JObject>())
                {
                    if (ParseLong(item["result"]) != 1) continue;
                    var id = SafeString(item["publishedfileid"]);
                    if (!IsNumericWorkshopId(id)) continue;

                    var previewUrl = SafeString(item["preview_url"]) ?? string.Empty;
                    var tags = (item["tags"] as JArray)?
                        .OfType<JObject>()
                        .Select(t => SafeString(t["tag"]))
                        .Where(t => !string.IsNullOrWhiteSpace(t))
                        .ToList() ?? new List<string>();

                    string coverFile = null;
                    if (cache.TryGetValue(id, out var existing) &&
                        string.Equals(existing.PreviewUrl ?? string.Empty, previewUrl, StringComparison.Ordinal) &&
                        TryGetValidCoverPath(id, existing.CoverFile, out _, out _))
                    {
                        coverFile = existing.CoverFile;
                    }

                    cache[id] = new WorkshopMetaEntry
                    {
                        WorkshopId = id,
                        Title = SafeString(item["title"]) ?? string.Empty,
                        PreviewUrl = previewUrl,
                        TimeUpdated = ParseLong(item["time_updated"]),
                        FileSize = ParseLong(item["file_size"]),
                        Tags = tags,
                        FetchedAtUtc = utcNow,
                        CoverFile = coverFile
                    };
                    updatedIds.Add(id);
                }

                return (updatedIds, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { return (updatedIds, "请求 Steam 元数据超时，已回退本地缓存。"); }
            catch (HttpRequestException ex) { return (updatedIds, $"无法连接 Steam 元数据接口：{ex.Message}"); }
            catch (JsonException ex) { return (updatedIds, $"Steam 元数据解析失败：{ex.Message}"); }
        }

        private async Task<string> DownloadAndSaveCoverAsync(string workshopId, string previewUrl, SemaphoreSlim gate, CancellationToken ct)
        {
            if (!Uri.TryCreate(previewUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return null;
            }

            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linkedCts.CancelAfter(_timeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode || response.Content == null)
                    return null;

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (string.IsNullOrEmpty(mediaType) || !MimeToExtension.TryGetValue(mediaType, out var ext))
                    return null;

                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && (contentLength.Value <= 0 || contentLength.Value > MaxCoverBytes))
                    return null;

                using var cancelReg = linkedCts.Token.Register(() => { try { response.Dispose(); } catch { } });
                using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var mem = new MemoryStream();
                var buffer = new byte[StreamBufferSize];
                var totalRead = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length, linkedCts.Token).ConfigureAwait(false)) > 0)
                {
                    if (read > MaxCoverBytes - totalRead)
                        return null;
                    mem.Write(buffer, 0, read);
                    totalRead += read;
                }

                if (totalRead <= 0)
                    return null;

                var fileName = workshopId + ext;
                var destPath = Path.Combine(_coversDir, fileName);
                if (!FileOps.IsPathUnderDirectory(_coversDir, destPath))
                    return null;

                mem.Position = 0;
                FileOps.WriteStreamAtomic(destPath, mem, onlyIfDoesntExist: false, out _);
                RemoveStaleCoverExtensions(workshopId, ext);
                return fileName;
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is HttpRequestException ||
                                       ex is IOException || ex is ObjectDisposedException ||
                                       ex is UnauthorizedAccessException || ex is SecurityException) { return null; }
            finally { gate.Release(); }
        }

        private Dictionary<string, WorkshopMetaEntry> LoadCacheLocked()
        {
            var dict = new Dictionary<string, WorkshopMetaEntry>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(_metaPath))
                return dict;

            try
            {
                var content = File.ReadAllText(_metaPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(content) || !(JToken.Parse(content) is JObject root))
                    return dict;

                foreach (var prop in root.Properties())
                {
                    if (!IsNumericWorkshopId(prop.Name) || !(prop.Value is JObject entryObj))
                        continue;

                    var entry = entryObj.ToObject<WorkshopMetaEntry>();
                    if (entry == null)
                        continue;

                    entry.WorkshopId = prop.Name;
                    entry.Tags = entry.Tags ?? new List<string>();
                    entry.FetchedAtUtc = ToUtc(entry.FetchedAtUtc);
                    if (!TryGetValidCoverPath(entry.WorkshopId, entry.CoverFile, out _, out _))
                        entry.CoverFile = null;

                    dict[prop.Name] = entry;
                }

                return dict;
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                return new Dictionary<string, WorkshopMetaEntry>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private void RemoveStaleCoverExtensions(string workshopId, string activeExt)
        {
            foreach (var ext in CoverExtensions)
            {
                if (string.Equals(ext, activeExt, StringComparison.OrdinalIgnoreCase))
                    continue;

                var oldPath = Path.Combine(_coversDir, workshopId + ext);
                if (FileOps.IsPathUnderDirectory(_coversDir, oldPath))
                    FileOps.BestEffortDeleteFile(oldPath);
            }
        }

        private bool TryGetValidCoverPath(string workshopId, string coverFile, out string fullPath, out string contentType)
        {
            fullPath = null;
            contentType = null;
            if (!IsNumericWorkshopId(workshopId) ||
                string.IsNullOrWhiteSpace(coverFile) ||
                !string.Equals(coverFile, Path.GetFileName(coverFile), StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.Equals(Path.GetFileNameWithoutExtension(coverFile), workshopId, StringComparison.Ordinal) ||
                !ExtensionToMime.TryGetValue(Path.GetExtension(coverFile), out var mime))
            {
                return false;
            }

            var candidate = Path.Combine(_coversDir, coverFile);
            if (!FileOps.IsPathUnderDirectory(_coversDir, candidate) || !File.Exists(candidate))
                return false;

            fullPath = Path.GetFullPath(candidate);
            contentType = mime;
            return true;
        }

        private static List<string> DeduplicateNumericIds(IEnumerable<string> workshopIds)
        {
            var list = new List<string>();
            if (workshopIds == null)
                return list;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in workshopIds)
            {
                if (IsNumericWorkshopId(id) && seen.Add(id))
                    list.Add(id);
            }
            return list;
        }

        private static bool IsNumericWorkshopId(string value) =>
            !string.IsNullOrEmpty(value) && value.All(c => c >= '0' && c <= '9');

        private static string SafeString(JToken token) =>
            token != null && (token.Type == JTokenType.String || token.Type == JTokenType.Integer) ? token.ToString() : null;

        private static long ParseLong(JToken token) =>
            token == null || token.Type == JTokenType.Null ? 0L :
            token.Type == JTokenType.Integer ? token.Value<long>() :
            long.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0L;

        private static DateTime ToUtc(DateTime value) =>
            value.Kind == DateTimeKind.Utc ? value :
            value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) :
            value.ToUniversalTime();

        private static WorkshopMetaEntry CloneEntry(WorkshopMetaEntry s) => new WorkshopMetaEntry
        {
            WorkshopId = s.WorkshopId,
            Title = s.Title,
            PreviewUrl = s.PreviewUrl,
            TimeUpdated = s.TimeUpdated,
            FileSize = s.FileSize,
            Tags = s.Tags != null ? new List<string>(s.Tags) : new List<string>(),
            FetchedAtUtc = ToUtc(s.FetchedAtUtc),
            CoverFile = s.CoverFile
        };
    }
}
