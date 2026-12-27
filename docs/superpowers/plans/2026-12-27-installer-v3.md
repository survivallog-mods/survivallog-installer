# 《生存日志》一键安装器 v3.0 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在独立项目目录 `E:\Game\Mod\survivallog-installer\` 中交付全新的离线单文件桌面安装器（`生存日志MOD安装器_v3.0.0.exe`），提供分流快捷套餐 + 4 页分类引导、BepInEx 与官方格式 Mod 融合安装、纯本地现状与工坊冲突检测、全量用户知情选择与高风险二次确认弹窗、内置卸载/恢复纯净管理，以及可复用于后续项目 B 的无 UI C# 核心库与单文件 WebView2 宿主。

**Architecture:** 解决方案拆为无 UI 依赖的 `SurvivalLog.Installer.Core`（目录探测、进程检测、纯本地扫描、计划/冲突/风险建模、Trailer 载荷读取、原子安装与安全卸载引擎）、`SurvivalLog.Installer.App`（`net48` x64 WinForms + WebView2 宿主，内嵌托管与原生 DLL 及前端静态资源，支持 CLI 静默回归模式）和 `SurvivalLog.Installer.Tests`（xUnit 单元与沙箱集成测试）。构建流水线 `tools/pack.ps1` 以 `catalog/catalog.json` 钉版为唯一事实源组装 `payload.zip` 并以 24 字节 `SLPK0001` Trailer 拼装单文件 exe。

**Tech Stack:** C# / .NET Framework 4.8 (`net48`, `x64`, via portable `.NET 6 SDK` + `Microsoft.NETFramework.ReferenceAssemblies.net48`), `Microsoft.Web.WebView2`, `Newtonsoft.Json 13.0.1`, `xUnit 2.6.6`, Vanilla HTML/CSS/ES6 JS (zero build step), Windows PowerShell 5.1 (ASCII-only / UTF-8 with BOM where Chinese strings are required).

**Spec:**
- 设计规格：[docs/superpowers/specs/2026-12-27-installer-v3-design.md](../specs/2026-12-27-installer-v3-design.md)
- 决策记录：[docs/adr/001](../../adr/001-split-installer-and-workshop-tool.md) · [002](../../adr/002-net48-webview2-appended-payload.md) · [003](../../adr/003-local-conflict-and-safety-boundaries.md)
- 定稿原型：[docs/installer-prototype.html](../../installer-prototype.html)

## Global Constraints

- 所有代码与工具位于 `E:\Game\Mod\survivallog-installer\`，不反向修改 `survivallog-mods\suite\release\` 或任何玩家游戏目录中的真实文件（回归测试一律使用临时沙箱目录）。
- 构建必须使用便携 SDK `"E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe"`，且严禁在命令末尾加 `| tail` 等管道吞掉 `$LASTEXITCODE`。
- 100% 纯本地离线运行：安装器运行期绝不发起任何网络请求（除非用户主动点击底部抖音链接或 WebView2 缺失弹窗中的官方运行时下载链接）。
- 安全红线：绝不静默覆盖更高版本或工坊订阅版；绝不静默删除未勾选已装项；绝不删除或覆写游戏存档、第三方插件、第三方官方 Mod、`BepInEx\plugins-data\` 及玩家业务 `BepInEx\config\*.cfg`（仅允许 `QuickAction` 在条件满足时精准改 5 键，及 `ModCenter` `[DisabledTp]` 对明确安装/覆盖的目标插件窄范围置 `false`）。
- 底部常驻署名条仅保留文字跳转链接 `MOD 免费分享 · 请支持正版 ｜ 作者 Night · 抖音号 166660371（点击打开主页）`（URL `https://v.douyin.com/z99n5ZQfkyw/`），绝不内嵌二维码；不写入 Windows 注册表卸载项。
- 单文件宿主目标 `net48` `x64`，`requestedExecutionLevel="asInvoker"`；PowerShell 含中文脚本采用 UTF-8 带 BOM，所有生成给游戏的配置文件（`.cfg`、`pending.json`、`.sl_base_version`）一律 **UTF-8 无 BOM**。
- 初始入包 28 项（1 基座 + 23 BepInEx + 4 官方格式），明确排除 `AircraftCarrier` 与 `difficulty_overclock_hardcore`；`CraftQueue` / `CookQueue` 在第 3 页「提速与改规则」；`StartMoney` / `ItemOneCell` 不在「全套爽玩」套餐内；`ItemOneCell` 标红高卸载风险、`RedAlertTowers` 标卸载前先拆设施。
- 代码模块行数遵循全局约束（单文件不超 500 行，工具辅助模块不超 300 行，按职责拆分）。

## Review Focus

1. **损坏/畸形 JSON 与 VDF 容错**：玩家目录中若存在第三方损坏的 `mod.json`、`libraryfolders.vdf` 或非标准 `pending.json`，扫描与协调绝不能抛未捕获异常阻塞整个安装流程，必须跳过坏条目并记录可读警告（由 Task 3、Task 4、Task 6 测试覆盖）。
2. **Zip Slip 路径穿越与只读/失败回滚**：解压 zip 条目时必须拦截 `..` / 绝对路径越界；替换现有文件遇到只读属性先清只读，写入使用 `.sltmp` 原子替换且失败时清理临时文件不留半截损坏 DLL（由 Task 2、Task 7 测试覆盖）。
3. **`QuickAction` cfg 边缘格式保真**：老玩家 `com.local.survivallog.quickaction.cfg` 可能带 UTF-8 BOM、缺少 `[分类修改]` 段、含自定义毫秒数（如 `200`）与中文注释及 `[其他] Overrides`，未显式修改子项时绝不覆写，显式修改时无损保留其余行并以 UTF-8 无 BOM 写回（由 Task 6 测试覆盖）。
4. **手动非注册表路径与玩家改名后的官方 Mod 目录**：玩家手动选择非 Steam 注册表库路径时，`ProcessGuard` 仍能大小写不敏感精确命中目标目录进程，`LocalScanner` 仍能反推 `..\..\workshop\content\4164790\` 检出工坊冲突；若玩家把 `Mods\collegegirl_look_cards` 改名成 `Mods\my_heiress`，覆盖或移除时必须定位到真实目录而非只按 `folderName` 删（由 Task 3、Task 4、Task 7 测试覆盖）。
5. **`legacy` 基座防误报与 `ModCenter` `pending.json` 字段保留**：本地基座存在 `BepInEx.Core.dll`（`6.0.0.0`）但无 `.sl_base_version` 时必须判为 `legacy` 且绝不报降级；过滤 `pending.json` 同目标 op 时必须原样保留 `ModCenter` 顶层及非目标 op 的全部未知字段（由 Task 4、Task 5、Task 6 测试覆盖）。

---

### Task 1: 解决方案骨架、`catalog/catalog.json` 与 `CatalogModels` + 版本比较器

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.sln`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\SurvivalLog.Installer.Core.csproj`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj`
- Create: `E:\Game\Mod\survivallog-installer\catalog\catalog.json`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Catalog\SemVer.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Catalog\CatalogModels.cs`
- Test: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\CatalogTests.cs`

**Interfaces:**
- Produces:
  - `SemVer.Normalize(string raw) -> string`（剔除 `+metadata` / `-prerelease` 及多余尾部 `.0` 对齐，空值返回 `""`）
  - `SemVer.Compare(string a, string b) -> int`（`-1 / 0 / 1`，按数字段逐位比较）
  - `CatalogDocument`（`SuiteVersion`, `BaseVersion`, `GameAppId`, `DouyinUrl`, `RetiredSuiteFiles`, `Categories`, `Presets`, `Items`）
  - `CatalogItem`（`Id`, `Category`, `Format`, `Name`, `Version`, `SizeKB`, `PayloadPath`, `DllName`, `ExtraDeployFiles`, `OfficialId`, `FolderName`, `ReadmeDestName`, `Badges`, `Desc`, `RiskLevel`, `RiskTitle`, `RiskText`, `SubOptions`, `Presets`, `DefaultChecked`, `LegacyCleanup`）
  - `CatalogLoader.LoadFromJson(string json) -> CatalogDocument`（校验必填项、唯一 `Id` 与合法 `Format`/`Category`）

- [ ] **Step 1: 创建解决方案、Core 与 Tests 工程文件（`net48`，`x64`，引用 `Microsoft.NETFramework.ReferenceAssemblies.net48`、`Newtonsoft.Json 13.0.1`、`xUnit 2.6.6`、`Microsoft.NET.Test.Sdk 17.8.0`）**

确认工程引用配置：
- `Core.csproj`: `<TargetFramework>net48</TargetFramework>`, `<LangVersion>latest</LangVersion>`, `<PlatformTarget>x64</PlatformTarget>`, 引用 `Microsoft.NETFramework.ReferenceAssemblies.net48`、`Newtonsoft.Json 13.0.1`、框架内置 `System.IO.Compression`。
- `Tests.csproj`: `<TargetFramework>net48</TargetFramework>`, `<PlatformTarget>x64</PlatformTarget>`, 引用 `Core.csproj`、`Microsoft.NET.Test.Sdk 17.8.0`、`xunit 2.6.6`、`xunit.runner.visualstudio 2.5.6`。

- [ ] **Step 2: 编写初始 `catalog/catalog.json`（完整 28 项 + `retiredSuiteFiles`）**

写入 spec §4.2–§4.3 锁定的全部 28 项精确版本号（`suiteVersion="3.0.0"`、`baseVersion="3.0.0"`、23 个 BepInEx Mod 当前 release 版本与 `ItemOneCell` `0.1.0`、4 个官方格式 Mod `officialId` 与 `folderName`、`QuickAction` 5 个 `subOptions`、`ItemOneCell` `riskLevel="high"`、`RedAlertTowers` `riskLevel="med"`、每项 `legacyCleanup` 及顶层 `retiredSuiteFiles`）。严禁包含 `AircraftCarrier` 与 `difficulty_overclock_hardcore`。

- [ ] **Step 3: 编写失败的单元测试 `CatalogTests.cs`**

```csharp
[Fact] public void SemVer_Compare_HandlesThreePartFourPartAndMetadata()
// Assert: Compare("1.4.0+abc", "1.3.8") == 1; Compare("2.5.5.0", "2.5.5") == 0; Compare("0.1.0", "1.0.0") == -1

[Fact] public void CatalogLoader_LoadsRealCatalog_MatchesSpecInvariants()
// Assert: Items.Count == 28; Base=1, BepInEx=23, Official=4;
// No AircraftCarrier or difficulty_overclock_hardcore;
// CraftQueue & CookQueue in "balance"; StartMoney & ItemOneCell NOT in "full";
// ItemOneCell.RiskLevel == "high"; RedAlertTowers.RiskLevel == "med";
// RetiredSuiteFiles contains no "*.cfg" entries.

[Fact] public void CatalogLoader_DuplicateItemId_ThrowsInvalidDataException()
```

- [ ] **Step 4: 运行测试确认失败**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj"`
Expected: FAIL（`SemVer` / `CatalogLoader` 尚未定义）

- [ ] **Step 5: 实现 `SemVer.cs` 与 `CatalogModels.cs`**

在 `CatalogModels.cs` 中定义完整强类型模型与 `CatalogLoader.LoadFromJson(string json)`，严格校验字段合法性（非空 `Id`、无重复 `Id`、`Format ∈ {base, bepinex, official}`、`Category ∈ {core, qol, balance, content}`、官方项必有 `OfficialId` 与 `FolderName`、BepInEx 项必有 `DllName`、`RetiredSuiteFiles` 拒绝 `.cfg` 结尾路径）。

- [ ] **Step 6: 运行测试验证通过**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~CatalogTests"`
Expected: PASS（全部通过，exit code 0）

---

### Task 2: `PayloadSource`（24 字节 `SLPK0001` Trailer 流读取 + 开发目录模式 + Zip Slip 防护）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Payload\SubReadOnlyStream.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Payload\PayloadSource.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Payload\SafeZipExtractor.cs`
- Test: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\PayloadTests.cs`

**Interfaces:**
- Consumes: `CatalogDocument`, `CatalogLoader`
- Produces:
  - `IPayloadSource : IDisposable`
    - `string ReadCatalogJson()`
    - `Stream OpenEntryStream(string payloadPath)`（返回独立可释放流，供 `ZipArchive` 读取内层 zip）
  - `PayloadSource.OpenAuto(string exePath, string devPayloadDir = null) -> IPayloadSource`（若 `devPayloadDir` 非空则读磁盘目录；否则读取 `exePath` 尾部 24 字节 Trailer `[uint64 offset LE][uint64 length LE]["SLPK0001"]`）
  - `PayloadPacker.AppendPayloadToExe(string hostExePath, string payloadZipPath, string outputExePath)`（纯 C# 拼接辅助，供测试与 `pack.ps1` 共用，保证读写端协议逐字节一致）
  - `SafeZipExtractor.ResolveSafeDestPath(string destRoot, string entryRelativePath) -> string`（拦截 `..`、根路径与越出 `destRoot` 的 Zip Slip 条目并抛 `InvalidDataException`）

- [ ] **Step 1: 编写失败的单元测试 `PayloadTests.cs`**

```csharp
[Fact] public void PayloadSource_AppendedTrailer_ReadsCatalogAndNestedZip()
// 构造伪造 PE 字节 + 合法 payload.zip + AppendPayloadToExe -> OpenAuto 读取 catalog.json 与内层 zip 字节完全一致

[Fact] public void PayloadSource_DirectoryMode_ReadsFilesFromDisk()
// OpenAuto(exePath, devDir) 读取 devDir\catalog.json 与相对路径条目

[Fact] public void PayloadSource_MissingOrCorruptMagic_ThrowsInvalidDataException()

[Fact] public void SafeZipExtractor_RejectsZipSlipTraversalAndAbsolutePaths()
// Review Focus #2: "../../evil.dll", "/abs.dll", "a/../../outside.dll" 全部抛 InvalidDataException；
// 正常 "BepInEx/plugins/Mod.dll" 返回落在 destRoot 内的完整路径
```

- [ ] **Step 2: 运行测试确认失败**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~PayloadTests"`
Expected: FAIL

- [ ] **Step 3: 实现 `SubReadOnlyStream.cs`、`PayloadSource.cs` 与 `SafeZipExtractor.cs`**

关键实现点：
- `SubReadOnlyStream` 封装基础流 `[offset, offset + length)`，支持 `CanRead`/`CanSeek`，禁止越界读取，不关闭共享底层流（或每次 `OpenEntryStream` 为内层 zip 拷贝到 `MemoryStream` / 独立只读 `FileStream` 以避免多线程并发 Seek 竞争）。
- `PayloadSource.OpenAuto` 校验 Trailer 长度 `>= 24`、`magic == "SLPK0001"`、`offset + length == fileLength - 24`。
- `SafeZipExtractor.ResolveSafeDestPath` 统一将 `/` 和 `\` 规范化后用 `Path.GetFullPath` 检查以 `destRootFull + Path.DirectorySeparatorChar` 开头（`StringComparison.OrdinalIgnoreCase`）。

- [ ] **Step 4: 运行测试验证通过**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~PayloadTests"`
Expected: PASS

---

### Task 3: `SteamLocator` 与 `ProcessGuard`

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Steam\SteamLocator.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Steam\ProcessGuard.cs`
- Test: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SteamAndProcessTests.cs`

**Interfaces:**
- Produces:
  - `SteamDiscoveryResult`（`string DetectedGameDir`, `bool IsValid`, `IReadOnlyList<string> SteamLibraries`, `IReadOnlyList<string> Warnings`）
  - `SteamLocator.ParseLibraryFoldersVdf(string content) -> IReadOnlyList<string>`（解析新版带 `"path"` 键与旧版数字路径键，反转义 `\\`）
  - `SteamLocator.DiscoverGameAndLibraries(string steamRootOverride = null) -> SteamDiscoveryResult`
  - `SteamLocator.CollectWorkshopAppDirs(string gameDir, IEnumerable<string> steamLibraries, string appId) -> IReadOnlyList<string>`（合并全部 Steam 库的 `steamapps\workshop\content\<appId>` 及由 `gameDir` 反推的 `..\..\workshop\content\<appId>`，去重且只返回存在目录）
  - `ProcessGuard.IsGameRunningAt(string gameDir, Func<IEnumerable<string>> runningProcessPathsProvider = null) -> bool`（默认使用 Win32 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageName` 查询名为 `SurvivalLog` 的进程，大小写不敏感前缀匹配 `gameDir`）

- [ ] **Step 1: 编写失败的单元测试 `SteamAndProcessTests.cs`**

```csharp
[Fact] public void ParseLibraryFoldersVdf_ExtractsEscapedPathsAndIgnoresMalformedLines()
// Review Focus #1: 正常双反斜杠路径 + 截断行/坏引号容错不抛异常

[Fact] public void CollectWorkshopAppDirs_IncludesManualNonRegistryGameDirSibling()
// Review Focus #4: 传入不在 steamLibraries 里的手动路径 X:\CustomLib\steamapps\common\Survival Log，
// 正确反推并包含 X:\CustomLib\steamapps\workshop\content\4164790

[Fact] public void ProcessGuard_MatchesOnlyTargetGameDirCaseInsensitively()
// Review Focus #4: 进程在 E:\Game\Survival Log\SurvivalLog.exe 时，检查 e:\game\survival log 返回 true，
// 检查 E:\Sandbox\Game 返回 false；检查 E:\Game\Survival Log2 不误判为前缀命中（必须带目录分隔符边界）
```

- [ ] **Step 2: 运行测试确认失败**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~SteamAndProcessTests"`
Expected: FAIL

- [ ] **Step 3: 实现 `SteamLocator.cs` 与 `ProcessGuard.cs`**

注意目录前缀匹配必须以规范化 `Path.GetFullPath(gameDir).TrimEnd('\\') + "\\"` 比对，避免 `C:\Game` 误命中 `C:\Game2\SurvivalLog.exe`。Win32 P/Invoke 访问被拒绝时安全忽略该进程不崩溃。

- [ ] **Step 4: 运行测试验证通过**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~SteamAndProcessTests"`
Expected: PASS

---

### Task 4: `LocalScanner`（纯本地环境体检与双轨 Mod / 工坊扫描）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Scan\LocalScanResult.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Scan\LocalScanner.cs`
- Test: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\LocalScannerTests.cs`

**Interfaces:**
- Consumes: `CatalogDocument`, `SemVer`, `SteamLocator`, `ProcessGuard`
- Produces:
  - `BaseInstallState` enum：`NotInstalled`, `Broken`, `Installed`
  - `LocalScanResult`：
    - `string GameDir`, `bool ValidGameDir`, `bool GameRunning`
    - `BaseInstallState BaseState`, `string BaseVersion`（`Installed` 无 `.sl_base_version` 时固定 `"legacy"`）, `IReadOnlyList<string> BaseMissingParts`
    - `Dictionary<string, InstalledModInfo> InstalledMods`（key=`CatalogItem.Id`；含 `Version`, `IsDisabled`, `ActualPath`——对官方 Mod 为真实目录路径，对 BepInEx 为真实 dll 路径）
    - `Dictionary<string, WorkshopOfficialInfo> WorkshopOfficialMods`（key=`officialId`；含 `WorkshopItemId`, `Version`, `DirectoryPath`）
    - `bool HasQuickActionCfg`, `Dictionary<string, bool> QuickActionSubStates`（按 `QuickAction` 5 个子项 id 回显已有 cfg 中 `> 0` 的开启状态）
    - `IReadOnlyList<string> ScanWarnings`（遇到坏 `mod.json` 等记录的诊断警告）
  - `LocalScanner.Scan(string gameDir, CatalogDocument catalog, IEnumerable<string> steamLibraries, Func<string, bool> isRunningOverride = null) -> LocalScanResult`

- [ ] **Step 1: 编写失败的单元测试 `LocalScannerTests.cs`**

```csharp
[Fact] public void Scan_LegacyBaseWithoutMarker_ReturnsInstalledLegacyNotCoreDll6()
// Review Focus #5: 构造 5 项完整基座（含真实 6.0.0.0 版本资源或桩文件，无 .sl_base_version）
// Assert: BaseState == Installed && BaseVersion == "legacy"

[Fact] public void Scan_BrokenBase_ReportsMissingParts()
// 缺少 winhttp.dll 或 unity-libs 空目录 -> BaseState == Broken 且 BaseMissingParts 非空

[Fact] public void Scan_DetectsDisabledBepInExDllAndReadsProductVersion()
// 放置 SurvivalLog.RedAlertTowers.dll.disabled -> InstalledMods["RedAlertTowers"].IsDisabled == true

[Fact] public void Scan_OfficialModRenamedFolderAndWorkshopOverlap_DetectedIndependently()
// Review Focus #4: Mods\custom_renamed_dir\mod.json (id=com.local.survivallog.lucky_slots)
// 且 workshop\content\4164790\3863419151\mod.json (同 id)
// Assert: InstalledMods["lucky_slots"].ActualPath 指向 custom_renamed_dir 且 WorkshopOfficialMods 亦含该 id

[Fact] public void Scan_SkipsUnderscoreFoldersAndCorruptModJsonWithoutCrashing()
// Review Focus #1: Mods\_Guide 与 Mods\broken\mod.json("{bad json") 均跳过，ScanWarnings 含提示且其余合法项正常检出

[Fact] public void Scan_ParsesExistingQuickActionCfgFiveKeys()
// 写入含 BOM 的 quickaction.cfg（物品使用Ms = 200, 家具功能Ms = 0 等）-> HasQuickActionCfg == true，qa_item=true, qa_furn=false
```

- [ ] **Step 2: 运行测试确认失败**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~LocalScannerTests"`
Expected: FAIL

- [ ] **Step 3: 实现 `LocalScanResult.cs` 与 `LocalScanner.cs`**

关键实现点：
- 基座五项校验严格对照 spec §6.2：`winhttp.dll`、`doorstop_config.ini`、`dotnet\coreclr.dll`、`BepInEx\core\BepInEx.Core.dll`、`BepInEx\unity-libs\`（至少含 1 个 `.zip` 或 `.dll`）。
- 永不读取 `BepInEx.Core.dll` 作为基座版本。
- `FileVersionInfo.GetVersionInfo` 读取 BepInEx dll 版本：`ProductVersion` 经 `SemVer.Normalize` 为空时回退 `FileVersion`，仍空时记 `"unknown"`。
- 扫描 `Mods\` 时跳过以 `_` 或 `.` 开头的一级目录。

- [ ] **Step 4: 运行测试验证通过**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~LocalScannerTests"`
Expected: PASS

---

### Task 5: `InstallPlanner`（冲突建模、3 选 1 双存在、未勾选已装项与风险弹窗汇总）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Plan\InstallPlanModels.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Plan\InstallPlanner.cs`
- Test: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\InstallPlannerTests.cs`

**Interfaces:**
- Consumes: `CatalogDocument`, `LocalScanResult`, `SemVer`
- Produces:
  - `ConflictKind` enum：`BaseLegacy`, `BaseBroken`, `Upgrade`, `SameVersion`, `Downgrade`, `WorkshopOnly`, `DualLocalAndWorkshop`
  - `ConflictAction` enum：`Overwrite`, `Skip`, `RemoveLocalUseWorkshop`
  - `UnselectedAction` enum：`Keep`, `Uninstall`
  - `PlanInput`（`HashSet<string> SelectedIds`, `Dictionary<string, ConflictAction> ConflictDecisions`, `Dictionary<string, UnselectedAction> UnselectedDecisions`）
  - `InstallPlan`（`List<CatalogItem> FreshInstalls`, `List<ConflictItem> Conflicts`, `List<UnselectedInstalledItem> UnselectedInstalled`, `List<RiskNotice> BlockingRisks`）
  - `InstallPlanner.Build(CatalogDocument catalog, LocalScanResult scan, PlanInput input) -> InstallPlan`
  - `InstallPlanner.CollectRisks(InstallPlan plan, LocalScanResult scan) -> List<RiskNotice>`（汇总全部必须弹窗确认的风险项）
  - `InstallPlanner.CollectUninstallRisks(CatalogDocument catalog, LocalScanResult scan, IEnumerable<string> idsToRemove, bool purgeAll) -> List<RiskNotice>`

- [ ] **Step 1: 编写失败的单元测试 `InstallPlannerTests.cs`**

```csharp
[Fact] public void Build_LegacyBase_ClassifiedAsBaseLegacyDefaultOverwriteNoDowngradeRisk()
// Review Focus #5: scan.BaseState=Installed, BaseVersion="legacy" -> Kind=BaseLegacy, DefaultAction=Overwrite, 不进降级风险

[Fact] public void Build_NewerLocalBepInEx_ClassifiedAsDowngradeDefaultSkipAndRiskOnOverwrite()
// RedAlertTowers 本地 1.4.0 > 包内 1.3.8 -> DefaultAction=Skip；用户改为 Overwrite 时 CollectRisks 返回降级 danger 项

[Fact] public void Build_DualOfficialAndWorkshop_ExposesThreeWayChoiceAndSuperimposesDowngrade()
// 本地 Mods 有 1.2.0 且工坊有同 id -> Kind=DualLocalAndWorkshop, IsDowngrade=true, DefaultAction=RemoveLocalUseWorkshop

[Fact] public void CollectRisks_TriggersForMissingBaseHighRiskInstallAndRiskyUninstall()
// 1) 未勾 base 且本地无 base 但勾了 ModCenter -> 缺基座风险
// 2) 勾了 ItemOneCell -> 高卸载风险提醒
// 3) ItemOneCell 未勾且用户选 UnselectedAction.Uninstall -> 高风险卸载提醒
// 4) Disabled BepInEx 项标记 WasDisabled=true 供确认页提示恢复启用
```

- [ ] **Step 2: 运行测试确认失败**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~InstallPlannerTests"`
Expected: FAIL

- [ ] **Step 3: 实现 `InstallPlanModels.cs` 与 `InstallPlanner.cs`**

确保每类冲突的默认推荐决策严格符合 spec §5：
- `BaseLegacy` / `BaseBroken` / `Upgrade` / `SameVersion` → 默认 `Overwrite`
- `Downgrade` / `WorkshopOnly` → 默认 `Skip`
- `DualLocalAndWorkshop` → 默认 `RemoveLocalUseWorkshop`
- `UnselectedInstalled` → 默认 `Keep`（绝不默认删除）

- [ ] **Step 4: 运行测试验证通过**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~InstallPlannerTests"`
Expected: PASS

---

### Task 6: `QuickActionCfgEditor` 与 `ModCenterCoordinator`（精准局部配置协调）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Engine\QuickActionCfgEditor.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Engine\ModCenterCoordinator.cs`
- Test: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\ConfigCoordinatorTests.cs`

**Interfaces:**
- Produces:
  - `QuickActionCfgEditor.ReadFiveKeys(string cfgPath) -> Dictionary<string, int>`（返回 5 项 id 对应的毫秒值）
  - `QuickActionCfgEditor.ApplyFiveKeys(string cfgPath, IReadOnlyDictionary<string, bool> selectedSubs)`（UTF-8 无 BOM 写入：仅在 `[分类修改]` 段内更新 5 个中文键 `500`/`0`，保留所有注释、其他段、`[其他] Overrides`；段缺失时末尾补段；文件不存在时生成最小 cfg）
  - `ModCenterCoordinator.ClearDisabledMarker(string gameDir, string dllName) -> bool`（若 `BepInEx\config\com.local.survivallog.modcenter.cfg` `[DisabledTp]` 节含 `<dllName> = true`，仅将该行改为 `<dllName> = false`，UTF-8 无 BOM 写回，不动其余任何行）
  - `ModCenterCoordinator.RemoveConflictingPendingOps(string gameDir, string dllName) -> int`（解析 `BepInEx\ModCenter\pending.json`，仅过滤掉目标指向该 `<dllName>` 的 op，保留顶层结构、未知字段和其他 Mod 的 op；坏 JSON 容错记录警告不崩）

- [ ] **Step 1: 编写失败的单元测试 `ConfigCoordinatorTests.cs`**

```csharp
[Fact] public void QuickActionCfgEditor_PreservesCommentsOverridesAndWritesUtf8NoBom()
// Review Focus #3: 输入带 UTF-8 BOM + 中文注释 + [其他] Overrides = 1001:200 -> 写入后无 BOM，5 键按勾选为 500/0，注释与 Overrides 逐字保留

[Fact] public void QuickActionCfgEditor_MissingSection_AppendsSectionWithoutDataLoss()

[Fact] public void ModCenterCoordinator_ClearsOnlyTargetDisabledTpKeyAndPreservesOthers()
// [DisabledTp] 有 SurvivalLog.QuickAction.dll = true 和 OtherThirdParty.dll = true -> 仅 QuickAction 变 false，ThirdParty 与 [Debug] 原样保留

[Fact] public void ModCenterCoordinator_FiltersTargetPendingOpsPreservesUnknownFieldsAndSurvivesCorruptJson()
// Review Focus #1 & #5: 构造含未知顶层字段 "extraMeta": 42 与 2 条 op 的 pending.json -> 仅删目标 dll op，extraMeta 与另一条 op 完好；
// 坏 JSON "{broken" 时返回 0 不抛异常
```

- [ ] **Step 2: 运行测试确认失败**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~ConfigCoordinatorTests"`
Expected: FAIL

- [ ] **Step 3: 实现 `QuickActionCfgEditor.cs` 与 `ModCenterCoordinator.cs`**

先查阅 `ModCenter\SurvivalLog.ModCenter\Contracts\McPending.cs` 确认 `pending.json` 中实际使用的 op 字段名（如 `target` / `dll` / `ops`）再精确匹配过滤逻辑，绝不猜测字段名！

- [ ] **Step 4: 运行测试验证通过**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~ConfigCoordinatorTests"`
Expected: PASS

---

### Task 7: `InstallEngine` 与 `UninstallEngine`（原子部署、退役清理与纯净卸载）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Engine\ExecutionModels.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Engine\InstallEngine.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Core\Engine\UninstallEngine.cs`
- Test: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\EngineIntegrationTests.cs`

**Interfaces:**
- Consumes: `CatalogDocument`, `IPayloadSource`, `LocalScanResult`, `InstallPlan`, `SafeZipExtractor`, `ProcessGuard`, `QuickActionCfgEditor`, `ModCenterCoordinator`
- Produces:
  - `ProgressEvent`（`int Percent`, `string Stage`, `string LogLevel`, `string Message`）
  - `InstallExecutionOptions`（`Dictionary<string, bool> QuickActionSubs`, `bool QuickActionSubModified`, `bool SkipProcessCheckForTest`）
  - `ExecutionSummary`（`bool Success`, `string ErrorMessage`, `int Added`, `int Overwritten`, `int Skipped`, `int Uninstalled`, `bool WroteBepInEx`, `bool WroteOfficial`）
  - `InstallEngine.Execute(CatalogDocument catalog, IPayloadSource payload, LocalScanResult scan, InstallPlan plan, InstallExecutionOptions options, Action<ProgressEvent> onProgress) -> ExecutionSummary`
  - `UninstallEngine.UninstallItems(CatalogDocument catalog, LocalScanResult scan, IEnumerable<string> itemIds, bool purgeAll, Action<ProgressEvent> onProgress) -> ExecutionSummary`

- [ ] **Step 1: 编写失败的沙箱集成测试 `EngineIntegrationTests.cs`**

```csharp
[Fact] public void InstallEngine_FreshAndUpgrade_AtomicWriteProtectsCfgAndCleansLegacy()
// 1) 沙箱预置只读旧 dll、玩家已调 cfg、第三方插件、第三方 cfg、退役 BackpackExpand.dll/cfg、MCCleaner.dll、selfupdate.flag
// 2) 安装 Base + ModCenter + CabinetEverywhere + QuickAction(自定义子项未改动) + 官方 Mod
// Assert: .sl_base_version 落地；玩家 cfg 原样保留；QuickAction 已有自定义 200ms 未被覆写；
// 退役旧件与 flags 清除；无 .sltmp 残骸；第三方插件/cfg 完好。

[Fact] public void InstallEngine_QuickActionSubModified_WritesFiveKeys()
// QuickActionSubModified=true -> 5 键按勾选落盘且保留 Overrides

[Fact] public void InstallEngine_DualOfficialMod_RemoveLocalAndOverwriteRenamedFolder()
// Review Focus #4: 玩家改名后的 Mods\custom_name\ (同 officialId)：
// 1) RemoveLocalUseWorkshop -> 精准删掉 custom_name 不写新目录
// 2) Overwrite -> 删掉 custom_name 并部署到 Mods\<folderName>\，确保无双份同 id 目录

[Fact] public void InstallEngine_DisabledModOverwrite_ReEnablesAndSyncsModCenter()
// 预置 .disabled + modcenter.cfg [DisabledTp]=true + pending.json delete op -> 覆盖后 .disabled 消失、.dll 落地、[DisabledTp]=false、冲突 op 清除

[Fact] public void UninstallEngine_PurgeAll_CleansBaseSuiteAndRetiredButPreservesCfgSavesAndThirdParty()
// 预置基座 + 自家插件 + 退役 RoleUnlock.dll + MCCleaner.dll + 第三方插件 + 第三方官方 Mod + 玩家 cfg + plugins-data
// PurgeAll 后：基座/自家插件/自家官方 Mod/退役 dll 全部移除；所有 *.cfg、plugins-data、第三方插件与第三方官方 Mod 完好无损
```

- [ ] **Step 2: 运行测试确认失败**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj" --filter "FullyQualifiedName~EngineIntegrationTests"`
Expected: FAIL

- [ ] **Step 3: 实现 `ExecutionModels.cs`、`InstallEngine.cs` 与 `UninstallEngine.cs`**

关键实现点：
- 写入前检测目标目录写权限（创建/删除一个 probe 文件，失败即返回清晰中文权限错误）。
- 覆盖文件前清除 `FileAttributes.ReadOnly`，写 `<target>.sltmp` 后原子替换（`File.Delete` + `File.Move`），`finally` 清理遗留 `.sltmp`。
- `BepInEx\config\*.cfg` 一律 `onlyifdoesntexist`。
- `UninstallEngine` 在 `purgeAll=true` 时共享遍历 `catalog.RetiredSuiteFiles`，并再次防御性跳过任何 `.cfg` 路径。

- [ ] **Step 4: 运行全套 `Core` 单元测试与集成测试验证通过**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj"`
Expected: PASS（全绿，exit code 0）

---

### Task 8: `SurvivalLog.Installer.App`（单文件 WinForms + WebView2 宿主、JSON RPC 桥与 `--silent` CLI 模式）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\SurvivalLog.Installer.App.csproj`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\app.manifest`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\RuntimeBootstrap.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\SilentCliRunner.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\WebBridge.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\MainForm.cs`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\Program.cs`
- Modify: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.sln`（加入 `App.csproj`）

**Interfaces:**
- Consumes: `SurvivalLog.Installer.Core` 全部服务
- Produces:
  - 独立可执行宿主 `SurvivalLog.Installer.App.exe`（`net48`, `WinExe`, `x64`, `asInvoker`），所有 NuGet 托管 DLL 与 `WebView2Loader.dll` 内嵌为资源，启动零伴随 DLL。
  - CLI 参数契约（供自动化回归与开发调试）：
    - `--payload-dir <dir>`（可选：开发期指定外部载荷目录）
    - `--silent --dir "<gameDir>" [--preset recommended|full] [--components "base,QuickAction,..."] [--qa-subs "qa_item,qa_misc"] [--conflict overwrite|skip|remove-local]`（返回码 `0`=成功，非 `0`=失败并写 stderr）
    - `--silent --uninstall-all --dir "<gameDir>"`
  - WebView2 JSON RPC 协议（`window.chrome.webview.postMessage({ id, method, params })` → `{ id, ok, data, error }`，以及服务端推送 `{ event: "progress", data: ProgressEvent }`）：
    - `init` → `{ catalog, discovery, scan }`
    - `scanDir({ gameDir })` → `{ scan }`
    - `browseDir({ initialDir })` → `{ gameDir }`（弹出原生系统目录选择框）
    - `buildPlan({ selectedIds, conflictDecisions, unselectedDecisions })` → `{ plan }`
    - `runInstall({ selectedIds, conflictDecisions, unselectedDecisions, qaSubs, qaSubModified })` → 异步推送 `progress` 事件，返回 `{ summary, scan }`
    - `previewUninstall({ itemIds, purgeAll })` → `{ risks }`
    - `runUninstall({ itemIds, purgeAll })` → 异步推送 `progress` 事件，返回 `{ summary, scan }`
    - `openUrl({ url })`（仅放行白名单 `https://v.douyin.com/` 与 `steam://rungameid/4164790`）

- [ ] **Step 1: 创建 `App.csproj` 与 `app.manifest`（`asInvoker` + PerMonitorV2 DPI 感知）并加入 `.sln`**

配置 MSBuild 目标将 `Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`、`Newtonsoft.Json.dll` 以及 `runtimes/win-x64/native/WebView2Loader.dll`、`web/*` 嵌入程序集资源，且关闭输出目录冗余卫星目录。

- [ ] **Step 2: 实现 `RuntimeBootstrap.cs` 与 `Program.cs`**

关键实现点：
- `Program.Main` 第一行（在 JIT 触及任何引用 WebView2/Newtonsoft 类型的方法之前！）调用 `RuntimeBootstrap.Install()` 注册 `AssemblyResolve` 并按 SHA-256 哈希提取 `WebView2Loader.dll` 到 `%LOCALAPPDATA%\SurvivalLogInstaller\runtime\<hash>\` 后 `LoadLibrary`。
- 检测 `--silent` 参数时直接路由到 `SilentCliRunner.Run(args)`，绝不初始化 WinForms 或 WebView2。
- GUI 模式下用 `CoreWebView2Environment.GetAvailableBrowserVersionString()` 检测运行时；缺失时弹原生 WinForms 友好对话框，附按钮跳转 `https://go.microsoft.com/fwlink/p/?LinkId=2124703`。

- [ ] **Step 3: 实现 `SilentCliRunner.cs`、`WebBridge.cs` 与 `MainForm.cs`**

关键实现点：
- `MainForm` 初始尺寸 `980×700`（最小 `840×580`），窗体居中；WebView2 使用独立用户数据目录 `%LOCALAPPDATA%\SurvivalLogInstaller\webview2`；通过 `AddWebResourceRequestedFilter("https://app.local/*", ...)` 从嵌入资源零端口响应 HTML/CSS/JS；生产禁用右键审查与 F12（开发 `--payload-dir` 模式保留 DevTools）。
- `WebBridge` 在后台线程运行 `InstallEngine` / `UninstallEngine`，经 `BeginInvoke` 安全回主线程向 WebView2 推送进度。
- `openUrl` 严格校验 URL 前缀，仅允许抖音主页与 `steam://rungameid/4164790`。

- [ ] **Step 4: 构建 `App.csproj` 验证零警告错误并验证 `--silent` CLI 参数可运行**

Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" build "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\SurvivalLog.Installer.App.csproj" -c Release`
Expected: Build succeeded（0 Error，且检查输出 `SurvivalLog.Installer.App.exe` 独立拷贝到空临时目录仍能正常解析内嵌程序集运行）

---

### Task 9: 生产前端 UI（`src/SurvivalLog.Installer.App/web/`）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\web\index.html`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\web\styles.css`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\web\app.js`
- Create: `E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\web\rpc.js`

**Interfaces:**
- Consumes: Task 8 的 `WebBridge` JSON RPC 协议（`init`, `scanDir`, `browseDir`, `buildPlan`, `runInstall`, `previewUninstall`, `runUninstall`, `openUrl`, `progress` 事件）
- Produces: 与定稿原型 [installer-prototype.html](../../installer-prototype.html) 视觉与交互一致的正式生产前端（移除原型顶部控制台，接入真实后端扫描/计划/落盘/卸载数据）。

- [ ] **Step 1: 创建 `rpc.js`（Promise RPC 客户端 + `progress` 事件订阅）**

单文件职责清晰（<120 行），支持超时与后端错误 toast 展示。

- [ ] **Step 2: 创建 `index.html` 与 `styles.css`**

以定稿原型 [installer-prototype.html](../../installer-prototype.html) 为视觉蓝本：
- 去掉原型顶部 `.demo-bar` 与模拟窗口外框，让界面直接铺满 WebView2 真实窗口（`100vw × 100vh`，零外层滚动条）。
- 保留完整 CSS 变量体系、暗炭灰 + 琥珀金主题、天蓝右上角 `官方格式 · 免基座` 角标、红色高卸载风险框、底部纯文字抖音 ID 跳转条（无二维码）、`prefers-reduced-motion`、`:focus-visible`、全矢量 Lucide SVG 图标（零 emoji）。

- [ ] **Step 3: 创建 `app.js`（驱动全部 7 个页面与风险弹窗）**

严格对齐定稿规格中原型之后的 3 处评审补强：
1. **双重存在 3 选 1**：当后端 `buildPlan` 返回 `kind == "DualLocalAndWorkshop"` 时，确认页渲染 3 键切换（`移除本地改用工坊` / `跳过（保留现有本地版）` / `覆盖本地版`），且若同时 `isDowngrade == true` 叠加红字降级风险说明。
2. **`.disabled` 与 `Broken` 基座文案**：`wasDisabled == true` 的冲突行标注「此前在 MOD 管理中心被停用，覆盖安装将同时恢复启用」；`baseState == "Broken"` 在首页体检、确认页（建议覆盖修复）与卸载页（允许清理残件）均清晰展示。
3. **`QuickAction` `qaSubModified` 脏标记**：从 `scan.quickActionSubStates` 初始化 5 子项复选框，初始 `qaSubModified = false`；仅当用户在自定义页点改任一子项时置为 `true`，原样随 `runInstall` 传给后端。

- [ ] **Step 4: 重新编译 `App.csproj` 确认前端静态资源正确嵌入且无 JS 语法错误**

Run: `node --check "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\web\rpc.js"; node --check "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\web\app.js"; & "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" build "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.App\SurvivalLog.Installer.App.csproj" -c Release`
Expected: `node --check` 零输出退出码 0，dotnet build 成功。

---

### Task 10: 打包流水线与端到端沙箱回归闸门（`tools/`）

**Files:**
- Create: `E:\Game\Mod\survivallog-installer\tools\make_base_zip.ps1`
- Create: `E:\Game\Mod\survivallog-installer\tools\pack.ps1`
- Create: `E:\Game\Mod\survivallog-installer\tools\install_notes.tpl.txt`
- Create: `E:\Game\Mod\survivallog-installer\tools\test_installer.ps1`
- Modify: `E:\Game\Mod\survivallog-installer\docs\ROADMAP.md`（更新项目 A 状态与打包命令说明）

**Interfaces:**
- Consumes: `catalog/catalog.json`, `SurvivalLog.Installer.App.exe`, `PayloadPacker`（或同协议 24 字节 Trailer 拼装）, 相邻目录 `E:\Game\Mod\survivallog-mods\` 与 `E:\Game\Mod\survivallog-workshop-mods\mods\`
- Produces:
  - `dist\生存日志MOD安装器_v<suiteVersion>.exe`（完整离线单文件）
  - `dist\【必读】安装说明.txt`（UTF-8 带 BOM）
  - 可重复执行的沙箱回归脚本 `tools\test_installer.ps1`

- [ ] **Step 1: 编写 `tools/make_base_zip.ps1`**

参考 `legacy-inno\tools\make_base_release.ps1`，从本机游戏目录收集 `winhttp.dll`、`doorstop_config.ini`、`.doorstop_version`、`dotnet\`、`BepInEx\core\`、`BepInEx\unity-libs\`、`BepInEx\config\BepInEx.cfg`（强制确保 `[Logging.Disk] Enabled = true`），落盘至本仓 `cache\SurvivalLog.Base.zip`（绝不写回 `suite\release\`），并断言 `unity-libs` 文件数 ≥ 70。

- [ ] **Step 2: 编写 `tools/install_notes.tpl.txt` 与 `tools/pack.ps1`**

`pack.ps1` 参数：`[-RebuildBase]` `[-SkipTest]` `[-AllowMissingItemOneCell]`（默认严格模式：任意清单内 zip 缺失立刻 throw 报错提示具体仓库与命令，绝不静默跳过）：
1. 读取 `catalog/catalog.json`，验证 `suiteVersion`、`baseVersion`；
2. 定位 Base zip（优先 `cache\SurvivalLog.Base.zip`，回退 `suite\release\SurvivalLog.Base.zip`，`-RebuildBase` 先跑 `make_base_zip.ps1`）；
3. 严格按 `catalog.json` 钉死版本号收集 23 个 BepInEx zip，回填 `sizeKB`；
4. 打包 4 个官方格式 Mod（校验根 `mod.json` 与 `id` 一致，仅收白名单：`mod.json`、`preview.*`、`data/`、`icons/`、`models/`、`scripts/`、`textures/`、`audio/`，排除 `.blend` 等源文件），回填 `version` 与 `sizeKB`；
5. 组装 `payload.zip`（外层 Store 压缩避免重复压缩耗时），编译 `App.csproj -c Release`，拼接 `App.exe` + `payload.zip` + 24 字节 `SLPK0001` Trailer 输出 `dist\生存日志MOD安装器_v<suiteVersion>.exe`；
6. 生成 `dist\【必读】安装说明.txt`（UTF-8 带 BOM）；未传 `-SkipTest` 时自动调用 `tools\test_installer.ps1`。

- [ ] **Step 3: 编写端到端沙箱回归脚本 `tools/test_installer.ps1`**

针对最终生成的单文件 `dist\生存日志MOD安装器_v<Ver>.exe`（拷贝到独立空目录运行，证明零伴随 DLL 依赖！），覆盖 spec §7.2 全部 7 条断言：
1. 全新沙箱安装基座 + `unity-libs` + `BepInEx.cfg` + `.sl_base_version`；
2. 第三方插件、第三方 cfg、第三方官方 Mod 全程完好；
3. 退役旧件（`BackpackExpand`、`CabinetTagFilter`、`MCCleaner.dll`）与过时标志位被正确清理，且业务 cfg 不误删；
4. 预置新版 `RedAlertTowers` 与「本地+工坊双存在」官方 Mod 在 `--conflict skip` / `overwrite` / `remove-local` 下均准确执行；
5. `QuickAction` 已有自定义 cfg（`200ms`）在未传 `--qa-subs` 时保留原值，传入 `--qa-subs` 时精准覆写 5 键；
6. 预置 `.disabled` 插件 + `modcenter.cfg [DisabledTp]=true` + `pending.json` 冲突 op 在覆盖安装后恢复启用并清理冲突 op；
7. `--uninstall-all` 后基座、自家插件、自家官方 Mod 与退役旧 dll 全部清除，所有 `*.cfg`、`plugins-data\`、第三方插件与第三方官方 Mod 完好无损。

- [ ] **Step 4: 生成缺失前置 `ItemOneCell` release zip（或与用户确认后打包）并执行全量 `pack.ps1` + 实机 GUI 冒烟**

Run:
1. 先确认 `E:\Game\Mod\survivallog-mods\ItemOneCell\release\SurvivalLog.ItemOneCell_v0.1.0.zip` 就绪（若缺失则在 `ItemOneCell` 仓跑 `.\release.ps1 -PackageOnly` 生成）；
2. `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" test "E:\Game\Mod\survivallog-installer\src\SurvivalLog.Installer.Tests\SurvivalLog.Installer.Tests.csproj"`
3. `powershell -NoProfile -ExecutionPolicy Bypass -File "E:\Game\Mod\survivallog-installer\tools\pack.ps1"`
Expected: 全部单元测试通过 + 最终单文件 `dist\生存日志MOD安装器_v3.0.0.exe` 编译打包成功 + `test_installer.ps1` 全部 7 项回归通过，且人工双击启动 GUI 验证 WebView2 渲染、全部 7 个页面交互与风险弹窗无报错。

---

## Self-Review Check (Completed)

- **Spec coverage**: 逐节核对 `docs/superpowers/specs/2026-12-27-installer-v3-design.md` §1–§7，所有需求、4 项工程裁定与 3 项用户拍板均已落地到对应 Task 1–10。
- **Type consistency**: `CatalogDocument`, `LocalScanResult`, `BaseInstallState`, `ConflictKind`, `ConflictAction`, `UnselectedAction`, `InstallPlan`, `ExecutionSummary`, `WebBridge` RPC 方法名在全部 Task 间逐一对齐。
- **Review Focus coverage**: 5 类高危边缘情况均已绑定到对应 Task（Task 2/3/4/5/6/7）的具名断言测试中。
