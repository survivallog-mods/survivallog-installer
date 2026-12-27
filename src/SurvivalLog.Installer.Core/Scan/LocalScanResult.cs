using System;
using System.Collections.Generic;

namespace SurvivalLog.Installer.Core.Scan
{
    public enum BaseInstallState
    {
        NotInstalled,
        Broken,
        Installed
    }

    public sealed class InstalledModInfo
    {
        public string ItemId { get; set; }
        public string Version { get; set; }
        public bool IsDisabled { get; set; }
        public string ActualPath { get; set; }
    }

    public sealed class WorkshopOfficialInfo
    {
        public string OfficialId { get; set; }
        public string WorkshopItemId { get; set; }
        public string Version { get; set; }
        public string DirectoryPath { get; set; }
    }

    public sealed class LocalScanResult
    {
        public string GameDir { get; set; } = string.Empty;
        public bool ValidGameDir { get; set; }
        public bool GameRunning { get; set; }
        public BaseInstallState BaseState { get; set; }
        public string BaseVersion { get; set; } = string.Empty;
        public List<string> BaseMissingParts { get; set; } = new List<string>();
        public Dictionary<string, InstalledModInfo> InstalledMods { get; set; } =
            new Dictionary<string, InstalledModInfo>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, WorkshopOfficialInfo> WorkshopOfficialMods { get; set; } =
            new Dictionary<string, WorkshopOfficialInfo>(StringComparer.OrdinalIgnoreCase);
        public bool HasQuickActionCfg { get; set; }
        public Dictionary<string, bool> QuickActionSubStates { get; set; } =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public List<string> ScanWarnings { get; set; } = new List<string>();
    }
}
