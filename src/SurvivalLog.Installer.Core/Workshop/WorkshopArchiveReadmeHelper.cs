using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;

namespace SurvivalLog.Installer.Core.Workshop
{
    internal static class WorkshopArchiveReadmeHelper
    {
        private const int MaxReadmeChars = 16384;
        private const int MaxReadmeBytes = 1024 * 1024;
        private const string ReadmeTruncatedSuffix = "\n…（说明内容过长，已截断）";

        private static readonly string[] ExactCandidateNames = { "说明.txt", "README.txt", "README.md" };

        public static T PickBestReadme<T>(List<T> items, Func<T, string> getName) where T : class
        {
            foreach (var exact in ExactCandidateNames)
            {
                var hit = items.FirstOrDefault(x => string.Equals(getName(x), exact, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }

            return items.FirstOrDefault(x => IsFlexibleReadmeName(getName(x), preferInstall: true))
                ?? items.FirstOrDefault(x => IsFlexibleReadmeName(getName(x), preferInstall: false));
        }

        public static bool TryDecodeReadme(Func<Stream> open, string label, IList<string> warnings, out string text)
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
            catch (Exception ex) when (IsReadableError(ex))
            {
                warnings.Add($"Failed to read readme '{label}': {ex.Message}");
                return false;
            }
        }

        private static bool IsFlexibleReadmeName(string fileName, bool preferInstall)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            var isText = fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
            if (!isText) return false;
            if (preferInstall)
            {
                return fileName.StartsWith("readme", StringComparison.OrdinalIgnoreCase)
                    || fileName.IndexOf("安装说明", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            return fileName.IndexOf("说明", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string DecodeReadmeText(byte[] bytes)
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                try { text = Encoding.GetEncoding(936).GetString(bytes); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
                {
                    text = Encoding.Default.GetString(bytes);
                }
            }

            text = text.TrimStart('\uFEFF').Trim();
            return text.Length > MaxReadmeChars ? text.Substring(0, MaxReadmeChars) + ReadmeTruncatedSuffix : text;
        }

        private static bool IsReadableError(Exception ex) =>
            ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is SecurityException;
    }
}
