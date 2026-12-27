# 生存日志安装工具改造 · 方案与进度备忘

> 项目根目录：`E:\Game\Mod\survivallog-installer\`（与 `survivallog-mods`、`survivallog-workshop-mods` 平级）
> 更新日期：2026-12-27

---

## 一、整体拆解与目录现状

拆成**两个独立工具**，统一收口在 `E:\Game\Mod\survivallog-installer\`：

- **项目 A：《生存日志》一键安装器改造（v3.0）** —— **已完成核心引擎、WebView2 单文件外壳、前端界面、打包流水线与端到端沙箱回归**
  - 交互原型（已确认）：[installer-prototype.html](installer-prototype.html)
  - 正式设计文档（已确认）：[2026-12-27-installer-v3-design.md](superpowers/specs/2026-12-27-installer-v3-design.md)
  - 决策记录（ADR）：[docs/adr/](adr/)（001–003）
  - 实施计划：[2026-12-27-installer-v3.md](superpowers/plans/2026-12-27-installer-v3.md)
- **项目 B：轻量绿色 Steam 工坊 BepInEx 安装工具** —— **已完成核心引擎、单文件 WebView2 宿主、生产前端、打包流水线与端到端沙箱回归**（复用项目 A 的 `SurvivalLog.Installer.Core` 与 `net48 + WebView2` 单文件外壳）

### 目录现状
- `src/`：`SurvivalLog.Installer.Core`、`SurvivalLog.Installer.App`（`net48` + WebView2 + `--silent` CLI）、`SurvivalLog.WorkshopTool.App`（`net48` + WebView2 + `--silent` CLI）、`SurvivalLog.Installer.Tests`（100 条单元测试）。
- `catalog/`：`catalog.json`（28 项唯一事实源）。
- `tools/`：`make_base_zip.ps1`、`pack.ps1`、`install_notes.tpl.txt`、`test_installer.ps1`、`pack-workshop.ps1`、`test_workshop_tool.ps1`（产物落 `dist/`、重建基座落 `cache/`，均已 git 忽略）。
- `legacy-inno/`：已从 `survivallog-mods\suite` 迁出的旧版 Inno Setup 7 资产与脚本，待新安装器验收后由作者决定归档或清理。
- `docs/`：路线图、定稿交互原型、设计规格文档。

### 打包与回归命令速查
- 一键打包并自动跑 7 项端到端沙箱回归：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack.ps1`（附加 `-RebuildBase` 从本机游戏目录重建 `cache\SurvivalLog.Base.zip`；`-SkipTest` 跳过回归）
- 单独重建基座缓存：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\make_base_zip.ps1`
- 单独跑端到端沙箱回归：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\test_installer.ps1 -InstallerExe dist\生存日志MOD安装器_v3.0.0.exe`
- 跑核心单元测试：`E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe test src\SurvivalLog.Installer.sln -c Release`
- 工坊同步助手一键打包并自动跑 7 项端到端沙箱回归：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-workshop.ps1`（附加 `-RebuildBase` 重建 `cache\SurvivalLog.Base.zip`；`-SkipTest` 跳过回归；支持 `-ToolVersion` / `-BaseVersion`）
- 单独跑工坊同步助手端到端沙箱回归：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\test_workshop_tool.ps1 -ToolExe dist\生存日志工坊MOD同步助手_v1.0.0.exe`

---

## 二、项目 A 已全部拍板的核心结论

1. **技术方案**：`C# (.NET Framework 4.8) + WebView2 网页界面` + 尾部附加 `payload.zip` 纯离线单文件 exe（核心库与外壳供项目 B 直接复用）。
2. **引导与分流**：目录体检 → 分流页（`省心推荐` / `全套爽玩` 直达确认页，`自定义分页挑选` 进 4 页向导）→ 确认与冲突处理 → 进度 → 完成；首页附独立「管理 / 卸载已装 MOD」入口（不写 Windows 注册表）。
3. **署名精简**：移除欢迎页抖音二维码，仅保留每页底部抖音 ID 跳转条。
4. **Mod 入包与归页（共 28 项，数据驱动 `catalog.json`）**：
   - 核心前置（2，默认勾可取消不强制）：基座、MOD 管理中心；
   - 省心减负（9，默认勾）：储物、图鉴、存档、灾前加速、三一键拾取、家具重打包、一键日常；
   - 提速与改规则（11，默认不勾）：含制作队列、烹饪队列、动作加速（5 子项展开）、物品一格（红字高卸载风险）等；
   - 玩法与扩展（6）：红警防线、喜从天降 + 4 个官方格式 Mod（右上角 `官方格式 · 免基座` 角标）。
   - 明确剔除：航母（不入包）、难度超频包（半成品将删）。
5. **纯本地检测与用户知情决策**：零联网扫描本地已装及 Steam 工坊官方 Mod；所有冲突/降级/工坊重叠/未勾已装项全部由用户逐项选择；高风险操作一律弹窗二次确认。

---

## 三、项目 B：轻量绿色 Steam 工坊 BepInEx 安装工具（已完成）

### 已落地能力与验证范围
- **独立绿色单文件工具**：复用项目 A 的 `SurvivalLog.Installer.Core` 与 `net48 + WebView2` 单文件外壳，内置 1 项精简 `SLPK0001` 基座载荷（`SurvivalLog.Base.zip`），产物输出至 `dist\生存日志工坊MOD同步助手_v1.0.0.exe`。
- **引擎与交互**：支持 ACF 与目录指纹扫描、ZIP/散装 DLL/解压 `BepInEx/` 分类与边界识别、基座与根目录 `version.dll` 剥离保护、同批冲突与磁盘冲突裁决（含 `.disabled` + `ModCenter` 协调）、改名旧件清理与 `.cfg` 保留、退订孤儿清理与外部修改 SHA-256 卸载保护、Steam 元数据批量拉取与本地封面缓存。
- **验证闸门**：`tools\pack-workshop.ps1` 自动校验基座包、编译 Release 宿主、封装单文件载荷并调用 `tools\test_workshop_tool.ps1` 在独立 `%TEMP%` 沙箱执行 7 项端到端回归（`--offline --skip-process-check`）。
