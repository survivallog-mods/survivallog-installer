using System;
using System.Collections.Generic;
using SurvivalLog.Installer.Core.Catalog;

namespace SurvivalLog.Installer.Core.Plan
{
    public enum ConflictKind
    {
        BaseLegacy,
        BaseBroken,
        Upgrade,
        SameVersion,
        Downgrade,
        WorkshopOnly,
        DualLocalAndWorkshop
    }

    public enum ConflictAction
    {
        Overwrite,
        Skip,
        RemoveLocalUseWorkshop
    }

    public enum UnselectedAction
    {
        Keep,
        Uninstall
    }

    public sealed class PlanInput
    {
        public HashSet<string> SelectedIds { get; set; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, ConflictAction> ConflictDecisions { get; set; } =
            new Dictionary<string, ConflictAction>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, UnselectedAction> UnselectedDecisions { get; set; } =
            new Dictionary<string, UnselectedAction>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class ConflictItem
    {
        public CatalogItem Mod { get; set; }
        public ConflictKind Kind { get; set; }
        public string LocalVersion { get; set; } = string.Empty;
        public bool WasDisabled { get; set; }
        public bool IsDowngrade { get; set; }
        public string WorkshopItemId { get; set; }
        public string WorkshopVersion { get; set; }
        public List<string> BaseMissingParts { get; set; } = new List<string>();
        public ConflictAction DefaultAction { get; set; }
        public ConflictAction Action { get; set; }
        public List<ConflictAction> AllowedActions { get; set; } = new List<ConflictAction>();
    }

    public sealed class UnselectedInstalledItem
    {
        public CatalogItem Mod { get; set; }
        public string LocalVersion { get; set; } = string.Empty;
        public bool WasDisabled { get; set; }
        public UnselectedAction Action { get; set; } = UnselectedAction.Keep;
    }

    public sealed class RiskNotice
    {
        public string Level { get; set; }
        public string Title { get; set; }
        public string Body { get; set; }
        public string ItemId { get; set; }
    }

    public sealed class InstallPlan
    {
        public List<CatalogItem> FreshInstalls { get; set; } = new List<CatalogItem>();
        public List<ConflictItem> Conflicts { get; set; } = new List<ConflictItem>();
        public List<UnselectedInstalledItem> UnselectedInstalled { get; set; } = new List<UnselectedInstalledItem>();
        public List<RiskNotice> BlockingRisks { get; set; } = new List<RiskNotice>();
    }
}