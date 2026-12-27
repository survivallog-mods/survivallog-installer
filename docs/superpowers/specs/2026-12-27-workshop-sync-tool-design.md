# 《生存日志》创意工坊 MOD 同步助手（项目 B）— 正式设计文档

- **日期：** 2026-12-27
- **状态：** 已审批（按方案 A 实施）
- **交互原型：** [workshop-tool-prototype.html](../../workshop-tool-prototype.html)
- **相关决策：** [ADR 001](../../adr/001-split-installer-and-workshop-tool.md) · [ADR 002](../../adr/002-net48-webview2-appended-payload.md) · [ADR 003](../../adr/003-local-conflict-and-safety-boundaries.md) · [ADR 004](../../adr/004-workshop-sync-tool-architecture.md)

---

## 1. 背景与目标

### 1.1 问题与动机
《生存日志》（Steam AppID `4164790`）原生只会自动加载 Steam 创意工坊里的**官方格式 Mod**（含 `mod.json`）；玩家在创意工坊订阅的第三方 **BepInEx 插件**，Steam 只会下载到 `steamapps/workshop/content/4164790/<id>/`，游戏不会自动加载，小白玩家经常不知道怎么找工坊目录、怎么解压、怎么装 BepInEx 基座、以及取消订阅后怎么清理残留。

### 1.2 产品定位
做一个**独立、免安装、可反复打开使用**的单文件绿色桌面工具——**《生存日志 · 创意工坊 MOD 同步助手》**：
- **内置 BepInEx 框架基座**：即使玩家从未下载过一键安装包，打开本工具检测到未装或残缺基座时，也会在列表顶部默认勾选列出基座（可取消，不强制），一键把基座和工坊插件同时装齐。
- **高频日常工作台**：区别于项目 A 的一次性多步向导，本工具打开即进入 3 列封面卡片工作台，展示已订阅工坊条目的封面、标题、包结构、安装/更新/残留状态，支持单项或批量安装、更新、无痕卸载与残留清理。
- **零静默覆盖 + 强基座保护**：绝不静默覆盖游戏目录里已有且不受当前工坊条目托管的插件；强行剥离第三方压缩包里误夹带的旧 BepInEx 基座文件；绝不覆盖或删除玩家 `.cfg` 个人配置、存档与第三方手工插件。

### 1.3 非目标与反目标（Non-Goals / Anti-Goals）
- **非目标（本期不做）**：
  - 不做多游戏切换（本期专做《生存日志》AppID `4164790`，仅在核心扫描器保留 `appId` 参数方便未来扩展）；
  - 不内置 28 个套件 Mod 本体（那是项目 A 一键安装包的职责）；
  - 不自动解压 `.rar` / `.7z` 加密或专有格式（识别后标「需手动处理」并提供直达工坊目录按钮）；
  - 不做 Steam 账号登录、不代为订阅/取消订阅工坊条目（仅读取本地工坊目录与调用免登录公开元数据接口）。
- **反目标（绝对不能发生）**：
  - 第三方工坊压缩包把旧版 `winhttp.dll` / `BepInEx/core/` / `BepInEx.cfg` 覆盖进游戏导致基座损坏；
  - 同一插件 DLL 被写到两个不同子目录导致 BepInEx 启动重复 GUID 报错；
  - 断网或 Steam API 超时时卡死界面或阻止安装/卸载；
  - 卸载工坊插件时误删用户 `.cfg` 配置、游戏存档或其他 Mod 文件。

---

## 2. 技术选型与备选方案（Approaches）

与项目 A 同仓（`E:\Game\Mod\survivallog-installer\`）双入口复用：
- 共享 `SurvivalLog.Installer.Core`（扩充 `Workshop/` 命名空间）与 `SurvivalLog.Installer.Tests`；
- 新增轻量 WinForms + WebView2 宿主项目 `SurvivalLog.WorkshopTool.App`（`net48 x64`），复刻项目 A 的单文件依赖内嵌（`AssemblyResolve` + `WebView2Loader.dll`）、高 DPI 自适应（`GetDpiForWindow`）与原生启动加载遮罩（`StartupOverlay`）；
- 复刻 `SLPK0001` 尾部载荷机制，只塞入 1 条目的 `catalog.json`（`base`）与现有 `cache\SurvivalLog.Base.zip`，单文件成品约 47 MB。

### 压缩包解压方案对比（已选定方案 A）

| 方案 | 做法 | 收益 | 代价 | 结论 |
| :--- | :--- | :--- | :--- | :--- |
| **方案 A（已选定）** | 纯 `.NET 4.8` 原生 `ZipArchive`（复用 `SafeZipExtractor`）+ 目录直拷 + 散装 `.dll`；`.rar`/`.7z` 提示手动处理并一键开目录 | 零新增第三方 NuGet/原生依赖，单文件壳最干净，安全边界窄且已验证 | 不自动解 `.rar`/`.7z` | **采用** |
| **方案 B** | 额外内嵌 `SharpCompress` 自动解 `.rar`/`.7z` | 多覆盖极少数传 `.rar`/`.7z` 的作者 | 需额外内嵌 5+ 个传递 DLL，分卷/加密/部分 RAR5 仍会失败，扩大路径穿越与内存炸弹防御面 | 未采用 |
| **方案 C** | 合并进项目 A 一键安装包 | 单一入口 | 违背“一次性大整包 vs 高频轻量工坊同步”的定位拆分（见 ADR 001） | 已排除 |

---

## 3. 核心架构与模块边界

### 3.1 解决方案结构
```text
src/
├── SurvivalLog.Installer.Core/
│   ├── Catalog/     (复用)
│   ├── Steam/       (复用 SteamLocator, ProcessGuard)
│   ├── Payload/     (复用 PayloadSource, SafeZipExtractor, SubReadOnlyStream)
│   ├── Scan/        (复用 LocalScanner，补一个轻量 BaseScan 入口免填整份 28 项 catalog)
│   ├── Engine/      (复用 FileOps, InstallEngine.DeployBase, ModCenterCoordinator)
│   └── Workshop/    (新增)
│       ├── AcfParser.cs                 # 解析 appworkshop_4164790.acf
│       ├── WorkshopModels.cs            # 条目、分类、台账、冲突、计划与结果模型
│       ├── WorkshopArchiveClassifier.cs # 识别官方格式/ZIP/目录/散装DLL/不支持，并执行基座保护剥离
│       ├── WorkshopLedger.cs            # 读写 BepInEx\.sl_workshop_ledger.json
│       ├── WorkshopScanner.cs           # 扫描工坊目录 + ACF + 台账 + 冲突预检
│       ├── WorkshopMetaClient.cs        # 批量请求 Steam GetPublishedFileDetails + 本地封面/元数据缓存
│       └── WorkshopSyncEngine.cs        # 优先部署基座 + 原子安装/更新/卸载/残留清理
├── SurvivalLog.Installer.App/           (项目 A，保持不变)
├── SurvivalLog.WorkshopTool.App/        (新增：项目 B 单文件 WebView2 宿主 + --silent CLI)
│   ├── Program.cs / RuntimeBootstrap.cs / MainForm.cs / StartupOverlay.cs
│   ├── WorkshopBridge.cs / SilentWorkshopCliRunner.cs
│   ├── assets/app.ico
│   └── web/ (index.html, styles.css, icons.js, rpc.js, views.js, modals.js, app.js)
└── SurvivalLog.Installer.Tests/
    └── Workshop*.cs                     (新增全套核心单元测试)
tools/
├── pack-workshop.ps1                    # 编译并拼接 cache\SurvivalLog.Base.zip → dist\生存日志工坊MOD同步助手_v1.0.0.exe
└── test_workshop_tool.ps1               # 独立空目录单文件 E2E 回归脚本（模拟工坊目录/ACF/基座/冲突/卸载）
```

> 共享约定：若 `RuntimeBootstrap` / `StartupOverlay` 逻辑在两个 App 间高度一致，可在 `tools/` 或 `src/SurvivalLog.Installer.Shared/` 以 compile-include 方式共享，避免两份拷贝漂移（由实现者决定，保证单文件内嵌行为完全一致）。

---

## 4. 关键业务规则与数据结构

### 4.1 Steam 工坊扫描与版本戳（`AcfParser` + `WorkshopScanner`）
1. **目录定位**：复用 `SteamLocator.DiscoverGameAndLibraries()` 与 `CollectWorkshopAppDirs(gameDir, steamLibraries, "4164790")`。用户手动切换游戏目录时，同步推算该游戏目录同库 `../../workshop/content/4164790` 并重新扫描。
2. **ACF 解析**：对每个工坊内容目录，读取其上两级对应的 `steamapps\workshop\appworkshop_4164790.acf`，解析 `"WorkshopItemsInstalled"` 节点下每个数字 ID 的 `"manifest"`、`"timeupdated"`（Unix 秒）与 `"size"`。采用容错 VDF 块解析（支持嵌套大括号、转义引号、忽略未知字段，文件缺失或损坏时记录 warning 而非崩溃）。
3. **条目去重**：若多个 Steam 库中意外出现同一工坊 ID，优先采用其同库 ACF 中已登记的目录；否则选目录最后修改时间较新的一个。
4. **本地内容指纹（ACF 兜底）**：每个工坊目录同时计算确定性内容指纹 `contentFingerprint`（目录内所有文件的「小写相对路径 + 字节长度 + UTC LastWriteTimeTicks」按路径排序后取 SHA-256 前 16 位）。
   - 更新判定规则：当 ACF 中存在非空 `manifest` 或 `timeupdated > 0` 且台账中也记录了 ACF 字段时，比对 `(acfManifest, acfTimeUpdated)`；否则回退比对 `contentFingerprint`。两者只要变化即判为 `UpdateAvailable`。

### 4.2 工坊包结构分类与路径归一化（`WorkshopArchiveClassifier`）
对每个数字 ID 目录按**严格顺序**分类（单个文件只读扫描，不解压落盘）：

1. **官方格式（`OfficialNative`）**：
   - **仅检查工坊条目根目录** `<itemDir>\mod.json`，且解析 JSON 校验存在非空字符串 `"id"`（与项目 A `LocalScanner.ScanWorkshopOfficialMods` 及《生存日志》游戏本体实际加载规则严格一致）。
   - 若 `mod.json` 错套在子目录下（游戏不会加载），不误判为 `OfficialNative`，交由后续规则处理或落入 `Unsupported`（附提示“检测到嵌套 mod.json，游戏无法直接加载”）。
   - 不可勾选安装；UI 归入「官方格式（免搬运）」页签，明确告知游戏原生直读。
2. **ZIP 压缩包（`BepInExZip`）**：
   - 在目录根层（或单层包装目录）查找 `*.zip`：
     - 恰好 1 个 `.zip`：以只读 `ZipArchive` 枚举全部条目，逐条经过 `SafeZipExtractor` 同款路径穿越与绝对路径校验。
     - 若根层有 ≥ 2 个 `.zip`：直接判为 `Unsupported`（原因：`MultipleArchives`，不猜装哪一个）。
     - 若 `.zip` 损坏或加密：判为 `Unsupported`（原因：`CorruptOrEncryptedArchive`）。
   - **单层壳剥离**：若压缩包内所有非目录条目共享同一个顶层目录名且该顶层目录名**不是** `BepInEx` / `plugins` / `patchers` / `config`（例如 `MyMod_v1.2/BepInEx/plugins/Foo.dll`），自动剥掉这层外壳再做路径映射。
   - **目标路径映射（严格白名单收口在 `BepInEx/` 子树内）**：
     - 若包含 `BepInEx/` 前缀条目：仅保留 `BepInEx/plugins/**`、`BepInEx/patchers/**`、`BepInEx/config/**` 下的合法文件；**凡位于 `BepInEx/` 之外的任何根层/旁路条目**（无论是否为已知黑名单，如 `安装教程.txt`、`演示.png`、`Mods/`、`version.dll`、辅助 `.exe` 等）一律不落盘，并记入 `StrippedOutOfScopeFiles`。
     - 否则若顶层包含 `plugins/`、`patchers/` 或 `config/`：仅将这 3 个目录下的合法文件补齐 `BepInEx/` 前缀，其余顶层杂项一律剥离记入 `StrippedOutOfScopeFiles`。
     - 否则若存在有效 `.dll` 文件（满足 PE 头 `MZ` 校验且非被禁止基座 DLL）：将所有非忽略、非被禁止文件映射至 `BepInEx/plugins/<relPath>`。
     - 否则：判为 `Unsupported`（原因：`UnrecognizedStructure`）。
3. **直接解包目录（`BepInExDirectory`）**：
   - 无 `.zip`，但工坊目录直接包含 `BepInEx/`、`plugins/` 或 `patchers/` 子目录；按规则 2 相同规则归一化目标路径。
4. **散装 DLL（`LooseDll`）**：
   - 无 `.zip`、无 `.rar`/`.7z`、无 `BepInEx/`/`plugins/` 目录，且目录内存在 ≥ 1 个通过 `MZ` 头校验且非基座 DLL 的 `.dll` 文件；将全部非忽略、非基座文件映射至 `BepInEx/plugins/<relPath>`。
5. **不支持 / 需手动处理（`Unsupported`）**：
   - 发现 `.rar` / `.7z` 且无可用 `.zip`/`BepInEx/`/`.dll` → `UnsupportedArchiveFormat`；
   - 其他不符合以上规则 → `UnrecognizedStructure`；
   - 不可勾选安装，卡片提供「文件与说明」和「打开工坊目录」。

**说明文本提取**：扫描阶段顺带读取工坊目录或压缩包顶层的 `说明.txt` / `README.txt` / `README.md`（优先 UTF-8，含 GBK/ANSI 兜底，截断上限 16 KB）供「文件与说明」弹窗展示。

### 4.3 `BepInEx/` 白名单沙箱、基座强保护与配置保护
1. **目录写权限白名单（核心安全不变量）**：
   - 工坊同步引擎**只允许向 `BepInEx/plugins/**`、`BepInEx/patchers/**`、`BepInEx/config/**` 三个子树写入**（内置基座安装走独立 `InstallEngine.DeployBase` 路径，不受此限）。任何落点在允许子树之外的文件（如游戏根目录的 `winhttp.dll`、`version.dll`、`doorstop_config.ini`、`.exe`、`Mods/`、`dotnet/`、`BepInEx/core/`、`BepInEx/unity-libs/`、`BepInEx/cache/`、`BepInEx/interop/`、`BepInEx/.sl_base_version`、`BepInEx/.sl_workshop_ledger.json`、`BepInEx/config/BepInEx.cfg`、`BepInEx/LogOutput.log` 等）一律**强制剥离不写盘**。
   - 被剥离条目区分归入 `StrippedBaseFiles`（基座/核心保护文件，UI 显示绿色 `基座保护已开启` 标签）与 `IgnoredFiles`（说明文档/预览图等非运行文件），均在「文件与说明」弹窗中透明展示。
   - **安全闸门**：若剥离越界与忽略文件后，剩余有效待安装文件数为 0（或者有效文件里不含任何 `.dll` 且不含 `BepInEx/plugins/`、`BepInEx/patchers/` 下的文件），则降级判为 `Unsupported`（`OnlyBaseOrEmpty`）。
2. **说明/预览文件忽略（不拷贝进 `BepInEx/plugins/`）**：
   - 在扁平 ZIP / 散装 DLL 分支中，忽略顶层的说明与工坊杂项：`说明.txt`、`readme.txt`、`readme.md`、`license`、`license.txt`、`changelog.txt`、`changelog.md`、`preview.png`、`preview.jpg`、`item.vdf`。
3. **`.cfg` 配置文件保护**：
   - 映射到 `BepInEx/config/**.cfg` 的文件标记 `IsConfig = true`：安装时执行 `onlyifdoesntexist`（已存在则保留玩家配置，绝不覆盖）；卸载与更新清理时**绝不删除**。
4. **预加载器风险标记**：
   - 若映射结果包含 `BepInEx/patchers/**`，标记 `HasPatchers = true`，确认弹窗高亮提示「含底层补丁（patchers），仅建议信任作者时安装」。

### 4.4 本地台账（`BepInEx\.sl_workshop_ledger.json`）、状态机与外部修改校验
- 位置：`<GameDir>\BepInEx\.sl_workshop_ledger.json`（随游戏目录走，换机/重开工具不丢失；统一 UTF-8 无 BOM 经 `FileOps.WriteUtf8NoBomAtomic` 原子写入）。
- 字段：`schemaVersion: 1`，`entries` 为 `workshopId -> LedgerEntry`，包含 `workshopId`、`title`、`acfManifest`、`acfTimeUpdated`、`contentFingerprint`、`installedAtUtc`、`files[]`（每项含 `relPath`、`sha256`、`isConfig`）。
- **扫描期状态推导（只检查存在性与版本戳，扫描期不对大文件算哈希以保证秒开）**：
  - 存在于工坊 + 存在于台账：
    - 若台账中所有非配置插件文件均存在（或存在对应 `.disabled` 禁用副本）：版本戳变化 → `UpdateAvailable`，未变化 → `Installed`（存在 `.disabled` 时附 `HasDisabledNotice = true`）。
    - 若台账中所有非配置文件都已被手动删光 → `NotInstalled`（可重新安装）。
    - 若仅部分非配置文件丢失 → `UpdateAvailable`（提示「文件不完整，建议重新同步」）。
  - 存在于工坊 + 不在台账：按分类器结果置 `NotInstalled` / `Official` / `Unsupported`。
  - 不在工坊 + 存在于台账：
    - 若台账中仍有 ≥ 1 个非配置文件存在于磁盘 → `Orphaned`（`已取关 · 有残留`，归入「残留与异常」并在顶部提示一键清理）。
    - 若磁盘已无任何残留 → 扫描结果不展示（下次写台账时自动裁剪）。
- **`files[].sha256` 外部修改校验闸门（仅在卸载/更新预览与执行前按需校验目标文件）**：
  - 玩家可能在安装后通过游戏内 `ModCenter` 在线更新、项目 A 覆盖或手工替换了该 DLL。
  - **卸载 / 清理残留预览（`previewUninstall`）**：逐一比对目标非配置文件磁盘 `sha256` 与台账记录值：
    - 一致 → 正常标记「将被删除」；
    - 不一致 → 标为 `ExternallyModified`，在卸载确认弹窗高亮提醒「该文件曾被 ModCenter 或其他方式更新/修改过」，由用户选择 **`仍要删除文件`** 或 **`保留磁盘文件（仅移除工坊台账）`**，绝不静默删掉外部新版。
  - **覆盖更新预览（`previewSync`）**：若待更新条目的旧文件磁盘 `sha256` 与台账不一致，同样归入冲突提醒，由用户决定「覆盖为工坊版」或「跳过整条保留现状」。

### 4.5 冲突检测、条目级原子决策与 `ModCenter` 协调
每次 `previewSync` 对批次内所有待安装/更新条目执行三层冲突预检：
1. **磁盘同路径冲突（`SamePathExisting`）**：目标 `relPath` **或 `relPath + ".disabled"`** 已存在于磁盘，且在台账中**不属于当前条目 `X`**（含被另一工坊条目 `Y` 占用，或一键安装包/手动安装的非台账文件）。
2. **磁盘异路径同名 DLL 冲突（`DuplicateDllElsewhere`）**：目标文件是 `.dll` 且落点在 `BepInEx/plugins/` 下，但 `BepInEx/plugins/` 的**其他子路径**已存在同名 `.dll` 或 `.dll.disabled`（不属于 `X`）。
3. **同批次内部冲突（`IntraBatchCollision`）**：用户在同一次批量同步中同时勾选了 `X` 和 `Y`，且两者映射出相同目标路径或 `BepInEx/plugins/` 下同名 `.dll`。
4. **条目级原子决策规则（禁止半成品落盘）**：
   - 冲突决策以**工坊条目（`workshopId`）为原子粒度**（不做单文件半跳过，避免只落 `.assets` 不落 `.dll` 造成残缺和台账失真）：
     - 存在磁盘冲突（含 `ExternallyModified`）的条目，用户二选一：**`Overwrite`（覆盖并清理冲突/重复/禁用副本）** 或 **`Skip`（整条跳过，不写任何文件、不改台账、不删旧版文件）**。
     - 存在 `IntraBatchCollision` 的冲突组，确认弹窗要求用户指定**唯一保留安装的条目**（其余互撞条目自动置 `Skip`，或全组跳过），禁止未裁决直接执行。
   - **台账归属移交与 `ModCenter` 协调**：
     - 选 `Overwrite` 接管原属台账条目 `Y` 的路径时，同步从 `Y` 的台账 `files[]` 中剥离该路径（防止日后卸载 `Y` 误删 `X` 的文件）。
     - 无论首次安装还是覆盖更新，只要目标位置或清理的重复位置存在 `.disabled` 禁用副本，选 `Overwrite` 后一律删除 `.disabled` 并调用 `ModCenterCoordinator` 清除 `[DisabledTp]` 与 `pending.json` 中对应目标项（同步补齐 `ModCenterCoordinator` 对 `BepInEx/plugins/` 子目录路径分隔符的归一匹配，确保与 `ModCenter` 一致）。
   - **更新期旧件清理**：仅在条目整条落盘成功后，再删除旧台账中已不再出现在新版里的非配置文件（先验 `sha256` 未被外部修改或已获用户覆盖确认），最后原子写入新台账。
5. **内置基座前置规则**：
   - 检测到基座为 `NotInstalled` 或 `Broken` 时：列表顶部置顶展示「BepInEx 框架基座 v3.0.0（前置必装 · 已内置 · 默认勾选）」，支持「仅装基座」或随工坊插件一起一键安装；执行时**永远先落地基座**（复用 `InstallEngine` 基座部署逻辑，写入 `BepInEx/.sl_base_version` 且保护已有 `BepInEx.cfg`），再同步工坊插件。
   - 用户可手动取消勾选基座（不做强制锁死）；若未装基座且取消勾选同时安装工坊插件，确认弹窗显示醒目红色风险提示，确认后允许继续复制文件。
   - 若基座已处于 `Installed` 状态（含 `legacy` 或任意完整基座）：顶部仅显示绿色「BepInEx 基座已就绪」状态标，不占用列表空间。

### 4.6 Steam 封面与标题拉取及本地缓存（`WorkshopMetaClient`）
- **接口**：`POST https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/`（表单 `itemcount=N&publishedfileids[0]=...`，每批最多 50 条，单次请求超时 6 秒，自动继承 Windows 系统代理）。
- **返回字段**：提取 `title`、`preview_url`、`time_updated`、`file_size`、`tags`（不依赖需要 API Key 的作者昵称接口；未联网时标题回退为本地压缩包名/目录名）。
- **本地缓存**：`%LOCALAPPDATA%\SurvivalLogWorkshopTool\cache\`
  - `meta.json`（缓存元数据，软刷新周期 24 小时；点「重新扫描工坊」可刷新缺失或过期条目）；
  - `covers/<workshopId>.<ext>`（仅接受 `image/jpeg|png|webp|gif` 且体积 ≤ 5 MB，按 `https://app.local/cover/<workshopId>` 由宿主本地流响应给 WebView2，保证 WebView2 仍保持零外链、严禁外域导航的安全边界）。
- **异步非阻塞加载**：启动时先完成本地扫描并立即渲染工作台（已缓存封面秒出），再在后台异步拉取缺失/过期的元数据与封面，拉回后通过 `metaUpdated` 事件增量更新卡片；断网或超时时切为离线提示横幅，绝不阻塞安装、更新与卸载。

---

## 5. 前端 UI 与宿主契约

### 5.1 视觉与交互（与定稿原型一致）
- 沿用项目 A 暗色战术视觉体系（`#151822` + `#e8a33d` 琥珀强调 + `#c084fc` 工坊紫区分身份），逻辑默认窗口 `1140×780`（按真实 DPI 缩放）、深色标题栏、原生 `StartupOverlay` 启动遮罩。
- 单页卡片工作台：顶栏（品牌/基座状态/重扫）→ 目录条（游戏目录/工坊目录/切换目录/打开 plugins）→ 动态提示区（运行中拦截 / 未装基座默认勾选置顶卡片 / 离线横幅 / 残留提醒）→ 5 个筛选页签（`待安装 / 有更新`、`全部订阅`、`已安装托管`、`官方格式 (免搬运)`、`残留与异常`）+ 搜索框 → 3 列封面卡片网格 → 底部批量操作条 → 底部作者抖音跳转条（无二维码）。
- 3 个模态框：`文件与说明预览`、`同步安装/更新与冲突确认 + 实时进度`、`卸载/残留清理确认`。

### 5.2 RPC 协议（`WorkshopBridge`）
所有前后端消息走 `window.chrome.webview.postMessage` JSON-RPC：
- `uiReady`：前端首屏挂载后通知宿主切走 `StartupOverlay`。
- `scan({ gameDir?, refreshMeta? })`：返回环境体检（`gameDir`、`validGameDir`、`gameRunning`、`baseState`、`baseVersion`、`baseMissingParts`、`bundledBaseVersion`、`workshopDirs`、`items[]`、`offline`），并异步触发 `metaUpdated` 推送。
- `browseGameDir({ initialDir })`：打开目录选择器（经 `BeginInvoke` 防 WebView2 COM 重入）。
- `previewSync({ includeBase, workshopIds })`：返回详细计划（文件落点、基座/越界剥离项、条目级磁盘冲突与批次内互撞清单、patcher/缺基座风险提示）。
- `executeSync({ includeBase, workshopIds, itemDecisions })`：按 `workshopId -> "overwrite" | "skip"` 条目级原子决策在后台执行部署并流式推送 `progress` 事件，完成后返回汇总并触发重扫。
- `previewUninstall({ workshopIds })`：按台账核对目标非配置文件的磁盘 `sha256`，区分正常删除项与外部修改项（`ExternallyModified`）。
- `executeUninstall({ workshopIds, modifiedDecisions })`：按 `workshopId -> "delete" | "keepFileDetachLedger"` 仅删除授权的非配置文件并更新台账，流式推送进度并重扫。
- `openPath({ kind, workshopId? })`：安全白名单打开目录（`plugins` / `workshopItem`）或打开固定外部链接（`douyin` / `workshopPage` / `workshopItemPage`），绝不执行任意外部路径。

### 5.3 静默 CLI（用于自动化 E2E 回归）
支持 `--dev-payload <dir>`、`--silent`、`--game-dir <dir>`、`--workshop-dir <dir>`、`--offline`、`--skip-process-check`、`--scan`、`--install-base`、`--sync <id1,id2>`、`--uninstall <id1,id2>`、`--conflict overwrite|skip`（作用于有冲突的条目，未指定时有冲突直接返回失败退出码 `4`）、`--modified-uninstall delete|keep`（作用于卸载前检测到 `sha256` 已被外部修改的条目，默认 `keep` 保守保留文件仅移台账），输出结构化 JSON 结果与明确退出码（`0` 成功 / `1` 失败 / `2` 参数错误 / `3` 游戏运行中 / `4` 存在未裁决冲突）。

---

## 6. 打包、验收与留给实现者的细节

### 6.1 打包与沙箱回归
- `tools/pack-workshop.ps1`：编译 `SurvivalLog.WorkshopTool.App` Release x64，复用 `cache\SurvivalLog.Base.zip` 生成 1 条目 `payload.zip` 并以 `SLPK0001` 拼接，产出 `dist\生存日志工坊MOD同步助手_v1.0.0.exe`（并自动跑 E2E 回归，支持 `-SkipTest` / `-RebuildBase`）。
- `tools/test_workshop_tool.ps1`：将单文件 exe 复制到隔离空目录，无联网实测 7 类场景：
  1. 空游戏目录自动安装内置基座 + 标准 `BepInEx/` ZIP 工坊包（核验 `.sl_base_version`、`BepInEx.cfg` 与台账）；
  2. 含多余旧基座的第三方 ZIP 自动剥离保护（核验 `winhttp.dll` / `BepInEx.Core.dll` / `BepInEx.cfg` 字节未被篡改）；
  3. 散装 `.dll` 与直解 `BepInEx/` 目录识别部署；
  4. 官方格式（`mod.json`）与 `.rar`/多 zip 准确分类且不被误装；
  5. 同路径冲突 + 异路径同名 DLL 冲突的 `skip` 与 `overwrite` 分支（含清理另一处重复 DLL 及台账归属移交）；
  6. 修改 `appworkshop_4164790.acf` 触发更新检测，新版改名 DLL 后自动清理旧版残留且保留 `.cfg`；
  7. 模拟取消订阅（删除工坊目录）检测 `Orphaned` 残留并一键清理，验证不删 `.cfg` 与第三方插件。

### 6.2 留给实现者自行决定的细节
- `StartupOverlay` / `RuntimeBootstrap` 的跨项目共享方式（独立 `.Shared` compile-include 或各自维护）；
- 封面卡片离线占位图与工具专属应用图标（`assets/app.ico`）的视觉微调（保持与项目 A 同系风格且一眼可区分）；
- 前端模块拆分粒度（满足每文件 ≤ 500 行、工具函数 ≤ 300 行的工程约束）；
- `WorkshopMetaClient` 的并发封面下载度与重试退避策略（保证不拖慢首屏）。
