using System;
using System.IO;
using System.Linq;
using SurvivalLog.Installer.Core.Steam;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class SteamAndProcessTests : IDisposable
    {
        private readonly string _tempDir;

        public SteamAndProcessTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.SteamTests." + Guid.NewGuid().ToString("N"));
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
        public void ParseLibraryFoldersVdf_ExtractsEscapedPathsAndIgnoresMalformedLines()
        {
            var vdf = @"
""libraryfolders""
{
	""0""
	{
		""path""		""C:\\Program Files (x86)\\Steam""
		""label""		""""
	}
	""1""
	{
		""path""		""D:\\SteamLibrary\\""
	}
	""2""
	{
		""path""		""d:/steamlibrary""
	}
	""3""		""E:\\LegacyLib""
	""4""		""C:\\Broken\
	""path""		""F:\\Bad""Quote""
	""unclosed_line
}
";
            var warnings = new System.Collections.Generic.List<string>();
            var libraries = SteamLocator.ParseLibraryFoldersVdf(vdf, warnings);

            Assert.Equal(
                new[]
                {
                    @"C:\Program Files (x86)\Steam",
                    @"D:\SteamLibrary",
                    @"E:\LegacyLib"
                },
                libraries);
            Assert.NotEmpty(warnings);

            Assert.Empty(SteamLocator.ParseLibraryFoldersVdf(null));
            Assert.Empty(SteamLocator.ParseLibraryFoldersVdf("   \r\n  "));
        }

        [Fact]
        public void DiscoverGameAndLibraries_FindsGameInSecondaryLibraryFromOverride()
        {
            var steamRoot = Path.Combine(_tempDir, "SteamRoot");
            var secondaryLib = Path.Combine(_tempDir, "SecondaryLib");
            var expectedGameDir = Path.Combine(secondaryLib, "steamapps", "common", "Survival Log");
            Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
            Directory.CreateDirectory(expectedGameDir);
            File.WriteAllBytes(Path.Combine(expectedGameDir, SteamLocator.GameExeName), new byte[] { 0x4D, 0x5A });

            var escapedRoot = steamRoot.Replace(@"\", @"\\");
            var escapedSecondary = secondaryLib.Replace(@"\", @"\\");
            var vdf = $@"
""libraryfolders""
{{
	""0""
	{{
		""path""		""{escapedRoot}""
	}}
	""1""
	{{
		""path""		""{escapedSecondary}""
	}}
}}
";
            File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), vdf);

            var result = SteamLocator.DiscoverGameAndLibraries(steamRoot);

            Assert.True(result.IsValid);
            Assert.Equal(Path.GetFullPath(expectedGameDir), result.DetectedGameDir, ignoreCase: true);
            Assert.Equal(2, result.SteamLibraries.Count);
            Assert.Contains(result.SteamLibraries, p => string.Equals(p, Path.GetFullPath(steamRoot), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(result.SteamLibraries, p => string.Equals(p, Path.GetFullPath(secondaryLib), StringComparison.OrdinalIgnoreCase));

            var emptyRoot = Path.Combine(_tempDir, "EmptySteam");
            Directory.CreateDirectory(emptyRoot);
            var fallbackResult = SteamLocator.DiscoverGameAndLibraries(emptyRoot);

            Assert.False(fallbackResult.IsValid);
            Assert.Equal(SteamLocator.DefaultFallbackGameDir, fallbackResult.DetectedGameDir);
            Assert.Single(fallbackResult.SteamLibraries);
        }

        [Fact]
        public void CollectWorkshopAppDirs_IncludesManualNonRegistryGameDirSibling()
        {
            const string appId = "4164790";

            var registryLib = Path.Combine(_tempDir, "RegLib");
            var registryWorkshop = Path.Combine(registryLib, "steamapps", "workshop", "content", appId);
            Directory.CreateDirectory(registryWorkshop);

            var missingLib = Path.Combine(_tempDir, "MissingLib");
            Directory.CreateDirectory(missingLib);

            var manualLib = Path.Combine(_tempDir, "Custom");
            var manualGameDir = Path.Combine(manualLib, "steamapps", "common", "Survival Log");
            var manualWorkshop = Path.Combine(manualLib, "steamapps", "workshop", "content", appId);
            Directory.CreateDirectory(manualGameDir);
            Directory.CreateDirectory(manualWorkshop);

            var results = SteamLocator.CollectWorkshopAppDirs(
                manualGameDir,
                new[] { registryLib, registryLib.ToLowerInvariant(), missingLib },
                appId);

            Assert.Equal(2, results.Count);
            Assert.Contains(results, p => string.Equals(p, Path.GetFullPath(registryWorkshop), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(results, p => string.Equals(p, Path.GetFullPath(manualWorkshop), StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(results, p => p.IndexOf("MissingLib", StringComparison.OrdinalIgnoreCase) >= 0);

            var dedupResults = SteamLocator.CollectWorkshopAppDirs(
                manualGameDir,
                new[] { manualLib.ToLowerInvariant(), registryLib },
                appId);
            Assert.Equal(2, dedupResults.Count);
        }

        [Fact]
        public void ProcessGuard_MatchesOnlyTargetGameDirCaseInsensitively()
        {
            var targetDir = @"E:\Game\Survival Log";
            var sameDirDifferentCase = new[] { @"e:\game\survival log\SurvivalLog.exe" };
            var sandboxDir = new[] { @"E:\Sandbox\Survival Log\SurvivalLog.exe" };
            var siblingPrefixDir = new[] { @"E:\Game\Survival Log2\SurvivalLog.exe" };

            Assert.True(ProcessGuard.IsGameRunningAt(targetDir, () => sameDirDifferentCase));
            Assert.False(ProcessGuard.IsGameRunningAt(targetDir, () => sandboxDir));
            Assert.False(ProcessGuard.IsGameRunningAt(targetDir, () => siblingPrefixDir));
            Assert.False(ProcessGuard.IsGameRunningAt("   ", () => sameDirDifferentCase));
        }
    }
}
