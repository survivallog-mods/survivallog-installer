using System;
using System.Collections.Generic;
using SurvivalLog.Installer.Core.Catalog;
using SurvivalLog.Installer.Core.Scan;

namespace SurvivalLog.Installer.Core.Plan
{
    public static class InstallPlanner
    {
        private static readonly ConflictAction[] TwoWayActions =
        {
            ConflictAction.Skip,
            ConflictAction.Overwrite
        };

        private static readonly ConflictAction[] ThreeWayActions =
        {
            ConflictAction.RemoveLocalUseWorkshop,
            ConflictAction.Skip,
            ConflictAction.Overwrite
        };

        public static InstallPlan Build(CatalogDocument catalog, LocalScanResult scan, PlanInput input)
        {
            if (catalog == null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            if (scan == null)
            {
                throw new ArgumentNullException(nameof(scan));
            }

            var effectiveInput = input ?? new PlanInput();
            var selectedIds = ToIgnoreCaseSet(effectiveInput.SelectedIds);
            var conflictDecisions = ToIgnoreCaseDict(effectiveInput.ConflictDecisions);
            var unselectedDecisions = ToIgnoreCaseDict(effectiveInput.UnselectedDecisions);

            var plan = new InstallPlan();

            foreach (var item in catalog.Items)
            {
                var isBase = IsFormat(item, "base");

                if (selectedIds.Contains(item.Id))
                {
                    var conflict = ClassifySelected(catalog, item, scan, isBase);
                    if (conflict == null)
                    {
                        plan.FreshInstalls.Add(item);
                    }
                    else
                    {
                        conflict.Action = ResolveConflictAction(item.Id, conflict, conflictDecisions);
                        plan.Conflicts.Add(conflict);
                    }
                }
                else if (!isBase && scan.InstalledMods.TryGetValue(item.Id, out var localInfo))
                {
                    var action = unselectedDecisions.TryGetValue(item.Id, out var chosen)
                        ? chosen
                        : UnselectedAction.Keep;

                    plan.UnselectedInstalled.Add(new UnselectedInstalledItem
                    {
                        Mod = item,
                        LocalVersion = localInfo.Version ?? string.Empty,
                        WasDisabled = localInfo.IsDisabled,
                        Action = action
                    });
                }
            }

            plan.BlockingRisks = CollectRisks(plan, scan);
            return plan;
        }

        public static List<RiskNotice> CollectRisks(InstallPlan plan, LocalScanResult scan)
        {
            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            if (scan == null)
            {
                throw new ArgumentNullException(nameof(scan));
            }

            var risks = new List<RiskNotice>();
            var writes = new List<CatalogItem>();

            foreach (var item in plan.FreshInstalls)
            {
                writes.Add(item);
            }

            foreach (var conflict in plan.Conflicts)
            {
                if (conflict.Action == ConflictAction.Overwrite)
                {
                    writes.Add(conflict.Mod);
                }
            }

            var writesBase = false;
            var writesBepInEx = false;
            foreach (var item in writes)
            {
                if (IsFormat(item, "base"))
                {
                    writesBase = true;
                }
                else if (IsFormat(item, "bepinex"))
                {
                    writesBepInEx = true;
                }
            }

            if (writesBepInEx && !writesBase && scan.BaseState != BaseInstallState.Installed)
            {
                var stateText = scan.BaseState == BaseInstallState.Broken ? "不完整" : "未安装";
                risks.Add(new RiskNotice
                {
                    Level = "danger",
                    ItemId = "base",
                    Title = "缺少 BepInEx 基座",
                    Body = $"当前 BepInEx 基座{stateText}，且本次未勾选安装基座；所选 BepInEx 插件将无法加载生效。"
                });
            }

            foreach (var item in writes)
            {
                if (IsRiskLevel(item, "high"))
                {
                    risks.Add(new RiskNotice
                    {
                        Level = "danger",
                        ItemId = item.Id,
                        Title = FirstNonBlank(item.RiskTitle, $"高风险模组：{item.Name}"),
                        Body = FirstNonBlank(item.RiskText, $"将安装高风险模组「{item.Name}」，请确认已知晓风险。")
                    });
                }
            }

            foreach (var conflict in plan.Conflicts)
            {
                if (conflict.Action != ConflictAction.Overwrite)
                {
                    continue;
                }

                if (conflict.IsDowngrade)
                {
                    risks.Add(new RiskNotice
                    {
                        Level = "danger",
                        ItemId = conflict.Mod.Id,
                        Title = $"覆盖降级：{conflict.Mod.Name}",
                        Body = $"本地版本 {conflict.LocalVersion} 高于安装包版本 {conflict.Mod.Version}，继续覆盖将执行降级。"
                    });
                }

                if (conflict.Kind == ConflictKind.WorkshopOnly || conflict.Kind == ConflictKind.DualLocalAndWorkshop)
                {
                    var wsLabel = string.IsNullOrWhiteSpace(conflict.WorkshopVersion)
                        ? "未知版本"
                        : conflict.WorkshopVersion;
                    risks.Add(new RiskNotice
                    {
                        Level = "warn",
                        ItemId = conflict.Mod.Id,
                        Title = $"覆盖创意工坊模组：{conflict.Mod.Name}",
                        Body = $"写入本地副本后可能遮盖创意工坊版本（{wsLabel}）的自动更新。"
                    });
                }
            }

            foreach (var unselected in plan.UnselectedInstalled)
            {
                if (unselected.Action != UnselectedAction.Uninstall)
                {
                    continue;
                }

                var mod = unselected.Mod;
                if (IsRiskLevel(mod, "high") || IsRiskLevel(mod, "med"))
                {
                    risks.Add(new RiskNotice
                    {
                        Level = "danger",
                        ItemId = mod.Id,
                        Title = FirstNonBlank(mod.RiskTitle, $"卸载风险：{mod.Name}"),
                        Body = FirstNonBlank(mod.RiskText, $"将顺带卸载「{mod.Name}」，可能影响现有存档。")
                    });
                }
            }

            return risks;
        }

        public static List<RiskNotice> CollectUninstallRisks(
            CatalogDocument catalog,
            LocalScanResult scan,
            IEnumerable<string> idsToRemove,
            bool purgeAll)
        {
            if (catalog == null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            if (scan == null)
            {
                throw new ArgumentNullException(nameof(scan));
            }

            var targetIds = ToIgnoreCaseSet(idsToRemove);
            if (purgeAll)
            {
                foreach (var installedId in scan.InstalledMods.Keys)
                {
                    targetIds.Add(installedId);
                }
            }

            var risks = new List<RiskNotice>();
            if ((purgeAll || targetIds.Contains("base")) && scan.BaseState != BaseInstallState.NotInstalled)
            {
                risks.Add(new RiskNotice
                {
                    Level = "warn",
                    ItemId = "base",
                    Title = "移除 BepInEx 基座",
                    Body = "移除基座将导致全部 BepInEx 插件停用；不会删除游戏存档、.cfg 配置文件及第三方模组。"
                });
            }

            var pendingNames = new List<string>();
            foreach (var item in catalog.Items)
            {
                if (IsFormat(item, "base") || !targetIds.Contains(item.Id))
                {
                    continue;
                }

                pendingNames.Add(item.Name);
                if (IsRiskLevel(item, "high") || IsRiskLevel(item, "med"))
                {
                    risks.Add(new RiskNotice
                    {
                        Level = "danger",
                        ItemId = item.Id,
                        Title = FirstNonBlank(item.RiskTitle, $"卸载风险：{item.Name}"),
                        Body = FirstNonBlank(item.RiskText, $"将卸载「{item.Name}」，可能影响现有存档。")
                    });
                }
            }

            if (risks.Count == 0 && pendingNames.Count > 0)
            {
                risks.Add(new RiskNotice
                {
                    Level = "warn",
                    ItemId = string.Empty,
                    Title = "确认卸载所选模组",
                    Body = $"即将卸载：{string.Join("、", pendingNames)}；游戏存档与配置文件将被保留。"
                });
            }

            return risks;
        }

        private static ConflictItem ClassifySelected(CatalogDocument catalog, CatalogItem item, LocalScanResult scan, bool isBase)
        {
            if (isBase)
            {
                return ClassifyBase(catalog, item, scan);
            }

            if (IsFormat(item, "official"))
            {
                return ClassifyOfficial(item, scan);
            }

            if (scan.InstalledMods.TryGetValue(item.Id, out var localInfo))
            {
                return CreateVersionConflict(item, localInfo.Version, localInfo.IsDisabled);
            }

            return null;
        }

        private static ConflictItem ClassifyBase(CatalogDocument catalog, CatalogItem item, LocalScanResult scan)
        {
            if (scan.BaseState == BaseInstallState.NotInstalled)
            {
                return null;
            }

            if (scan.BaseState == BaseInstallState.Broken)
            {
                return new ConflictItem
                {
                    Mod = item,
                    Kind = ConflictKind.BaseBroken,
                    LocalVersion = scan.BaseVersion ?? string.Empty,
                    BaseMissingParts = scan.BaseMissingParts != null
                        ? new List<string>(scan.BaseMissingParts)
                        : new List<string>(),
                    DefaultAction = ConflictAction.Overwrite,
                    AllowedActions = new List<ConflictAction>(TwoWayActions)
                };
            }

            if (string.Equals(scan.BaseVersion, "legacy", StringComparison.OrdinalIgnoreCase))
            {
                return new ConflictItem
                {
                    Mod = item,
                    Kind = ConflictKind.BaseLegacy,
                    LocalVersion = scan.BaseVersion,
                    IsDowngrade = false,
                    DefaultAction = ConflictAction.Overwrite,
                    AllowedActions = new List<ConflictAction>(TwoWayActions)
                };
            }

            var targetBaseVersion = !string.IsNullOrWhiteSpace(catalog.BaseVersion) ? catalog.BaseVersion : item.Version;
            return CreateVersionConflict(item, scan.BaseVersion, wasDisabled: false, targetVersion: targetBaseVersion);
        }

        private static ConflictItem ClassifyOfficial(CatalogItem item, LocalScanResult scan)
        {
            var hasLocal = scan.InstalledMods.TryGetValue(item.Id, out var localInfo);
            WorkshopOfficialInfo wsInfo = null;
            var hasWs = !string.IsNullOrEmpty(item.OfficialId) &&
                        scan.WorkshopOfficialMods.TryGetValue(item.OfficialId, out wsInfo);

            if (hasLocal && hasWs)
            {
                return new ConflictItem
                {
                    Mod = item,
                    Kind = ConflictKind.DualLocalAndWorkshop,
                    LocalVersion = localInfo.Version ?? string.Empty,
                    WasDisabled = localInfo.IsDisabled,
                    WorkshopItemId = wsInfo.WorkshopItemId,
                    WorkshopVersion = wsInfo.Version,
                    IsDowngrade = CompareVersions(localInfo.Version, item.Version) > 0,
                    DefaultAction = ConflictAction.RemoveLocalUseWorkshop,
                    AllowedActions = new List<ConflictAction>(ThreeWayActions)
                };
            }

            if (hasWs)
            {
                return new ConflictItem
                {
                    Mod = item,
                    Kind = ConflictKind.WorkshopOnly,
                    WorkshopItemId = wsInfo.WorkshopItemId,
                    WorkshopVersion = wsInfo.Version,
                    IsDowngrade = false,
                    DefaultAction = ConflictAction.Skip,
                    AllowedActions = new List<ConflictAction>(TwoWayActions)
                };
            }

            if (hasLocal)
            {
                return CreateVersionConflict(item, localInfo.Version, localInfo.IsDisabled);
            }

            return null;
        }

        private static ConflictItem CreateVersionConflict(CatalogItem item, string localVersion, bool wasDisabled, string targetVersion = null)
        {
            var effectiveTarget = !string.IsNullOrWhiteSpace(targetVersion) ? targetVersion : item.Version;
            var cmp = CompareVersions(localVersion, effectiveTarget);
            ConflictKind kind;
            if (cmp > 0)
            {
                kind = ConflictKind.Downgrade;
            }
            else if (cmp == 0)
            {
                kind = ConflictKind.SameVersion;
            }
            else
            {
                kind = ConflictKind.Upgrade;
            }

            var isDowngrade = kind == ConflictKind.Downgrade;
            return new ConflictItem
            {
                Mod = item,
                Kind = kind,
                LocalVersion = localVersion ?? string.Empty,
                WasDisabled = wasDisabled,
                IsDowngrade = isDowngrade,
                DefaultAction = isDowngrade ? ConflictAction.Skip : ConflictAction.Overwrite,
                AllowedActions = new List<ConflictAction>(TwoWayActions)
            };
        }

        private static ConflictAction ResolveConflictAction(
            string itemId,
            ConflictItem conflict,
            Dictionary<string, ConflictAction> decisions)
        {
            if (decisions.TryGetValue(itemId, out var chosen) && conflict.AllowedActions.Contains(chosen))
            {
                return chosen;
            }

            return conflict.DefaultAction;
        }

        private static int CompareVersions(string localVersion, string packageVersion)
        {
            if (string.IsNullOrWhiteSpace(localVersion) ||
                string.Equals(localVersion, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                return -1;
            }

            return SemVer.Compare(localVersion, packageVersion);
        }

        private static bool IsFormat(CatalogItem item, string expected)
        {
            return string.Equals(item.Format, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRiskLevel(CatalogItem item, string expected)
        {
            return string.Equals(item.RiskLevel, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static string FirstNonBlank(string primary, string fallback)
        {
            return string.IsNullOrWhiteSpace(primary) ? fallback : primary;
        }

        private static HashSet<string> ToIgnoreCaseSet(IEnumerable<string> values)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (values == null)
            {
                return set;
            }

            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    set.Add(value);
                }
            }

            return set;
        }

        private static Dictionary<string, T> ToIgnoreCaseDict<T>(Dictionary<string, T> source)
        {
            var dict = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            if (source == null)
            {
                return dict;
            }

            foreach (var pair in source)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                {
                    dict[pair.Key] = pair.Value;
                }
            }

            return dict;
        }
    }
}