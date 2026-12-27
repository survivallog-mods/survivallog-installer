using System;
using System.Collections.Generic;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Plan;
using SurvivalLog.Installer.Core.Scan;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class InstallPlannerTests
    {
        [Fact]
        public void Build_LegacyBase_ClassifiedAsBaseLegacyDefaultOverwriteNoDowngradeRisk()
        {
            var catalog = CreateCatalog();
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Installed,
                BaseVersion = "legacy"
            };
            var input = new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "base" }
            };

            var plan = InstallPlanner.Build(catalog, scan, input);

            Assert.Empty(plan.FreshInstalls);
            Assert.Empty(plan.UnselectedInstalled);
            var conflict = Assert.Single(plan.Conflicts);
            Assert.Equal("base", conflict.Mod.Id);
            Assert.Equal(ConflictKind.BaseLegacy, conflict.Kind);
            Assert.Equal("legacy", conflict.LocalVersion);
            Assert.False(conflict.IsDowngrade);
            Assert.Equal(ConflictAction.Overwrite, conflict.DefaultAction);
            Assert.Equal(ConflictAction.Overwrite, conflict.Action);
            Assert.Equal(new[] { ConflictAction.Skip, ConflictAction.Overwrite }, conflict.AllowedActions);
            Assert.Empty(plan.BlockingRisks);
        }

        [Fact]
        public void Build_BaseVersionPrefersCatalogBaseVersionOverItemVersion()
        {
            var catalog = CreateCatalog();
            catalog.BaseVersion = "3.1.0";
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Installed,
                BaseVersion = "3.0.0"
            };

            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "base" }
            });

            var conflict = Assert.Single(plan.Conflicts);
            Assert.Equal(ConflictKind.Upgrade, conflict.Kind);
            Assert.Equal(ConflictAction.Overwrite, conflict.DefaultAction);
        }

        [Fact]
        public void Build_BrokenBase_ClassifiedAsBaseBrokenDefaultOverwrite()
        {
            var catalog = CreateCatalog();
            var missing = new List<string> { "winhttp.dll", @"dotnet\coreclr.dll" };
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Broken,
                BaseVersion = string.Empty,
                BaseMissingParts = missing
            };
            var input = new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "base" }
            };

            var plan = InstallPlanner.Build(catalog, scan, input);

            Assert.Empty(plan.FreshInstalls);
            var conflict = Assert.Single(plan.Conflicts);
            Assert.Equal(ConflictKind.BaseBroken, conflict.Kind);
            Assert.False(conflict.IsDowngrade);
            Assert.Equal(ConflictAction.Overwrite, conflict.DefaultAction);
            Assert.Equal(ConflictAction.Overwrite, conflict.Action);
            Assert.Equal(missing, conflict.BaseMissingParts);
            Assert.Equal(new[] { ConflictAction.Skip, ConflictAction.Overwrite }, conflict.AllowedActions);
            Assert.Empty(plan.BlockingRisks);
        }

        [Fact]
        public void Build_NewerLocalBepInEx_ClassifiedAsDowngradeDefaultSkipAndRiskOnOverwrite()
        {
            var catalog = CreateCatalog();
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Installed,
                BaseVersion = "3.0.0",
                InstalledMods = new Dictionary<string, InstalledModInfo>(StringComparer.OrdinalIgnoreCase)
                {
                    ["QuickAction"] = new InstalledModInfo
                    {
                        ItemId = "QuickAction",
                        Version = "2.5.0",
                        IsDisabled = false
                    }
                }
            };

            var defaultInput = new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "QuickAction" }
            };
            var defaultPlan = InstallPlanner.Build(catalog, scan, defaultInput);
            var defaultConflict = Assert.Single(defaultPlan.Conflicts);
            Assert.Equal(ConflictKind.Downgrade, defaultConflict.Kind);
            Assert.True(defaultConflict.IsDowngrade);
            Assert.Equal("2.5.0", defaultConflict.LocalVersion);
            Assert.Equal(ConflictAction.Skip, defaultConflict.DefaultAction);
            Assert.Equal(ConflictAction.Skip, defaultConflict.Action);
            Assert.Equal(new[] { ConflictAction.Skip, ConflictAction.Overwrite }, defaultConflict.AllowedActions);
            Assert.Empty(defaultPlan.BlockingRisks);

            var overwriteInput = new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "QuickAction" },
                ConflictDecisions = new Dictionary<string, ConflictAction>(StringComparer.OrdinalIgnoreCase)
                {
                    ["QuickAction"] = ConflictAction.Overwrite
                }
            };
            var overwritePlan = InstallPlanner.Build(catalog, scan, overwriteInput);
            var overwriteConflict = Assert.Single(overwritePlan.Conflicts);
            Assert.Equal(ConflictAction.Overwrite, overwriteConflict.Action);
            var risk = Assert.Single(overwritePlan.BlockingRisks);
            Assert.Equal("danger", risk.Level);
            Assert.Equal("QuickAction", risk.ItemId);
        }

        [Fact]
        public void Build_DualOfficialAndWorkshop_ExposesThreeWayChoiceAndSuperimposesDowngrade()
        {
            var catalog = CreateCatalog();
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Installed,
                BaseVersion = "3.0.0",
                InstalledMods = new Dictionary<string, InstalledModInfo>(StringComparer.OrdinalIgnoreCase)
                {
                    ["lucky_slots"] = new InstalledModInfo
                    {
                        ItemId = "lucky_slots",
                        Version = "2.0.0"
                    }
                },
                WorkshopOfficialMods = new Dictionary<string, WorkshopOfficialInfo>(StringComparer.OrdinalIgnoreCase)
                {
                    ["com.local.survivallog.lucky_slots"] = new WorkshopOfficialInfo
                    {
                        OfficialId = "com.local.survivallog.lucky_slots",
                        WorkshopItemId = "3863419151",
                        Version = "1.2.0"
                    }
                }
            };

            var defaultPlan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lucky_slots" }
            });
            var conflict = Assert.Single(defaultPlan.Conflicts);
            Assert.Equal(ConflictKind.DualLocalAndWorkshop, conflict.Kind);
            Assert.Equal("2.0.0", conflict.LocalVersion);
            Assert.Equal("3863419151", conflict.WorkshopItemId);
            Assert.Equal("1.2.0", conflict.WorkshopVersion);
            Assert.True(conflict.IsDowngrade);
            Assert.Equal(ConflictAction.RemoveLocalUseWorkshop, conflict.DefaultAction);
            Assert.Equal(ConflictAction.RemoveLocalUseWorkshop, conflict.Action);
            Assert.Equal(
                new[] { ConflictAction.RemoveLocalUseWorkshop, ConflictAction.Skip, ConflictAction.Overwrite },
                conflict.AllowedActions);
            Assert.Empty(defaultPlan.BlockingRisks);

            var overwritePlan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lucky_slots" },
                ConflictDecisions = new Dictionary<string, ConflictAction>(StringComparer.OrdinalIgnoreCase)
                {
                    ["lucky_slots"] = ConflictAction.Overwrite
                }
            });
            Assert.Contains(overwritePlan.BlockingRisks, r => r.Level == "danger" && r.ItemId == "lucky_slots");
            Assert.Contains(overwritePlan.BlockingRisks, r => r.Level == "warn" && r.ItemId == "lucky_slots");
        }

        [Fact]
        public void Build_WorkshopOnlyOfficial_TwoWayDefaultSkipAndWarnOnOverwrite()
        {
            var catalog = CreateCatalog();
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Installed,
                BaseVersion = "3.0.0",
                WorkshopOfficialMods = new Dictionary<string, WorkshopOfficialInfo>(StringComparer.OrdinalIgnoreCase)
                {
                    ["com.local.survivallog.lucky_slots"] = new WorkshopOfficialInfo
                    {
                        OfficialId = "com.local.survivallog.lucky_slots",
                        WorkshopItemId = "3863419151",
                        Version = "1.0.0"
                    }
                }
            };

            var invalidDecisionPlan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lucky_slots" },
                ConflictDecisions = new Dictionary<string, ConflictAction>(StringComparer.OrdinalIgnoreCase)
                {
                    ["lucky_slots"] = ConflictAction.RemoveLocalUseWorkshop
                }
            });
            var conflict = Assert.Single(invalidDecisionPlan.Conflicts);
            Assert.Equal(ConflictKind.WorkshopOnly, conflict.Kind);
            Assert.False(conflict.IsDowngrade);
            Assert.Equal("3863419151", conflict.WorkshopItemId);
            Assert.Equal("1.0.0", conflict.WorkshopVersion);
            Assert.Equal(ConflictAction.Skip, conflict.DefaultAction);
            Assert.Equal(ConflictAction.Skip, conflict.Action);
            Assert.Equal(new[] { ConflictAction.Skip, ConflictAction.Overwrite }, conflict.AllowedActions);
            Assert.Empty(invalidDecisionPlan.BlockingRisks);

            var overwritePlan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lucky_slots" },
                ConflictDecisions = new Dictionary<string, ConflictAction>(StringComparer.OrdinalIgnoreCase)
                {
                    ["lucky_slots"] = ConflictAction.Overwrite
                }
            });
            var warn = Assert.Single(overwritePlan.BlockingRisks);
            Assert.Equal("warn", warn.Level);
            Assert.Equal("lucky_slots", warn.ItemId);
        }

        [Fact]
        public void Build_DisabledBepInEx_SetsWasDisabledTrue()
        {
            var catalog = CreateCatalog();
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Installed,
                BaseVersion = "3.0.0",
                InstalledMods = new Dictionary<string, InstalledModInfo>(StringComparer.OrdinalIgnoreCase)
                {
                    ["QuickAction"] = new InstalledModInfo
                    {
                        ItemId = "QuickAction",
                        Version = "unknown",
                        IsDisabled = true
                    },
                    ["RedAlertTowers"] = new InstalledModInfo
                    {
                        ItemId = "RedAlertTowers",
                        Version = "1.3.0",
                        IsDisabled = true
                    }
                }
            };

            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "QuickAction" }
            });

            var conflict = Assert.Single(plan.Conflicts);
            Assert.Equal(ConflictKind.Upgrade, conflict.Kind);
            Assert.True(conflict.WasDisabled);
            Assert.Equal(ConflictAction.Overwrite, conflict.DefaultAction);

            var unselected = Assert.Single(plan.UnselectedInstalled);
            Assert.Equal("RedAlertTowers", unselected.Mod.Id);
            Assert.True(unselected.WasDisabled);
            Assert.Equal(UnselectedAction.Keep, unselected.Action);
            Assert.DoesNotContain(plan.UnselectedInstalled, u => u.Mod.Id == "base");
        }

        [Fact]
        public void CollectRisks_TriggersForMissingBaseHighRiskInstallAndRiskyUninstall()
        {
            var catalog = CreateCatalog();
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.NotInstalled,
                InstalledMods = new Dictionary<string, InstalledModInfo>(StringComparer.OrdinalIgnoreCase)
                {
                    ["RedAlertTowers"] = new InstalledModInfo
                    {
                        ItemId = "RedAlertTowers",
                        Version = "1.3.8"
                    }
                }
            };

            var plan = InstallPlanner.Build(catalog, scan, new PlanInput
            {
                SelectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ItemOneCell" },
                UnselectedDecisions = new Dictionary<string, UnselectedAction>(StringComparer.OrdinalIgnoreCase)
                {
                    ["RedAlertTowers"] = UnselectedAction.Uninstall
                }
            });

            Assert.DoesNotContain(plan.UnselectedInstalled, u => u.Mod.Id == "base");
            Assert.Equal(3, plan.BlockingRisks.Count);
            Assert.Contains(plan.BlockingRisks, r => r.Level == "danger" && r.ItemId == "base");
            Assert.Contains(plan.BlockingRisks, r => r.Level == "danger" && r.ItemId == "ItemOneCell" && r.Title == "单格存档风险");
            Assert.Contains(plan.BlockingRisks, r => r.Level == "danger" && r.ItemId == "RedAlertTowers" && r.Title == "防御塔存档风险");
        }

        [Fact]
        public void CollectUninstallRisks_IncludesPurgeBaseAndHighRiskMods()
        {
            var catalog = CreateCatalog();
            var scan = new LocalScanResult
            {
                BaseState = BaseInstallState.Installed,
                BaseVersion = "3.0.0",
                InstalledMods = new Dictionary<string, InstalledModInfo>(StringComparer.OrdinalIgnoreCase)
                {
                    ["ItemOneCell"] = new InstalledModInfo
                    {
                        ItemId = "ItemOneCell",
                        Version = "1.0.0"
                    }
                }
            };

            var purgeRisks = InstallPlanner.CollectUninstallRisks(catalog, scan, Array.Empty<string>(), purgeAll: true);
            Assert.Contains(purgeRisks, r => r.Level == "warn" && r.ItemId == "base" && r.Body.Contains("BepInEx"));
            Assert.Contains(
                purgeRisks,
                r => r.Level == "danger" && r.ItemId == "ItemOneCell" && r.Title == "单格存档风险" && r.Body.Contains("物品位置"));

            var baseOnlyRisks = InstallPlanner.CollectUninstallRisks(catalog, scan, new[] { "base" }, purgeAll: false);
            var baseWarn = Assert.Single(baseOnlyRisks);
            Assert.Equal("warn", baseWarn.Level);
            Assert.Equal("base", baseWarn.ItemId);

            var harmlessRisks = InstallPlanner.CollectUninstallRisks(catalog, scan, new[] { "lucky_slots" }, purgeAll: false);
            var genericWarn = Assert.Single(harmlessRisks);
            Assert.Equal("warn", genericWarn.Level);
            Assert.Contains("Lucky Slots", genericWarn.Body);
        }

        private static CatalogDocument CreateCatalog()
        {
            return new CatalogDocument
            {
                SuiteVersion = "3.0.0",
                BaseVersion = "3.0.0",
                GameAppId = "4164790",
                DouyinUrl = "https://v.douyin.com/z99n5ZQfkyw/",
                Items = new List<CatalogItem>
                {
                    new CatalogItem
                    {
                        Id = "base",
                        Format = "base",
                        Category = "core",
                        Name = "BepInEx 基座",
                        Version = "3.0.0",
                        PayloadPath = "base/SurvivalLog.Base.zip"
                    },
                    new CatalogItem
                    {
                        Id = "QuickAction",
                        Format = "bepinex",
                        Category = "qol",
                        Name = "QuickAction",
                        Version = "1.4.0",
                        DllName = "SurvivalLog.QuickAction.dll",
                        PayloadPath = "bepinex/QuickAction.zip"
                    },
                    new CatalogItem
                    {
                        Id = "ItemOneCell",
                        Format = "bepinex",
                        Category = "balance",
                        Name = "ItemOneCell",
                        Version = "1.0.0",
                        DllName = "SurvivalLog.ItemOneCell.dll",
                        PayloadPath = "bepinex/ItemOneCell.zip",
                        RiskLevel = "high",
                        RiskTitle = "单格存档风险",
                        RiskText = "卸载后物品位置可能发生重叠。"
                    },
                    new CatalogItem
                    {
                        Id = "RedAlertTowers",
                        Format = "bepinex",
                        Category = "content",
                        Name = "RedAlertTowers",
                        Version = "1.3.8",
                        DllName = "SurvivalLog.RedAlertTowers.dll",
                        PayloadPath = "bepinex/RedAlertTowers.zip",
                        RiskLevel = "med",
                        RiskTitle = "防御塔存档风险",
                        RiskText = "卸载前请先拆除已建防御塔。"
                    },
                    new CatalogItem
                    {
                        Id = "lucky_slots",
                        Format = "official",
                        Category = "content",
                        Name = "Lucky Slots",
                        Version = "1.0.0",
                        OfficialId = "com.local.survivallog.lucky_slots",
                        FolderName = "lucky_slots",
                        PayloadPath = "official/lucky_slots.zip"
                    }
                }
            };
        }
    }
}