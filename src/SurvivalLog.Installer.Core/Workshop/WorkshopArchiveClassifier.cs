using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using SurvivalLog.Installer.Core.Payload;
using SurvivalLog.Installer.Core.Scan;

namespace SurvivalLog.Installer.Core.Workshop
{
    public static class WorkshopArchiveClassifier
    {
        private const int MaxReadmeChars = 16384;
        private const int MaxReadmeBytes = 1024 * 1024;
        private const string ReadmeTruncatedSuffix = "\n…（说明内容过长，已截断）";

        private static readonly string[] AllowedPrefixes = { "BepInEx/plugins/", "BepInEx/patchers/", "BepInEx/config/" };
        private static readonly string[] Mode2bPrefixes = { "plugins/", "patchers/", "config/" };
        private static readonly string[] ReadmeCandidateNames = { "说明.txt", "README.txt", "README.md" };
        private static readonly string[] BasePrefixes = { "dotnet/", "BepInEx/core/", "BepInEx/unity-libs/", "BepInEx/cache/", "BepInEx/interop/" };

        private static readonly HashSet<string> ProtectedTopFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BepInEx", "plugins", "patchers", "config" };
        private static readonly HashSet<string> Rule3TriggerFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BepInEx", "plugins", "patchers" };
        private static readonly HashSet<string> BaseExactFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "SurvivalLog.exe",
            "UnityPlayer.dll", "GameAssembly.dll", "baselib.dll", "steam_api64.dll",
            "BepInEx/config/BepInEx.cfg", "BepInEx/.sl_base_version", "BepInEx/.sl_workshop_ledger.json", "BepInEx/LogOutput.log"
        };
        private static readonly HashSet<string> TopLevelIgnoredFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "说明.txt", "readme.txt", "readme.md", "license", "license.txt",
            "changelog.txt", "changelog.md", "preview.png", "preview.jpg", "item.vdf"
        };

        private sealed class LogicalEntry
        {
            public ZipArchiveEntry ZipEntry { get; set; }
            public string DiskPath { get; set; }
            public string LogicalPath { get; set; }
            public long Length { get; set; }
        }

        public static bool IsAllowedWorkshopTargetPath(string normalizedRelPath)
        {
            if (string.IsNullOrWhiteSpace(normalizedRelPath)) return false;
            var candidate = normalizedRelPath.Replace('\\', '/');
            if (candidate.Any(char.IsControl) || candidate.StartsWith("//", StringComparison.Ordinal) || candidate.IndexOf(':') >= 0 || candidate.EndsWith("/", StringComparison.Ordinal))
                return false;
            candidate = candidate.TrimStart('/');
            if (candidate.Length == 0) return false;
            string clean;
            try { clean = SafeZipExtractor.NormalizeRelativePath(candidate); }
            catch (InvalidDataException) { return false; }
            return !HasTrailingDotOrSpaceSegment(clean)
                && !IsExplicitBaseOrSystemFile(clean)
                && AllowedPrefixes.Any(p => clean.StartsWith(p, StringComparison.OrdinalIgnoreCase) && clean.Length > p.Length);
        }

        public static WorkshopClassificationResult Classify(string workshopItemDir, string workshopId, IList<string> warnings = null)
        {
            var effectiveWarnings = warnings ?? new List<string>();
            var defaultTitle = !string.IsNullOrWhiteSpace(workshopId)
                ? workshopId.Trim()
                : (string.IsNullOrWhiteSpace(workshopItemDir) ? string.Empty : Path.GetFileName(workshopItemDir.TrimEnd('\\', '/')));

            if (string.IsNullOrWhiteSpace(workshopItemDir) || !Directory.Exists(workshopItemDir))
            {
                effectiveWarnings.Add($"Workshop item directory not found: '{workshopItemDir}'.");
                return BuildUnsupported(UnsupportedReason.UnrecognizedStructure, "工坊目录不存在或无法访问，请检查 Steam 订阅状态", defaultTitle, null, 0);
            }

            var totalDirSize = ComputeDirectorySize(workshopItemDir, effectiveWarnings);
            var topFiles = GetFilesSafe(workshopItemDir, SearchOption.TopDirectoryOnly, effectiveWarnings);
            var rootReadme = ReadRootReadme(topFiles, effectiveWarnings);
            var topDirs = GetDirectoriesSafe(workshopItemDir, effectiveWarnings);

            // Rule 1: Official native mod.json (root valid, or single nested directory)
            var officialResult = TryClassifyOfficialOrNested(workshopItemDir, topDirs, defaultTitle, rootReadme, totalDirSize, effectiveWarnings);
            if (officialResult != null) return officialResult;

            var archiveSearchDir = (topFiles.Count == 0 && topDirs.Count == 1 && !ProtectedTopFolders.Contains(Path.GetFileName(topDirs[0]))) ? topDirs[0] : workshopItemDir;
            var archiveFiles = archiveSearchDir == workshopItemDir ? topFiles : GetFilesSafe(archiveSearchDir, SearchOption.TopDirectoryOnly, effectiveWarnings);

            // Rule 2: ZIP archive
            var zipFiles = archiveFiles.Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
            if (zipFiles.Count > 0) return ClassifyZipCandidates(zipFiles, rootReadme, totalDirSize, defaultTitle, effectiveWarnings);

            // Rule 3: Direct unpacked BepInEx / plugins / patchers directory
            if (topDirs.Any(d => Rule3TriggerFolders.Contains(Path.GetFileName(d))))
                return ClassifyDiskItem(workshopItemDir, isLooseDll: false, rootReadme, totalDirSize, defaultTitle, effectiveWarnings);

            // Rule 5 (pre-Rule 4): .rar / .7z archive guard
            if (archiveFiles.Any(f => f.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)))
                return BuildUnsupported(UnsupportedReason.UnsupportedArchiveFormat, "压缩包为 .rar / .7z 格式，请打开工坊目录手动解压", defaultTitle, rootReadme, totalDirSize);

            // Rule 4: Loose DLL
            var looseResult = ClassifyDiskItem(workshopItemDir, isLooseDll: true, rootReadme, totalDirSize, defaultTitle, effectiveWarnings);
            if (looseResult != null) return looseResult;

            // Rule 5: Unrecognized
            return BuildUnsupported(UnsupportedReason.UnrecognizedStructure, "未能识别工坊目录结构，请打开工坊目录检查文件", defaultTitle, rootReadme, totalDirSize);
        }

        private static WorkshopClassificationResult TryClassifyOfficialOrNested(
            string itemDir, List<string> topDirs, string defaultTitle, string rootReadme, long totalDirSize, IList<string> warnings)
        {
            var rootModJson = Path.Combine(itemDir, "mod.json");
            if (File.Exists(rootModJson))
            {
                if (!LocalScanner.TryReadModManifest(rootModJson, warnings, out var officialId, out _)) return null;
                return new WorkshopClassificationResult { Kind = WorkshopItemKind.OfficialNative, FallbackTitle = officialId, ReadmeText = rootReadme, TotalSizeBytes = totalDirSize };
            }

            if (topDirs.Count != 1 || !File.Exists(Path.Combine(topDirs[0], "mod.json"))) return null;
            if (topDirs.Any(d => string.Equals(Path.GetFileName(d), "BepInEx", StringComparison.OrdinalIgnoreCase))) return null;
            if (GetFilesSafe(itemDir, SearchOption.AllDirectories, warnings).Any(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) return null;
            return BuildUnsupported(UnsupportedReason.NestedOfficialManifest, "检测到嵌套目录中的 mod.json，游戏原生无法直接加载，请打开工坊目录检查打包结构", defaultTitle, rootReadme, totalDirSize);
        }

        private static WorkshopClassificationResult ClassifyZipCandidates(
            List<string> zipFiles, string rootReadme, long totalDirSize, string defaultTitle, IList<string> warnings)
        {
            if (zipFiles.Count >= 2)
                return BuildUnsupported(UnsupportedReason.MultipleArchives, $"工坊目录包含 {zipFiles.Count} 个 .zip 压缩包，无法自动确定要安装哪一个，请打开工坊目录检查", defaultTitle, rootReadme, totalDirSize);

            var zipPath = zipFiles[0];
            var title = Path.GetFileNameWithoutExtension(zipPath);
            if (string.IsNullOrWhiteSpace(title)) title = defaultTitle;
            try
            {
                using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false))
                {
                    var entries = new List<LogicalEntry>(archive.Entries.Count);
                    foreach (var entry in archive.Entries)
                    {
                        var isDir = IsDirectoryEntry(entry.FullName);
                        if (isDir)
                        {
                            var trimmedDir = entry.FullName.TrimEnd('/', '\\');
                            if (trimmedDir.Length == 0 || trimmedDir == ".") continue;
                        }
                        if (!TryNormalizeAndValidateEntryPath(entry.FullName, isDir, out var cleanPath))
                            return BuildUnsupported(UnsupportedReason.UnsafePath, "压缩包包含越界或非法路径，已拒绝自动安装", title, rootReadme, totalDirSize, zipPath);
                        if (!isDir) entries.Add(new LogicalEntry { ZipEntry = entry, LogicalPath = cleanPath, Length = entry.Length });
                    }
                    StripCommonWrapper(entries);
                    return ClassifyLogicalEntries(WorkshopItemKind.BepInExZip, entries, true, true, zipPath, title, rootReadme ?? ReadZipReadme(entries, warnings), totalDirSize);
                }
            }
            catch (Exception ex) when (IsArchiveReadException(ex))
            {
                warnings.Add($"Failed to read archive '{zipPath}': {ex.Message}");
                return BuildUnsupported(UnsupportedReason.CorruptOrEncryptedArchive, "压缩包已损坏、加密或格式不受支持，无法自动解压安装，请打开工坊目录手动处理", title, rootReadme, totalDirSize, zipPath);
            }
        }

        private static WorkshopClassificationResult ClassifyDiskItem(
            string itemDir, bool isLooseDll, string rootReadme, long totalDirSize, string defaultTitle, IList<string> warnings)
        {
            var entries = CollectDiskEntries(itemDir, out var unsafeFound, warnings);
            if (unsafeFound)
                return BuildUnsupported(UnsupportedReason.UnsafePath, "工坊目录包含越界或非法路径，已拒绝自动安装", defaultTitle, rootReadme, totalDirSize);
            if (!isLooseDll)
                return ClassifyLogicalEntries(WorkshopItemKind.BepInExDirectory, entries, false, false, null, defaultTitle, rootReadme, totalDirSize);
            if (!HasValidNonBaseDll(entries, isZip: false)) return null;

            var result = new WorkshopClassificationResult { Kind = WorkshopItemKind.LooseDll, FallbackTitle = defaultTitle, ReadmeText = rootReadme, TotalSizeBytes = totalDirSize };
            foreach (var entry in entries)
            {
                if (IsExplicitBaseOrSystemFile(entry.LogicalPath)) result.StrippedBaseFiles.Add(entry.LogicalPath);
                else if (IsTopLevelIgnoredFile(entry.LogicalPath)) result.IgnoredFiles.Add(entry.LogicalPath);
                else AddAllowedEntry(result, entry, "BepInEx/plugins/" + entry.LogicalPath, isZip: false);
            }
            return result;
        }

        private static WorkshopClassificationResult ClassifyLogicalEntries(
            WorkshopItemKind kind, List<LogicalEntry> entries, bool isZip, bool allowFlatMode,
            string sourceArchivePath, string fallbackTitle, string readmeText, long totalSizeBytes)
        {
            var result = new WorkshopClassificationResult
            {
                Kind = kind,
                UnsupportedReason = UnsupportedReason.None,
                SourceArchivePath = sourceArchivePath,
                FallbackTitle = fallbackTitle,
                ReadmeText = readmeText,
                TotalSizeBytes = totalSizeBytes
            };

            var hasBepInEx = entries.Any(e => e.LogicalPath.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase));
            var hasMode2b = !hasBepInEx && entries.Any(e => Mode2bPrefixes.Any(p => e.LogicalPath.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

            if (hasBepInEx || hasMode2b)
            {
                foreach (var entry in entries)
                {
                    if (TryMapWhitelistTarget(entry.LogicalPath, hasBepInEx, out var targetPath))
                    {
                        if (IsAllowedWorkshopTargetPath(targetPath)) AddAllowedEntry(result, entry, targetPath, isZip);
                        else if (IsExplicitBaseOrSystemFile(targetPath)) result.StrippedBaseFiles.Add(targetPath);
                        else result.IgnoredFiles.Add(entry.LogicalPath);
                    }
                    else if (IsExplicitBaseOrSystemFile(entry.LogicalPath) || IsRootDll(entry.LogicalPath))
                        result.StrippedBaseFiles.Add(entry.LogicalPath);
                    else
                        result.IgnoredFiles.Add(entry.LogicalPath);
                }
            }
            else if (allowFlatMode)
            {
                var hasValidDll = HasValidNonBaseDll(entries, isZip);
                foreach (var entry in entries)
                {
                    if (IsExplicitBaseOrSystemFile(entry.LogicalPath)) result.StrippedBaseFiles.Add(entry.LogicalPath);
                    else if (IsTopLevelIgnoredFile(entry.LogicalPath)) result.IgnoredFiles.Add(entry.LogicalPath);
                    else if (hasValidDll) AddAllowedEntry(result, entry, "BepInEx/plugins/" + entry.LogicalPath, isZip);
                }
                if (!hasValidDll) return ToEmptyOrUnrecognized(result);
            }

            if (isZip) ProbeZipEntriesReadable(result.Files, entries);

            var hasDll = result.Files.Any(f => f.TargetRelPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
            var hasPluginsOrPatchers = result.Files.Any(f =>
                f.TargetRelPath.StartsWith("BepInEx/plugins/", StringComparison.OrdinalIgnoreCase)
                || f.TargetRelPath.StartsWith("BepInEx/patchers/", StringComparison.OrdinalIgnoreCase));
            if (result.Files.Count == 0 || (!hasDll && !hasPluginsOrPatchers)) return ToEmptyOrUnrecognized(result);

            result.HasPatchers = result.Files.Any(f => f.TargetRelPath.StartsWith("BepInEx/patchers/", StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static WorkshopClassificationResult ToEmptyOrUnrecognized(WorkshopClassificationResult result)
        {
            var reason = result.StrippedBaseFiles.Count > 0 ? UnsupportedReason.OnlyBaseOrEmpty : UnsupportedReason.UnrecognizedStructure;
            result.Kind = WorkshopItemKind.Unsupported;
            result.UnsupportedReason = reason;
            result.UnsupportedMessage = reason == UnsupportedReason.OnlyBaseOrEmpty
                ? "包内仅包含前置/系统文件或无可安装插件，已跳过"
                : "未能识别工坊包目录结构，请打开工坊目录检查文件";
            result.Files.Clear();
            result.HasPatchers = false;
            return result;
        }

        private static void AddAllowedEntry(WorkshopClassificationResult result, LogicalEntry entry, string targetRelPath, bool isZip)
        {
            if (!IsAllowedWorkshopTargetPath(targetRelPath))
            {
                result.IgnoredFiles.Add(entry.LogicalPath);
                return;
            }

            var planned = new PlannedFileEntry
            {
                SourceEntryName = isZip ? entry.ZipEntry.FullName : null,
                SourceDiskPath = isZip ? null : entry.DiskPath,
                TargetRelPath = targetRelPath,
                IsConfig = targetRelPath.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase)
                           && targetRelPath.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase),
                SizeBytes = entry.Length
            };
            var existingIdx = result.Files.FindIndex(f => string.Equals(f.TargetRelPath, targetRelPath, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0) result.Files[existingIdx] = planned;
            else result.Files.Add(planned);
        }

        private static bool TryMapWhitelistTarget(string logicalPath, bool hasBepInEx, out string canonicalTarget)
        {
            var matchPrefixes = hasBepInEx ? AllowedPrefixes : Mode2bPrefixes;
            for (var i = 0; i < matchPrefixes.Length; i++)
            {
                var p = matchPrefixes[i];
                if (logicalPath.StartsWith(p, StringComparison.OrdinalIgnoreCase) && logicalPath.Length > p.Length)
                {
                    canonicalTarget = AllowedPrefixes[i] + logicalPath.Substring(p.Length);
                    return true;
                }
            }

            canonicalTarget = null;
            return false;
        }

        private static List<LogicalEntry> CollectDiskEntries(string rootDir, out bool unsafeFound, IList<string> warnings)
        {
            unsafeFound = false;
            var rootFull = Path.GetFullPath(rootDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var entries = new List<LogicalEntry>();

            foreach (var filePath in GetFilesSafe(rootDir, SearchOption.AllDirectories, warnings))
            {
                var fullPath = Path.GetFullPath(filePath);
                if (!fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)
                    || !TryNormalizeAndValidateEntryPath(fullPath.Substring(rootFull.Length), isDirectory: false, out var cleanPath))
                {
                    unsafeFound = true;
                    return entries;
                }

                long length = 0;
                try { length = new FileInfo(fullPath).Length; }
                catch (Exception ex) when (IsIoAccessException(ex)) { warnings.Add($"Failed to stat '{fullPath}': {ex.Message}"); }

                entries.Add(new LogicalEntry { DiskPath = fullPath, LogicalPath = cleanPath, Length = length });
            }

            return entries;
        }

        private static bool TryNormalizeAndValidateEntryPath(string rawPath, bool isDirectory, out string cleanPath)
        {
            cleanPath = null;
            if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Any(char.IsControl)) return false;
            var candidate = isDirectory ? rawPath.TrimEnd('/', '\\') : rawPath;
            if (candidate.Length == 0) return false;
            try { cleanPath = SafeZipExtractor.NormalizeRelativePath(candidate); }
            catch (InvalidDataException) { return false; }
            return !HasTrailingDotOrSpaceSegment(cleanPath);
        }

        private static bool HasTrailingDotOrSpaceSegment(string path) =>
            path.Split('/').Any(seg => seg.EndsWith(".", StringComparison.Ordinal) || seg.EndsWith(" ", StringComparison.Ordinal));

        private static void StripCommonWrapper(List<LogicalEntry> entries)
        {
            if (entries.Count == 0) return;
            var firstSlash = entries[0].LogicalPath.IndexOf('/');
            if (firstSlash <= 0) return;

            var seg0 = entries[0].LogicalPath.Substring(0, firstSlash);
            if (ProtectedTopFolders.Contains(seg0)) return;

            var prefix = seg0 + "/";
            if (!entries.All(e => e.LogicalPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && e.LogicalPath.Length > prefix.Length))
                return;

            foreach (var entry in entries) entry.LogicalPath = entry.LogicalPath.Substring(prefix.Length);
        }

        private static bool HasValidNonBaseDll(List<LogicalEntry> entries, bool isZip) =>
            entries.Any(e => e.LogicalPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                && !IsExplicitBaseOrSystemFile(e.LogicalPath)
                && HasValidPeHeader(e, isZip));

        private static bool HasValidPeHeader(LogicalEntry entry, bool isZip)
        {
            if (entry.Length < 2) return false;
            var header = new byte[2];
            try
            {
                using (var s = isZip ? entry.ZipEntry.Open() : (Stream)File.OpenRead(entry.DiskPath))
                {
                    var total = 0;
                    while (total < 2)
                    {
                        var read = s.Read(header, total, 2 - total);
                        if (read <= 0) return false;
                        total += read;
                    }
                    return header[0] == 0x4D && header[1] == 0x5A;
                }
            }
            catch (Exception ex) when (!isZip && IsIoAccessException(ex)) { return false; }
        }

        private static void ProbeZipEntriesReadable(List<PlannedFileEntry> plannedFiles, List<LogicalEntry> entries)
        {
            var targetNames = new HashSet<string>(plannedFiles.Select(f => f.SourceEntryName), StringComparer.Ordinal);
            var buf = new byte[1];
            foreach (var entry in entries)
                if (entry.Length > 0 && targetNames.Contains(entry.ZipEntry.FullName))
                    using (var s = entry.ZipEntry.Open()) s.Read(buf, 0, 1);
        }

        private static string ReadRootReadme(List<string> topFiles, IList<string> warnings)
        {
            foreach (var candidate in ReadmeCandidateNames)
            {
                var match = topFiles.FirstOrDefault(f => string.Equals(Path.GetFileName(f), candidate, StringComparison.OrdinalIgnoreCase));
                if (match != null && TryDecodeReadme(() => File.OpenRead(match), match, warnings, out var text)) return text;
            }
            return null;
        }

        private static string ReadZipReadme(List<LogicalEntry> entries, IList<string> warnings)
        {
            foreach (var candidate in ReadmeCandidateNames)
            {
                var match = entries.FirstOrDefault(e => e.LogicalPath.IndexOf('/') < 0 && string.Equals(e.LogicalPath, candidate, StringComparison.OrdinalIgnoreCase));
                if (match != null && TryDecodeReadme(() => match.ZipEntry.Open(), match.ZipEntry.FullName, warnings, out var text)) return text;
            }
            return null;
        }

        private static bool TryDecodeReadme(Func<Stream> open, string label, IList<string> warnings, out string text)
        {
            text = null;
            try
            {
                using (var s = open())
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[4096];
                    var remaining = MaxReadmeBytes;
                    while (remaining > 0)
                    {
                        var read = s.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                        if (read <= 0) break;
                        ms.Write(buffer, 0, read);
                        remaining -= read;
                    }
                    text = DecodeReadmeText(ms.ToArray());
                    return true;
                }
            }
            catch (Exception ex) when (IsArchiveReadException(ex) || IsIoAccessException(ex))
            {
                warnings.Add($"Failed to read readme '{label}': {ex.Message}");
                return false;
            }
        }

        private static string DecodeReadmeText(byte[] bytes)
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException)
            {
                try { text = Encoding.GetEncoding(936).GetString(bytes); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException) { text = Encoding.Default.GetString(bytes); }
            }

            text = text.TrimStart('\uFEFF').Trim();
            return text.Length > MaxReadmeChars ? text.Substring(0, MaxReadmeChars) + ReadmeTruncatedSuffix : text;
        }

        private static bool IsDirectoryEntry(string fullName) =>
            !string.IsNullOrEmpty(fullName) && (fullName.EndsWith("/", StringComparison.Ordinal) || fullName.EndsWith("\\", StringComparison.Ordinal));

        private static bool IsExplicitBaseOrSystemFile(string path) =>
            BaseExactFiles.Contains(path) || BasePrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        private static bool IsRootDll(string path) => path.IndexOf('/') < 0 && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

        private static bool IsTopLevelIgnoredFile(string path) => path.IndexOf('/') < 0 && TopLevelIgnoredFiles.Contains(path);

        private static WorkshopClassificationResult BuildUnsupported(
            UnsupportedReason reason, string message, string fallbackTitle, string readmeText, long totalSizeBytes, string sourceArchivePath = null) =>
            new WorkshopClassificationResult
            {
                Kind = WorkshopItemKind.Unsupported, UnsupportedReason = reason, UnsupportedMessage = message,
                FallbackTitle = fallbackTitle, ReadmeText = readmeText, TotalSizeBytes = totalSizeBytes, SourceArchivePath = sourceArchivePath
            };

        private static long ComputeDirectorySize(string dir, IList<string> warnings)
        {
            long total = 0;
            foreach (var file in GetFilesSafe(dir, SearchOption.AllDirectories, warnings))
            {
                try { total += new FileInfo(file).Length; }
                catch (Exception ex) when (IsIoAccessException(ex)) { warnings.Add($"Failed to stat '{file}': {ex.Message}"); }
            }
            return total;
        }

        private static List<string> GetFilesSafe(string dir, SearchOption option, IList<string> warnings)
        {
            try { return Directory.EnumerateFiles(dir, "*", option).ToList(); }
            catch (Exception ex) when (IsIoAccessException(ex)) { warnings.Add($"Failed to enumerate files in '{dir}': {ex.Message}"); return new List<string>(); }
        }

        private static List<string> GetDirectoriesSafe(string dir, IList<string> warnings)
        {
            try { return Directory.EnumerateDirectories(dir).ToList(); }
            catch (Exception ex) when (IsIoAccessException(ex)) { warnings.Add($"Failed to enumerate directories in '{dir}': {ex.Message}"); return new List<string>(); }
        }

        private static bool IsArchiveReadException(Exception ex) =>
            ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException;

        private static bool IsIoAccessException(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException;
    }
}
