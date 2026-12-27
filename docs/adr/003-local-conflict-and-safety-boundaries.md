# ADR 003 — 纯本地冲突检测、零静默决策边界与四处防误修工程约束

- **状态：** Accepted
- **日期：** 2026-12
- **决策人：** 作者 Night

## 背景

新安装器同时管理 BepInEx 插件与官方格式 Mod，并引入了带显著卸载风险的 Mod（`ItemOneCell` 卸载后首次读档预计 10 分钟以上或须卸载前将全部物品丢地上；`RedAlertTowers` 卸载前须先拆设施）。同时实机与源码核查确认了四处隐蔽事实：游戏规定本地 `<Game>\Mods\` 副本优先级恒高于 Steam 工坊同 `id` 订阅；老玩家基座无版本标记而 `BepInEx.Core.dll` 自身版本为 `6.0.0`；`ModCenter` 把停用/待删意图记录在 `com.local.survivallog.modcenter.cfg [DisabledTp]` 与 `pending.json` 中并由 `MCShell.dll` 在下次启动时自动重放；「全套爽玩」跳过自定义页时会直接进入确认页，可能意外冲掉老玩家手调的 `QuickAction` 毫秒值。

## 决策

安装器 100% 仅读本地文件完成扫描，绝不静默覆盖更高版本或工坊订阅版、绝不静默删除未勾选已装项，凡涉及高风险操作必须弹窗由用户二次确认。在此红线下明确四条不可擅自“简化”的硬约束：
1. 官方 Mod 同时存在本地 `Mods\` 副本与工坊订阅时，确认页必须提供 3 选 1（`移除本地改用工坊` / `跳过（保留本地版）` / `覆盖本地版`）。
2. 用户明确安装/覆盖当前处于 `.disabled` 状态的插件时，允许窄范围同步将 `modcenter.cfg [DisabledTp]` 仅该插件键改为 `false` 并过滤 `pending.json` 同目标冲突 op。
3. 基座在 `catalog.json` 独立维护 `baseVersion`，安装后写 `BepInEx\.sl_base_version`；缺失标记时一律判为 `legacy`（低于包内版本），严禁读取 `BepInEx.Core.dll` 版本做 SemVer 比对。
4. 本地已有 `quickaction.cfg` 时仅在用户进入自定义页显式改动 5 子项（`qaSubModified == true`）才直写；一键恢复纯净通过 `retiredSuiteFiles` 顺带清理退役老自家 dll 与 `MCCleaner.dll`，严禁删除任何业务 `*.cfg`。

## 理由

- **消除双存在官方 Mod 的“假跳过”：** 若本地与工坊同时存在而仅提供“跳过（用工坊版）”，不删除本地目录会导致游戏仍加载本地旧副本，按钮语义与实际结果矛盾。
- **避免覆盖重装后进游戏“被神秘停用”：** 实查 `ModCenter` `CleanupRunner.cs` 与 `DllDisabler.cs`，若只删 `.disabled` 而不清 `[DisabledTp]` 与 `pending.json`，下次启动游戏 `MCShell.dll` 会立即把刚装好的插件改回 `.disabled` 或删掉。
- **避免全体老玩家误报降级：** `BepInEx.Core.dll` 的 `ProductVersion` 为 `6.0.0-dev...`，拿它与基座版本 `3.0.0` 比对会导致所有 v1/v2 老玩家看到红色降级警报并默认跳过基座修复。
- **保护老玩家手调参数：** 「全套爽玩」跳过自定义页时默认 5 项全勾 `500`，条件直写可防止老玩家在 `ModCenter` 里微调的自定义毫秒值（如 `200ms`）或单项开关被冲毁。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 彻底杜绝静默降级、误卸高风险 Mod、重装被回滚与老玩家误报 | `LocalScanner`、`InstallPlanner` 与确认页状态机复杂度显著上升 |
| 玩家对每一次覆盖、跳过、切回工坊和卸载均有清晰知情权 | 首次遇到多冲突的老玩家需要在确认页多看并确认几行选项 |
| 窄范围协调 `ModCenter` 状态，同时守住不碰其他业务 `*.cfg` 的底线 | 与 `ModCenter` 的 `[DisabledTp]` 节名及 `pending.json` op 结构存在弱契约耦合 |

## 影响

- `LocalScanner` 必须将 `<Game>\Mods\*\mod.json` 与全部 Steam 库的 `steamapps\workshop\content\4164790\*\mod.json` 分开建表，绝不可做成互斥分支；按 `mod.json` 的 `id` 而非文件夹名匹配，兼容用户改名目录。
- `LocalScanner` 禁止读取 `BepInEx.Core.dll` 作为基座版本；`Broken` 残缺基座必须在安装页（建议修复）与卸载页（允许清理残件）同时可见。
- `ModCenterCoordinator` 改写 `modcenter.cfg` 与 `pending.json` 必须保留未知字段与非目标项，且全部以 UTF-8 无 BOM 写回；遇到坏 JSON 必须容错记录日志而非中断安装。
- `UninstallEngine` 必须防御性拒绝删除任何 `.cfg` 文件及 `BepInEx\plugins-data\`，且不触碰旧版 Inno 的 `unins000.*` 与 Windows 注册表。
- 若未来 `ModCenter` 更改 `[DisabledTp]` 或 `pending.json` 格式，只需修改单一边界类 `ModCenterCoordinator` 并同步其单元测试。

## 备选方案

- **沿用旧版 Inno 强同步（未勾选自家 Mod 一律预清理删除）：** 未采用原因：在存在 `ItemOneCell`（卸载导致 10 分钟+ 读档）与 `RedAlertTowers`（需先拆塔）的套件中，老玩家单补装一个 Mod 时极易触发误删事故。
- **严守绝不触碰任何 `.cfg`（放弃协调 `ModCenter` 与 `QuickAction`）：** 未采用原因：会导致曾停用的 Mod 重装后启动再次被停用，且新玩家勾选的动作加速 5 子项无法在首次落地时生效。
- **本地+工坊双存在维持 2 选 1（仅改文案提示仍跑本地版）：** 未采用原因：玩家想切回工坊自动更新时仍须退出安装器手动删文件夹，违背小白减负目标。

## 重新评估的触发条件

- `ModCenter` 升级停用/待办存储机制（不再使用 `[DisabledTp]` 或 `pending.json` 字段结构变更）。
- 游戏官方修改 Mod 加载优先级规则（如改为工坊新版自动覆盖本地 `Mods\` 旧版）。
- 套件出现新的高风险卸载联动机制，现有三级风险标记（`none / med / high`）无法表达前置检查步骤。

## 参考

- [2026-12-27-installer-v3-design.md](../superpowers/specs/2026-12-27-installer-v3-design.md)
- [2026-12-27-installer-v3.md](../superpowers/plans/2026-12-27-installer-v3.md)
- `ModCenter/SurvivalLog.ModCenter/DllDisabler.cs`、`CleanupRunner.cs`
