using System;
using System.Collections.Generic;
using System.Globalization;

namespace SurvivalLog.Installer.Core.Catalog
{
    public static class SemVer
    {
        public static string Normalize(string raw)
        {
            var parts = ParseParts(raw);
            if (parts.Count == 0)
            {
                return string.Empty;
            }

            while (parts.Count > 3 && parts[parts.Count - 1] == 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }

            while (parts.Count < 3)
            {
                parts.Add(0);
            }

            return string.Join(".", parts);
        }

        public static int Compare(string a, string b)
        {
            var pa = ParseParts(a);
            var pb = ParseParts(b);
            var maxLen = Math.Max(pa.Count, pb.Count);

            for (var i = 0; i < maxLen; i++)
            {
                var da = i < pa.Count ? pa[i] : 0;
                var db = i < pb.Count ? pb[i] : 0;
                if (da != db)
                {
                    return da > db ? 1 : -1;
                }
            }

            return 0;
        }

        private static List<int> ParseParts(string raw)
        {
            var result = new List<int>();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return result;
            }

            var s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1);
            }

            var cutIdx = s.IndexOfAny(new[] { '+', '-' });
            if (cutIdx >= 0)
            {
                s = s.Substring(0, cutIdx);
            }

            s = s.Trim();
            if (s.Length == 0)
            {
                return result;
            }

            var tokens = s.Split('.');
            foreach (var token in tokens)
            {
                if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var num))
                {
                    result.Clear();
                    return result;
                }

                result.Add(num);
            }

            return result;
        }
    }
}
