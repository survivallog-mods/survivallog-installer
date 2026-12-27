using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SurvivalLog.Installer.Core.Payload
{
    public interface IPayloadSource : IDisposable
    {
        string ReadCatalogJson();
        Stream OpenEntryStream(string payloadPath);
    }

    public static class PayloadSource
    {
        public const string TrailerMagic = "SLPK0001";
        public const int TrailerSize = 24;

        private static readonly byte[] TrailerMagicBytes = Encoding.ASCII.GetBytes(TrailerMagic);

        public static IPayloadSource OpenAuto(string exePath, string devPayloadDir = null)
        {
            if (!string.IsNullOrWhiteSpace(devPayloadDir))
            {
                return new DirectoryPayloadSource(devPayloadDir);
            }

            RequireNonEmpty(exePath, nameof(exePath), "Executable path is empty.");

            var fullExePath = Path.GetFullPath(exePath);
            var keepAlive = new FileStream(fullExePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (keepAlive.Length < TrailerSize)
                {
                    throw new InvalidDataException("Executable is too small to contain an SLPK0001 payload trailer.");
                }

                keepAlive.Seek(keepAlive.Length - TrailerSize, SeekOrigin.Begin);
                var trailer = new byte[TrailerSize];
                ReadExact(keepAlive, trailer, TrailerSize);

                for (var i = 0; i < TrailerMagicBytes.Length; i++)
                {
                    if (trailer[16 + i] != TrailerMagicBytes[i])
                    {
                        throw new InvalidDataException("Missing or invalid SLPK0001 payload trailer magic.");
                    }
                }

                var payloadOffset = ReadUInt64Le(trailer, 0);
                var payloadLength = ReadUInt64Le(trailer, 8);
                var dataEnd = (ulong)(keepAlive.Length - TrailerSize);

                if (payloadLength == 0 ||
                    payloadOffset > dataEnd ||
                    payloadLength != dataEnd - payloadOffset ||
                    payloadOffset > long.MaxValue ||
                    payloadLength > long.MaxValue)
                {
                    throw new InvalidDataException("Invalid SLPK0001 payload trailer offset or length.");
                }

                return new AppendedPayloadSource(fullExePath, keepAlive, (long)payloadOffset, (long)payloadLength);
            }
            catch
            {
                keepAlive.Dispose();
                throw;
            }
        }

        internal static ulong ReadUInt64Le(byte[] buffer, int offset)
        {
            ulong value = 0;
            for (var i = 0; i < 8; i++)
            {
                value |= (ulong)buffer[offset + i] << (8 * i);
            }

            return value;
        }

        internal static void WriteUInt64Le(byte[] buffer, int offset, ulong value)
        {
            for (var i = 0; i < 8; i++)
            {
                buffer[offset + i] = (byte)(value >> (8 * i));
            }
        }

        internal static void RequireNonEmpty(string value, string paramName, string message)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException(message, paramName);
            }
        }

        private static void ReadExact(Stream stream, byte[] buffer, int count)
        {
            var totalRead = 0;
            while (totalRead < count)
            {
                var read = stream.Read(buffer, totalRead, count - totalRead);
                if (read == 0)
                {
                    throw new InvalidDataException("Unexpected end of stream while reading payload trailer.");
                }

                totalRead += read;
            }
        }

        private sealed class DirectoryPayloadSource : IPayloadSource
        {
            private readonly string _rootDir;
            private bool _disposed;

            public DirectoryPayloadSource(string devPayloadDir)
            {
                _rootDir = Path.GetFullPath(devPayloadDir);
                if (!Directory.Exists(_rootDir))
                {
                    throw new DirectoryNotFoundException($"Dev payload directory not found: '{_rootDir}'.");
                }

                var catalogPath = Path.Combine(_rootDir, "catalog.json");
                if (!File.Exists(catalogPath))
                {
                    throw new FileNotFoundException("catalog.json not found in dev payload directory.", catalogPath);
                }
            }

            public string ReadCatalogJson()
            {
                ThrowIfDisposed();
                var catalogPath = Path.Combine(_rootDir, "catalog.json");
                return File.ReadAllText(catalogPath, Encoding.UTF8);
            }

            public Stream OpenEntryStream(string payloadPath)
            {
                ThrowIfDisposed();
                var fullPath = SafeZipExtractor.ResolveSafeDestPath(_rootDir, payloadPath);
                return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }

            public void Dispose()
            {
                _disposed = true;
            }

            private void ThrowIfDisposed()
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(DirectoryPayloadSource));
                }
            }
        }

        private sealed class AppendedPayloadSource : IPayloadSource
        {
            private const int MaxPreallocBytes = 64 * 1024 * 1024;

            private readonly string _exePath;
            private readonly FileStream _keepAliveStream;
            private readonly long _payloadOffset;
            private readonly long _payloadLength;
            private bool _disposed;

            public AppendedPayloadSource(string exePath, FileStream keepAliveStream, long payloadOffset, long payloadLength)
            {
                _exePath = exePath;
                _keepAliveStream = keepAliveStream;
                _payloadOffset = payloadOffset;
                _payloadLength = payloadLength;
            }

            public string ReadCatalogJson()
            {
                using (var stream = OpenEntryStream("catalog.json"))
                using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                {
                    return reader.ReadToEnd();
                }
            }

            public Stream OpenEntryStream(string payloadPath)
            {
                ThrowIfDisposed();
                var normalizedTarget = SafeZipExtractor.NormalizeRelativePath(payloadPath);

                using (var fileStream = new FileStream(_exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var subStream = new SubReadOnlyStream(fileStream, _payloadOffset, _payloadLength, leaveOpen: false))
                using (var archive = new ZipArchive(subStream, ZipArchiveMode.Read, leaveOpen: false))
                {
                    ZipArchiveEntry matched = null;
                    foreach (var entry in archive.Entries)
                    {
                        var normalizedEntry = entry.FullName.Replace('\\', '/');
                        if (!normalizedEntry.EndsWith("/", StringComparison.Ordinal) &&
                            string.Equals(normalizedEntry, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            matched = entry;
                            break;
                        }
                    }

                    if (matched == null)
                    {
                        throw new FileNotFoundException($"Payload entry not found: '{payloadPath}'.", payloadPath);
                    }

                    var initialCapacity = matched.Length >= 0 && matched.Length <= MaxPreallocBytes
                        ? (int)matched.Length
                        : 0;
                    var copy = new MemoryStream(initialCapacity);
                    try
                    {
                        using (var entryStream = matched.Open())
                        {
                            entryStream.CopyTo(copy);
                        }

                        copy.Position = 0;
                        return copy;
                    }
                    catch
                    {
                        copy.Dispose();
                        throw;
                    }
                }
            }

            public void Dispose()
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _keepAliveStream.Dispose();
                }
            }

            private void ThrowIfDisposed()
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(AppendedPayloadSource));
                }
            }
        }
    }

    public static class PayloadPacker
    {
        public static void AppendPayloadToExe(string hostExePath, string payloadZipPath, string outputExePath)
        {
            PayloadSource.RequireNonEmpty(hostExePath, nameof(hostExePath), "Host executable path is empty.");
            PayloadSource.RequireNonEmpty(payloadZipPath, nameof(payloadZipPath), "Payload zip path is empty.");
            PayloadSource.RequireNonEmpty(outputExePath, nameof(outputExePath), "Output executable path is empty.");

            var fullHost = Path.GetFullPath(hostExePath);
            var fullPayload = Path.GetFullPath(payloadZipPath);
            var fullOutput = Path.GetFullPath(outputExePath);

            if (string.Equals(fullOutput, fullHost, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fullOutput, fullPayload, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Output path must differ from host and payload input paths.", nameof(outputExePath));
            }

            var outputDir = Path.GetDirectoryName(fullOutput);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            using (var hostStream = new FileStream(fullHost, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var payloadStream = new FileStream(fullPayload, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var outputStream = new FileStream(fullOutput, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                hostStream.CopyTo(outputStream);
                var payloadOffset = (ulong)outputStream.Position;

                payloadStream.CopyTo(outputStream);
                var payloadLength = (ulong)outputStream.Position - payloadOffset;

                var trailer = new byte[PayloadSource.TrailerSize];
                PayloadSource.WriteUInt64Le(trailer, 0, payloadOffset);
                PayloadSource.WriteUInt64Le(trailer, 8, payloadLength);
                Encoding.ASCII.GetBytes(PayloadSource.TrailerMagic, 0, 8, trailer, 16);
                outputStream.Write(trailer, 0, trailer.Length);
            }
        }
    }
}
