using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SurvivalLog.Installer.Core.Engine;

namespace SurvivalLog.Installer.Core.Workshop
{
    public sealed class WorkshopLedgerFile
    {
        public string RelPath;
        public string Sha256;
        public bool IsConfig;
    }

    public sealed class WorkshopLedgerEntry
    {
        public string WorkshopId;
        public string Title;
        public string AcfManifest;
        public long AcfTimeUpdated;
        public string ContentFingerprint;
        public DateTime InstalledAtUtc;
        public List<WorkshopLedgerFile> Files = new List<WorkshopLedgerFile>();
    }

    public sealed class WorkshopLedgerDocument
    {
        public int SchemaVersion = 1;
        public Dictionary<string, WorkshopLedgerEntry> Entries = new Dictionary<string, WorkshopLedgerEntry>(StringComparer.OrdinalIgnoreCase);
    }

    public static class WorkshopLedger
    {
        public const string LedgerRelPath = @"BepInEx\.sl_workshop_ledger.json";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static WorkshopLedgerDocument Load(string gameDir, IList<string> warnings = null)
        {
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                return new WorkshopLedgerDocument();
            }

            var path = Path.Combine(gameDir, LedgerRelPath);
            if (!File.Exists(path))
            {
                return new WorkshopLedgerDocument();
            }

            try
            {
                var content = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(content))
                {
                    warnings?.Add($"工坊台账文件为空，已按空台账处理：'{path}'。");
                    return new WorkshopLedgerDocument();
                }

                var token = JToken.Parse(content);
                if (!(token is JObject obj))
                {
                    warnings?.Add($"工坊台账文件格式无效（非 JSON 对象），已按空台账处理：'{path}'。");
                    return new WorkshopLedgerDocument();
                }

                var raw = obj.ToObject<WorkshopLedgerDocument>();
                return NormalizeDocument(raw);
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                warnings?.Add($"工坊台账文件损坏或无法读取，已按空台账处理：'{path}'（{ex.Message}）。");
                return new WorkshopLedgerDocument();
            }
        }

        public static void Save(string gameDir, WorkshopLedgerDocument doc)
        {
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                throw new ArgumentException("游戏目录不能为空。", nameof(gameDir));
            }

            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            var json = JsonConvert.SerializeObject(doc, Formatting.Indented);
            FileOps.WriteUtf8NoBomAtomic(Path.Combine(gameDir, LedgerRelPath), json);
        }

        public static string ComputeFileSha256(string fullPath)
        {
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sha = SHA256.Create())
            {
                return ToLowerHex(sha.ComputeHash(fs));
            }
        }

        public static string ComputeDirectoryContentFingerprint(string itemDir, IList<string> warnings = null)
        {
            if (string.IsNullOrWhiteSpace(itemDir) || !Directory.Exists(itemDir))
            {
                return string.Empty;
            }

            var rootFull = Path.GetFullPath(itemDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            var records = new List<(string RelLower, long Length, long LastWriteTicks)>();
            var pendingDirs = new Stack<string>();
            pendingDirs.Push(rootFull);

            while (pendingDirs.Count > 0)
            {
                var currentDir = pendingDirs.Pop();
                foreach (var filePath in EnumerateSafe(() => Directory.EnumerateFiles(currentDir), currentDir, "文件", warnings))
                {
                    try
                    {
                        var info = new FileInfo(filePath);
                        var relLower = info.FullName.Substring(rootFull.Length).Replace('\\', '/').ToLowerInvariant();
                        records.Add((relLower, info.Length, info.LastWriteTimeUtc.Ticks));
                    }
                    catch (Exception ex) when (IsIoAccessException(ex))
                    {
                        warnings?.Add($"读取工坊文件指纹失败 '{filePath}': {ex.Message}");
                    }
                }

                foreach (var subDir in EnumerateSafe(() => Directory.EnumerateDirectories(currentDir), currentDir, "子目录", warnings))
                {
                    pendingDirs.Push(subDir);
                }
            }

            records.Sort((a, b) => string.CompareOrdinal(a.RelLower, b.RelLower));

            var sb = new StringBuilder(records.Count * 48);
            foreach (var r in records)
            {
                sb.Append(r.RelLower)
                  .Append('|')
                  .Append(r.Length.ToString(CultureInfo.InvariantCulture))
                  .Append('|')
                  .Append(r.LastWriteTicks.ToString(CultureInfo.InvariantCulture))
                  .Append('\n');
            }

            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Utf8NoBom.GetBytes(sb.ToString()));
                return ToLowerHex(hash, 8);
            }
        }

        private static IEnumerable<string> EnumerateSafe(
            Func<IEnumerable<string>> enumerate, string dirPath, string kind, IList<string> warnings)
        {
            try
            {
                return enumerate().ToList();
            }
            catch (Exception ex) when (IsIoAccessException(ex))
            {
                warnings?.Add($"枚举工坊{kind}失败（已跳过）'{dirPath}': {ex.Message}");
                return Array.Empty<string>();
            }
        }

        private static bool IsIoAccessException(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException;

        internal static string NormalizeRelPath(string relPath)
        {
            return string.IsNullOrWhiteSpace(relPath)
                ? string.Empty
                : relPath.Replace('\\', '/').TrimStart('/');
        }

        private static WorkshopLedgerDocument NormalizeDocument(WorkshopLedgerDocument raw)
        {
            var doc = new WorkshopLedgerDocument
            {
                SchemaVersion = raw != null && raw.SchemaVersion > 0 ? raw.SchemaVersion : 1,
                Entries = new Dictionary<string, WorkshopLedgerEntry>(StringComparer.OrdinalIgnoreCase)
            };

            if (raw?.Entries == null)
            {
                return doc;
            }

            foreach (var kv in raw.Entries)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null)
                {
                    continue;
                }

                var entry = kv.Value;
                if (string.IsNullOrWhiteSpace(entry.WorkshopId))
                {
                    entry.WorkshopId = kv.Key.Trim();
                }

                entry.Files = entry.Files == null
                    ? new List<WorkshopLedgerFile>()
                    : entry.Files
                        .Where(f => f != null && !string.IsNullOrWhiteSpace(f.RelPath))
                        .Select(f => new WorkshopLedgerFile
                        {
                            RelPath = NormalizeRelPath(f.RelPath),
                            Sha256 = f.Sha256 ?? string.Empty,
                            IsConfig = f.IsConfig
                        })
                        .ToList();

                doc.Entries[entry.WorkshopId] = entry;
            }

            return doc;
        }

        private static string ToLowerHex(byte[] bytes, int? byteCount = null)
        {
            var count = byteCount.HasValue ? Math.Min(byteCount.Value, bytes.Length) : bytes.Length;
            var chars = new char[count * 2];
            const string Hex = "0123456789abcdef";
            for (var i = 0; i < count; i++)
            {
                var b = bytes[i];
                chars[i * 2] = Hex[b >> 4];
                chars[i * 2 + 1] = Hex[b & 0x0F];
            }

            return new string(chars);
        }
    }
}
