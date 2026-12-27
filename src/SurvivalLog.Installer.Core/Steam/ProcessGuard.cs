using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SurvivalLog.Installer.Core.Steam
{
    public static class ProcessGuard
    {
        private const string GameProcessName = "SurvivalLog";
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int MaxPathBufferSize = 4096;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(
            IntPtr hProcess,
            int dwFlags,
            StringBuilder lpExeName,
            ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static bool IsGameRunningAt(string gameDir, Func<IEnumerable<string>> runningProcessPathsProvider = null)
        {
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                return false;
            }

            if (!SteamLocator.TryNormalizePath(gameDir, out var normalizedGameDir))
            {
                return false;
            }

            var targetPrefix = normalizedGameDir.TrimEnd('\\', '/') + "\\";
            var provider = runningProcessPathsProvider ?? EnumerateRunningGameProcessPaths;
            var paths = provider();
            if (paths == null)
            {
                return false;
            }

            foreach (var rawPath in paths)
            {
                if (!SteamLocator.TryNormalizePath(rawPath, out var normalizedProcessPath))
                {
                    continue;
                }

                if (normalizedProcessPath.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static IEnumerable<string> EnumerateRunningGameProcessPaths()
        {
            var results = new List<string>();
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(GameProcessName);
            }
            catch (InvalidOperationException)
            {
                return results;
            }

            foreach (var process in processes)
            {
                using (process)
                {
                    var fullPath = TryQueryProcessImagePath(process);
                    if (!string.IsNullOrWhiteSpace(fullPath))
                    {
                        results.Add(fullPath);
                    }
                }
            }

            return results;
        }

        private static string TryQueryProcessImagePath(Process process)
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
                if (handle == IntPtr.Zero)
                {
                    return null;
                }

                var size = MaxPathBufferSize;
                var buffer = new StringBuilder(size);
                return QueryFullProcessImageName(handle, 0, buffer, ref size) && size > 0
                    ? buffer.ToString(0, size)
                    : null;
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is NotSupportedException)
            {
                return null;
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                }
            }
        }
    }
}
