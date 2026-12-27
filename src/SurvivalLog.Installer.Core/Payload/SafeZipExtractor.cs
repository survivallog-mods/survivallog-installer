using System;
using System.Collections.Generic;
using System.IO;

namespace SurvivalLog.Installer.Core.Payload
{
    public static class SafeZipExtractor
    {
        public static string ResolveSafeDestPath(string destRoot, string entryRelativePath)
        {
            if (string.IsNullOrWhiteSpace(destRoot))
            {
                throw new ArgumentException("Destination root path is empty.", nameof(destRoot));
            }

            var normalizedRelative = NormalizeRelativePath(entryRelativePath);
            var rootFull = Path.GetFullPath(destRoot);
            var rootWithSep = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                              + Path.DirectorySeparatorChar;

            var combined = Path.Combine(rootFull, normalizedRelative.Replace('/', Path.DirectorySeparatorChar));
            var fullDest = Path.GetFullPath(combined);

            if (!fullDest.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Entry path escapes destination root: '{entryRelativePath}'.");
            }

            return fullDest;
        }

        internal static string NormalizeRelativePath(string entryRelativePath)
        {
            if (string.IsNullOrWhiteSpace(entryRelativePath))
            {
                throw new InvalidDataException("Entry path is empty.");
            }

            if (entryRelativePath.IndexOf('\0') >= 0)
            {
                throw new InvalidDataException($"Entry path contains null character: '{entryRelativePath}'.");
            }

            if (entryRelativePath.IndexOf(':') >= 0)
            {
                throw new InvalidDataException($"Entry path must not contain a drive prefix or colon: '{entryRelativePath}'.");
            }

            if (entryRelativePath.StartsWith("/", StringComparison.Ordinal) ||
                entryRelativePath.StartsWith("\\", StringComparison.Ordinal) ||
                Path.IsPathRooted(entryRelativePath))
            {
                throw new InvalidDataException($"Entry path must be relative: '{entryRelativePath}'.");
            }

            var rawSegments = entryRelativePath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            var cleanSegments = new List<string>(rawSegments.Length);
            foreach (var segment in rawSegments)
            {
                if (segment == "..")
                {
                    throw new InvalidDataException($"Entry path contains parent traversal: '{entryRelativePath}'.");
                }

                if (segment == ".")
                {
                    continue;
                }

                cleanSegments.Add(segment);
            }

            if (cleanSegments.Count == 0)
            {
                throw new InvalidDataException($"Entry path does not resolve to a relative file: '{entryRelativePath}'.");
            }

            return string.Join("/", cleanSegments);
        }
    }
}
