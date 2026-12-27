# ADR 002 — 采用 C# (.NET 4.8) + WebView2 单文件宿主与 EXE 尾部 24 字节 Trailer 离线打包

- **状态：** Accepted
- **日期：** 2026-12
- **决策人：** 作者 Night

## 背景

旧版 Inno Setup 7 安装器（`installer.iss`）的 Win32 勾选树与 Pascal 脚本无法清晰承载 28 项 Mod 的分流快捷套餐、4 页分类卡片、官方格式角标、展开式子项抽屉与逐项冲突选择器，且改配置需外挂 PowerShell、无法复用到项目 B。另一方面，45 MB 基座与 30 MB+ Mod 资源如果改走腾讯云 COS CDN（0.21 元/GB）在线拉取，会产生持续流量成本并受弱网/代理影响；若使用 7-Zip SFX 自解压壳，每次启动窗口前都要先耗十余秒把整包解压到临时目录。本机目标玩家均为 64 位 Windows 10/11，且仓库已有便携 `.NET SDK`。

## 决策

我们放弃 Inno Setup 7，采用 `C# (.NET Framework 4.8, x64) + WebView2` 构建单文件桌面宿主（内嵌托管依赖、`WebView2Loader.dll` 与零构建静态 HTML/CSS/JS），并在编译后的 exe 尾部直接拼接离线 `payload.zip` 与固定 24 字节 Trailer（`uint64 offset + uint64 length + "SLPK0001"`）。宿主不写入 Windows 卸载注册表，卸载入口内置于首页；`pack.ps1` 严格以 `catalog/catalog.json` 钉死版本号为唯一打包事实源，`-RebuildBase` 落盘本仓 `cache\`。

## 理由

- **零额外运行时与秒开体感：** Win10/11 原生自带 .NET 4.8 与 Edge WebView2 运行时；尾部 Trailer 方案启动时直接从自身 exe 流式读取 `catalog.json`，窗口 <0.5 秒打开且仅解压用户勾选的条目。
- **零流量费用与打包效率：** 纯离线整包不消耗腾讯云 COS 流量；外层 Store 拼装单文件仅需 2–3 秒，远快于 Inno LZMA2 全量重压。
- **前端样式统一与跨项目复用：** 可直接沿用 `ModCenter` 的深灰琥珀风格与矢量 SVG 图标，且项目 B 去掉尾部载荷即是 1.5–2 MB 的绿色桌面壳。
- **防误发未转正预览包：** 各 Mod 仓 `release\` 下并存多个历史版与内测预览 zip，以 `catalog.json` 钉版作为唯一源头可杜绝自动抓最新版导致的预览包泄露。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 玩家免装运行库、窗口秒开、零 COS 流量费、前后端开发调试快 | 极少数手动强拆 Edge 的魔改精简版 Win10 缺少 WebView2 运行时 |
| 单文件无伴随 DLL、不写系统注册表、降低杀软启发式误报 | 玩家无法在 Windows 控制面板“应用与功能”中看到卸载项，需通过安装器首页卸载 |
| `catalog.json` 钉版彻底杜绝误打包预览版，且不反向污染 `suite\release\` | 每次发新套件版本时需显式更新 `catalog.json` 中对应 Mod 的版本号再重跑 `pack.ps1` |

## 影响

- `SurvivalLog.Installer.App` 必须在 `Program.Main` 首个方法调用前注册 `AppDomain.AssemblyResolve` 并按内容哈希释放/预加载 `WebView2Loader.dll`，且启动时检测 WebView2 运行时，缺失时弹原生 WinForms 对话框引导官方常青版安装页。
- 前端资源必须经 WebView2 虚拟域名 `https://app.local/` 从嵌入资源内存响应，禁止启动本地 HTTP 端口或引入外部 CDN。
- `App.exe` 必须内置 `--silent` 命令行模式以承接 `tools\test_installer.ps1` 沙箱回归闸门；禁止在打包流水线中使用自动抓取 `release\` 最新 zip 的逻辑。
- 将来若需切换 UI 框架（如改 WPF），只须替换 `SurvivalLog.Installer.App` 与 `web/`，无需改动 `SurvivalLog.Installer.Core` 或 24 字节 Trailer 载荷协议。

## 备选方案

- **沿用 Inno Setup 7 手写自定义页面：** 未采用原因：Pascal 脚本缺少原生 JSON 与现代高分屏布局能力，逐项冲突选择与动态子项难以维护，且无法复用到项目 B。
- **C# (.NET 4.8) + 原生 WPF：** 未采用原因：虽然不依赖 Edge，但现代卡片、角标与项目 B 封面图网格的样式调优成本显著高于 HTML/CSS。
- **Electron 桌面应用：** 未采用原因：空壳体积 150 MB+，与项目 B “轻量绿色”定位直接冲突。
- **轻壳 + 全程 COS 在线拉取：** 未采用原因：45 MB 基座走按量计费 CDN 带来持续流量支出，且在离线/代理异常环境下无法完成首装。

## 重新评估的触发条件

- 玩家反馈“系统缺少 WebView2 运行时导致无法打开安装器”的比例超过下载反馈总数的 5%。
- 离线单文件 exe 体积超过 150 MB，导致主流网盘或粉丝群文件传输受限。
- 需要支持非 Windows 平台（如 Steam Deck / Linux 原生 GUI）。

## 参考

- [2026-12-27-installer-v3-design.md](../superpowers/specs/2026-12-27-installer-v3-design.md)
- [ADR 001](./001-split-installer-and-workshop-tool.md)
