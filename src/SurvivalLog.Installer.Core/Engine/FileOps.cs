using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SurvivalLog.Installer.Core.Steam;

namespace SurvivalLog.Installer.Core.Engine
{
    internal static class FileOps
    {
        internal static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static bool EnsureWritableGameDir(string gameDir, bool skipProcessCheck, out string errorMessage)
        {
            if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            {
                errorMessage = $"目标游戏目录不存在：{gameDir}";
                return false;
            }

            var probePath = Path.Combine(gameDir, ".sl_write_probe_" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fs = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.WriteByte(0);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is SecurityException)
            {
                errorMessage = $"目标游戏目录没有写入权限，请检查目录权限或以管理员身份运行：{ex.Message}";
                return false;
            }
            finally
            {
                BestEffortDeleteFile(probePath);
            }

            if (!skipProcessCheck && ProcessGuard.IsGameRunningAt(gameDir))
            {
                errorMessage = "检测到《生存日志》正在运行，请先退出游戏后再继续操作。";
                return false;
            }

            errorMessage = null;
            return true;
        }

        public static bool WriteStreamAtomic(string destPath, Stream source, bool onlyIfDoesntExist, out bool skipped)
        {
            if (onlyIfDoesntExist && File.Exists(destPath))
            {
                skipped = true;
                return false;
            }

            var parentDir = Path.GetDirectoryName(Path.GetFullPath(destPath));
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var tmpPath = destPath + ".sltmp";
            try
            {
                ClearReadOnly(tmpPath);
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    source.CopyTo(fs);
                }

                if (File.Exists(destPath))
                {
                    if (onlyIfDoesntExist)
                    {
                        skipped = true;
                        return false;
                    }

                    ClearReadOnly(destPath);
                    File.Replace(tmpPath, destPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tmpPath, destPath);
                }

                skipped = false;
                return true;
            }
            finally
            {
                BestEffortDeleteFile(tmpPath);
            }
        }

        public static void WriteUtf8NoBomAtomic(string destPath, string content)
        {
            var bytes = Utf8NoBom.GetBytes(content ?? string.Empty);
            using (var ms = new MemoryStream(bytes, writable: false))
            {
                WriteStreamAtomic(destPath, ms, onlyIfDoesntExist: false, out _);
            }
        }

        public static bool IsCfgPath(string path)
        {
            return !string.IsNullOrWhiteSpace(path) &&
                   path.Trim().EndsWith(".cfg", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsBepInExConfigCfg(string normalizedRelativePath)
        {
            return normalizedRelativePath.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase) &&
                   normalizedRelativePath.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsPathUnderDirectory(string parentDir, string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(parentDir) || string.IsNullOrWhiteSpace(candidatePath))
            {
                return false;
            }

            var parentFull = Path.GetFullPath(parentDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var candidateFull = Path.GetFullPath(candidatePath);
            return candidateFull.Length > parentFull.Length &&
                   candidateFull.StartsWith(parentFull, StringComparison.OrdinalIgnoreCase);
        }

        public static void ClearReadOnly(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return;
            }

            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
        }

        public static bool DeleteFileIfExists(string path, bool forbidCfg)
        {
            if (string.IsNullOrWhiteSpace(path) || (forbidCfg && IsCfgPath(path)) || !File.Exists(path))
            {
                return false;
            }

            ClearReadOnly(path);
            File.Delete(path);
            return true;
        }

        public static void BestEffortDeleteFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return;
            }

            try
            {
                ClearReadOnly(path);
                File.Delete(path);
            }
            catch
            {
            }
        }

        public static void BestEffortDeleteDirectory(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
            {
                return;
            }

            try
            {
                TryDeleteDirectory(dirPath);
            }
            catch
            {
            }
        }

        public static bool TryDeleteDirectory(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
            {
                return false;
            }

            foreach (var file in Directory.GetFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                ClearReadOnly(file);
            }

            foreach (var subDir in Directory.GetDirectories(dirPath, "*", SearchOption.AllDirectories))
            {
                var attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(subDir, attrs & ~FileAttributes.ReadOnly);
                }
            }

            var rootAttrs = File.GetAttributes(dirPath);
            if ((rootAttrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(dirPath, rootAttrs & ~FileAttributes.ReadOnly);
            }

            Directory.Delete(dirPath, recursive: true);
            return true;
        }

        public static bool TryDeleteDirectoryIfEmpty(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
            {
                return false;
            }

            if (Directory.EnumerateFileSystemEntries(dirPath).Any())
            {
                return false;
            }

            Directory.Delete(dirPath, recursive: false);
            return true;
        }

        public static string ReadOfficialModId(string modDir)
        {
            var modJsonPath = Path.Combine(modDir, "mod.json");
            if (!File.Exists(modJsonPath))
            {
                return null;
            }

            try
            {
                var obj = JObject.Parse(File.ReadAllText(modJsonPath, Encoding.UTF8));
                var token = obj["id"];
                return token != null && token.Type == JTokenType.String ? token.Value<string>()?.Trim() : null;
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
