# ADR 004 — 工坊同步助手内置基座、原生 ZIP 解压与本地台账架构

- **状态：** Accepted
- **日期：** 2026-12
- **决策人：** Night

## 背景

项目 A（一键安装器）已经覆盖一次性整包部署，但玩家从 Steam 创意工坊持续订阅第三方 BepInEx 插件属于高频重复操作。Steam 下载到本地 `workshop/content/4164790/<id>/` 的目录里只有作者上传的文件（常见为 `.zip` 或散装 `.dll` 及说明文本），不含封面图与标题；同时游戏目录可能尚未安装 BepInEx 基座、或已有其他渠道安装的同名插件，且 Steam 取消订阅不会清理玩家手动搬进 `BepInEx/plugins/` 的旧文件。需要在与项目 A 同仓复用核心库的前提下，确定项目 B 的打包内容、解压能力与状态追踪边界。

## 决策

我们在 `E:\Game\Mod\survivallog-installer\` 中新增独立入口项目 `SurvivalLog.WorkshopTool.App`，复刻 `SLPK0001` 尾部载荷机制**直接内置 `SurvivalLog.Base.zip`**；压缩包解析**仅使用 `.NET 4.8` 原生 `ZipArchive`（支持 `.zip`、直解目录与散装 `.dll`）而不引入第三方 RAR/7z 库**；工坊部署记录统一写入 `<GameDir>\BepInEx\.sl_workshop_ledger.json`，更新检测优先读取本地 `appworkshop_4164790.acf`（缺省回退内容指纹），封面与标题通过 Steam 公开 `GetPublishedFileDetails` 接口异步拉取并缓存于 `%LOCALAPPDATA%`。

## 理由

- **内置基座消除小白“二次找包”断层：** 仅内置 1 份 `SurvivalLog.Base.zip`（约 45 MB，不含 28 个套件 Mod）即可让从未装过基座的玩家在单一工具内一次装齐基座与工坊插件，直接复用项目 A 的 `SLPK0001` 与 `InstallEngine` 基座部署路径，零重复逻辑。
- **零外部解压依赖控制单文件复杂度与安全面：** 在 `.NET Framework 4.8` 单文件内嵌模式下，引入 `SharpCompress` 需额外打包 5+ 个传递托管程序集，且加密包、分卷包与部分 RAR5 仍不可解；Steam 创意工坊 BepInEx 条目绝大多数为 `.zip` 或散装 `.dll`，复用已通过安全回归的 `SafeZipExtractor` 可将路径穿越与基座剥离逻辑收口在单一代码路径。
- **本地台账 + ACF 解耦“安装/更新/卸载”与网络状态：** Steam 封面接口可能在国内网络环境下间歇超时，将元数据缓存于 `%LOCALAPPDATA%` 而将更新戳与文件归属写入游戏目录台账，可确保断网时仍能精准提示工坊更新、识别取消订阅残留并安全卸载，同时保护 `.cfg` 与第三方文件。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 单工具开箱即用，未装基座的玩家无需再去寻找并运行另一套一键安装包 | 单文件体积由约 2 MB 增至约 47 MB（随基座版本更新需重打 exe） |
| 零新增第三方 NuGet/原生解压 DLL，单文件启动快、基座保护与路径安全规则统一 | 遇到上传 `.rar` / `.7z` 的少数工坊条目不能一键自动解压，需引导用户打开目录手动处理 |
| 台账随游戏目录存放，重装工具或断网仍保留完整的更新判定与无痕卸载能力 | 用户若手工删除台账文件，已装工坊条目会退化为「非台账已有文件」，需走冲突确认重新纳管 |

## 影响

- `SurvivalLog.WorkshopTool.App` 与 `SurvivalLog.Installer.App` 共享 `SurvivalLog.Installer.Core` 及 `cache\SurvivalLog.Base.zip`，两者对 `BepInEx\.sl_base_version` 与 `BepInEx.cfg` 的读写契约必须保持一致，禁止各自修改基座目录结构。
- 工坊部署引擎必须坚持 **`BepInEx/plugins/`、`BepInEx/patchers/`、`BepInEx/config/` 以及经校验含 `mod.json` 且不含可执行脚本/二进制的伴随资源目录 `Mods/<subDir>/` 写权限白名单**（禁止向游戏根目录、`dotnet/`、`BepInEx/core/`、`BepInEx/unity-libs/`、`BepInEx/config/BepInEx.cfg` 与台账文件写入），并对同路径（含 `.disabled`）、异路径同名 DLL 及同批次互撞强制弹窗确认，采用条目级原子决策，禁止静默覆盖；卸载与清理残留前必须校验台账 `sha256`，检测到被 `ModCenter` 或外部替换时弹窗确认，禁止静默删除。
- 封面图片必须经宿主下载并验证 MIME/大小后通过 `https://app.local/cover/<id>` 供给 WebView2，禁止放开 WebView2 外域网络直连或外域导航。
- 将来若要扩展 `.rar`/`.7z` 自动解压，仅需在 `WorkshopArchiveClassifier` 与 `WorkshopSyncEngine` 背后替换/扩展归档读取接口，不改动台账与 UI 协议。

## 备选方案

- **外置基座（约 2 MB 极简版）：** 不内置 `SurvivalLog.Base.zip`，检测到无基座时拦截安装并引导玩家去下载一键安装包。未采用原因：小白玩家从工坊入口拿到本工具时多半尚未装基座，二次跳出下载另一份 69 MB 安装包会造成明显流失。
- **内嵌 `SharpCompress` 多格式解压：** 在单文件内额外嵌入多格式解压库以尝试支持 `.rar` / `.7z`。未采用原因：增加多个传递依赖与安全防御面，而加密/分卷 RAR 仍无法彻底解决，投入产出比低。
- **将工坊同步页直接合并进项目 A 一键安装包：** 仅维护一个 exe。未采用原因：违反 ADR 001 的使用频次拆分原则（一键包 69 MB 含 28 个套件 Mod 属低频首装，工坊工具属高频日常同步）。

## 重新评估的触发条件

- Steam 创意工坊《生存日志》热门 BepInEx 条目中 `.rar` / `.7z` 占比超过 15% 且玩家因手动解压产生持续高频反馈时，重开是否引入多格式解压引擎的评估。
- 本工具需要支持第二个及以上 Steam AppID（通用多游戏模式）时，重开内置基座策略（因不同游戏 Unity/BepInEx 版本不同，无法共用单一内嵌基座）。

## 参考

- [ADR 001 — 一键安装器与工坊同步工具拆分](./001-split-installer-and-workshop-tool.md)
- [ADR 002 — .NET 4.8 + WebView2 + 尾部附加载荷](./002-net48-webview2-appended-payload.md)
- [ADR 003 — 纯本地冲突检测与安全边界](./003-local-conflict-and-safety-boundaries.md)
- [项目 B 正式设计文档](../superpowers/specs/2026-12-27-workshop-sync-tool-design.md)
- [项目 B 交互原型](../workshop-tool-prototype.html)
