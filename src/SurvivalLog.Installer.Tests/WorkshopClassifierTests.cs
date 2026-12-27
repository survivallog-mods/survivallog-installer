using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SurvivalLog.Installer.Core.Workshop;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class WorkshopClassifierTests : IDisposable
    {
        private readonly string _tempDir;
        private static readonly byte[] FakePeBytes = { 0x4D, 0x5A, 0x90, 0x00 };
        private static readonly byte[] NonPeBytes = Encoding.UTF8.GetBytes("not a pe dll");

        public WorkshopClassifierTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.WorkshopClassifierTests." + Guid.NewGuid().ToString("N"));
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

        [Fact]
        public void IsAllowedWorkshopTargetPath_EnforcesStrictWhitelistAndDenylist()
        {
            Assert.True(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/plugins/Foo.dll"));
            Assert.True(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(@"bepinex\PLUGINS\sub\Foo.dll"));
            Assert.True(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("/BepInEx/patchers/Patch.dll"));
            Assert.True(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/config/my.mod.cfg"));

            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(null));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(""));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("   "));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/plugins/"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/plugins"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/plugins/../core/a.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/plugins/a\0b.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/plugins/a\nb.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("C:/BepInEx/plugins/Foo.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(@"\\server\share\BepInEx\plugins\Foo.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("//server/share/BepInEx/plugins/Foo.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/config/BepInEx.cfg"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("bepinex/CONFIG/bepinex.cfg"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/config/BepInEx.cfg."));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/config/BepInEx.cfg "));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/config./custom.cfg"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/plugins /Foo.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/core/BepInEx.Core.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/unity-libs/libs.zip"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/cache/chainloader.cache"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/interop/Assembly-CSharp.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/.sl_base_version"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/.sl_workshop_ledger.json"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("BepInEx/LogOutput.log"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("winhttp.dll"));
            Assert.True(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("Mods/MyMod/mod.json"));
            Assert.True(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("Mods/MyMod/models/pig.glb"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("Mods/loose.txt"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("Mods/MyMod/evil.dll"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("Mods/MyMod/Install.bat"));
            Assert.False(WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath("Mods/MyMod/Install.ps1"));
        }

        [Fact]
        public void Classify_RootModJsonWithId_ReturnsOfficialNative()
        {
            var itemDir = CreateItemDir("official_item");
            File.WriteAllText(
                Path.Combine(itemDir, "mod.json"),
                "{ \"id\": \"my.official.mod\", \"version\": \"1.2.3\" }",
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(itemDir, "README.md"), "Official readme", new UTF8Encoding(false));

            var result = WorkshopArchiveClassifier.Classify(itemDir, "10001");

            Assert.Equal(WorkshopItemKind.OfficialNative, result.Kind);
            Assert.Equal(UnsupportedReason.None, result.UnsupportedReason);
            Assert.Equal("my.official.mod", result.FallbackTitle);
            Assert.Equal("Official readme", result.ReadmeText);
            Assert.True(result.TotalSizeBytes > 0);
        }

        [Fact]
        public void Classify_NestedModJson_ReturnsUnsupportedNestedOfficialManifest()
        {
            var itemDir = CreateItemDir("nested_official");
            var subDir = Path.Combine(itemDir, "InnerMod");
            Directory.CreateDirectory(subDir);
            File.WriteAllText(
                Path.Combine(subDir, "mod.json"),
                "{ \"id\": \"nested.mod\", \"version\": \"1.0.0\" }",
                new UTF8Encoding(false));

            var result = WorkshopArchiveClassifier.Classify(itemDir, "10002");

            Assert.Equal(WorkshopItemKind.Unsupported, result.Kind);
            Assert.Equal(UnsupportedReason.NestedOfficialManifest, result.UnsupportedReason);
            Assert.Contains("mod.json", result.UnsupportedMessage);
        }

        [Fact]
        public void Classify_StandardZipWithWrapperAndBundledBase_StripsOutOfScopeAndProtectsBase()
        {
            var itemDir = CreateItemDir("std_zip");
            var zipPath = Path.Combine(itemDir, "AwesomeMod_v1.zip");
            CreateZip(zipPath, new[]
            {
                ("Pkg_v1/winhttp.dll", FakePeBytes),
                ("Pkg_v1/version.dll", FakePeBytes),
                ("Pkg_v1/BepInEx/core/BepInEx.Core.dll", FakePeBytes),
                ("Pkg_v1/BepInEx/config/BepInEx.cfg", Encoding.UTF8.GetBytes("[Logging]")),
                ("Pkg_v1/安装教程.txt", Encoding.UTF8.GetBytes("guide")),
                ("Pkg_v1/BepInEx/plugins/Foo.dll", FakePeBytes)
            });

            var result = WorkshopArchiveClassifier.Classify(itemDir, "10003");

            Assert.Equal(WorkshopItemKind.BepInExZip, result.Kind);
            Assert.Equal(UnsupportedReason.None, result.UnsupportedReason);
            Assert.Equal(zipPath, result.SourceArchivePath);
            Assert.Equal("AwesomeMod_v1", result.FallbackTitle);
            Assert.False(result.HasPatchers);

            var file = Assert.Single(result.Files);
            Assert.Equal("Pkg_v1/BepInEx/plugins/Foo.dll", file.SourceEntryName);
            Assert.Equal("BepInEx/plugins/Foo.dll", file.TargetRelPath);
            Assert.False(file.IsConfig);
            Assert.Equal(FakePeBytes.Length, file.SizeBytes);

            Assert.Contains("winhttp.dll", result.StrippedBaseFiles);
            Assert.Contains("version.dll", result.StrippedBaseFiles);
            Assert.Contains("BepInEx/core/BepInEx.Core.dll", result.StrippedBaseFiles);
            Assert.Contains("BepInEx/config/BepInEx.cfg", result.StrippedBaseFiles);
            Assert.Contains("安装教程.txt", result.IgnoredFiles);
        }

        [Fact]
        public void Classify_PluginsTopLevelZip_PrependsBepInExAndMarksConfig()
        {
            var itemDir = CreateItemDir("plugins_top_zip");
            var zipPath = Path.Combine(itemDir, "PluginsPkg.zip");
            CreateZip(zipPath, new[]
            {
                ("plugins/Foo.dll", FakePeBytes),
                ("config/foo.cfg", Encoding.UTF8.GetBytes("enabled=true")),
                ("config/BepInEx.cfg", Encoding.UTF8.GetBytes("[Chainloader]")),
                ("readme.txt", Encoding.UTF8.GetBytes("hi"))
            });

            var result = WorkshopArchiveClassifier.Classify(itemDir, "10004");

            Assert.Equal(WorkshopItemKind.BepInExZip, result.Kind);
            Assert.Equal(2, result.Files.Count);

            var plugin = result.Files.Single(f => f.TargetRelPath == "BepInEx/plugins/Foo.dll");
            Assert.False(plugin.IsConfig);
            Assert.Equal("plugins/Foo.dll", plugin.SourceEntryName);

            var cfg = result.Files.Single(f => f.TargetRelPath == "BepInEx/config/foo.cfg");
            Assert.True(cfg.IsConfig);
            Assert.Equal("config/foo.cfg", cfg.SourceEntryName);

            Assert.Contains(result.StrippedBaseFiles, p => p.Equals("BepInEx/config/BepInEx.cfg", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("readme.txt", result.IgnoredFiles);
        }

        [Fact]
        public void Classify_FlatZipAndLooseDll_ChecksPeHeaderAndMapsUnderPlugins()
        {
            var validZipDir = CreateItemDir("flat_zip_valid");
            CreateZip(Path.Combine(validZipDir, "FlatMod.zip"), new[]
            {
                ("FlatMod.dll", FakePeBytes),
                ("FlatMod.txt", Encoding.UTF8.GetBytes("notes")),
                ("README.txt", Encoding.UTF8.GetBytes("flat readme")),
                ("winhttp.dll", FakePeBytes)
            });

            var validZipResult = WorkshopArchiveClassifier.Classify(validZipDir, "10005");
            Assert.Equal(WorkshopItemKind.BepInExZip, validZipResult.Kind);
            Assert.Contains(validZipResult.Files, f => f.TargetRelPath == "BepInEx/plugins/FlatMod.dll");
            Assert.Contains(validZipResult.Files, f => f.TargetRelPath == "BepInEx/plugins/FlatMod.txt");
            Assert.Contains("winhttp.dll", validZipResult.StrippedBaseFiles);
            Assert.Contains("README.txt", validZipResult.IgnoredFiles);
            Assert.Equal("flat readme", validZipResult.ReadmeText);

            var invalidZipDir = CreateItemDir("flat_zip_invalid");
            CreateZip(Path.Combine(invalidZipDir, "NotADll.zip"), new[]
            {
                ("fake.dll", NonPeBytes),
                ("info.txt", Encoding.UTF8.GetBytes("just text"))
            });

            var invalidZipResult = WorkshopArchiveClassifier.Classify(invalidZipDir, "10006");
            Assert.Equal(WorkshopItemKind.Unsupported, invalidZipResult.Kind);
            Assert.Equal(UnsupportedReason.UnrecognizedStructure, invalidZipResult.UnsupportedReason);

            var looseDir = CreateItemDir("loose_dll");
            File.WriteAllBytes(Path.Combine(looseDir, "Solo.dll"), FakePeBytes);
            File.WriteAllText(Path.Combine(looseDir, "preview.png"), "png", new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(looseDir, "winhttp.dll"), FakePeBytes);

            var looseResult = WorkshopArchiveClassifier.Classify(looseDir, "10007");
            Assert.Equal(WorkshopItemKind.LooseDll, looseResult.Kind);
            var soloFile = Assert.Single(looseResult.Files);
            Assert.Equal("BepInEx/plugins/Solo.dll", soloFile.TargetRelPath);
            Assert.Equal(Path.Combine(looseDir, "Solo.dll"), soloFile.SourceDiskPath);
            Assert.Contains("winhttp.dll", looseResult.StrippedBaseFiles);
            Assert.Contains("preview.png", looseResult.IgnoredFiles);

            var fakeLooseDir = CreateItemDir("loose_fake");
            File.WriteAllBytes(Path.Combine(fakeLooseDir, "fake.dll"), NonPeBytes);
            var fakeLooseResult = WorkshopArchiveClassifier.Classify(fakeLooseDir, "10008");
            Assert.Equal(WorkshopItemKind.Unsupported, fakeLooseResult.Kind);
            Assert.Equal(UnsupportedReason.UnrecognizedStructure, fakeLooseResult.UnsupportedReason);
        }

        [Fact]
        public void Classify_UnpackedBepInExDir_MapsCleanlyAndFlagsPatchers()
        {
            var itemDir = CreateItemDir("unpacked_bepinex");
            WriteBytes(Path.Combine(itemDir, "BepInEx", "patchers", "MyPatcher.dll"), FakePeBytes);
            WriteBytes(Path.Combine(itemDir, "BepInEx", "plugins", "MyPlugin.dll"), FakePeBytes);
            WriteBytes(Path.Combine(itemDir, "BepInEx", "config", "myplugin.cfg"), Encoding.UTF8.GetBytes("k=v"));
            WriteBytes(Path.Combine(itemDir, "BepInEx", "config", "BepInEx.cfg"), Encoding.UTF8.GetBytes("base"));
            WriteBytes(Path.Combine(itemDir, "winhttp.dll"), FakePeBytes);

            var result = WorkshopArchiveClassifier.Classify(itemDir, "10009");

            Assert.Equal(WorkshopItemKind.BepInExDirectory, result.Kind);
            Assert.True(result.HasPatchers);
            Assert.Equal(3, result.Files.Count);
            Assert.Contains(result.Files, f => f.TargetRelPath == "BepInEx/patchers/MyPatcher.dll" && f.SourceDiskPath != null);
            Assert.Contains(result.Files, f => f.TargetRelPath == "BepInEx/plugins/MyPlugin.dll" && !f.IsConfig);
            Assert.Contains(result.Files, f => f.TargetRelPath == "BepInEx/config/myplugin.cfg" && f.IsConfig);
            Assert.Contains("winhttp.dll", result.StrippedBaseFiles);
            Assert.Contains("BepInEx/config/BepInEx.cfg", result.StrippedBaseFiles);
        }

        [Fact]
        public void Classify_RarMultiZipCorruptZipOnlyBaseZip_ReturnsSpecificUnsupportedReasons()
        {
            var rarDir = CreateItemDir("rar_item");
            var rarWrapper = Path.Combine(rarDir, "Sub");
            Directory.CreateDirectory(rarWrapper);
            File.WriteAllBytes(Path.Combine(rarWrapper, "mod.rar"), new byte[] { 0x52, 0x61, 0x72, 0x21 });
            var rarResult = WorkshopArchiveClassifier.Classify(rarDir, "10010");
            Assert.Equal(WorkshopItemKind.Unsupported, rarResult.Kind);
            Assert.Equal(UnsupportedReason.UnsupportedArchiveFormat, rarResult.UnsupportedReason);

            var sevenZipDir = CreateItemDir("7z_item");
            File.WriteAllBytes(Path.Combine(sevenZipDir, "mod.7z"), new byte[] { 0x37, 0x7A, 0xBC, 0xAF });
            var sevenZipResult = WorkshopArchiveClassifier.Classify(sevenZipDir, "10011");
            Assert.Equal(WorkshopItemKind.Unsupported, sevenZipResult.Kind);
            Assert.Equal(UnsupportedReason.UnsupportedArchiveFormat, sevenZipResult.UnsupportedReason);

            var multiDir = CreateItemDir("multi_zip");
            CreateZip(Path.Combine(multiDir, "a.zip"), new[] { ("a.dll", FakePeBytes) });
            CreateZip(Path.Combine(multiDir, "b.zip"), new[] { ("b.dll", FakePeBytes) });
            var multiResult = WorkshopArchiveClassifier.Classify(multiDir, "10012");
            Assert.Equal(WorkshopItemKind.Unsupported, multiResult.Kind);
            Assert.Equal(UnsupportedReason.MultipleArchives, multiResult.UnsupportedReason);

            var corruptDir = CreateItemDir("corrupt_zip");
            File.WriteAllBytes(Path.Combine(corruptDir, "bad.zip"), new byte[] { 0x01, 0x02, 0x03, 0x04 });
            var corruptResult = WorkshopArchiveClassifier.Classify(corruptDir, "10013");
            Assert.Equal(WorkshopItemKind.Unsupported, corruptResult.Kind);
            Assert.Equal(UnsupportedReason.CorruptOrEncryptedArchive, corruptResult.UnsupportedReason);

            var onlyBaseDir = CreateItemDir("only_base_zip");
            CreateZip(Path.Combine(onlyBaseDir, "base.zip"), new[]
            {
                ("winhttp.dll", FakePeBytes),
                ("BepInEx/core/BepInEx.Core.dll", FakePeBytes)
            });
            var onlyBaseResult = WorkshopArchiveClassifier.Classify(onlyBaseDir, "10014");
            Assert.Equal(WorkshopItemKind.Unsupported, onlyBaseResult.Kind);
            Assert.Equal(UnsupportedReason.OnlyBaseOrEmpty, onlyBaseResult.UnsupportedReason);
            Assert.Contains("winhttp.dll", onlyBaseResult.StrippedBaseFiles);
        }

        [Fact]
        public void Classify_ZipSlipTraversalEntry_RejectedAsUnsafePath()
        {
            var cases = new[]
            {
                "../evil.dll",
                @"..\evil.dll",
                "BepInEx/plugins/../../winhttp.dll",
                "/etc/passwd",
                @"C:\evil.dll"
            };

            for (var i = 0; i < cases.Length; i++)
            {
                var itemDir = CreateItemDir("zipslip_" + i);
                CreateZip(Path.Combine(itemDir, "evil.zip"), new[]
                {
                    ("BepInEx/plugins/Good.dll", FakePeBytes),
                    (cases[i], FakePeBytes)
                });

                var result = WorkshopArchiveClassifier.Classify(itemDir, "2000" + i);
                Assert.Equal(WorkshopItemKind.Unsupported, result.Kind);
                Assert.Equal(UnsupportedReason.UnsafePath, result.UnsupportedReason);
                Assert.Contains("越界", result.UnsupportedMessage);
            }
        }

        [Fact]
        public void Classify_GbkReadmeText_DecodesChineseWithoutThrowing()
        {
            var gbk = Encoding.GetEncoding(936);
            const string sample = "中文安装说明：请先安装前置。";

            var rootReadmeDir = CreateItemDir("gbk_root_readme");
            File.WriteAllBytes(Path.Combine(rootReadmeDir, "说明.txt"), gbk.GetBytes(sample));
            File.WriteAllBytes(Path.Combine(rootReadmeDir, "Tool.dll"), FakePeBytes);

            var rootResult = WorkshopArchiveClassifier.Classify(rootReadmeDir, "30001");
            Assert.Equal(WorkshopItemKind.LooseDll, rootResult.Kind);
            Assert.Equal(sample, rootResult.ReadmeText);

            var zipReadmeDir = CreateItemDir("gbk_zip_readme");
            CreateZip(Path.Combine(zipReadmeDir, "WithReadme.zip"), new[]
            {
                ("Wrap/BepInEx/plugins/Mod.dll", FakePeBytes),
                ("Wrap/README.txt", gbk.GetBytes(sample))
            });

            var zipResult = WorkshopArchiveClassifier.Classify(zipReadmeDir, "30002");
            Assert.Equal(WorkshopItemKind.BepInExZip, zipResult.Kind);
            Assert.Equal(sample, zipResult.ReadmeText);

            var truncatedDir = CreateItemDir("long_readme");
            var longText = "\uFEFF" + new string('A', 17000);
            File.WriteAllText(Path.Combine(truncatedDir, "README.md"), longText, new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(truncatedDir, "Long.dll"), FakePeBytes);

            var truncatedResult = WorkshopArchiveClassifier.Classify(truncatedDir, "30003");
            Assert.StartsWith("AAA", truncatedResult.ReadmeText);
            Assert.Contains("已截断", truncatedResult.ReadmeText);
        }

        [Fact]
        public void Classify_DuplicateZipEntries_DoesNotThrowAndDeduplicatesTarget()
        {
            var itemDir = CreateItemDir("dup_zip_entries");
            var newerBytes = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x01, 0x02 };
            CreateZip(Path.Combine(itemDir, "DupMod.zip"), new[]
            {
                ("BepInEx/plugins/Foo.dll", FakePeBytes),
                ("BepInEx/plugins/Foo.dll", newerBytes)
            });

            var result = WorkshopArchiveClassifier.Classify(itemDir, "40001");

            Assert.Equal(WorkshopItemKind.BepInExZip, result.Kind);
            var single = Assert.Single(result.Files);
            Assert.Equal("BepInEx/plugins/Foo.dll", single.TargetRelPath);
            Assert.Equal(newerBytes.Length, single.SizeBytes);
        }

        [Fact]
        public void Classify_TrailingDotOrSpaceZipEntry_RejectedAsUnsafePath()
        {
            var cases = new[]
            {
                "BepInEx/config/BepInEx.cfg.",
                "BepInEx/config/BepInEx.cfg ",
                "BepInEx/config./foo.cfg",
                "BepInEx/plugins /Foo.dll"
            };

            for (var i = 0; i < cases.Length; i++)
            {
                var itemDir = CreateItemDir("ntfs_alias_" + i);
                CreateZip(Path.Combine(itemDir, "alias.zip"), new[]
                {
                    ("BepInEx/plugins/Good.dll", FakePeBytes),
                    (cases[i], FakePeBytes)
                });

                var result = WorkshopArchiveClassifier.Classify(itemDir, "4001" + i);
                Assert.Equal(WorkshopItemKind.Unsupported, result.Kind);
                Assert.Equal(UnsupportedReason.UnsafePath, result.UnsupportedReason);
            }
        }

        [Fact]
        public void Classify_ZipWithBenignDotRootDirectory_SucceedsWhileRejectingTraversalAndNonDirDot()
        {
            var okDir = CreateItemDir("benign_dot_root");
            CreateZip(Path.Combine(okDir, "OkMod.zip"), new[]
            {
                ("./", Array.Empty<byte>()),
                (@".\", Array.Empty<byte>()),
                ("BepInEx/plugins/Ok.dll", FakePeBytes)
            });

            var okResult = WorkshopArchiveClassifier.Classify(okDir, "40020");
            Assert.Equal(WorkshopItemKind.BepInExZip, okResult.Kind);
            var okFile = Assert.Single(okResult.Files);
            Assert.Equal("BepInEx/plugins/Ok.dll", okFile.TargetRelPath);

            var badCases = new[] { "../", "./../foo", "." };
            for (var i = 0; i < badCases.Length; i++)
            {
                var badDir = CreateItemDir("bad_dot_case_" + i);
                CreateZip(Path.Combine(badDir, "Bad.zip"), new[]
                {
                    (badCases[i], Array.Empty<byte>()),
                    ("BepInEx/plugins/Ok.dll", FakePeBytes)
                });

                var badResult = WorkshopArchiveClassifier.Classify(badDir, "4002" + (i + 1));
                Assert.Equal(WorkshopItemKind.Unsupported, badResult.Kind);
                Assert.Equal(UnsupportedReason.UnsafePath, badResult.UnsupportedReason);
            }
        }

        [Fact]
        public void Classify_HybridOfficialAndBepInExDir_DeploysPluginOnlyAndReadsFlexibleReadme()
        {
            var dir = CreateItemDir("hybrid_futuretech");
            File.WriteAllText(Path.Combine(dir, "mod.json"), "{\"id\":\"local.sltfuturetech\",\"version\":\"1.25.0\"}", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "README_安装说明.txt"), "未来科技安装说明：需前置 SLTweaksCore。", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "其他说明.txt"), "次要文本", Encoding.UTF8);
            WriteBytes(Path.Combine(dir, "models", "solar.glb"), new byte[] { 1, 2, 3, 4 });
            WriteBytes(Path.Combine(dir, "BepInEx", "plugins", "SLTFutureTech", "SLTFutureTech.dll"), FakePeBytes);
            WriteBytes(Path.Combine(dir, "BepInEx", "plugins", "SLTFutureTech", "assets", "icon.png"), new byte[] { 9, 8, 7 });

            var result = WorkshopArchiveClassifier.Classify(dir, "3859465118");

            Assert.Equal(WorkshopItemKind.BepInExDirectory, result.Kind);
            Assert.True(result.HasOfficialManifest);
            Assert.Equal("local.sltfuturetech", result.FallbackTitle);
            Assert.Contains("SLTweaksCore", result.ReadmeText);
            Assert.Equal(2, result.Files.Count);
            Assert.Contains(result.Files, f => f.TargetRelPath == "BepInEx/plugins/SLTFutureTech/SLTFutureTech.dll");
            Assert.Contains(result.Files, f => f.TargetRelPath == "BepInEx/plugins/SLTFutureTech/assets/icon.png");
            Assert.DoesNotContain(result.Files, f => f.TargetRelPath.IndexOf("mod.json", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.DoesNotContain(result.Files, f => f.TargetRelPath.IndexOf("solar.glb", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.Contains("mod.json", result.IgnoredFiles);
            Assert.Contains("models/solar.glb", result.IgnoredFiles);
        }

        [Fact]
        public void Classify_HybridBepInExAndCompanionModsDir_DeploysBothAndIgnoresScriptsAndUnsignedModsFolder()
        {
            var dir = CreateItemDir("hybrid_husbandry");
            File.WriteAllText(Path.Combine(dir, "Install.bat"), "@echo off", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "Install.ps1"), "Write-Host hi", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "README.txt"), "猪羊养殖说明", Encoding.UTF8);
            WriteBytes(Path.Combine(dir, "BepInEx", "plugins", "HusbandryMod.dll"), FakePeBytes);
            WriteBytes(Path.Combine(dir, "Mods", "local.survlog.husbandry.model", "mod.json"), Encoding.UTF8.GetBytes("{\"id\":\"local.survlog.husbandry.model\"}"));
            WriteBytes(Path.Combine(dir, "Mods", "local.survlog.husbandry.model", "models", "pig.glb"), new byte[] { 1, 2, 3 });
            WriteBytes(Path.Combine(dir, "Mods", "local.survlog.husbandry.model", "bad.bat"), new byte[] { 4, 5 });
            WriteBytes(Path.Combine(dir, "Mods", "NoManifestFolder", "junk.txt"), new byte[] { 6, 7 });

            var result = WorkshopArchiveClassifier.Classify(dir, "3859746810");

            Assert.Equal(WorkshopItemKind.BepInExDirectory, result.Kind);
            Assert.False(result.HasOfficialManifest);
            Assert.True(result.HasCompanionOfficialMod);
            Assert.Equal(3, result.Files.Count);
            Assert.Contains(result.Files, f => f.TargetRelPath == "BepInEx/plugins/HusbandryMod.dll");
            Assert.Contains(result.Files, f => f.TargetRelPath == "Mods/local.survlog.husbandry.model/mod.json");
            Assert.Contains(result.Files, f => f.TargetRelPath == "Mods/local.survlog.husbandry.model/models/pig.glb");
            Assert.Contains("Install.bat", result.IgnoredFiles);
            Assert.Contains("Install.ps1", result.IgnoredFiles);
            Assert.Contains("Mods/local.survlog.husbandry.model/bad.bat", result.IgnoredFiles);
            Assert.Contains("Mods/NoManifestFolder/junk.txt", result.IgnoredFiles);
        }

        private string CreateItemDir(string name)
        {
            var dir = Path.Combine(_tempDir, name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void WriteBytes(string path, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, data);
        }

        private static void CreateZip(string zipPath, IEnumerable<(string EntryName, byte[] Content)> entries)
        {
            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (var (entryName, content) in entries)
                {
                    var entry = archive.CreateEntry(entryName);
                    using (var s = entry.Open())
                    {
                        s.Write(content, 0, content.Length);
                    }
                }
            }
        }
    }
}
