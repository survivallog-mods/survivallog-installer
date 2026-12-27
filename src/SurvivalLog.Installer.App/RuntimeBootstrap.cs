using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SurvivalLog.Installer.App
{
    internal static class RuntimeBootstrap
    {
        private const string ManagedPrefix = "Embed.Managed.";
        private const string NativeLoaderResource = "Embed.Native.WebView2Loader.dll";

        private static readonly object SyncRoot = new object();
        private static readonly Dictionary<string, Assembly> LoadedAssemblies =
            new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        private static bool _installed;
        private static bool _nativeLoaded;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpLibFileName);

        public static void Install()
        {
            lock (SyncRoot)
            {
                if (_installed)
                {
                    return;
                }

                AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAssembly;
                _installed = true;
            }
        }

        public static void EnsureNativeWebView2Loader()
        {
            lock (SyncRoot)
            {
                if (_nativeLoaded)
                {
                    return;
                }

                var bytes = ReadEmbeddedBytes(NativeLoaderResource);
                if (bytes == null)
                {
                    throw new InvalidOperationException("Missing embedded resource: " + NativeLoaderResource);
                }

                var hashPrefix = ComputeSha256Prefix16(bytes);
                var baseDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SurvivalLogInstaller",
                    "runtime",
                    hashPrefix);
                var loaderPath = Path.Combine(baseDir, "WebView2Loader.dll");

                EnsureFileMaterialized(loaderPath, bytes);

                var handle = LoadLibrary(loaderPath);
                if (handle == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to load WebView2Loader.dll from " + loaderPath);
                }

                _nativeLoaded = true;
            }
        }

        private static Assembly ResolveEmbeddedAssembly(object sender, ResolveEventArgs args)
        {
            var simpleName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(simpleName))
            {
                return null;
            }

            lock (SyncRoot)
            {
                if (LoadedAssemblies.TryGetValue(simpleName, out var cached))
                {
                    return cached;
                }

                var bytes = ReadEmbeddedBytes(ManagedPrefix + simpleName + ".dll");
                if (bytes == null)
                {
                    return null;
                }

                var assembly = Assembly.Load(bytes);
                LoadedAssemblies[simpleName] = assembly;
                return assembly;
            }
        }

        private static byte[] ReadEmbeddedBytes(string resourceName)
        {
            using (var stream = typeof(RuntimeBootstrap).Assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    return null;
                }

                using (var copy = new MemoryStream())
                {
                    stream.CopyTo(copy);
                    return copy.ToArray();
                }
            }
        }

        private static string ComputeSha256Prefix16(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(data);
                var chars = new char[16];
                const string Hex = "0123456789abcdef";
                for (var i = 0; i < 8; i++)
                {
                    var b = hash[i];
                    chars[i * 2] = Hex[b >> 4];
                    chars[i * 2 + 1] = Hex[b & 0x0F];
                }

                return new string(chars);
            }
        }

        private static void EnsureFileMaterialized(string targetPath, byte[] bytes)
        {
            if (HasExpectedLength(targetPath, bytes.Length))
            {
                return;
            }

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmpPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tmpPath, bytes);
                try
                {
                    if (File.Exists(targetPath))
                    {
                        try
                        {
                            File.SetAttributes(targetPath, FileAttributes.Normal);
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                        }

                        File.Replace(tmpPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    }
                    else
                    {
                        File.Move(tmpPath, targetPath);
                    }
                }
                catch (FileNotFoundException) when (!File.Exists(targetPath))
                {
                    File.Move(tmpPath, targetPath);
                }
                catch (IOException) when (HasExpectedLength(targetPath, bytes.Length))
                {
                    // Another instance materialized the same content-addressed file concurrently.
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

        private static bool HasExpectedLength(string path, int expectedLength)
        {
            try
            {
                return File.Exists(path) && new FileInfo(path).Length == expectedLength;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }
}
