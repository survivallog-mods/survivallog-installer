# 生存日志 MOD 安装工具集（Survival Log Installer）

《生存日志》（Survival Log, Steam AppID `4164790`）的两款独立绿色桌面工具，基于 `C# (.NET Framework 4.8) + WebView2` 单文件架构开发，共用核心引擎 `SurvivalLog.Installer.Core`。

## 工具一览

| 工具 | 定位 | 核心能力 |
|---|---|---|
| **《生存日志》MOD 一键安装器 v3.0** (`src/SurvivalLog.Installer.App`) | 套件整包离线安装与卸载管理 | 自动检测游戏目录、分流引导（省心推荐 / 全套爽玩 / 4 页自定义挑选）、兼容 BepInEx 与官方格式 MOD、纯本地冲突/重复检测、逐项知情裁决与独立卸载 |
| **创意工坊 MOD 同步助手 v1.0** (`src/SurvivalLog.WorkshopTool.App`) | Steam 创意工坊多次订阅同步与卸载 | 自动扫描多库 Steam 工坊目录与 ACF 更新状态、内置 BepInEx 基座、识别纯 BepInEx / 官方格式 / 双轨混合 MOD、自动拦截 `.bat/.ps1/.exe` 等风险脚本、保留个人 `.cfg`、基于 SHA-256 台账安全卸载与退订孤儿清理 |

## 目录结构

- `src/SurvivalLog.Installer.Core`：共享核心库（目录定位、载荷解析、本地扫描、工坊分类与同步引擎、ModCenter 协调）
- `src/SurvivalLog.Installer.App`：一键安装器桌面宿主、WebView2 前端与 `--silent` 静默 CLI
- `src/SurvivalLog.WorkshopTool.App`：创意工坊同步助手桌面宿主、WebView2 前端与 `--silent` 静默 CLI
- `src/SurvivalLog.Installer.Tests`：核心与工坊引擎单元测试（107 项）
- `catalog/`：`catalog.json` 套件元数据清单
- `tools/`：基座构建、单文件封装与端到端沙箱回归脚本（`pack.ps1`、`pack-workshop.ps1`、`test_installer.ps1`、`test_workshop_tool.ps1`）
- `docs/`：设计规格、交互原型、路线图与架构决策记录（ADR 001–004）

> 仓库不提交打包产物（`dist/`）、基座缓存（`cache/`）及任何 `.exe / .zip / .dll` 大文件，见 `.gitignore`。

## 构建、测试与打包

需本机安装 `.NET SDK`（支持编译 `net48`）与 Windows PowerShell 5.1：

```powershell
# 运行全部单元测试
dotnet test src\SurvivalLog.Installer.sln -c Release

# 打包一键安装器并跑端到端沙箱回归（输出至 dist\）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack.ps1

# 打包创意工坊同步助手并跑端到端沙箱回归（输出至 dist\）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-workshop.ps1
```

## 反馈与许可

- 建议与问题请提交本仓库 Issues，或通过抖音联系作者 **Night（抖音号 `166660371`）**。
- 源码仅限个人自用与学习，禁止二次分发、换皮再发与商业用途，详见 [LICENSE](LICENSE)。
