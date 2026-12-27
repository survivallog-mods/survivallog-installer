using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Steam;

namespace SurvivalLog.Installer.Core.Scan
{
    public static class LocalScanner
    {
        public const string BaseVersionMarkerRelPath = @"BepInEx\.sl_base_version";

        private static readonly string[] BaseRequiredFiles =
        {
            "winhttp.dll",
            "doorstop_config.ini",
            @"dotnet\coreclr.dll",
            @"BepInEx\core\BepInEx.Core.dll"
        };

        private const string UnityLibsRelDir = @"BepInEx\unity-libs\";

        public static LocalScanResult Scan(
            string gameDir,
            CatalogDocument catalog,
            IEnumerable<string> steamLibraries,
            Func<string, bool> isRunningOverride = null)
        {
            if (catalog == null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            var result = ScanBaseOnly(gameDir, isRunningOverride);
            foreach (var entry in QuickActionCfgKeys.Entries)
            {
                result.QuickActionSubStates[entry.SubId] = true;
            }

            if (!string.IsNullOrWhiteSpace(result.GameDir) && Directory.Exists(result.GameDir))
            {
                ScanBepInExPlugins(result.GameDir, catalog, result);
                ScanQuickActionCfg(result.GameDir, result);
                ScanLocalOfficialMods(result.GameDir, catalog, result);
            }

            ScanWorkshopOfficialMods(result.GameDir, catalog, steamLibraries, result);
            return result;
        }

        public static LocalScanResult ScanBaseOnly(string gameDir, Func<string, bool> isRunningOverride = null)
        {
            var normalizedGameDir = SteamLocator.TryNormalizePath(gameDir, out var norm)
                ? norm
                : gameDir ?? string.Empty;

            var result = new LocalScanResult
            {
                GameDir = normalizedGameDir,
                ValidGameDir = !string.IsNullOrWhiteSpace(normalizedGameDir)
                    && Directory.Exists(normalizedGameDir)
                    && File.Exists(Path.Combine(normalizedGameDir, SteamLocator.GameExeName)),
                GameRunning = isRunningOverride != null
                    ? isRunningOverride(normalizedGameDir)
                    : ProcessGuard.IsGameRunningAt(normalizedGameDir)
            };

            if (!string.IsNullOrWhiteSpace(normalizedGameDir) && Directory.Exists(normalizedGameDir))
            {
                ScanBase(normalizedGameDir, result);
            }

            return result;
        }

        private static void ScanBase(string gameDir, LocalScanResult result)
        {
            var missing = new List<string>();
            var presentCount = 0;

            foreach (var relFile in BaseRequiredFiles)
            {
                if (File.Exists(Path.Combine(gameDir, relFile)))
                {
                    presentCount++;
                }
                else
                {
                    missing.Add(relFile);
                }
            }

            if (HasUnityLibsPayload(Path.Combine(gameDir, "BepInEx", "unity-libs"), result.ScanWarnings))
            {
                presentCount++;
            }
            else
            {
                missing.Add(UnityLibsRelDir);
            }

            if (presentCount == 5)
            {
                result.BaseState = BaseInstallState.Installed;
                result.BaseVersion = ReadBaseVersionMarker(gameDir, result.ScanWarnings);
                return;
            }

            if (presentCount > 0)
            {
                result.BaseState = BaseInstallState.Broken;
                result.BaseMissingParts = missing;
                return;
            }

            result.BaseState = BaseInstallState.NotInstalled;
        }

        private static bool HasUnityLibsPayload(string unityLibsDir, IList<string> warnings)
        {
            if (!Directory.Exists(unityLibsDir))
            {
                return false;
            }

            try
            {
                return Directory.EnumerateFiles(unityLibsDir, "*", SearchOption.TopDirectoryOnly)
                    .Any(path =>
                        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (IsIoAccessException(ex))
            {
                warnings.Add($"Failed to inspect '{unityLibsDir}': {ex.Message}");
                return false;
            }
        }

        private static string ReadBaseVersionMarker(string gameDir, IList<string> warnings)
        {
            var markerPath = Path.Combine(gameDir, BaseVersionMarkerRelPath);
            if (!File.Exists(markerPath))
            {
                return "legacy";
            }

            try
            {
                var content = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
                return content.Length > 0 ? content : "legacy";
            }
            catch (Exception ex) when (IsIoAccessException(ex))
            {
                warnings.Add($"Failed to read '{markerPath}': {ex.Message}");
                return "legacy";
            }
        }

        private static void ScanBepInExPlugins(string gameDir, CatalogDocument catalog, LocalScanResult result)
        {
            var pluginsDir = Path.Combine(gameDir, "BepInEx", "plugins");
            if (!Directory.Exists(pluginsDir) || catalog.Items == null)
            {
                return;
            }

            foreach (var item in catalog.Items)
            {
                if (item == null
                    || !string.Equals(item.Format, "bepinex", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(item.DllName))
                {
                    continue;
                }

                var enabledPath = Path.Combine(pluginsDir, item.DllName);
                var disabledPath = enabledPath + ".disabled";
                string actualPath;
                bool isDisabled;

                if (File.Exists(enabledPath))
                {
                    actualPath = enabledPath;
                    isDisabled = false;
                }
                else if (File.Exists(disabledPath))
                {
                    actualPath = disabledPath;
                    isDisabled = true;
                }
                else
                {
                    continue;
                }

                result.InstalledMods[item.Id] = new InstalledModInfo
                {
                    ItemId = item.Id,
                    Version = ReadDllVersion(actualPath, result.ScanWarnings),
                    IsDisabled = isDisabled,
                    ActualPath = actualPath
                };
            }
        }

        private static string ReadDllVersion(string dllPath, IList<string> warnings)
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(dllPath);
                var productVer = SemVer.Normalize(vi.ProductVersion);
                if (!string.IsNullOrEmpty(productVer))
                {
                    return productVer;
                }

                var fileVer = SemVer.Normalize(vi.FileVersion);
                return !string.IsNullOrEmpty(fileVer) ? fileVer : "unknown";
            }
            catch (Exception ex) when (IsIoAccessException(ex))
            {
                warnings.Add($"Failed to read version info from '{dllPath}': {ex.Message}");
                return "unknown";
            }
        }

        private static void ScanQuickActionCfg(string gameDir, LocalScanResult result)
        {
            var cfgPath = Path.Combine(gameDir, QuickActionCfgKeys.CfgRelativePath);
            if (!File.Exists(cfgPath))
            {
                return;
            }

            result.HasQuickActionCfg = true;
            try
            {
                var parsed = QuickActionCfgKeys.ParseFiveKeys(cfgPath);
                foreach (var kv in parsed)
                {
                    result.QuickActionSubStates[kv.Key] = kv.Value > 0;
                }
            }
            catch (Exception ex) when (IsIoAccessException(ex))
            {
                result.ScanWarnings.Add($"Failed to read '{cfgPath}': {ex.Message}");
            }
        }

        private static void ScanLocalOfficialMods(string gameDir, CatalogDocument catalog, LocalScanResult result)
        {
            var modsDir = Path.Combine(gameDir, "Mods");
            if (!Directory.Exists(modsDir) || catalog.Items == null)
            {
                return;
            }

            var officialById = new Dictionary<string, CatalogItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in catalog.Items)
            {
                if (item != null
                    && string.Equals(item.Format, "official", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(item.OfficialId))
                {
                    officialById[item.OfficialId] = item;
                }
            }

            if (officialById.Count == 0)
            {
                return;
            }

            foreach (var dir in EnumerateDirectoriesSafe(modsDir, result.ScanWarnings))
            {
                var folderName = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(folderName)
                    || folderName.StartsWith("_", StringComparison.Ordinal)
                    || folderName.StartsWith(".", StringComparison.Ordinal))
                {
                    continue;
                }

                var modJsonPath = Path.Combine(dir, "mod.json");
                if (!File.Exists(modJsonPath))
                {
                    continue;
                }

                if (!TryReadModManifest(modJsonPath, result.ScanWarnings, out var officialId, out var version))
                {
                    continue;
                }

                if (!officialById.TryGetValue(officialId, out var catalogItem))
                {
                    continue;
                }

                if (result.InstalledMods.ContainsKey(catalogItem.Id))
                {
                    result.ScanWarnings.Add($"Duplicate local official mod '{officialId}' at '{dir}' ignored.");
                    continue;
                }

                result.InstalledMods[catalogItem.Id] = new InstalledModInfo
                {
                    ItemId = catalogItem.Id,
                    Version = version,
                    IsDisabled = false,
                    ActualPath = dir
                };
            }
        }

        private static void ScanWorkshopOfficialMods(
            string gameDir,
            CatalogDocument catalog,
            IEnumerable<string> steamLibraries,
            LocalScanResult result)
        {
            var appDirs = SteamLocator.CollectWorkshopAppDirs(gameDir, steamLibraries, catalog.GameAppId);
            foreach (var appDir in appDirs)
            {
                foreach (var itemDir in EnumerateDirectoriesSafe(appDir, result.ScanWarnings))
                {
                    var modJsonPath = Path.Combine(itemDir, "mod.json");
                    if (!File.Exists(modJsonPath))
                    {
                        continue;
                    }

                    if (!TryReadModManifest(modJsonPath, result.ScanWarnings, out var officialId, out var version))
                    {
                        continue;
                    }

                    if (result.WorkshopOfficialMods.ContainsKey(officialId))
                    {
                        continue;
                    }

                    result.WorkshopOfficialMods[officialId] = new WorkshopOfficialInfo
                    {
                        OfficialId = officialId,
                        WorkshopItemId = Path.GetFileName(itemDir),
                        Version = version,
                        DirectoryPath = itemDir
                    };
                }
            }
        }

        internal static bool TryReadModManifest(
            string modJsonPath,
            IList<string> warnings,
            out string officialId,
            out string version)
        {
            officialId = null;
            version = "unknown";

            try
            {
                var content = File.ReadAllText(modJsonPath, Encoding.UTF8);
                var obj = JObject.Parse(content);
                var rawId = ReadJsonString(obj, "id");
                if (string.IsNullOrWhiteSpace(rawId))
                {
                    warnings.Add($"Manifest '{modJsonPath}' is missing 'id'.");
                    return false;
                }

                officialId = rawId.Trim();
                var rawVersion = ReadJsonString(obj, "version");
                version = string.IsNullOrWhiteSpace(rawVersion) ? "unknown" : rawVersion.Trim();
                return true;
            }
            catch (Exception ex) when (ex is JsonException || IsIoAccessException(ex))
            {
                warnings.Add($"Failed to parse '{modJsonPath}': {ex.Message}");
                return false;
            }
        }

        private static string ReadJsonString(JObject obj, string propertyName)
        {
            var token = obj[propertyName];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        private static IEnumerable<string> EnumerateDirectoriesSafe(string parentDir, IList<string> warnings)
        {
            try
            {
                return Directory.EnumerateDirectories(parentDir).ToList();
            }
            catch (Exception ex) when (IsIoAccessException(ex))
            {
                warnings.Add($"Failed to enumerate '{parentDir}': {ex.Message}");
                return Array.Empty<string>();
            }
        }

        private static bool IsIoAccessException(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException;
    }
}
