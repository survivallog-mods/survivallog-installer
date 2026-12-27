using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace SurvivalLog.Installer.Core.Steam
{
    public sealed class SteamDiscoveryResult
    {
        public string DetectedGameDir { get; set; } = SteamLocator.DefaultFallbackGameDir;
        public bool IsValid { get; set; }
        public List<string> SteamLibraries { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class SteamLocator
    {
        public const string DefaultFallbackGameDir = @"C:\Program Files (x86)\Steam\steamapps\common\Survival Log";
        public const string GameExeName = "SurvivalLog.exe";

        private const string HkcuSteamKey = @"HKEY_CURRENT_USER\Software\Valve\Steam";
        private const string HklmSteamKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam";
        private static readonly string[] NewLineTokens = { "\r\n", "\n", "\r" };

        public static IReadOnlyList<string> ParseLibraryFoldersVdf(string content, IList<string> warnings = null)
        {
            var results = new List<string>();
            if (string.IsNullOrWhiteSpace(content)) return results;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lines = content.Split(NewLineTokens, StringSplitOptions.None);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line == "{" || line == "}" || line.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!TryParseKeyValueLine(line, out var key, out var value, out var hasValue, out var error))
                {
                    warnings?.Add($"libraryfolders.vdf line {i + 1}: {error}");
                    continue;
                }

                if (!hasValue || string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var isPathKey = string.Equals(key, "path", StringComparison.OrdinalIgnoreCase);
                var isLegacyNumericKey = !isPathKey && key.Length > 0 && key.All(c => c >= '0' && c <= '9');
                if ((!isPathKey && !isLegacyNumericKey) || (isLegacyNumericKey && !IsRootedPath(value)))
                {
                    continue;
                }

                if (!TryNormalizePath(value, out var normalized))
                {
                    warnings?.Add($"libraryfolders.vdf line {i + 1}: invalid path '{value}'");
                    continue;
                }

                if (seen.Add(normalized))
                {
                    results.Add(normalized);
                }
            }

            return results;
        }

        public static SteamDiscoveryResult DiscoverGameAndLibraries(string steamRootOverride = null)
        {
            var result = new SteamDiscoveryResult();
            var rawRoot = string.IsNullOrWhiteSpace(steamRootOverride)
                ? ReadSteamRootFromRegistry(result.Warnings)
                : steamRootOverride;

            if (!string.IsNullOrWhiteSpace(rawRoot))
            {
                AddLibrariesFromRoot(rawRoot, result);
            }

            foreach (var lib in result.SteamLibraries)
            {
                var candidateGameDir = Path.Combine(lib, "steamapps", "common", "Survival Log");
                if (File.Exists(Path.Combine(candidateGameDir, GameExeName)))
                {
                    result.DetectedGameDir = candidateGameDir;
                    result.IsValid = true;
                    return result;
                }
            }

            result.DetectedGameDir = DefaultFallbackGameDir;
            result.IsValid = false;
            return result;
        }

        public static IReadOnlyList<string> CollectWorkshopAppDirs(
            string gameDir,
            IEnumerable<string> steamLibraries,
            string appId)
        {
            var results = new List<string>();
            if (string.IsNullOrWhiteSpace(appId)) return results;

            var trimmedAppId = appId.Trim();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var lib in steamLibraries ?? Enumerable.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(lib))
                {
                    TryAddExistingDir(Path.Combine(lib, "steamapps", "workshop", "content", trimmedAppId), seen, results);
                }
            }

            if (!string.IsNullOrWhiteSpace(gameDir))
            {
                TryAddExistingDir(Path.Combine(gameDir, "..", "..", "workshop", "content", trimmedAppId), seen, results);
            }

            return results;
        }

        internal static bool TryNormalizePath(string rawPath, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(rawPath)) return false;

            try
            {
                var full = Path.GetFullPath(rawPath.Trim().Replace('/', '\\'));
                var root = Path.GetPathRoot(full);
                normalized = !string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
                    ? full
                    : full.TrimEnd('\\', '/');
                return !string.IsNullOrWhiteSpace(normalized);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return false;
            }
        }

        private static void AddLibrariesFromRoot(string rawRoot, SteamDiscoveryResult result)
        {
            if (!TryNormalizePath(rawRoot, out var normalizedRoot))
            {
                result.Warnings.Add($"Invalid Steam root path '{rawRoot}'.");
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalizedRoot };
            result.SteamLibraries.Add(normalizedRoot);

            var vdfPath = Path.Combine(normalizedRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
            {
                return;
            }

            try
            {
                var content = File.ReadAllText(vdfPath, Encoding.UTF8);
                foreach (var lib in ParseLibraryFoldersVdf(content, result.Warnings))
                {
                    if (seen.Add(lib))
                    {
                        result.SteamLibraries.Add(lib);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                result.Warnings.Add($"Failed to read '{vdfPath}': {ex.Message}");
            }
        }

        private static void TryAddExistingDir(string candidate, HashSet<string> seen, List<string> results)
        {
            if (TryNormalizePath(candidate, out var normalized) && seen.Add(normalized) && Directory.Exists(normalized))
            {
                results.Add(normalized);
            }
        }

        private static string ReadSteamRootFromRegistry(IList<string> warnings)
        {
            var path = TryReadRegistryString(HkcuSteamKey, "SteamPath", warnings);
            return !string.IsNullOrWhiteSpace(path)
                ? path
                : TryReadRegistryString(HklmSteamKey, "InstallPath", warnings);
        }

        private static string TryReadRegistryString(string keyName, string valueName, IList<string> warnings)
        {
            try
            {
                return Registry.GetValue(keyName, valueName, null) as string;
            }
            catch (Exception ex) when (ex is SecurityException || ex is UnauthorizedAccessException || ex is IOException)
            {
                warnings?.Add($"Failed to read registry '{keyName}\\{valueName}': {ex.Message}");
                return null;
            }
        }

        private static bool TryParseKeyValueLine(
            string line, out string key, out string value, out bool hasValue, out string error)
        {
            key = null;
            value = null;
            hasValue = false;
            var index = 0;

            if (!TryReadQuotedToken(line, ref index, out key, out error)) return false;
            SkipWhitespace(line, ref index);
            if (index >= line.Length || IsCommentStart(line, index)) return true;
            if (!TryReadQuotedToken(line, ref index, out value, out error)) return false;

            hasValue = true;
            SkipWhitespace(line, ref index);
            if (index < line.Length && !IsCommentStart(line, index))
            {
                error = "unexpected trailing characters after quoted value";
                return false;
            }

            return true;
        }

        private static bool TryReadQuotedToken(string line, ref int index, out string token, out string error)
        {
            token = null;
            error = null;
            if (index >= line.Length || line[index] != '"')
            {
                error = "expected opening quote";
                return false;
            }

            index++;
            var sb = new StringBuilder();
            while (index < line.Length)
            {
                var ch = line[index++];
                if (ch == '"')
                {
                    token = sb.ToString();
                    return true;
                }

                if (ch == '\\')
                {
                    if (index >= line.Length)
                    {
                        error = "truncated escape sequence";
                        return false;
                    }

                    var next = line[index++];
                    if (next != '\\' && next != '"') sb.Append('\\');
                    sb.Append(next);
                    continue;
                }

                sb.Append(ch);
            }

            error = "unterminated quoted string";
            return false;
        }

        private static void SkipWhitespace(string line, ref int index)
        {
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
        }

        private static bool IsCommentStart(string line, int index) =>
            index + 1 < line.Length && line[index] == '/' && line[index + 1] == '/';

        private static bool IsRootedPath(string value)
        {
            try { return Path.IsPathRooted(value.Trim().Replace('/', '\\')); }
            catch (ArgumentException) { return false; }
        }
    }
}
