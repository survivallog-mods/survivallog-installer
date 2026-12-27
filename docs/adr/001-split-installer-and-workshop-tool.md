# ADR 001 — 将离线一键安装器与 Steam 工坊 BepInEx 安装工具拆分为两个独立程序并共享 Core 层

- **状态：** Accepted
- **日期：** 2026-12
- **决策人：** 作者 Night

## 背景

《生存日志》玩家同时存在两类安装诉求：首次安装套件时的低频一次性装齐（基座 + 23 个套件 BepInEx Mod + 4 个官方格式 Mod，总包体约 75–85 MB），以及日常逛 Steam 创意工坊时对第三方 BepInEx 插件的高频多次订阅安装（需联网调 Steam 公开接口拉取封面与标题）。旧版 Inno 安装器原本混在 `survivallog-mods\suite\` 仓库中，与单 Mod 发版流水线耦合。如果两类高频与低频需求塞进同一个百 MB 离线安装包，玩家每次从工坊补装一个小插件都要背负庞大包体与完整安装向导。

## 决策

我们将安装工具迁出至独立平级项目 `E:\Game\Mod\survivallog-installer\`，并拆分为两个独立可执行程序：项目 A（纯离线一键安装器，绝不联网扫描第三方工坊 BepInEx 插件）与项目 B（轻量免安装绿色工坊工具，双击即开、联网拉取封面）。两者共享无 UI 依赖的 `SurvivalLog.Installer.Core` 类库（目录探测、进程检测、本地扫描、安全落盘与卸载引擎）。

## 理由

- **使用频次与体积天然错配：** 离线套件整包约 75–85 MB，玩家通常只运行 1–2 次；绿色工坊工具仅约 1.5–2 MB，需要留存在桌面高频重复打开。
- **网络边界清晰：** 项目 A 保持 100% 离线零网络依赖，规避代理/断网导致的安装中断；项目 B 集中承接 Steam 公开接口（`GetPublishedFileDetails`）拉封面与缓存逻辑。
- **底座复用避免重复造轮子：** Steam 路径解析、`SurvivalLog.exe` 占用拦截与安全文件覆盖规则在两个工具中完全一致，抽进 `Core` 只需维护一套代码与回归测试。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 项目 A 保持零网络依赖与极简安装心智，项目 B 做到 2 MB 级绿色秒开 | 需要同时维护两个发布产物及各自面向玩家的使用入口说明 |
| `Core` 与 WebView2 宿主外壳可 100% 复用，不重复写文件系统边界逻辑 | 项目 A 开发期须提前约束 `Core` 零 UI 依赖与通用接口边界 |
| `survivallog-installer\` 独立后不再干扰 `survivallog-mods\suite\` 的日常 Mod 发版 | 跨仓库读取相邻目录的 Mod zip 与官方 Mod 源目录，打包路径依赖平级目录约定 |

## 影响

- `SurvivalLog.Installer.Core` 禁止引用任何 WinForms、WPF 或 WebView2 程序集，所有界面交互通过接口/回调驱动。
- 项目 A 禁止引入任何 HTTP 客户端或工坊第三方 BepInEx 解压逻辑；项目 B 禁止内嵌 45 MB+ 基座整包。
- 旧版 Inno 资产全部迁至 `survivallog-installer\legacy-inno\` 留档，打包脚本 `pack.ps1` 按相对平级目录读取 `..\survivallog-mods\` 与 `..\survivallog-workshop-mods\`。
- 若未来决定合并为单一工具，可通过新建统一外壳同时挂载 `Core` 与项目 B 模块完成，无需重写核心引擎。

## 备选方案

- **合进同一个离线一键安装器：** 将工坊 BepInEx 扫描做成一个常驻页。未采用原因：每次高频同步工坊插件都要带着 80 MB 离线载荷运行，且把网络拉图异常耦合进了离线安装主路径。
- **做成跨多款 Unity 游戏的通用 BepInEx 工具：** 未采用原因：不同 Unity 游戏的框架版本（Mono/IL2CPP、BepInEx 5/6、各版本 `unity-libs`）差异极大，通用工具无法替小白解决基座问题。

## 重新评估的触发条件

- 项目 A 与项目 B 的核心扫描/部署代码分叉超过 30%，导致单处安全修复需要在两套逻辑中重复提交。
- 玩家反馈“分两个工具导致下载选错”的工单占比连续两周超过安装相关咨询总量的 25%。

## 参考

- [2026-12-27-installer-v3-design.md](../superpowers/specs/2026-12-27-installer-v3-design.md)
- [ROADMAP.md](../ROADMAP.md)
