using System;
using System.Collections.Generic;
using SurvivalLog.Installer.Core.Scan;

namespace SurvivalLog.Installer.Core.Workshop
{
    public enum WorkshopItemKind
    {
        OfficialNative,
        BepInExZip,
        BepInExDirectory,
        LooseDll,
        Orphaned,
        Unsupported
    }

    public enum WorkshopItemStatus
    {
        NotInstalled,
        Installed,
        UpdateAvailable,
        Orphaned,
        Official,
        Unsupported
    }

    public enum UnsupportedReason
    {
        None,
        UnsupportedArchiveFormat,
        MultipleArchives,
        CorruptOrEncryptedArchive,
        UnsafePath,
        NestedOfficialManifest,
        OnlyBaseOrEmpty,
        UnrecognizedStructure
    }

    public enum WorkshopConflictKind
    {
        SamePathExisting,
        SamePathDisabled,
        DuplicateDllElsewhere,
        DuplicateDllDisabledElsewhere,
        ExternallyModifiedOnUpdate
    }

    public enum WorkshopItemDecision
    {
        Overwrite,
        Skip
    }

    public enum ModifiedUninstallDecision
    {
        Delete,
        KeepFileDetachLedger
    }

    public sealed class PlannedFileEntry
    {
        public string SourceEntryName { get; set; }
        public string SourceDiskPath { get; set; }
        public string TargetRelPath { get; set; }
        public bool IsConfig { get; set; }
        public long SizeBytes { get; set; }
    }

    public sealed class WorkshopClassificationResult
    {
        public WorkshopItemKind Kind { get; set; }
        public UnsupportedReason UnsupportedReason { get; set; }
        public string UnsupportedMessage { get; set; }
        public string SourceArchivePath { get; set; }
        public string FallbackTitle { get; set; }
        public string ReadmeText { get; set; }
        public long TotalSizeBytes { get; set; }
        public bool HasPatchers { get; set; }
        public bool HasOfficialManifest { get; set; }
        public bool HasCompanionOfficialMod { get; set; }
        public List<PlannedFileEntry> Files { get; set; } = new List<PlannedFileEntry>();
        public List<string> StrippedBaseFiles { get; set; } = new List<string>();
        public List<string> IgnoredFiles { get; set; } = new List<string>();
    }

    public sealed class WorkshopConflict
    {
        public WorkshopConflictKind Kind { get; set; }
        public string TargetRelPath { get; set; }
        public string ExistingRelPath { get; set; }
        public string ExistingOwnerWorkshopId { get; set; }
        public string Reason { get; set; }
    }

    public sealed class IntraBatchCollision
    {
        public string CollisionKey { get; set; }
        public string Reason { get; set; }
        public List<string> WorkshopIds { get; set; } = new List<string>();
    }

    public sealed class AcfWorkshopItem
    {
        public string WorkshopId { get; set; }
        public string Manifest { get; set; }
        public long TimeUpdated { get; set; }
        public long Size { get; set; }
    }

    public sealed class WorkshopMetaEntry
    {
        public string WorkshopId { get; set; }
        public string Title { get; set; }
        public string PreviewUrl { get; set; }
        public long TimeUpdated { get; set; }
        public long FileSize { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
        public DateTime FetchedAtUtc { get; set; }
        public string CoverFile { get; set; }
    }

    public sealed class WorkshopItemInfo
    {
        public string WorkshopId { get; set; }
        public string ItemDir { get; set; }
        public WorkshopItemKind Kind { get; set; }
        public WorkshopItemStatus Status { get; set; }
        public UnsupportedReason UnsupportedReason { get; set; }
        public string UnsupportedMessage { get; set; }
        public string FallbackTitle { get; set; }
        public string Title { get; set; }
        public string ReadmeText { get; set; }
        public long TotalSizeBytes { get; set; }
        public string AcfManifest { get; set; }
        public long AcfTimeUpdated { get; set; }
        public string ContentFingerprint { get; set; }
        public DateTime? InstalledAtUtc { get; set; }
        public bool HasPatchers { get; set; }
        public bool HasOfficialManifest { get; set; }
        public bool HasCompanionOfficialMod { get; set; }
        public bool HasDisabledNotice { get; set; }
        public bool HasCover { get; set; }
        public string CoverVersionToken { get; set; }
        public List<PlannedFileEntry> Files { get; set; } = new List<PlannedFileEntry>();
        public List<string> StrippedBaseFiles { get; set; } = new List<string>();
        public List<string> IgnoredFiles { get; set; } = new List<string>();
        public List<string> LedgerFiles { get; set; } = new List<string>();
    }

    public sealed class WorkshopScanResult
    {
        public string GameDir { get; set; } = string.Empty;
        public bool ValidGameDir { get; set; }
        public bool GameRunning { get; set; }
        public BaseInstallState BaseState { get; set; }
        public string BaseVersion { get; set; } = string.Empty;
        public List<string> BaseMissingParts { get; set; } = new List<string>();
        public List<string> WorkshopAppDirs { get; set; } = new List<string>();
        public List<WorkshopItemInfo> Items { get; set; } = new List<WorkshopItemInfo>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class WorkshopSyncItemPlan
    {
        public string WorkshopId { get; set; }
        public string Title { get; set; }
        public bool IsUpdate { get; set; }
        public bool HasPatchers { get; set; }
        public bool HasOfficialManifest { get; set; }
        public bool HasCompanionOfficialMod { get; set; }
        public List<PlannedFileEntry> Files { get; set; } = new List<PlannedFileEntry>();
        public List<string> StrippedBaseFiles { get; set; } = new List<string>();
        public List<WorkshopConflict> Conflicts { get; set; } = new List<WorkshopConflict>();
    }

    public sealed class WorkshopSyncPlan
    {
        public bool IncludeBase { get; set; }
        public bool BaseAlreadyInstalled { get; set; }
        public bool HasMissingBaseRisk { get; set; }
        public bool HasPatcherRisk { get; set; }
        public List<WorkshopSyncItemPlan> Items { get; set; } = new List<WorkshopSyncItemPlan>();
        public List<IntraBatchCollision> IntraBatchCollisions { get; set; } = new List<IntraBatchCollision>();
    }

    public sealed class WorkshopUninstallFileCheck
    {
        public string RelPath { get; set; }
        public bool ExistsOnDisk { get; set; }
        public string ExpectedSha256 { get; set; }
        public string ActualSha256 { get; set; }
        public bool IsExternallyModified { get; set; }
        public bool IsDisabledCopy { get; set; }
    }

    public sealed class WorkshopUninstallItemPlan
    {
        public string WorkshopId { get; set; }
        public string Title { get; set; }
        public bool IsOrphaned { get; set; }
        public List<WorkshopUninstallFileCheck> Files { get; set; } = new List<WorkshopUninstallFileCheck>();
        public bool HasExternallyModifiedFiles { get; set; }
    }

    public sealed class WorkshopUninstallPlan
    {
        public List<WorkshopUninstallItemPlan> Items { get; set; } = new List<WorkshopUninstallItemPlan>();
    }

    public sealed class WorkshopExecutionSummary
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public bool BaseInstalled { get; set; }
        public int InstalledCount { get; set; }
        public int UpdatedCount { get; set; }
        public int SkippedCount { get; set; }
        public int UninstalledCount { get; set; }
        public int DetachedCount { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }
}
