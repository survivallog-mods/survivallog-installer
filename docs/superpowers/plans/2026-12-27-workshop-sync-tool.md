# 《生存日志》创意工坊 MOD 同步助手（项目 B）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在 `E:\Game\Mod\survivallog-installer\` 中构建并打包单文件绿色工具 `dist\生存日志工坊MOD同步助手_v1.0.0.exe`（内置 `BepInEx` 基座、自动扫描 Steam AppID `4164790` 工坊订阅、拉取并缓存封面/标题、执行白名单安全同步/更新/无痕卸载与残留清理）。

**Architecture:** 复用现有 `SurvivalLog.Installer.Core`（扩充 `Workshop/` 命名空间）与 `SLPK0001` 尾部附加载荷机制（只打包 1 项内置基座 `SurvivalLog.Base.zip`），新增独立 `.NET Framework 4.8 x64 + WebView2` 桌面宿主 `SurvivalLog.WorkshopTool.App` 及单页卡片工作台前端，配合 `tools/pack-workshop.ps1` 与空目录单文件 E2E 回归脚本 `tools/test_workshop_tool.ps1`。

**Tech Stack:** C# / .NET Framework 4.8 (`net48 x64`, `LangVersion=latest`), `Newtonsoft.Json 13.0.1`, `Microsoft.Web.WebView2 1.0.4443.33`, `System.IO.Compression`, `System.Net.Http`, xUnit (`SurvivalLog.Installer.Tests`), Vanilla ES6 HTML/CSS/JS, PowerShell 5.1.

**Spec:** `docs/superpowers/specs/2026-12-27-workshop-sync-tool-design.md`（并遵循 `docs/adr/001`–`004`）

## Global Constraints

- 构建与测试工具链固定使用便携 SDK：`E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe`；全程 0 警告 0 错误。
- 代码规模约束：核心模块与页面模块每文件 ≤ 500 行，辅助工具文件 ≤ 300 行。
- 严格零新增第三方 NuGet 依赖（仅允许添加 `net48` 内置框架引用 `System.Net.Http`；禁止引入 `SharpCompress` / `7z`）。
- 工坊同步写盘严格执行三子树白名单：`BepInEx/plugins/**`、`BepInEx/patchers/**`、`BepInEx/config/**`（且禁止写 `BepInEx/config/BepInEx.cfg`、`BepInEx/.sl_base_version`、`BepInEx/.sl_workshop_ledger.json`）；内置基座部署走 `InstallEngine` 独立基座路径。
- 所有写磁盘 JSON/CFG/标记均经 `FileOps.WriteUtf8NoBomAtomic`（UTF-8 无 BOM + 清除只读属性 + 原子替换）；`.cfg` 安装遵循 `onlyifdoesntexist` 且卸载绝不删除。
- 冲突决策以 `workshopId` 为条目级原子粒度（禁止半跳过落盘），且绝不静默覆盖或静默删除被外部修改（`sha256` 变更）的文件。
- WebView2 严禁外域导航与外域静态资源直连；封面图片经宿主下载校验后通过 `https://app.local/cover/<workshopId>` 本地流供给。
- 高 DPI 窗口默认逻辑尺寸 `1140×780`（最小 `900×620`），通过 Win32 `GetDpiForWindow` 缩放，配备原生 `StartupOverlay` 零黑屏启动遮罩与深色标题栏，底部仅留抖音主页跳转链接（无二维码）。
- 严禁触碰或结束用户正在运行的真实 `SurvivalLog.exe` 进程；自动化回归一律在独立临时沙箱目录 + `--skip-process-check` 下运行。

## Review Focus

1. **GBK/CP936 编码的 `说明.txt` 与含 Zip Slip `../` 的恶意第三方压缩包**：读取非 UTF-8 中文说明时不抛出异常且正确回退 GBK；任何含路径穿越条目或非法绝对路径的压缩包直接判为 `Unsupported`（`CorruptOrEncryptedArchive` / `UnsafePath`）而非静默跳过或崩溃 → 锁定于 **Task 2** 测试。
2. **损坏或半截的 `appworkshop_4164790.acf` 与 `.sl_workshop_ledger.json`**：Steam 异常关闭或断电留下的截断 VDF/JSON 绝不能导致工具启动崩溃，必须记录可读 warning 并优雅降级扫描（ACF 损坏时回退 `contentFingerprint`） → 锁定于 **Task 1** 与 **Task 3** 测试。
3. **只读文件覆盖与卸载期间磁盘文件被外部（`ModCenter` / 项目 A）替换**：覆盖前自动清除目标文件只读属性；卸载或更新清理前校验台账 `sha256`，不一致时拒绝静默删除，改为要求显式 `delete` 或 `keepFileDetachLedger` → 锁定于 **Task 4** 测试。
4. **Steam API 超时、返回 HTML 劫持页或超大封面图（>5 MB / 非图片 MIME）**：必须安全拒绝且不写入脏缓存、不阻塞本地扫描与同步 → 锁定于 **Task 5** 测试。
5. **UI 快速连点重入与同步进行中关闭窗口**：`_isExecuting` 并发锁防重复执行、`BeginInvoke` 防 WebView2 弹窗 COM 重入、`OnFormClosing` 拦截写入中关闭窗口并在完成后延迟释放资源 → 锁定于 **Task 6** 实现与校验。

---

### Task 1: Core Foundations — Models, ACF Parser, LocalScanner & ModCenter Reuse

**Files:**
- Modify: `src/SurvivalLog.Installer.Core/SurvivalLog.Installer.Core.csproj`
- Modify: `src/SurvivalLog.Installer.Core/Scan/LocalScanner.cs`
- Modify: `src/SurvivalLog.Installer.Core/Engine/ModCenterCoordinator.cs`
- Create: `src/SurvivalLog.Installer.Core/Workshop/WorkshopModels.cs`
- Create: `src/SurvivalLog.Installer.Core/Workshop/AcfParser.cs`
- Test: `src/SurvivalLog.Installer.Tests/WorkshopAcfTests.cs`

**Interfaces:**
- Consumes: `LocalScanner` (`BaseInstallState`, `BaseVersionMarkerRelPath`), `ModCenterCoordinator`, `FileOps.WriteUtf8NoBomAtomic`, `SteamLocator.TryNormalizePath`.
- Produces:
  - `LocalScanner.ScanBaseOnly(string gameDir, Func<string, bool> isRunningOverride = null) -> LocalScanResult`
  - `LocalScanner.TryReadModManifest(string modJsonPath, IList<string> warnings, out string officialId, out string version) -> bool`（改为 `internal` 供同程序集复用）
  - `ModCenterCoordinator.ClearDisabledMarker(string gameDir, string dllRelOrName) -> bool` 与 `RemoveConflictingPendingOps(string gameDir, string dllRelOrName, IList<string> warnings = null) -> int`（兼容 `Sub/Foo.dll` 与 `Sub\Foo.dll` 子目录路径归一，保持原有裸文件名调用行为 100% 兼容）
  - `WorkshopModels`：`WorkshopItemKind`、`WorkshopItemStatus`、`UnsupportedReason`、`PlannedFileEntry`、`WorkshopConflictKind`、`WorkshopConflict`、`IntraBatchCollision`、`WorkshopItemInfo`、`WorkshopScanResult`、`WorkshopSyncPlan`、`WorkshopUninstallPlan`、`WorkshopExecutionSummary`、`WorkshopItemDecision` (`Overwrite`, `Skip`)、`ModifiedUninstallDecision` (`Delete`, `KeepFileDetachLedger`)、`WorkshopMetaEntry`
  - `AcfParser.ParseInstalledItems(string acfContent, IList<string> warnings = null) -> Dictionary<string, AcfWorkshopItem>`（含 `WorkshopId`, `Manifest`, `TimeUpdated`, `Size`）与 `AcfParser.TryReadFromWorkshopContentDir(string workshopAppContentDir, IList<string> warnings = null)`

- [ ] **Step 1: 在 `SurvivalLog.Installer.Core.csproj` 添加 `<Reference Include="System.Net.Http" />`**

- [ ] **Step 2: 编写 `WorkshopAcfTests.cs` 失败测试**

覆盖：
- `ParseInstalledItems_ExtractsManifestTimeUpdatedAndSize`（标准 Steam `appworkshop_4164790.acf` 含 `WorkshopItemsInstalled` 与嵌套 `WorkshopItemDetails`，只提取已安装块）
- `ParseInstalledItems_HandlesTruncatedOrCorruptAcfWithoutThrowing`（Review Focus #2：半截大括号/乱码不抛异常且写入 `warnings`）
- `ScanBaseOnly_DetectsNotInstalledBrokenAndInstalled`
- `ModCenterCoordinator_HandlesSubfolderPluginSeparators`（`[DisabledTp]` 含 `Sub\Foo.dll = true` 与 `pending.json` 含 `plugins\Sub\Foo.dll.disabled` 均能匹配清除）

- [ ] **Step 3: 运行定向测试确认红灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj --filter WorkshopAcfTests`
Expected: FAIL（新增类型与方法尚未定义）

- [ ] **Step 4: 实现 `LocalScanner.ScanBaseOnly`、`internal TryReadModManifest`、`ModCenterCoordinator` 子目录分隔符归一、`WorkshopModels.cs` 与 `AcfParser.cs`**

要点：
- `AcfParser` 采用词法 token 扫描（支持引号字符串、转义 `\"`、`{`、`}`、忽略 `//` 注释），仅收集顶层 `"AppWorkshop"` → `"WorkshopItemsInstalled"` 下每个数字键的 `manifest` / `timeupdated` / `size`。
- `ModCenterCoordinator` 归一比较 `\` 与 `/` 时，写回 `[DisabledTp]` 保留原键名风格或规范 `/` 并设为 `false`；不破坏现有 `ConfigCoordinatorTests` 的所有断言。

- [ ] **Step 5: 运行全量单元测试确认绿灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj -c Release`
Expected: PASS（含全部既有 52 条 + 新增测试，0 警告 0 错误）

- [ ] **Step 6: Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add src/SurvivalLog.Installer.Core/SurvivalLog.Installer.Core.csproj src/SurvivalLog.Installer.Core/Scan/LocalScanner.cs src/SurvivalLog.Installer.Core/Engine/ModCenterCoordinator.cs src/SurvivalLog.Installer.Core/Workshop/WorkshopModels.cs src/SurvivalLog.Installer.Core/Workshop/AcfParser.cs src/SurvivalLog.Installer.Tests/WorkshopAcfTests.cs
git -C E:\Game\Mod\survivallog-installer commit -m "feat：新增工坊核心模型、ACF 解析器并扩展基座与 ModCenter 复用入口"
```

---

### Task 2: Workshop Archive Classifier & `BepInEx/` Whitelist Sandbox

**Files:**
- Create: `src/SurvivalLog.Installer.Core/Workshop/WorkshopArchiveClassifier.cs`
- Test: `src/SurvivalLog.Installer.Tests/WorkshopClassifierTests.cs`

**Interfaces:**
- Consumes: `LocalScanner.TryReadModManifest`, `SafeZipExtractor.NormalizeRelativePath`, `WorkshopModels`.
- Produces:
  - `WorkshopClassificationResult`：`Kind`, `UnsupportedReason`, `UnsupportedMessage`, `SourceArchivePath` (nullable), `FallbackTitle`, `ReadmeText`, `TotalSizeBytes`, `HasPatchers`, `Files` (`List<PlannedFileEntry>`, 每项含 `SourceEntryName` / `SourceDiskPath`, `TargetRelPath`, `IsConfig`, `SizeBytes`), `StrippedBaseFiles` (`List<string>`), `IgnoredFiles` (`List<string>`)
  - `WorkshopArchiveClassifier.Classify(string workshopItemDir, string workshopId, IList<string> warnings = null) -> WorkshopClassificationResult`
  - `WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath(string normalizedRelPath) -> bool`（静态白名单校验器，供 `WorkshopSyncEngine` 写盘前二次断言）

- [ ] **Step 1: 编写 `WorkshopClassifierTests.cs` 失败测试**

覆盖：
- `Classify_RootModJsonWithId_ReturnsOfficialNative`（校验根目录 `mod.json` 含 `id`）
- `Classify_NestedModJson_DoesNotReturnOfficialNative`（套在 `sub/mod.json` 时判 `Unsupported` 并提示嵌套 `mod.json`）
- `Classify_StandardZipWithWrapperAndBundledBase_StripsOutOfScopeAndProtectsBase`（`Pkg_v1/BepInEx/plugins/Foo.dll` + `Pkg_v1/winhttp.dll` + `Pkg_v1/version.dll` + `Pkg_v1/BepInEx/core/BepInEx.Core.dll` + `Pkg_v1/BepInEx/config/BepInEx.cfg` + `Pkg_v1/安装教程.txt` → 仅保留 `BepInEx/plugins/Foo.dll`，其余按基座保护/忽略分类，绝不放行任何 `BepInEx/` 外文件）
- `Classify_PluginsTopLevelZip_PrependsBepInExAndMarksConfig`（`plugins/Foo.dll` + `config/foo.cfg` → `BepInEx/plugins/Foo.dll` 与 `BepInEx/config/foo.cfg` `IsConfig=true`）
- `Classify_FlatZipAndLooseDll_ChecksPeHeaderAndMapsUnderPlugins`（合法 `MZ` 头 DLL 映射至 `BepInEx/plugins/<name>.dll`；纯 txt 无 DLL → `Unsupported`）
- `Classify_UnpackedBepInExDir_MapsCleanlyAndFlagsPatchers`（直接解包目录含 `BepInEx/patchers/P.dll` → `HasPatchers=true`）
- `Classify_RarMultiZipCorruptZipOnlyBaseZip_ReturnsSpecificUnsupportedReasons`
- `Classify_ZipSlipTraversalEntry_RejectedAsUnsafePath`（Review Focus #1：含 `../../SurvivalLog.exe` 的 zip 判 `Unsupported`）
- `Classify_GbkReadmeText_DecodesChineseWithoutThrowing`（Review Focus #1：GBK 字节编码的 `说明.txt` 正确解码并截断 ≤ 16 KB）

- [ ] **Step 2: 运行定向测试确认红灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj --filter WorkshopClassifierTests`
Expected: FAIL

- [ ] **Step 3: 实现 `WorkshopArchiveClassifier.cs`**

要点：
- 严格遵守 spec §4.2、§4.3 全部 5 条分类优先级与 `BepInEx/{plugins,patchers,config}` 三子树白名单（单独封禁 `BepInEx/config/BepInEx.cfg`、`.sl_base_version`、`.sl_workshop_ledger.json`、`LogOutput.log`）。
- 仅在检测到文件头前 2 字节为 `0x4D 0x5A` (`MZ`) 且不在基座 DLL 黑名单时视 `.dll` 为有效插件；读取 `说明.txt`/`README.txt`/`README.md` 时先用 `new UTF8Encoding(false, true)` 尝试严格 UTF-8，捕获 `DecoderFallbackException` 后回退 `Encoding.GetEncoding(936)`（再兜底 `Encoding.Default`），并按字符/字节上限 16 KB 截断。

- [ ] **Step 4: 运行全量单元测试确认绿灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj -c Release`
Expected: PASS

- [ ] **Step 5: Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add src/SurvivalLog.Installer.Core/Workshop/WorkshopArchiveClassifier.cs src/SurvivalLog.Installer.Tests/WorkshopClassifierTests.cs
git -C E:\Game\Mod\survivallog-installer commit -m "feat：实现工坊包结构分类器、BepInEx 白名单沙箱与 GBK 说明解析"
```

---

### Task 3: Local Ledger & Workshop Scanner (ACF + Fingerprint + 3-Layer Conflict & SHA-256 Previews)

**Files:**
- Create: `src/SurvivalLog.Installer.Core/Workshop/WorkshopLedger.cs`
- Create: `src/SurvivalLog.Installer.Core/Workshop/WorkshopScanner.cs`
- Test: `src/SurvivalLog.Installer.Tests/WorkshopScannerTests.cs`

**Interfaces:**
- Consumes: `SteamLocator`, `LocalScanner.ScanBaseOnly`, `AcfParser`, `WorkshopArchiveClassifier`, `FileOps.WriteUtf8NoBomAtomic`, `WorkshopModels`.
- Produces:
  - `WorkshopLedgerDocument` / `WorkshopLedgerEntry` / `WorkshopLedgerFile`
  - `WorkshopLedger.LedgerRelPath` (`@"BepInEx\.sl_workshop_ledger.json"`)
  - `WorkshopLedger.Load(string gameDir, IList<string> warnings = null) -> WorkshopLedgerDocument`
  - `WorkshopLedger.Save(string gameDir, WorkshopLedgerDocument doc)`
  - `WorkshopLedger.ComputeFileSha256(string fullPath) -> string`
  - `WorkshopScanner.Scan(string gameDir, IEnumerable<string> steamLibraries, string appId = "4164790", Func<string, bool> isRunningOverride = null, IEnumerable<string> extraWorkshopAppDirs = null) -> WorkshopScanResult`
  - `WorkshopScanner.PreviewSync(WorkshopScanResult scan, bool includeBase, IEnumerable<string> workshopIds) -> WorkshopSyncPlan`
  - `WorkshopScanner.PreviewUninstall(WorkshopScanResult scan, IEnumerable<string> workshopIds) -> WorkshopUninstallPlan`

- [ ] **Step 1: 编写 `WorkshopScannerTests.cs` 失败测试**

覆盖：
- `Ledger_LoadCorruptJson_ReturnsEmptyDocumentWithWarning`（Review Focus #2）
- `Scan_MultiLibraryDuplicateWorkshopId_PrefersLibraryWithAcfEntry`
- `Scan_UpdateDetection_UsesAcfStampWhenPresentAndFallsBackToFingerprint`
- `Scan_UnsubscribedItemWithRemainingFile_MarkedOrphaned_AndAutoHiddenWhenFilesGone`
- `Scan_MissingAllLedgerFiles_RevertsToNotInstalled_PartialMissingMarksUpdateAvailable`
- `PreviewSync_DetectsSamePathAndDisabledAndDuplicateDllElsewhereAndIntraBatchCollisions`（覆盖全部 3 层冲突，含首次安装撞非台账 `.disabled` 及异路径同名 `.dll.disabled`）
- `PreviewSync_ExternallyModifiedLedgerFileOnUpdate_FlagsConflict`
- `PreviewUninstall_ChecksSha256_FlagsExternallyModifiedWithoutTouchingConfig`

- [ ] **Step 2: 运行定向测试确认红灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj --filter WorkshopScannerTests`
Expected: FAIL

- [ ] **Step 3: 实现 `WorkshopLedger.cs` 与 `WorkshopScanner.cs`**

要点：
- `Scan()` 阶段**不计算大文件 `sha256`**，仅按路径存在性（含 `.disabled`）+ ACF `(manifest, timeupdated)` / `contentFingerprint` 推导状态，确保秒开；
- 仅在 `PreviewSync()`（针对待更新条目已存在台账文件）与 `PreviewUninstall()`（针对待卸载条目非配置文件）按需计算 `ComputeFileSha256` 检测外部修改。
- `PreviewSync()` 汇总 `IntraBatchCollisions`（分组列出互撞的 `workshopId` 与冲突目标/同名 DLL）及 `HasMissingBaseRisk`（`BaseState != Installed && !includeBase && selectedWorkshopItems > 0`）与 `HasPatcherRisk`。

- [ ] **Step 4: 运行全量单元测试确认绿灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj -c Release`
Expected: PASS

- [ ] **Step 5: Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add src/SurvivalLog.Installer.Core/Workshop/WorkshopLedger.cs src/SurvivalLog.Installer.Core/Workshop/WorkshopScanner.cs src/SurvivalLog.Installer.Tests/WorkshopScannerTests.cs
git -C E:\Game\Mod\survivallog-installer commit -m "feat：实现本地工坊台账、多库扫描器与三层冲突及哈希预检"
```

---

### Task 4: Workshop Sync & Uninstall Engine (Built-In Base + Atomic Execution + ModCenter Sync)

**Files:**
- Create: `src/SurvivalLog.Installer.Core/Workshop/WorkshopSyncEngine.cs`
- Test: `src/SurvivalLog.Installer.Tests/WorkshopSyncEngineTests.cs`

**Interfaces:**
- Consumes: `IPayloadSource`, `InstallEngine`, `CatalogLoader`, `FileOps`, `SafeZipExtractor`, `ModCenterCoordinator`, `WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath`, `WorkshopLedger`, `WorkshopScanner`.
- Produces:
  - `WorkshopSyncOptions` (`SkipProcessCheckForTest`, `ItemDecisions`: `Dictionary<string, WorkshopItemDecision>`)
  - `WorkshopUninstallOptions` (`SkipProcessCheckForTest`, `ModifiedDecisions`: `Dictionary<string, ModifiedUninstallDecision>`)
  - `WorkshopSyncEngine.ExecuteSync(IPayloadSource basePayload, WorkshopScanResult scan, WorkshopSyncPlan plan, WorkshopSyncOptions options, Action<ProgressEvent> onProgress = null) -> WorkshopExecutionSummary`
  - `WorkshopSyncEngine.ExecuteUninstall(WorkshopScanResult scan, WorkshopUninstallPlan plan, WorkshopUninstallOptions options, Action<ProgressEvent> onProgress = null) -> WorkshopExecutionSummary`

- [ ] **Step 1: 编写 `WorkshopSyncEngineTests.cs` 失败测试**

覆盖：
- `ExecuteSync_InstallsBundledBaseFirstThenWorkshopPlugins_AndPreservesExistingBepInExCfg`
- `ExecuteSync_ReadOnlyExistingDll_ClearsReadOnlyAndOverwritesCleanly`（Review Focus #3）
- `ExecuteSync_SkipConflictingMultiFileItem_WritesNothingAndLeavesLedgerUntouched`（条目级原子跳过，验证 `.assets` 也不会写入）
- `ExecuteSync_IntraBatchCollisionWithTwoOverwriteDecisions_RejectsBatch`（硬性阻止同批次未裁决互撞）
- `ExecuteSync_OverwriteTakesOwnershipFromOtherLedgerEntryAndCleansDuplicateDllAndDisabledAndModCenter`（验证跨条目台账移交、异路径重复 DLL 删除、`.disabled` 删除与 `ModCenterCoordinator` 联动）
- `ExecuteSync_UpdateWithRenamedDll_CleansOldUnmodifiedDllAndPreservesWorkshopCfg`
- `ExecuteUninstall_ExternallyModifiedFile_RespectsKeepFileDetachLedgerAndDeleteDecisions`（Review Focus #3）
- `ExecuteUninstall_OrphanCleanup_RemovesOnlyLedgerNonConfigFilesAndPrunesEmptySubdir`

- [ ] **Step 2: 运行定向测试确认红灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj --filter WorkshopSyncEngineTests`
Expected: FAIL

- [ ] **Step 3: 实现 `WorkshopSyncEngine.cs`**

要点：
- 内置基座部署直接从 `basePayload.ReadCatalogJson()` 解析 1 条目 `CatalogDocument` 并构建 1 项 `InstallPlan` 调用既有 `InstallEngine.Execute`（彻底复用基座落盘、`.sl_base_version` 与 `BepInEx.cfg` 保护，零重复代码）。
- 工坊文件写入前再次调用 `WorkshopArchiveClassifier.IsAllowedWorkshopTargetPath` 断言安全边界；非 `.cfg` 文件写入经 `FileOps.WriteStreamAtomic`（内部自动清只读属性），同时计算写入流 `sha256` 记入新 `WorkshopLedgerEntry`；`.cfg` 文件仅在 `!File.Exists(destPath)` 时写入且标 `IsConfig = true`。
- 更新与卸载清理磁盘文件前实时比对磁盘 `sha256`：不匹配且未获得用户 `Delete` / `Overwrite` 明确授权时绝不删除。

- [ ] **Step 4: 运行全量单元测试确认绿灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj -c Release`
Expected: PASS

- [ ] **Step 5: Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add src/SurvivalLog.Installer.Core/Workshop/WorkshopSyncEngine.cs src/SurvivalLog.Installer.Tests/WorkshopSyncEngineTests.cs
git -C E:\Game\Mod\survivallog-installer commit -m "feat：实现工坊同步与无痕卸载引擎（内置基座优先、原子裁决与外部修改保护）"
```

---

### Task 5: Steam Metadata & Cover Image Cache Client (`WorkshopMetaClient`)

**Files:**
- Create: `src/SurvivalLog.Installer.Core/Workshop/WorkshopMetaClient.cs`
- Test: `src/SurvivalLog.Installer.Tests/WorkshopMetaClientTests.cs`

**Interfaces:**
- Consumes: `WorkshopMetaEntry`, `FileOps.WriteUtf8NoBomAtomic`, `FileOps.WriteStreamAtomic`, `System.Net.Http`.
- Produces:
  - `WorkshopMetaClient(string cacheRootDir, HttpMessageHandler handler = null, TimeSpan? timeout = null)`（`IDisposable`）
  - `LoadCachedSnapshot() -> Dictionary<string, WorkshopMetaEntry>`
  - `FetchAndCacheAsync(IEnumerable<string> workshopIds, bool forceRefresh, CancellationToken ct) -> Task<WorkshopMetaFetchResult>`（含 `Entries`, `Offline`, `ErrorMessage`）
  - `TryResolveCoverFile(string workshopId, out string fullPath, out string contentType) -> bool`（仅返回校验通过的 `covers/<numericId>.<ext>`）

- [ ] **Step 1: 编写 `WorkshopMetaClientTests.cs` 失败测试**

覆盖：
- `FetchAndCacheAsync_BatchesOver50IdsAndCachesMetaAndCover`（注入 mock `HttpMessageHandler`，验证 55 个 ID 拆为 2 批 POST 到 `GetPublishedFileDetails/v1/`，下载 `preview_url` 落盘 `covers/<id>.jpg` 且 `TryResolveCoverFile` 返回 `image/jpeg`）
- `FetchAndCacheAsync_UsesFresh24hCacheUnlessForceRefresh`
- `FetchAndCacheAsync_TimeoutOr500_MarksOfflineAndPreservesExistingCache`（Review Focus #4）
- `FetchAndCacheAsync_RejectsHtmlOrOversizedCoverOver5MB`（Review Focus #4：返回 `text/html` 或 >5 MB 响应时拒绝写入封面缓存，不影响标题缓存）
- `TryResolveCoverFile_RejectsNonNumericOrTraversalId`

- [ ] **Step 2: 运行定向测试确认红灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj --filter WorkshopMetaClientTests`
Expected: FAIL

- [ ] **Step 3: 实现 `WorkshopMetaClient.cs`**

要点：
- 静态构造器启用 `ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12`；默认单次请求超时 6 秒；最多 4 路并发拉取封面图；封面仅接受 `image/jpeg`、`image/png`、`image/webp`、`image/gif` 且读取流硬限制 `5 * 1024 * 1024` 字节。
- `meta.json` 写盘前按只读/原子替换写入，损坏时优雅重置为空缓存不抛异常。

- [ ] **Step 4: 运行全量单元测试确认绿灯**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj -c Release`
Expected: PASS

- [ ] **Step 5: Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add src/SurvivalLog.Installer.Core/Workshop/WorkshopMetaClient.cs src/SurvivalLog.Installer.Tests/WorkshopMetaClientTests.cs
git -C E:\Game\Mod\survivallog-installer commit -m "feat：实现 Steam 工坊元数据批量拉取与本地封面安全缓存客户端"
```

---

### Task 6: `SurvivalLog.WorkshopTool.App` Single-File Desktop Host, RPC Bridge & Silent CLI

**Files:**
- Modify: `src/SurvivalLog.Installer.sln`（注册新项目 `SurvivalLog.WorkshopTool.App`）
- Create: `src/SurvivalLog.WorkshopTool.App/SurvivalLog.WorkshopTool.App.csproj`
- Create: `src/SurvivalLog.WorkshopTool.App/app.manifest`
- Create: `src/SurvivalLog.WorkshopTool.App/assets/app.ico` + `web/app-icon.png`（专属工坊暗紫+琥珀补给箱同步图标，清晰区分于项目 A）
- Create: `src/SurvivalLog.WorkshopTool.App/Program.cs`
- Create: `src/SurvivalLog.WorkshopTool.App/RuntimeBootstrap.cs`
- Create: `src/SurvivalLog.WorkshopTool.App/StartupOverlay.cs`
- Create: `src/SurvivalLog.WorkshopTool.App/MainForm.cs`
- Create: `src/SurvivalLog.WorkshopTool.App/WorkshopBridge.cs`
- Create: `src/SurvivalLog.WorkshopTool.App/SilentWorkshopCliRunner.cs`
- Create: `src/SurvivalLog.WorkshopTool.App/web/index.html`（最小占位页，供 Task 6 编译验证，Task 7 完整替换）

**Interfaces:**
- Consumes: `PayloadSource.OpenAuto`, `SteamLocator`, `WorkshopScanner`, `WorkshopSyncEngine`, `WorkshopMetaClient`, `ModCenterCoordinator`.
- Produces:
  - 虚拟源 `https://app.local/`：`web/*` 嵌入资源 + `https://app.local/cover/<workshopId>` 本地封面流端点；严禁外域导航。
  - JSON-RPC 契约：`uiReady`、`scan`、`browseGameDir`、`previewSync`、`executeSync`、`previewUninstall`、`executeUninstall`、`openPath`；宿主推送事件：`metaUpdated`、`progress`。
  - CLI 退出码：`0` 成功 / `1` 失败 / `2` 参数错误 / `3` 游戏运行中 / `4` 存在未裁决冲突。

- [ ] **Step 1: 生成项目 B 专属图标（`assets/app.ico` + `web/app-icon.png`）与 `.csproj` / `app.manifest` / 解决方案注册**

复用与项目 A 一致的 `EmbedDependencies` MSBuild target，嵌入 4 个托管 DLL + 原生 `WebView2Loader.dll` + `assets/app.ico` + `web/**/*`。

- [ ] **Step 2: 实现 `Program.cs`、`RuntimeBootstrap.cs`、`StartupOverlay.cs` 与 `MainForm.cs`**

要点（Review Focus #5）：
- `MainForm` 按 Win32 `GetDpiForWindow` 缩放逻辑 `1140×780`（最小 `900×620`，工作区 92% 封顶）、深色标题栏、`StartupOverlay` 零黑屏加载遮罩（`uiReady` + 3500ms 兜底）、`BeginInvoke` 包裹 `WebMessageReceived` 防弹窗 COM 重入、`OnFormClosing` 在 `_bridge.IsExecuting` 时阻断关窗并延迟释放资源。
- `OnWebResourceRequested` 对 `cover/<id>` 路由调用 `_metaClient.TryResolveCoverFile` 返回本地图片流（`Cache-Control: no-store`）。

- [ ] **Step 3: 实现 `WorkshopBridge.cs` 与 `SilentWorkshopCliRunner.cs`**

要点：
- `_isExecuting` 并发闸门防重入（含异常/参数校验失败时必释放锁）；
- `scan` 立即返回本地扫描 + 本地缓存封面结果，并在后台 `Task.Run` 异步拉取缺失/过期 Steam 元数据后推送 `metaUpdated`（带扫描代际序号防旧结果覆盖新目录扫描）；
- `openPath` 仅允许白名单目标（`plugins`、`workshopItem`、`douyin`、`workshopPage`、`workshopItemPage`），`workshopId` 必须全数字。
- `SilentWorkshopCliRunner` 完整支持 spec §5.3 全部参数与 5 种退出码。

- [ ] **Step 4: 编译全解决方案验证 0 警告 0 错误与行数约束**

Run: `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe build src\SurvivalLog.Installer.sln -c Release`
Expected: `已成功生成。 0 个警告 0 个错误`，且所有 `.cs` 均 ≤ 500 行（工具类 ≤ 300 行）。

- [ ] **Step 5: Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add src/SurvivalLog.Installer.sln src/SurvivalLog.WorkshopTool.App/
git -C E:\Game\Mod\survivallog-installer commit -m "feat：实现 SurvivalLog.WorkshopTool.App 单文件宿主、RPC 桥与静默 CLI"
```

---

### Task 7: Workshop Tool Production Offline Frontend (`web/`)

**Files:**
- Modify: `src/SurvivalLog.WorkshopTool.App/web/index.html`
- Create: `src/SurvivalLog.WorkshopTool.App/web/styles.css`
- Create: `src/SurvivalLog.WorkshopTool.App/web/icons.js`
- Create: `src/SurvivalLog.WorkshopTool.App/web/rpc.js`
- Create: `src/SurvivalLog.WorkshopTool.App/web/views.js`
- Create: `src/SurvivalLog.WorkshopTool.App/web/modals.js`
- Create: `src/SurvivalLog.WorkshopTool.App/web/app.js`

**Interfaces:**
- Consumes: Task 6 `WorkshopBridge` RPC 方法与 `metaUpdated` / `progress` 推送事件 + `https://app.local/cover/<id>` 封面路由。
- Produces: 与定稿原型 [workshop-tool-prototype.html](../../workshop-tool-prototype.html) 对齐的完整单页工作台 UI。

- [ ] **Step 1: 实现 `index.html`、`styles.css`、`icons.js`、`rpc.js`**

要点：
- 严格遵守 `ui-ux-pro-max` 与项目 A 暗色视觉系统（无 emoji 图标、对比度 ≥ 4.5:1、`prefers-reduced-motion`、无横向滚动）；
- `index.html` 底部仅保留作者抖音跳转条（点击调 `rpc.openPath({ kind: 'douyin' })`），无二维码；
- 首屏渲染后通过 `setTimeout(() => rpc.uiReady().catch(() => {}), 0)` 通知宿主切走 `StartupOverlay`（不用 `requestAnimationFrame`）。

- [ ] **Step 2: 实现 `views.js`、`modals.js`、`app.js`**

要点：
- 未安装或残缺基座时顶部显示默认勾选的「BepInEx 框架基座」置顶卡片（可取消不强制，支持「查看文件」「仅装基座」与随插件一键同步）；
- 搜索框采用中文 IME 安全局部刷新（`compositionstart`/`compositionend` + 仅更新 `.card-grid`），不丢焦点不打断拼字；
- 收到 `metaUpdated` 事件时增量更新卡片标题与封面 `<img>`（`https://app.local/cover/<id>?v=...`），保留当前勾选、筛选页签和滚动位置；
- 3 个模态框完整实现：① 文件与说明预览（含基座保护剥离与 `说明.txt`）；② 同步确认（条目级冲突二选一、批次内互撞唯一选择、patcher/缺基座风险提示 + 实时进度日志，失败时保留用户选择）；③ 卸载/残留清理确认（含 `ExternallyModified` 外部修改文件的「仍要删除」vs「保留文件仅移台账」选择）。

- [ ] **Step 3: 校验 JS 语法、文件行数与 Release 编译**

Run:
- `node --check` 全部 5 个 JS 文件（每模块 ≤ 500 行，辅助 ≤ 300 行）
- `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe build src\SurvivalLog.Installer.sln -c Release`
Expected: 全部 exit 0，0 警告 0 错误。

- [ ] **Step 4: Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add src/SurvivalLog.WorkshopTool.App/web/
git -C E:\Game\Mod\survivallog-installer commit -m "feat：实现工坊同步助手单页工作台生产前端与冲突/卸载确认交互"
```

---

### Task 8: Packaging Pipeline, Isolated Single-File E2E Regression & Live High-DPI GUI Verification

**Files:**
- Create: `tools/pack-workshop.ps1`
- Create: `tools/test_workshop_tool.ps1`
- Modify: `docs/ROADMAP.md`（同步项目 B 完成状态与打包命令）

**Interfaces:**
- Consumes: `cache\SurvivalLog.Base.zip`（若不存在或传 `-RebuildBase` 则子进程调用 `tools/make_base_zip.ps1`）、`SurvivalLog.WorkshopTool.App.exe`、`SLPK0001` Trailer 打包格式。
- Produces: `dist\生存日志工坊MOD同步助手_v1.0.0.exe`（单文件绿色成品，位于 `.gitignore` 忽略目录内）。

- [ ] **Step 1: 编写 `tools/pack-workshop.ps1`**（UTF-8 BOM，PowerShell 5.1 兼容，≤ 300 行）

步骤：可选子进程重建基座 → 校验 `cache\SurvivalLog.Base.zip`（含 `BepInEx.cfg [Logging.Disk] Enabled=true`）→ 编译 `SurvivalLog.WorkshopTool.App` Release x64 → 构建仅含 1 条目 `base` 的 `catalog.json` + `payload/base/SurvivalLog.Base.zip` 的 `payload.zip` → 用 `SLPK0001` Trailer 拼接输出 `dist\生存日志工坊MOD同步助手_v1.0.0.exe` → 如未传 `-SkipTest`，子进程执行 `tools/test_workshop_tool.ps1`。

- [ ] **Step 2: 编写 `tools/test_workshop_tool.ps1`**（隔离空目录复制单文件 exe，旁无任何 DLL，纯离线 `--offline --skip-process-check`）

实测 spec §6.1 全部 7 类 E2E 用例：
1. 空游戏目录自动装内置基座 + 标准 `BepInEx/` ZIP 工坊包（校验 `.sl_base_version`、`BepInEx.cfg` 与台账）；
2. 含多余旧基座 + 游戏根 `version.dll` 的第三方 ZIP 自动剥离保护（校验 `winhttp.dll` / `BepInEx.Core.dll` / `BepInEx.cfg` 字节未被改、`version.dll` 未落盘）；
3. 散装 `.dll` 与直解 `BepInEx/` 目录部署；
4. 根目录 `mod.json` 判 `Official`、嵌套 `sub/mod.json` 与 `.rar`/多 zip 判 `Unsupported` 且不被误装；
5. 同路径冲突（含 `.disabled` + `ModCenter` 联动）与异路径同名 DLL 冲突的 `skip` / `overwrite` 分支及同批次互撞退出码 `4`；
6. 更新 `appworkshop_4164790.acf` 触发更新检测，新版改名 DLL 自动清旧件且保留 `.cfg`；
7. 取消订阅（删除工坊目录）检测 `Orphaned` 并清理，以及修改磁盘 DLL 后卸载校验 `sha256`（`--modified-uninstall keep` 保留文件仅清台账、`delete` 删除文件且不碰 `.cfg`/第三方插件）。

- [ ] **Step 3: 实跑全量打包 + 单测 + 7 项 E2E 回归 + 4K 175% DPI 实机拉起截屏验收**

Run:
1. `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.sln -c Release`
2. `powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-workshop.ps1`
3. 按 `PerMonitorV2` 实机拉起 `dist\生存日志工坊MOD同步助手_v1.0.0.exe` 截屏核验启动加载遮罩与就绪首页（不碰 `SurvivalLog.exe`，验收后立即清理临时截屏）。
Expected: 单测全过、E2E 7/7 用例全过、GUI 尺寸与加载态及图标视觉无瑕疵。

- [ ] **Step 4: 更新 `docs/ROADMAP.md` 并 Commit**

```powershell
git -C E:\Game\Mod\survivallog-installer add tools/pack-workshop.ps1 tools/test_workshop_tool.ps1 docs/ROADMAP.md
git -C E:\Game\Mod\survivallog-installer commit -m "feat：新增工坊同步助手打包流水线、独立 E2E 回归闸门并更新路线图"
```
