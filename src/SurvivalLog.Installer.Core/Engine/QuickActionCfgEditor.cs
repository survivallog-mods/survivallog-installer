using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SurvivalLog.Installer.Core.Scan;

namespace SurvivalLog.Installer.Core.Engine
{
    public static class QuickActionCfgEditor
    {
        private const string MigrationSectionHeader = "[迁移]";
        private const string DefaultsV21Key = "DefaultsV21";

        public static Dictionary<string, int> ReadFiveKeys(string cfgPath)
        {
            return QuickActionCfgKeys.ParseFiveKeys(cfgPath);
        }

        public static void ApplyFiveKeys(string cfgPath, IReadOnlyDictionary<string, bool> selectedSubs)
        {
            if (string.IsNullOrWhiteSpace(cfgPath))
            {
                throw new ArgumentException("QuickAction cfg path is empty.", nameof(cfgPath));
            }

            if (!File.Exists(cfgPath))
            {
                var minimal = new List<string>(QuickActionCfgKeys.Entries.Count + 7)
                {
                    QuickActionCfgKeys.SectionHeader
                };
                foreach (var entry in QuickActionCfgKeys.Entries)
                {
                    minimal.Add($"{entry.CfgKey} = {GetMsValue(entry.SubId, selectedSubs)}");
                }

                minimal.Add(string.Empty);
                minimal.Add("[其他]");
                minimal.Add("Overrides = ");
                minimal.Add(string.Empty);
                minimal.Add(MigrationSectionHeader);
                minimal.Add($"{DefaultsV21Key} = true");

                FileOps.WriteUtf8NoBomAtomic(cfgPath, string.Join(Environment.NewLine, minimal) + Environment.NewLine);
                return;
            }

            var raw = File.ReadAllText(cfgPath, Encoding.UTF8);
            var newLine = DetectNewLine(raw);
            var output = new List<string>();
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var inSection = false;
            var sawSection = false;
            var inMigration = false;
            var sawMigration = false;
            var wroteDefaultsV21 = false;

            using (var reader = new StringReader(raw))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var trimmed = line.Trim();
                    if (IsSectionHeader(trimmed))
                    {
                        if (inSection)
                        {
                            InsertMissingKeys(output, done, selectedSubs);
                            inSection = false;
                        }

                        if (inMigration)
                        {
                            if (!wroteDefaultsV21)
                            {
                                InsertLineAtSectionEnd(output, $"{DefaultsV21Key} = true");
                                wroteDefaultsV21 = true;
                            }

                            inMigration = false;
                        }

                        if (string.Equals(trimmed, QuickActionCfgKeys.SectionHeader, StringComparison.Ordinal))
                        {
                            inSection = true;
                            sawSection = true;
                        }
                        else if (string.Equals(trimmed, MigrationSectionHeader, StringComparison.Ordinal))
                        {
                            inMigration = true;
                            sawMigration = true;
                        }

                        output.Add(line);
                        continue;
                    }

                    if (inSection && TryReplaceCategoryKey(trimmed, done, selectedSubs, out var replacement))
                    {
                        output.Add(replacement);
                        continue;
                    }

                    if (inMigration && !wroteDefaultsV21 && TryReplaceDefaultsV21(trimmed, out var migrationReplacement))
                    {
                        output.Add(migrationReplacement);
                        wroteDefaultsV21 = true;
                        continue;
                    }

                    output.Add(line);
                }
            }

            if (inSection)
            {
                InsertMissingKeys(output, done, selectedSubs);
            }

            if (inMigration && !wroteDefaultsV21)
            {
                InsertLineAtSectionEnd(output, $"{DefaultsV21Key} = true");
            }

            if (!sawSection)
            {
                if (output.Count > 0 && output[output.Count - 1].Length > 0)
                {
                    output.Add(string.Empty);
                }

                output.Add(QuickActionCfgKeys.SectionHeader);
                foreach (var entry in QuickActionCfgKeys.Entries)
                {
                    output.Add($"{entry.CfgKey} = {GetMsValue(entry.SubId, selectedSubs)}");
                }
            }

            if (!sawMigration)
            {
                if (output.Count > 0 && output[output.Count - 1].Length > 0)
                {
                    output.Add(string.Empty);
                }

                output.Add(MigrationSectionHeader);
                output.Add($"{DefaultsV21Key} = true");
            }

            FileOps.WriteUtf8NoBomAtomic(cfgPath, string.Join(newLine, output) + newLine);
        }

        private static bool TryReplaceDefaultsV21(string trimmed, out string replacement)
        {
            replacement = null;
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
            if (string.Equals(key, DefaultsV21Key, StringComparison.OrdinalIgnoreCase))
            {
                replacement = $"{DefaultsV21Key} = true";
                return true;
            }

            return false;
        }

        private static void InsertLineAtSectionEnd(List<string> output, string line)
        {
            var insertAt = output.Count;
            while (insertAt > 0 && output[insertAt - 1].Trim().Length == 0)
            {
                insertAt--;
            }

            output.Insert(insertAt, line);
        }

        private static bool TryReplaceCategoryKey(
            string trimmed,
            HashSet<string> done,
            IReadOnlyDictionary<string, bool> selectedSubs,
            out string replacement)
        {
            replacement = null;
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
            foreach (var entry in QuickActionCfgKeys.Entries)
            {
                if (!done.Contains(entry.SubId) &&
                    string.Equals(key, entry.CfgKey, StringComparison.OrdinalIgnoreCase))
                {
                    replacement = $"{entry.CfgKey} = {GetMsValue(entry.SubId, selectedSubs)}";
                    done.Add(entry.SubId);
                    return true;
                }
            }

            return false;
        }

        private static void InsertMissingKeys(
            List<string> output,
            HashSet<string> done,
            IReadOnlyDictionary<string, bool> selectedSubs)
        {
            var insertAt = output.Count;
            while (insertAt > 0 && output[insertAt - 1].Trim().Length == 0)
            {
                insertAt--;
            }

            foreach (var entry in QuickActionCfgKeys.Entries)
            {
                if (done.Add(entry.SubId))
                {
                    output.Insert(insertAt++, $"{entry.CfgKey} = {GetMsValue(entry.SubId, selectedSubs)}");
                }
            }
        }

        private static int GetMsValue(string subId, IReadOnlyDictionary<string, bool> selectedSubs)
        {
            if (selectedSubs != null && selectedSubs.TryGetValue(subId, out var enabled))
            {
                return enabled ? 500 : 0;
            }

            return 500;
        }

        private static bool IsSectionHeader(string trimmed)
        {
            return trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']';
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
    }
}
