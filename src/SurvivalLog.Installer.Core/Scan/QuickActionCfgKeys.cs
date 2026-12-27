using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SurvivalLog.Installer.Core.Scan
{
    public static class QuickActionCfgKeys
    {
        public const string CfgRelativePath = @"BepInEx\config\com.local.survivallog.quickaction.cfg";
        public const string SectionHeader = "[分类修改]";

        public static readonly IReadOnlyList<(string SubId, string CfgKey)> Entries = new (string SubId, string CfgKey)[]
        {
            ("qa_item", "物品使用Ms"),
            ("qa_furn", "家具功能Ms"),
            ("qa_maint", "房屋维护Ms"),
            ("qa_misc", "杂项交互Ms"),
            ("qa_fun", "娱乐锻炼Ms")
        };

        private static readonly Dictionary<string, string> KeyToSubId = BuildKeyMap();

        public static Dictionary<string, int> ParseFiveKeys(string cfgPath)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath))
            {
                return result;
            }

            var lines = File.ReadAllLines(cfgPath, Encoding.UTF8);
            var inSection = false;
            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal) || trimmed.StartsWith(";", StringComparison.Ordinal))
                {
                    continue;
                }

                if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']')
                {
                    inSection = string.Equals(trimmed, SectionHeader, StringComparison.Ordinal);
                    continue;
                }

                if (!inSection)
                {
                    continue;
                }

                var eqIndex = trimmed.IndexOf('=');
                if (eqIndex <= 0)
                {
                    continue;
                }

                var key = trimmed.Substring(0, eqIndex).Trim();
                if (!KeyToSubId.TryGetValue(key, out var subId) || result.ContainsKey(subId))
                {
                    continue;
                }

                var rawValue = trimmed.Substring(eqIndex + 1).Trim();
                if (int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
                {
                    result[subId] = ms;
                }
            }

            return result;
        }

        private static Dictionary<string, string> BuildKeyMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Entries)
            {
                map[entry.CfgKey] = entry.SubId;
            }

            return map;
        }
    }
}
