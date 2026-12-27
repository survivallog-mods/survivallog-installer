# 《生存日志》一键安装器 v3.0 技术设计文档（项目 A）

> 项目位置：`E:\Game\Mod\survivallog-installer\`（与 `survivallog-mods`、`survivallog-workshop-mods` 平级）
> 交互原型：[installer-prototype.html](../installer-prototype.html)（视觉与交互定稿参考）
> 状态：设计定稿（已过独立工程评审，待最终批准后进入实施计划）
> 日期：2026-12-27

---

## 1. 背景、定位与边界

### 1.1 要解决的痛点
1. **旧版 Inno Setup 7 安装器引导不足**：全部 Mod 堆在单一勾选树里，面对 27 个 Mod 时玩家无法区分前置必装、原版平衡减负、影响平衡提速与玩法扩展。
2. **不支持官方格式 Mod 安装**：`survivallog-workshop-mods` 下基于游戏原生格式（`mod.json`，部署至 `<游戏>\Mods\`）的 4 个 Mod 无法通过一键安装器安装。
3. **重跑安装器存在误删与覆盖风险**：旧版每次运行都会预清空所有未勾选的自家插件；在新增 `物品一格`（卸载后首次读档超长）、`红警防线`（卸载前需先拆设施）以及「本地官方 Mod 覆盖 Steam 创意工坊自动更新」等场景下，静默删除或静默覆盖极易导致玩家体验事故。

### 1.2 项目拆分边界
- **本项目（项目 A）**：专注《生存日志》**离线一键安装器**（一次性/低频安装 + 偶发增删/卸载维护）。
- **后续独立项目（项目 B，待开始）**：轻量绿色 Steam 工坊 BepInEx 安装工具（免安装、双击即开、联网拉取工坊标题与封面图、面向高频工坊订阅同步）。
- **底座复用要求**：本项目须将核心逻辑拆出为无 UI 依赖的 `SurvivalLog.Installer.Core`，并与 `net48 + WebView2` 单文件宿主解耦，使项目 B 可直接复用目录探测、进程检测、安全部署引擎与 WebView2 桌面外壳。

### 1.3 Goals / Non-Goals / Anti-Goals
- **Goals（目标）**
  - 沿用**纯离线单文件 exe** 分发形态（零腾讯云 COS 流量费、不依赖网络）。
  - 提供「分流快捷套餐（省心推荐 / 全套爽玩）直达确认页」+「4 页分类引导自定义挑选」双路径体验。
  - 将官方格式 Mod 融入对应功能页，以醒目角标（`官方格式 · 免基座`）区分，支持部署到 `<游戏>\Mods\`。
  - 100% **纯本地文件检测**已装 Mod、版本高低及 Steam 工坊同 `id` 订阅状态。
  - **绝不替用户做决定**：所有覆盖、降级、工坊冲突、未勾选已装项的保留/卸载均在确认页由用户逐项选择；涉及高风险项一律弹窗要求二次确认。
  - 首页内置独立「管理 / 卸载已装 MOD」入口，支持按项卸载与一键恢复纯净游戏。
  - 全量 Mod 名单、分类页、套餐与风险文案由 `catalog.json` 数据驱动，后续增删改分类无需修改安装器代码。
- **Non-Goals（明确不做）**
  - 不在安装器内联网拉取 COS、GitHub 或 Steam 工坊 API。
  - 不扫描、不安装其他作者的创意工坊 BepInEx 插件（归项目 B）。
  - 不写入 Windows 控制面板「应用与功能」注册表卸载项。
  - 不展示欢迎页抖音名片二维码（仅保留每页底部抖音账号 ID 跳转链接条）。
  - 不纳入半成品 `difficulty_overclock_hardcore`（难度超频包）与暂不入包的 `AircraftCarrier`（航空母舰防线）。
- **Anti-Goals（不可触碰的失败红线）**
  - 绝不静默覆盖本地更高版本或静默盖掉工坊订阅版。
  - 绝不静默删除本次未勾选的已装自家 Mod（尤其防止误卸 `物品一格`、`红警防线`）。
  - 绝不覆盖或删除玩家已有 `BepInEx\config\*.cfg`、游戏存档、`BepInEx\plugins-data\` 或第三方插件/第三方官方 Mod。
  - 绝不在目标目录 `SurvivalLog.exe` 运行时强行写文件。
  - 绝不遗漏 `BepInEx\unity-libs` 预置（防首启联网拉基础库失败导致全部插件哑火）。

---

## 2. 技术路线对比与定案（Approaches）

| 方案 | 实现方式 | 优势 | 代价 / 风险 |
|---|---|---|---|
| **方案 1（已选定）**：`C# (.NET Framework 4.8) + WebView2` + 自带 Trailer 单文件包 | 纯 C# 核心 + WinForms WebView2 托管 HTML/CSS/JS 前端；单文件 exe 尾部拼接 `payload.zip` 与 24 字节 Trailer | Win10/11 原生自带 .NET 4.8 与 WebView2（零额外运行时安装）；前端布局与风险交互极易做到高完成度且可复用 `ModCenter` 暗色琥珀风格；打包快（秒级）、启动免预解压（<0.5s）；**项目 B 可 100% 复用外壳与扫描核心** | 极少数手动强拆 Edge 的魔改精简版 Win10 缺少 WebView2（通过启动检测 + 原生弹窗引导安装官方常青运行时兜底） |
| **方案 2**：`C# (.NET Framework 4.8) + WPF` + 单文件包 | 同核心，界面改用 XAML 原生绘制 | 零 Edge 依赖，精简系统亦可直接打开 | 卡片、角标、动态子项抽屉与项目 B 封面图列表的开发与样式维护成本明显更高 |
| **方案 3**：沿用 `Inno Setup 7` 自定义分页 | Pascal 脚本 `CreateCustomPage` 手画多页控件 | 沿用既有脚本与 Windows 卸载项 | 无原生 JSON/现代排版，高分屏与逐项冲突选择极其难维护，且完全无法复用到项目 B |

**选定原因**：用户采纳方案 1，兼顾项目 A 的分步引导体验与项目 B 的轻量绿色复用。

---

## 3. 系统架构与工程布局

### 3.1 目录规划（`E:\Game\Mod\survivallog-installer\`）

```text
survivallog-installer/
├── docs/
│   ├── ROADMAP.md                              # 项目 A/B 路线图
│   ├── installer-prototype.html                # 定稿交互原型（独立可双击预览）
│   └── superpowers/specs/
│       └── 2026-12-27-installer-v3-design.md   # 本文档
├── legacy-inno/                                # 旧版 Inno Setup 资产留档（新安装器验收前保留）
├── catalog/
│   └── catalog.json                            # 唯一 Mod 清单事实源（名称/分类/套餐/风险/清理映射）
├── src/
│   ├── SurvivalLog.Installer.sln
│   ├── SurvivalLog.Installer.Core/             # 纯 C# 核心库（net48，无 UI 依赖，项目 A/B 共用）
│   │   ├── Steam/SteamLocator.cs               # 注册表 + libraryfolders.vdf 定位游戏与所有 Steam 库
│   │   ├── Steam/ProcessGuard.cs               # 目标目录 SurvivalLog.exe 占用精确检测
│   │   ├── Scan/LocalScanner.cs                # 纯本地扫描：基座、BepInEx dll/.disabled、Mods、工坊官方 Mod
│   │   ├── Catalog/CatalogModels.cs            # catalog.json 模型、版本比较器
│   │   ├── Plan/InstallPlanner.cs              # 计算新增/升级/同版/降级/工坊冲突/未勾已装与风险项列表
│   │   ├── Payload/PayloadSource.cs            # 单文件 Trailer ZIP 流读取 + 本地目录开发模式
│   │   ├── Engine/InstallEngine.cs             # 原子部署、cfg 保护、QuickAction 5 键直写、退役清理
│   │   └── Engine/UninstallEngine.cs           # 按项卸载与一键恢复纯净游戏（零误伤保护）
│   ├── SurvivalLog.Installer.App/              # 桌面宿主（net48, WinExe, x64）
│   │   ├── Program.cs                          # 单文件依赖自举、CLI 静默回归模式入口、WebView2 探测兜底
│   │   ├── MainForm.cs                         # WinForms 窗体（980×700，最小 840×580）+ WebView2 宿主
│   │   ├── WebBridge.cs                        # JSON RPC 分发 + 异步进度推送 + 系统文件夹选择/打开链接
│   │   └── web/                                # 前端源码（作为 EmbeddedResource 打进 exe）
│   │       ├── index.html
│   │       ├── styles.css
│   │       └── app.js
│   └── SurvivalLog.Installer.Tests/            # 单元测试与端到端沙箱集成测试
├── tools/
│   ├── pack.ps1                                # 一键构建宿主 + 聚合 payload.zip + 拼装单文件 exe + 生成说明
│   ├── make_base_zip.ps1                       # 生成/刷新 SurvivalLog.Base.zip（含 unity-libs 与 Logging.Disk=true）
│   ├── test_installer.ps1                      # 命令行静默端到端回归测试（发版闸门）
│   └── install_notes.tpl.txt                   # 新版【必读】安装说明模板
└── dist/                                       # 输出产物（.gitignore 忽略）：生存日志MOD安装器_vX.Y.Z.exe 等
```

### 3.2 单文件自举与离线载荷格式

#### 宿主单文件依赖处理
- 目标框架：`net48`（`PlatformTarget=x64`，`Survival Log` 本体为 64 位 Unity 游戏，且支持全部 Win10/11 64 位玩家）。
- 使用 NuGet 官方 `Microsoft.NETFramework.ReferenceAssemblies.net48` 配合现有便携 `.NET SDK`（`E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe`）完成编译，不依赖本地 Visual Studio。
- `Microsoft.Web.WebView2.Core.dll` 与 `Microsoft.Web.WebView2.WinForms.dll` 作为内嵌资源打包，进程启动最早期注册 `AppDomain.CurrentDomain.AssemblyResolve` 从资源流加载。
- 原生 `WebView2Loader.dll`（x64）作为内嵌资源打包，启动时按版本哈希解压至 `%LOCALAPPDATA%\SurvivalLogInstaller\runtime\<hash>\WebView2Loader.dll`，在初始化 WebView2 前调用 Win32 `LoadLibrary` 预加载，实现真正的**单文件 exe、零伴随 DLL**。
- WebView2 缺失兜底：初始化前调用 `CoreWebView2Environment.GetAvailableBrowserVersionString()`；若抛出 `WebView2RuntimeNotFoundException`，弹原生 WinForms 对话框提示缺少 Microsoft Edge WebView2 运行时，并提供一键在默认浏览器打开微软官方常青版引导下载页的按钮。
- 前端资源全部以 `EmbeddedResource` 打包，经由 WebView2 `WebResourceRequested`（虚拟主机 `https://app.local/`）直接从内存响应，不启动任何本地 HTTP 端口、不落盘临时 HTML 文件。

#### 尾部附加 `payload.zip` 格式（Trailer 协议）
避免依赖 7-Zip SFX 预解压导致的启动卡顿，安装器 exe 末尾直接附加一个标准 ZIP 载荷与固定 24 字节 Trailer：

```text
[ Host PE Executable (约 1.5–2.5 MB) ]
[ payload.zip (Store/Deflate 混合，约 75 MB) ]
[ uint64 payloadOffset (8 bytes, Little-Endian) ]
[ uint64 payloadLength (8 bytes, Little-Endian) ]
[ ASCII Magic "SLPK0001" (8 bytes) ]
```

- **读取方式**：`PayloadSource` 打开当前进程自身 exe 的只读 `FileStream`，先读最后 24 字节校验 `"SLPK0001"` 及偏移边界，再使用自定义 `SubReadOnlyStream(offset, length)` 交给 `System.IO.Compression.ZipArchive`。
- **开发调试模式**：若未检测到 Trailer，或命令行传入 `--payload-dir <目录>`，直接从磁盘目录读取 `catalog.json` 与各 zip，便于前端和打包前快速迭代。
- **`payload.zip` 内部布局**：
  - `catalog.json`
  - `base/SurvivalLog.Base.zip`
  - `bepinex/SurvivalLog.<Mod>.zip`
  - `official/<folderName>.zip`（压缩包内根层直接放 `mod.json`、`data/`、`icons/`、`models/`、`scripts/`、`textures/`、`preview.*`）

---

## 4. `catalog.json` 数据驱动规范与初始名单

### 4.1 清单结构要点
- 顶层：`suiteVersion`、`baseVersion`（独立基座版本，仅在基座本身 `dotnet / BepInEx.Core / unity-libs` 更新时递增，不随单 Mod 小版本递增；*[工程裁定]*）、`gameAppId`（`"4164790"`）、`douyinUrl`（`"https://v.douyin.com/z99n5ZQfkyw/"`）、`retiredSuiteFiles[]`（全套件历史退役 dll/patcher/标志位清单，供「一键恢复纯净游戏」共享清理，绝不含业务 `*.cfg`；*[工程裁定]*）、`categories[]`、`presets[]`、`items[]`。
- **版本权威规则（已确认）**：`catalog/catalog.json` 中由作者登记的各 BepInEx Mod `version` 字段为**唯一打包事实源**（类似旧版 `pins`），防误把仓内未转正预览版 zip 打进公开安装包。
- 单个 `item` 关键字段：
  - 身份与分类：`id`、`category`（`core|qol|balance|content`）、`format`（`base|bepinex|official`）、`name`、`version`、`sizeKB`、`payloadPath`
  - 展示与风险：`badges[]`（`text`, `tone`）、`desc`、`riskLevel`（`none|med|high`）、`riskTitle`、`riskText`、`defaultChecked`、`presets[]`（如 `["recommended","full"]`）
  - 部署与检测元数据：
    - BepInEx 项：`dllName`（如 `SurvivalLog.CabinetEverywhere.dll`）、`extraDeployFiles[]`（如 `ModCenter` 的 `BepInEx/patchers/MCShell.dll`）、`readmeDestName`、`legacyCleanup[]`（安装本 Mod 时定向清理的退役旧文件/标志位）、`subOptions[]`（仅 `QuickAction` 使用：5 个分类键与默认值 `500`）
    - 官方格式项：`officialId`（对应 `mod.json` 的 `id`）、`folderName`（目标目录名 `<Game>\Mods\<folderName>\`）

### 4.2 初始入包名单与归页（共 28 项：1 基座 + 23 BepInEx + 4 官方格式）

> 明确排除：`AircraftCarrier`（不入包）、`difficulty_overclock_hardcore`（半成品将删）、以及已退役合并进储物系统的 `BackpackExpand` / `CabinetSize` / `CabinetBurden`。
> 打包前注意：`ItemOneCell` 当前仓内尚未产出 `release\SurvivalLog.ItemOneCell_v0.1.0.zip`，`pack.ps1` 会校验全部入包 zip 存在，打包前需先在 `ItemOneCell` 仓执行 `release.ps1 -PackageOnly`（或由 `pack.ps1` 明确报错提示缺失 zip）。

| 分页 | 项数 | 默认勾选 | 完整名单 | 特殊标注 / 风险说明 |
|---|---|---|---|---|
| **1. 核心前置** | 2 | 是（可取消不强制） | `BepInEx 框架基座`、`MOD 管理中心` | 标注「前置必装」，取消基座但勾 BepInEx 插件时仅提示并在安装前弹窗确认 |
| **2. 高推荐 · 省心减负** | 9 | 是 | `更好的储物柜`、`图鉴解锁方案`、`存档管理`、`灾前加速`、`陷阱一键拾取`、`灾前一键拾取`、`野外一键拾取`、`家具重新打包`、`一键日常` | 全部纳入「省心推荐」套餐，基本不破坏原版难度平衡 |
| **3. 按需自选 · 提速与改规则** | 11 | 否 | `制作队列`、`烹饪队列`、`动作加速`、`保鲜增强`、`机器人提速`、`染料桶加速`、`自选生存规划`、`解锁中心`、`囤鼠桃园（无尽守卫）`、`开局资金`、`物品一格` | `动作加速` 内置 5 子项可展开勾选；`物品一格` 标红 **高卸载风险**（卸载后首次读档预计 10 分钟以上，或卸载前将全部物品丢地上）；`开局资金` 与 `物品一格` 不进「全套爽玩」套餐 |
| **4. 玩法与内容扩展** | 6 | 否 | `红警防线`、`喜从天降` + **4 个官方格式**：`香槟千金·大学生选人卡`、`香槟晚礼裙·大学生换装`、`挑战契约`、`幸运老虎机` | 4 个官方格式 Mod 融入本页并在卡片右上角标 `官方格式 · 免基座`；`红警防线` 标注卸载前须先拆存档内设施 |

### 4.3 分流快捷套餐定义
1. **省心推荐（新手首选，默认高亮）**：核心前置（2）+ 省心减负（9）= **11 项** → 跳过 4 页，直达安装确认页。
2. **全套爽玩**：核心前置（2）+ 省心减负（9）+ 提速改规则（除 `开局资金`、`物品一格` 外 9 项）+ 玩法与扩展（6，含 4 个官方 Mod）= **26 项** → 跳过 4 页，直达安装确认页。
3. **自定义分页挑选**：进入 4 页分类向导（默认预勾核心前置 + 省心减负，全可自由增删）。

---

## 5. 界面流程与交互规格（对齐定稿原型）

视觉与布局以 [installer-prototype.html](../installer-prototype.html) 为准：
- **配色与风格**：深炭灰桌面主题（`#151822` 窗体、`#1c2130` 卡片、`#2a3142` 边框）+ 生存日志琥珀金主强调色（`#e8a33d`），与游戏内 `ModCenter` 视觉统一；全矢量 Lucide SVG 图标（零 emoji）；官方格式角标采用高对比天蓝（`#60a5fa`）；高风险提示采用醒目红色（`#f87171`）。
- **底部常驻署名条**：每页底部固定可点击跳转链接 `MOD 免费分享 · 请支持正版 ｜ 作者 Night · 抖音号 166660371（点击打开主页）`，无二维码图片。

### 页面清单与关键交互
1. **第 1 页 · 目录与体检**：
   - 自动探测 Steam《生存日志》目录 + 手动「浏览目录」按钮。
   - 三项体检卡片：游戏本体 `SurvivalLog.exe` 校验、进程占用检查（运行中红色拦截 + 「重新检测」按钮）、本地 MOD 现状摘要（已装数 + 工坊已订阅官方数）。
   - 底部次要入口卡片：**「管理 / 卸载已装 MOD」**（进入独立卸载管理页）。
2. **第 2 页 · 分流选择**：3 张大卡（省心推荐 / 全套爽玩 / 自定义分页挑选），选中点下一步直接分流。
3. **第 3 页 · 4 页分页挑选（自定义模式）**：
   - 顶部 4 步页签栏（显示每页 `已选/总数`，可任意直跳或按上/下一页顺序走）；页内提供关键词过滤、「全选本页」「清空本页」。
   - 若取消 `BepInEx 框架基座` 且勾了 BepInEx 插件（本地亦无基座），顶部即时出现琥珀色提醒条，不锁死按钮。
   - 勾选 `动作加速` 后卡片内直接展开 5 个子项复选框。
   - 已装或工坊已订阅的 Mod 在卡片上直接显示状态徽标（`本地已装 / 本地旧版 / 本地新版 / 工坊已订阅`）。
4. **第 4 页 · 安装确认与冲突处理**：
   - 顶部展示双路径落盘汇总（`<Game>\BepInEx\plugins\` 与 `<Game>\Mods\`）。
   - **冲突逐项选择区**（用户每项独立选，提供「全部跳过 / 全部覆盖」快捷按钮）：
     - 本地旧版/同版/基座 `legacy` 或 `Broken`：展示版本对比与「保留 cfg」说明 → 选 `覆盖升级/修复` 或 `跳过不动`（默认选覆盖升级；若插件当前处于 `.disabled` 停用态，行内明确标注「此前在 MOD 管理中心被停用，覆盖安装将同时恢复启用」）。
     - **本地版本高于安装包（降级风险）**：红色提示可能刚在 `ModCenter` 升过级 → 选 `跳过保留新版`（默认）或 `仍覆盖降级`。
     - **仅工坊已订阅（本地 `Mods\` 无副本）的官方格式 Mod**：紫色/琥珀提示装到本地 `Mods\` 会盖住工坊自动更新 → 2 选 1：`跳过（用工坊版）`（默认）或 `仍装本地版`。
     - **本地 `Mods\` 副本 + Steam 工坊订阅双重存在（已确认）**：标明「本地 + 工坊双存在（本地副本优先级恒高于工坊）」，若本地版本高于包内同时叠加降级提示 → **3 选 1**：
       1. `移除本地改用工坊`（默认推荐：删掉 `<Game>\Mods\<dir>\`，让工坊自动更新生效）；
       2. `跳过（保留现有本地版）`（不动硬盘，明示游戏仍优先跑本地旧副本）；
       3. `覆盖本地版`（用包内版替换本地目录，进入安装前风险二次确认弹窗）。
   - **本地已装但本次未勾选的本套件 Mod 区**：不偷偷删除，每项默认 `保留不动`，用户可主动切为 `顺带卸载`（带风险 Mod 同步高亮其卸载风险提示）。
   - **点「开始安装」触发统一风险二次确认弹窗**：凡存在以下任一情况，弹窗逐条列出白话风险，必须由用户点击「我已了解风险，开始安装」才写入磁盘：
     1. 将写入 BepInEx 插件但既未勾基座、本地也无完整基座；
     2. 本次新装或覆盖包含 `riskLevel == "high"` 的 Mod（如 `物品一格`）；
     3. 用户主动选择了「仍覆盖降级」或「仍装本地版 / 覆盖本地版（盖住工坊自动更新）」；
     4. 用户将 `riskLevel` 为 `high` 或 `med` 的 Mod 切为「顺带卸载」。
5. **第 5 页 · 安装进度**：进度条 + 阶段提示 + 实时落盘明细日志。
6. **第 6 页 · 安装完成**：统计卡（全新安装 / 覆盖 / 跳过 / 卸载）、分格式首启必读（BepInEx 首启生成 interop 等待说明 + 官方格式 Mod 在主菜单「Mod 管理」开关说明）、`通过 Steam 启动游戏`（调 `steam://rungameid/4164790`）与返回首页按钮。
7. **独立页 · 管理 / 卸载已装 MOD**：
   - 按「核心框架基座 / 已装 BepInEx 插件 / 已装本地官方格式 MOD」分组列出全部已装本套件项，展示风险提示；
   - 顶部绿色承诺条：绝不删除存档、个人 cfg 与第三方插件；
   - 支持勾选单项「卸载所选项」或「一键恢复纯净游戏」，两者执行前**一律弹出卸载风险确认弹窗**（含 `物品一格`、`红警防线`、卸载基座影响说明）。

---

## 6. 核心引擎精确规格（扫描、安装、卸载与工程红线）

### 6.1 Steam 路径探测与进程检测
- **游戏目录定位**：
  1. 读 `HKCU\Software\Valve\Steam\SteamPath`，缺失回退 `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath`；
  2. 解析 `<Steam>\steamapps\libraryfolders.vdf` 提取全部 `"path"` 库路径（合并主库去重）；
  3. 逐库检查 `<Lib>\steamapps\common\Survival Log\SurvivalLog.exe`，首个命中即作为默认目录；均未命中时回退 `C:\Program Files (x86)\Steam\steamapps\common\Survival Log` 并标记目录无效。
- **进程占用检测**：枚举进程名 `SurvivalLog`，使用 Win32 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageName` 获取完整路径；**仅当进程路径位于当前选定游戏目录下时拦截**（不干扰沙箱/多目录回归测试，避免外部拉起 PowerShell 闪窗）。

### 6.2 纯本地扫描（`LocalScanner`，零网络）
1. **基座检测（*[工程裁定]*）**：检查五项——`winhttp.dll`、`doorstop_config.ini`、`dotnet\coreclr.dll`、`BepInEx\core\BepInEx.Core.dll`、`BepInEx\unity-libs\`（至少含 1 个 `.zip` 或 `.dll`）。
   - 全部存在为 `Installed`：仅读取 `BepInEx\.sl_base_version` 获取已装基座版本；**文件不存在时一律标记为 `legacy`（绝不读取 `BepInEx.Core.dll` 的 `6.0.0` 做 SemVer 比对，避免 v1/v2 老玩家被误报降级风险）**，`legacy` 在计划判定中恒视为低于包内 `baseVersion`（默认建议覆盖升级）。
   - 部分存在为 `Broken`（引导覆盖修复，且在卸载页中同样列出，允许清理残件）。
   - 均无为 `NotInstalled`。
2. **BepInEx 插件与 `QuickAction` 现有配置检测**：
   - 对 `catalog.json` 中每个 `bepinex` 项，同时检测 `<Game>\BepInEx\plugins\<dllName>` 与 `<dllName>.disabled`。存在任一即视为已安装，通过 `FileVersionInfo.GetVersionInfo(path).ProductVersion` 读取版本（剔除 `+` 后构建元数据，空则回退 `FileVersion`），并记录是否处于禁用态（`.disabled`）。
   - 若 `<Game>\BepInEx\config\com.local.survivallog.quickaction.cfg` 已存在，解析 `[分类修改]` 5 个键（`> 0` 视为已勾、`== 0` 视为未勾）回显到界面初始状态，供后续脏标记判断使用（已确认）。
3. **本地官方格式 Mod 检测**：遍历 `<Game>\Mods\` 一级子目录（忽略 `_`、`.` 开头目录），读取根部 `mod.json` 的 `id` 与 `version`，按 `officialId` 建立映射（记录**真实磁盘目录路径**，不假设目录名未改）。
4. **Steam 工坊官方 Mod 检测**：遍历 `SteamLocator` 找出的**全部** Steam 库下 `<Lib>\steamapps\workshop\content\4164790\*\mod.json`（不跳过数字目录），解析 `id` 与 `version`，记录 `{ officialId -> (workshopItemId, version, path) }`。若游戏目录是手动选择的非注册表库路径，额外反推 `<Game>\..\..\workshop\content\4164790\` 一并纳入扫描。本地副本与工坊订阅独立记录，不互斥，交由 `InstallPlanner` 合成单冲突或双存在冲突。

### 6.3 安装执行引擎（`InstallEngine`）
- 执行前再次复验 `ProcessGuard` 与目标目录写权限（无写权限时给出明确提示，不强行静默失败）。
- **原子落盘原则**：核心文件先解压写入临时文件 `<dest>.sltmp` 再替换目标，避免中途中断留半截损坏 DLL。
- **基座部署**：展开 `SurvivalLog.Base.zip` 中 `winhttp.dll`、`doorstop_config.ini`、`.doorstop_version`、`dotnet\*`、`BepInEx\core\*`、`BepInEx\unity-libs\*`（强制覆盖以修复损坏件）；`BepInEx\config\BepInEx.cfg` **仅不存在时写入**；写入 `BepInEx\.sl_base_version` 记录本次 `baseVersion`。
- **BepInEx 插件部署**：
  - **`.disabled` 与 `ModCenter` 定向协调（*[工程裁定]*）**：若用户明确安装/覆盖某插件，除删除 `<dllName>.disabled` 再写入启用态 `.dll` 外，允许做两项窄范围协调（防止下次启动游戏时 `MCShell.dll` 把刚装好的插件又改回 `.disabled` 或删掉）：
    1. 若 `BepInEx\config\com.local.survivallog.modcenter.cfg` 的 `[DisabledTp]` 节存在 `<dllName> = true`，仅局部将该键改为 `false`（UTF-8 无 BOM，不动其余任何配置键）；
    2. 若 `BepInEx\ModCenter\pending.json` 存在针对该 `<dllName>` 的待执行禁用或删除 op，仅过滤移除同目标冲突 op；
  - 解压 `BepInEx\plugins\*` 与 `extraDeployFiles`（如 `BepInEx\patchers\MCShell.dll`）强制覆盖；
  - 包内 `BepInEx\config\*.cfg` **严格 `onlyifdoesntexist`**，绝不覆盖已有玩家配置；
  - 若包内含 `README.md` 且清单配置了 `readmeDestName`，写入 `<Game>\MOD说明\<readmeDestName>`；
  - 执行 `legacyCleanup` 定向清理：
    - 装 `CabinetEverywhere` 时清理已退役合并的旧件：`BackpackExpand / CabinetExpand / CabinetSize / FridgeExpand / CabinetBurden / CabinetTagFilter` 的 dll、对应失效 cfg 与旧说明文档；
    - 装 `UnlockHub` 时清理更名前旧件 `SurvivalLog.RoleUnlock.dll`、`com.local.survivallog.roleunlock.cfg`、`MOD说明\角色专属解锁.md`；
    - 装 `ModCenter` 时清理旧清理器 `BepInEx\patchers\MCCleaner.dll` 与过时生命周期标志 `BepInEx\ModCenter\selfupdate.flag`、`uninstalled.flag`；
    - 装 `QuickAction` 时清理旧 `BepInEx\config\quickaction.boot.ini`。**5 子项直写条件（已确认）**：仅当 `com.local.survivallog.quickaction.cfg` 不存在，或用户在自定义页显式修改过 5 个子项勾选（`qaSubModified == true`）时，才以纯 C# UTF-8 无 BOM 精确改写 `[分类修改]` 5 键（勾选=`500`、未勾=`0`，其余段/注释/`Overrides` 原样保留）；用户走快捷套餐升级且本地已有 cfg 时，原样保留玩家自定义的毫秒数值。
- **官方格式 Mod 部署与双存在处理**：
  - 用户选择 `移除本地改用工坊` 时：直接调用 `UninstallEngine` 删除匹配该 `officialId` 的 `<Game>\Mods\<dir>\` 目录，不写入本地副本；
  - 用户选择全新安装或 `覆盖本地版` 时：若本地 `<Game>\Mods\` 已存在同 `officialId` 目录（即使目录名不同），先整体删除旧目录，再将 `official/<folderName>.zip` 解压至 `<Game>\Mods\<folderName>\`，确保无同 `id` 重复目录冲突。
- **确认页中用户选择的「顺带卸载」项**：交由 `UninstallEngine` 按单项规则移除。

### 6.4 卸载与恢复纯净引擎（`UninstallEngine`）
- **单卸 BepInEx Mod**：仅删 `BepInEx\plugins\<dllName>`、`<dllName>.disabled`、`extraDeployFiles`（如 `MCShell.dll`）、对应 `MOD说明\<readmeDestName>`；若存在 `pending.json` 同目标 op 一并移除；**严禁删除** `BepInEx\config\*.cfg` 与 `BepInEx\plugins-data\`。
- **单卸官方格式 Mod**：仅删本地扫描匹配到该 `officialId` 的 `<Game>\Mods\<dir>\` 目录。
- **卸载基座 / 一键恢复纯净游戏（*[工程裁定]*）**：
  - 卸载基座（含 `Broken` 残缺基座）：移除 `winhttp.dll`、`doorstop_config.ini`、`.doorstop_version`、`dotnet\`、`BepInEx\core\`、`BepInEx\unity-libs\`、`BepInEx\interop\`、`BepInEx\.sl_base_version`；
  - 一键恢复纯净游戏：移除全部本套件已装项 + 基座 + `catalog.json` 顶层 `retiredSuiteFiles`（清理退役老自家插件 dll、`MCCleaner.dll` 与标志位，**绝不删任何 `*.cfg`**）；若 `MOD说明\` 为空则清理空目录；
  - **严禁删除**：`BepInEx\config\`、任何非清单内的第三方插件/补丁、第三方官方 Mod 与游戏存档；
  - **旧版 Inno 残留边界（*[工程裁定]*）**：遵循不碰 Windows 注册表原则，不主动删除旧版 Inno 留下的 `unins000.exe` / `unins000.dat` 及 HKCU 注册表卸载项（在安装说明中注明老版本用户如需清理系统应用列表可手动点一次旧版卸载）。

---

## 7. 打包流水线、静默回归测试与兼容衔接

### 7.1 `tools/pack.ps1` 构建与打包流程
1. 读取 `catalog/catalog.json`，核对 `suiteVersion`、`baseVersion` 与全部 28 项源码/zip 来源：
   - Base（*[工程裁定]*）：优先读本仓 `cache\SurvivalLog.Base.zip`，不存在时回退读 `E:\Game\Mod\survivallog-mods\suite\release\SurvivalLog.Base.zip`；传入 `-RebuildBase` 时调用 `tools\make_base_zip.ps1` 从本机游戏目录生成并落盘至本仓 `cache\SurvivalLog.Base.zip`（不反向污染 `suite\release\`），并校验 `unity-libs` 文件数 ≥ 70 与 `Logging.Disk=true`；
   - 23 个 BepInEx Mod（已确认）：**严格以 `catalog.json` 中作者登记的 `version` 为唯一事实源**，逐一校验 `E:\Game\Mod\survivallog-mods\<Mod>\release\SurvivalLog.<Mod>_v<ver>.zip` 存在（任一缺失立刻中止报错，绝不静默跳过或误抓预览版）；
   - 4 个官方格式 Mod：从 `E:\Game\Mod\survivallog-workshop-mods\mods\<folder>\` 实时打包（校验根部 `mod.json` 存在且 `id` 与 `catalog.json` 一致，仅收白名单目录与文件，排除 `.blend`/草稿）。
2. 自动回填各包实际 `sizeKB`（及官方 Mod 源 `mod.json` 的 `version`）写入打包态 `catalog.json`，生成 `payload.zip`。
3. 调用便携 SDK `E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe build -c Release` 构建 `SurvivalLog.Installer.App`。
4. 拼接 `App.exe` + `payload.zip` + 24 字节 Trailer，输出 `dist\生存日志MOD安装器_v<suiteVersion>.exe`，并按模板生成 `dist\【必读】安装说明.txt`（UTF-8 带 BOM）。

### 7.2 自动化回归测试（发版闸门）
- **核心单元测试（`SurvivalLog.Installer.Tests`）**：覆盖版本比对、`legacy`/`Broken` 基座判定、`QuickAction` cfg 读取与条件直写（保留自定义毫秒与 Overrides）、`LocalScanner` 识别 `.disabled` 与本地+工坊双重官方 Mod 冲突、`ModCenter` `[DisabledTp]`/`pending.json` 窄范围协调、`InstallPlanner` 风险汇总规则、Trailer 流读写。
- **静默端到端测试（`tools/test_installer.ps1`）**：通过 `App.exe` 内置静默 CLI 参数在临时沙箱目录执行完整回归，验证：
  1. 基座 + `unity-libs` + `BepInEx.cfg` + `.sl_base_version` 完整落地；
  2. 预置第三方插件 + 第三方 cfg + 第三方官方 Mod 不被误删；
  3. 预置退役旧件（`BackpackExpand`、`CabinetTagFilter`、`MCCleaner.dll` 等）在对应安装与一键恢复纯净时被正确清理（且不误删任何 `*.cfg`）；
  4. 预置新版 `RedAlertTowers`、本地+工坊双存在官方 Mod 在 `--conflict skip` / `--conflict overwrite` / `--conflict remove-local` 下均严格符合预期；
  5. `QuickAction` 已有自定义 cfg 在未改动子项时不覆写、显式传入子项改动时精准写 5 键；
  6. 预置 `.disabled` 插件与 `ModCenter` `[DisabledTp]`/`pending.json` 冲突项在覆盖安装后恢复启用且清理冲突 op；
  7. 静默 `--uninstall-all` 后基座与自家 Mod 全部移除，第三方插件、玩家 cfg 与第三方官方 Mod 完好无损。

### 7.3 与现有 `suite` 仓的衔接
- 新安装器独立在 `E:\Game\Mod\survivallog-installer\` 开发与测试，不破坏现有 `survivallog-mods` 各 Mod 仓的单发流水线（`release.ps1` + COS 发版）。
- `legacy-inno/` 保留至新安装器实机验证通过后再按用户指令归档或移除。

---

## 8. 留给实施阶段决定的细节（What's Left to the Builder）

- JSON 解析选型（优先采用 .NET 4.8 内置 `System.Web.Script.Serialization` / `DataContractJsonSerializer` 或内嵌极简 JSON 依赖，以最小化单文件体量与零额外 DLL）。
- 内嵌 `WebView2Loader.dll` 与托管程序集资源嵌入的 MSBuild 目标写法及临时运行时目录清理策略。
- 前端 JS 内部模块切分（保持零外部构建链、直接由 `EmbeddedResource` 装载，方便维护）。
- 单元测试框架选型（`xUnit` 或 `MSTest`，适配便携 .NET 6 SDK 跑 `net48` 测试）。
