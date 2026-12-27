using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SurvivalLog.Installer.Core.Catalog;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class CatalogTests
    {
        private static string GetRealCatalogPath()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "catalog", "catalog.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }

            throw new FileNotFoundException("Could not locate catalog/catalog.json from test output directory.");
        }

        [Fact]
        public void SemVer_Compare_HandlesThreePartFourPartAndMetadata()
        {
            Assert.Equal("2.5.5", SemVer.Normalize("2.5.5.0"));
            Assert.Equal("1.4.0", SemVer.Normalize("1.4.0+abc"));
            Assert.Equal("1.2.3", SemVer.Normalize("1.2.3-beta.1+build.9"));
            Assert.Equal("1.0.0", SemVer.Normalize("1.0"));
            Assert.Equal("", SemVer.Normalize("   "));
            Assert.Equal("", SemVer.Normalize(null));

            Assert.Equal(1, SemVer.Compare("1.4.0+abc", "1.3.8"));
            Assert.Equal(0, SemVer.Compare("2.5.5.0", "2.5.5"));
            Assert.Equal(-1, SemVer.Compare("0.1.0", "1.0.0"));
            Assert.Equal(0, SemVer.Compare("1.2", "1.2.0.0"));
            Assert.Equal(1, SemVer.Compare("1.14.1", "1.9.9"));
        }

        [Fact]
        public void CatalogLoader_LoadsRealCatalog_MatchesSpecInvariants()
        {
            var json = File.ReadAllText(GetRealCatalogPath());
            var catalog = CatalogLoader.LoadFromJson(json);

            Assert.Equal("3.0.0", catalog.SuiteVersion);
            Assert.Equal("3.0.0", catalog.BaseVersion);
            Assert.Equal("4164790", catalog.GameAppId);
            Assert.Equal("https://v.douyin.com/z99n5ZQfkyw/", catalog.DouyinUrl);

            Assert.Equal(28, catalog.Items.Count);
            Assert.Equal(1, catalog.Items.Count(i => i.Format == "base"));
            Assert.Equal(23, catalog.Items.Count(i => i.Format == "bepinex"));
            Assert.Equal(4, catalog.Items.Count(i => i.Format == "official"));

            Assert.DoesNotContain(catalog.Items, i => i.Id == "AircraftCarrier");
            Assert.DoesNotContain(catalog.Items, i => i.Id == "difficulty_overclock_hardcore");

            var craftQueue = catalog.Items.Single(i => i.Id == "CraftQueue");
            var cookQueue = catalog.Items.Single(i => i.Id == "CookQueue");
            Assert.Equal("balance", craftQueue.Category);
            Assert.Equal("balance", cookQueue.Category);

            var startMoney = catalog.Items.Single(i => i.Id == "StartMoney");
            var itemOneCell = catalog.Items.Single(i => i.Id == "ItemOneCell");
            var redAlertTowers = catalog.Items.Single(i => i.Id == "RedAlertTowers");
            Assert.DoesNotContain("full", startMoney.Presets);
            Assert.DoesNotContain("full", itemOneCell.Presets);
            Assert.Equal("high", itemOneCell.RiskLevel);
            Assert.Equal("med", redAlertTowers.RiskLevel);

            var quickAction = catalog.Items.Single(i => i.Id == "QuickAction");
            Assert.Equal(5, quickAction.SubOptions.Count);
            Assert.Equal(
                new[] { "qa_item", "qa_misc", "qa_maint", "qa_furn", "qa_fun" },
                quickAction.SubOptions.Select(s => s.Id).ToArray());
            Assert.Equal(
                new[] { "物品使用Ms", "杂项交互Ms", "房屋维护Ms", "家具功能Ms", "娱乐锻炼Ms" },
                quickAction.SubOptions.Select(s => s.CfgKey).ToArray());

            Assert.Equal(11, catalog.Items.Count(i => i.Presets.Contains("recommended")));
            Assert.Equal(26, catalog.Items.Count(i => i.Presets.Contains("full")));

            Assert.NotEmpty(catalog.RetiredSuiteFiles);
            Assert.DoesNotContain(catalog.RetiredSuiteFiles, p => p.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void CatalogLoader_DuplicateItemId_ThrowsInvalidDataException()
        {
            var json = File.ReadAllText(GetRealCatalogPath());
            var doc = CatalogLoader.LoadFromJson(json);
            doc.Items.Add(new CatalogItem
            {
                Id = "ModCenter",
                Category = "core",
                Format = "bepinex",
                Name = "Duplicate",
                Version = "1.0.0",
                PayloadPath = "bepinex/dup.zip",
                DllName = "SurvivalLog.Dup.dll"
            });

            var mutated = JsonConvert.SerializeObject(doc);
            Assert.Throws<InvalidDataException>(() => CatalogLoader.LoadFromJson(mutated));
        }

        [Fact]
        public void CatalogLoader_BaseItemVersionMismatch_ThrowsInvalidDataException()
        {
            var json = File.ReadAllText(GetRealCatalogPath());
            var doc = CatalogLoader.LoadFromJson(json);
            doc.Items.Single(i => i.Format == "base").Version = "2.9.9";

            var mutated = JsonConvert.SerializeObject(doc);
            Assert.Throws<InvalidDataException>(() => CatalogLoader.LoadFromJson(mutated));
        }

        [Fact]
        public void CatalogLoader_RetiredSuiteFilesContainsCfg_ThrowsInvalidDataException()
        {
            var json = File.ReadAllText(GetRealCatalogPath());
            var doc = CatalogLoader.LoadFromJson(json);
            doc.RetiredSuiteFiles.Add("BepInEx/config/some.user.cfg");

            var mutated = JsonConvert.SerializeObject(doc);
            Assert.Throws<InvalidDataException>(() => CatalogLoader.LoadFromJson(mutated));
        }
    }
}
