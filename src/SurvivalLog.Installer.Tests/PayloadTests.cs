using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SurvivalLog.Installer.Core.Payload;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class PayloadTests : IDisposable
    {
        private readonly string _tempDir;

        public PayloadTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.PayloadTests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        private string CreateTempFile(string relativeName, byte[] content)
        {
            var path = Path.Combine(_tempDir, relativeName);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, content);
            return path;
        }

        private static byte[] BuildZipBytes(params (string EntryPath, byte[] Content)[] entries)
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var entry in entries)
                    {
                        var zipEntry = zip.CreateEntry(entry.EntryPath, CompressionLevel.Optimal);
                        using (var s = zipEntry.Open())
                        {
                            s.Write(entry.Content, 0, entry.Content.Length);
                        }
                    }
                }

                return ms.ToArray();
            }
        }

        [Fact]
        public void PayloadSource_AppendedTrailer_ReadsCatalogAndNestedZip()
        {
            var fakeHostBytes = Encoding.ASCII.GetBytes("MZ_FAKE_HOST_EXE_HEADER_" + new string('X', 128));
            var catalogJson = "{\"suiteVersion\":\"3.0.0\",\"name\":\"测试清单\"}";
            var innerModDllBytes = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
            var innerZipBytes = BuildZipBytes(("BepInEx/plugins/Test.dll", innerModDllBytes));
            var secondPayloadBytes = Enumerable.Range(0, 2048).Select(i => (byte)((i * 7 + 13) % 256)).ToArray();

            var payloadZipBytes = BuildZipBytes(
                ("catalog.json", Encoding.UTF8.GetBytes(catalogJson)),
                ("bepinex/Test.zip", innerZipBytes),
                ("official/Other.bin", secondPayloadBytes));

            var hostPath = CreateTempFile("host.exe", fakeHostBytes);
            var payloadPath = CreateTempFile("payload.zip", payloadZipBytes);
            var outputExePath = Path.Combine(_tempDir, "bundled.exe");

            PayloadPacker.AppendPayloadToExe(hostPath, payloadPath, outputExePath);

            var expectedLength = fakeHostBytes.Length + payloadZipBytes.Length + PayloadSource.TrailerSize;
            Assert.Equal(expectedLength, new FileInfo(outputExePath).Length);

            using (var source = PayloadSource.OpenAuto(outputExePath))
            {
                Assert.Equal(catalogJson, source.ReadCatalogJson());

                using (var streamA = source.OpenEntryStream("bepinex/Test.zip"))
                using (var streamB = source.OpenEntryStream("official/Other.bin"))
                {
                    Assert.True(streamA.CanSeek);
                    Assert.True(streamB.CanSeek);

                    var bufB = new byte[128];
                    Assert.Equal(128, streamB.Read(bufB, 0, bufB.Length));
                    Assert.Equal(secondPayloadBytes.Take(128).ToArray(), bufB);

                    using (var nestedZip = new ZipArchive(streamA, ZipArchiveMode.Read, leaveOpen: false))
                    {
                        var dllEntry = nestedZip.GetEntry("BepInEx/plugins/Test.dll");
                        Assert.NotNull(dllEntry);
                        using (var dllStream = dllEntry.Open())
                        using (var actualMs = new MemoryStream())
                        {
                            dllStream.CopyTo(actualMs);
                            Assert.Equal(innerModDllBytes, actualMs.ToArray());
                        }
                    }

                    using (var restB = new MemoryStream())
                    {
                        streamB.CopyTo(restB);
                        Assert.Equal(secondPayloadBytes.Skip(128).ToArray(), restB.ToArray());
                    }
                }
            }
        }

        [Fact]
        public void PayloadSource_DirectoryMode_ReadsFilesFromDiskAndBlocksTraversal()
        {
            var devDir = Path.Combine(_tempDir, "dev-payload");
            var outsideFile = CreateTempFile("outside.txt", Encoding.UTF8.GetBytes("secret"));
            Assert.True(File.Exists(outsideFile));

            var catalogJson = "{\"suiteVersion\":\"3.0.0\"}";
            var modData = Encoding.UTF8.GetBytes("fake-zip-content");
            CreateTempFile(Path.Combine("dev-payload", "catalog.json"), Encoding.UTF8.GetBytes(catalogJson));
            CreateTempFile(Path.Combine("dev-payload", "bepinex", "Mod.zip"), modData);

            using (var source = PayloadSource.OpenAuto(exePath: null, devPayloadDir: devDir))
            {
                Assert.Equal(catalogJson, source.ReadCatalogJson());

                using (var s = source.OpenEntryStream("bepinex/Mod.zip"))
                using (var ms = new MemoryStream())
                {
                    Assert.True(s.CanSeek);
                    s.CopyTo(ms);
                    Assert.Equal(modData, ms.ToArray());
                }

                Assert.Throws<InvalidDataException>(() => source.OpenEntryStream("../outside.txt"));
                Assert.Throws<InvalidDataException>(() => source.OpenEntryStream(@"..\outside.txt"));
                Assert.Throws<InvalidDataException>(() => source.OpenEntryStream(outsideFile));
            }

            var missingCatalogDir = Path.Combine(_tempDir, "missing-catalog");
            Directory.CreateDirectory(missingCatalogDir);
            Assert.Throws<FileNotFoundException>(() => PayloadSource.OpenAuto(exePath: null, devPayloadDir: missingCatalogDir));
        }

        [Fact]
        public void PayloadSource_MissingOrCorruptMagicOrBadOffsets_ThrowsInvalidDataException()
        {
            var shortExe = CreateTempFile("short.exe", Encoding.ASCII.GetBytes("TOO_SHORT"));
            Assert.Throws<InvalidDataException>(() => PayloadSource.OpenAuto(shortExe));

            var badMagicBytes = new byte[64];
            Array.Copy(Encoding.ASCII.GetBytes("SLPK9999"), 0, badMagicBytes, 56, 8);
            var badMagicExe = CreateTempFile("bad_magic.exe", badMagicBytes);
            Assert.Throws<InvalidDataException>(() => PayloadSource.OpenAuto(badMagicExe));

            var badOffsetBytes = new byte[64];
            Array.Copy(BitConverter.GetBytes((ulong)10), 0, badOffsetBytes, 40, 8);
            Array.Copy(BitConverter.GetBytes((ulong)20), 0, badOffsetBytes, 48, 8);
            Array.Copy(Encoding.ASCII.GetBytes(PayloadSource.TrailerMagic), 0, badOffsetBytes, 56, 8);
            var badOffsetExe = CreateTempFile("bad_offset.exe", badOffsetBytes);
            Assert.Throws<InvalidDataException>(() => PayloadSource.OpenAuto(badOffsetExe));

            var overflowBytes = new byte[64];
            Array.Copy(BitConverter.GetBytes(ulong.MaxValue), 0, overflowBytes, 40, 8);
            Array.Copy(BitConverter.GetBytes((ulong)41), 0, overflowBytes, 48, 8);
            Array.Copy(Encoding.ASCII.GetBytes(PayloadSource.TrailerMagic), 0, overflowBytes, 56, 8);
            var overflowExe = CreateTempFile("overflow.exe", overflowBytes);
            Assert.Throws<InvalidDataException>(() => PayloadSource.OpenAuto(overflowExe));

            var zeroLenBytes = new byte[64];
            Array.Copy(BitConverter.GetBytes((ulong)40), 0, zeroLenBytes, 40, 8);
            Array.Copy(BitConverter.GetBytes((ulong)0), 0, zeroLenBytes, 48, 8);
            Array.Copy(Encoding.ASCII.GetBytes(PayloadSource.TrailerMagic), 0, zeroLenBytes, 56, 8);
            var zeroLenExe = CreateTempFile("zero_len.exe", zeroLenBytes);
            Assert.Throws<InvalidDataException>(() => PayloadSource.OpenAuto(zeroLenExe));
        }

        [Fact]
        public void SafeZipExtractor_RejectsZipSlipTraversalAndAbsolutePaths()
        {
            var destRoot = Path.Combine(_tempDir, "dest");
            Directory.CreateDirectory(destRoot);

            var badPaths = new[]
            {
                "",
                "   ",
                ".",
                "../../evil.dll",
                "/abs.dll",
                @"\abs.dll",
                @"C:\evil.dll",
                "C:evil.dll",
                "a/../../outside.dll",
                @"..\sibling\a.dll",
                @"..\dest-evil\a.dll",
                "BepInEx/plugins/Mod.dll:stream"
            };

            foreach (var bad in badPaths)
            {
                Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ResolveSafeDestPath(destRoot, bad));
            }

            var safe = SafeZipExtractor.ResolveSafeDestPath(destRoot, "BepInEx/plugins/Mod.dll");
            var expected = Path.GetFullPath(Path.Combine(destRoot, "BepInEx", "plugins", "Mod.dll"));
            Assert.Equal(expected, safe);
        }
    }
}
