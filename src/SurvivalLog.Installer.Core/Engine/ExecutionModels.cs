using System.Collections.Generic;

namespace SurvivalLog.Installer.Core.Engine
{
    public sealed class ProgressEvent
    {
        public int Percent { get; set; }
        public string Stage { get; set; }
        public string LogLevel { get; set; }
        public string Message { get; set; }
    }

    public sealed class InstallExecutionOptions
    {
        public Dictionary<string, bool> QuickActionSubs { get; set; }
        public bool QuickActionSubModified { get; set; }
        public bool SkipProcessCheckForTest { get; set; }
    }

    public sealed class ExecutionSummary
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public int Added { get; set; }
        public int Overwritten { get; set; }
        public int Skipped { get; set; }
        public int Uninstalled { get; set; }
        public bool WroteBepInEx { get; set; }
        public bool WroteOfficial { get; set; }
    }
}
