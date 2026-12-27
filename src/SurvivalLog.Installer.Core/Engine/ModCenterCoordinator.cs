using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SurvivalLog.Installer.Core.Engine
{
    public static class ModCenterCoordinator
    {
        public const string ModCenterCfgRelPath = @"BepInEx\config\com.local.survivallog.modcenter.cfg";
        public const string PendingJsonRelPath = @"BepInEx\ModCenter\pending.json";

        private const string DisabledTpSection = "[DisabledTp]";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static bool ClearDisabledMarker(string gameDir, string dllName)
        {
            if (string.IsNullOrWhiteSpace(gameDir) || string.IsNullOrWhiteSpace(dllName))
            {
                return false;
            }

            var cfgPath = Path.Combine(gameDir, ModCenterCfgRelPath);
            if (!File.Exists(cfgPath))
            {
                return false;
            }

            var normalizedDll = dllName.Trim();
            var raw = File.ReadAllText(cfgPath, Encoding.UTF8);
            var newLine = DetectNewLine(raw);
            var output = new List<string>();
            var inSection = false;
            var changed = false;

            using (var reader = new StringReader(raw))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']')
                    {
                        inSection = string.Equals(trimmed, DisabledTpSection, StringComparison.OrdinalIgnoreCase);
                        output.Add(line);
                        continue;
                    }

                    if (inSection && IsDisabledMarkerForTarget(trimmed, normalizedDll))
                    {
                        output.Add($"{normalizedDll} = false");
                        changed = true;
                        continue;
                    }

                    output.Add(line);
                }
            }

            if (!changed)
            {
                return false;
            }

            WriteUtf8NoBomAtomic(cfgPath, string.Join(newLine, output) + newLine);
            return true;
        }

        public static int RemoveConflictingPendingOps(string gameDir, string dllName, IList<string> warnings = null)
        {
            if (string.IsNullOrWhiteSpace(gameDir) || string.IsNullOrWhiteSpace(dllName))
            {
                return 0;
            }

            var pendingPath = Path.Combine(gameDir, PendingJsonRelPath);
            if (!File.Exists(pendingPath))
            {
                return 0;
            }

            JObject root;
            try
            {
                var raw = File.ReadAllText(pendingPath, Encoding.UTF8);
                JToken token;
                using (var stringReader = new StringReader(raw))
                using (var jsonReader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None })
                {
                    token = JToken.Load(jsonReader);
                    while (jsonReader.Read())
                    {
                        if (jsonReader.TokenType != JsonToken.Comment)
                        {
                            throw new JsonReaderException("Unexpected trailing content.");
                        }
                    }
                }

                root = token as JObject;
                if (root == null)
                {
                    warnings?.Add($"pending.json 根节点不是 JSON 对象，已跳过清理：{pendingPath}");
                    return 0;
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                warnings?.Add($"pending.json 解析失败，已跳过清理：{ex.Message}");
                return 0;
            }

            if (!(root["ops"] is JArray ops))
            {
                return 0;
            }

            var targetBase = "plugins/" + dllName.Trim();
            var targetDisabled = targetBase + ".disabled";
            var removed = 0;

            for (var i = ops.Count - 1; i >= 0; i--)
            {
                if (!(ops[i] is JObject opObj))
                {
                    continue;
                }

                var targetToken = opObj["target"];
                if (targetToken == null || targetToken.Type != JTokenType.String)
                {
                    continue;
                }

                var rawTarget = targetToken.Value<string>();
                if (string.IsNullOrWhiteSpace(rawTarget))
                {
                    continue;
                }

                var normalizedTarget = rawTarget.Trim().Replace('\\', '/');
                if (string.Equals(normalizedTarget, targetBase, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalizedTarget, targetDisabled, StringComparison.OrdinalIgnoreCase))
                {
                    ops.RemoveAt(i);
                    removed++;
                }
            }

            if (removed == 0)
            {
                return 0;
            }

            WriteUtf8NoBomAtomic(pendingPath, root.ToString(Formatting.Indented));
            return removed;
        }

        private static bool IsDisabledMarkerForTarget(string trimmed, string normalizedDll)
        {
            if (trimmed.Length == 0 ||
                trimmed.StartsWith("#", StringComparison.Ordinal) ||
                trimmed.StartsWith(";", StringComparison.Ordinal))
            {
                return false;
            }

            var eqIndex = trimmed.IndexOf('=');
            if (eqIndex <= 0)
            {
                return false;
            }

            var key = trimmed.Substring(0, eqIndex).Trim();
            var value = trimmed.Substring(eqIndex + 1).Trim();
            return string.Equals(key, normalizedDll, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string DetectNewLine(string raw)
        {
            if (raw.Contains("\r\n"))
            {
                return "\r\n";
            }

            if (raw.Contains("\n"))
            {
                return "\n";
            }

            return Environment.NewLine;
        }

        private static void WriteUtf8NoBomAtomic(string path, string content)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmpPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmpPath, content, Utf8NoBom);
                if (File.Exists(path))
                {
                    File.Replace(tmpPath, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tmpPath, path);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch
                {
                }
            }
        }
    }
}
