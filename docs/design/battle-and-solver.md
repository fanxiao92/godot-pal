# 战斗系统、离线求解器与表现验证

> **受众**：人类维护者 · **代码真源**：`src/Pal.Core/Battle`、`src/Pal.BattleSolver`、`tools/Pal.BattleSolver.Cli`（离线求解器完整 CLI 参数与报告契约见 [tools/Pal.BattleSolver.Cli/README.md](../../tools/Pal.BattleSolver.Cli/README.md)）。

## 1. 核心战斗状态机与确定性契约

战斗规则完全收敛在零 Godot 依赖的 `Pal.Core` 中，保证实机运行、单元测试与离线求解共享同一套确定性逻辑：

- **核心状态机**：由 `ClassicBattleLifecycleSession`、`BattleSession` 与 `ClassicBattleSession` 协同驱动回合调度、敏捷排序、物理/仙术/合体技/投掷/逃跑/毒与异常状态结算以及战斗内脚本（含升级与战后分支）。
- **原版 LCG 确定性随机**：战斗随机数由 `OriginalBattleRandom` 实现，采用显式可序列化的续接状态（`uint` continuation state，`OriginalBattleRandom.FromState`），确保相同开局快照与指令序列在任意平台重放结果逐事件一致。
- **规范固定数据**：`BattleDataRepository` 负责战斗固定数据的规范导出与导入，附带内容哈希与 `DataVersion` 校验，禁止以任意临时 JSON 替代规范固定数据。

## 2. 逻辑与表现分离：`BattleSetup` 边界

战斗核心与外部世界、渲染表现层之间通过单一显式契约解耦：

- **唯一输入边界（`BattleSetup`）**：进入战斗时，世界事件层（`TriggerScriptSession` / `DynamicEventWorld`）将当前队伍、角色属性与装备、背包、敌方编组、战场环境、随机续接状态及胜负分支约定冻结为不可变的 `BattleSetup`（配合规范固定数据）。战斗核心不反向持有世界对象引用。
- **单向表现意图**：战斗推进过程中仅向外产出结构化表现意图（`BattleVisualIntent`、`BattleSfxModels`、`BattleSpellVisualModels`、`BattleHudLayout`），由 `Pal.Game` 表现层按索引调色板分层渲染管线与音频系统播放动画和音效；表现层不修改核心战斗数值。
- **结果回写**：战斗结束后，`DynamicEventWorld` 仅根据确定的战果快照回写队伍状态、经验/金钱/物品消耗与胜负脚本分支。

## 3. 离线战斗求解器（`Pal.BattleSolver`）

离线求解器脱离 Godot 引擎与渲染层，直接驱动 `Pal.Core` 无头战斗执行器（`BattleSession.StartHeadless`），用于高效验证主线战役战斗可解性与定位卡点：

- **无头热路径零开销**：求解器在所有无头推演调用中显式传入 `NullLoggerFactory.Instance`（见 [ADR-0018](../adr/0018-structured-logging-architecture.md)），确保高频束搜索期间零日志分配。
- **确定性搜索与诊断**：在限定搜索预算内按目标（`win`、`lose`、`win-or-escape`、`continue-game`）搜索合法指令序列；未找到解时仅声明在当前预算范围内未找到（`not_found_within_scope`），并输出最多 3 条真实执行的近失轨迹（`nearMisses`）辅助分析资源、血量或伤害瓶颈。
- **离线假设换装推演**：支持通过有序装备计划（`BattleEquipmentPlan`）在真实脚本重放边界内评估换装或真实商店购装假设，绝不修改原开局快照或真实游戏世界。
- **命令行与报告契约**：完整参数、预算默认值、批量清单与报告字段定义见 [tools/Pal.BattleSolver.Cli/README.md](../../tools/Pal.BattleSolver.Cli/README.md)。

## 4. 战斗表现模式（`#431`，DEBUG / E2E Only）

战斗表现模式允许在开发与验收构建中直接从开局快照或模板进入战斗，用于独立验证后期法术、召唤、合体技、Boss 与战场渲染画面，而无需重走冗长地图与剧情流程。

### 编译隔离与入口约束

- **严格编译隔离**：仅在 `#if DEBUG` 下编译；`Release` 与 `ExportRelease` 发行构建中完全剔除，且发行版收到任何表现模式参数时立刻 fail-closed 退出 `1`。
- **实际调用方式**：不设独立的 `pal` 子命令，而是通过 E2E YAML 场景的 `args` 数组传入 `Main` 参数并经 `make e2e` 启动。

### 两条互斥参数路由

1. **捕获开局基线（+ 可选模板）**：传入 `--battle-presentation-setup <setup.json>` + `--battle-presentation-data <canonical-data.json>` + `--battle-presentation-plan <plan.json>`，保留导出的真实世界上下文。
2. **原生模板（`authored-empty` 上下文）**：传入 `--battle-presentation-native-template <plan.json>`（可选 `--battle-presentation-native-world <res://...WorldManifest.tres>`），要求计划中显式声明 `nativeContext: "authored-empty"` 与 `template`，使用初始角色/装备/背包/金钱与空世界标记。依赖实时世界或场景上下文的脚本必须使用路由 1。

### 路径、计划与模板不变量

- **路径安全**：所有 JSON 路径相对 `Pal.Game` 工程根（`res://`）解析，且必须包含 `.artifacts` 路径段，确保测试快照与计划永不进入仓库受控目录。
- **计划契约（`BattlePresentationPlan`）**：采用 `camelCase` 并严格拒绝未知字段；包含 `formatVersion: 1`、`inputSource`（`handwritten` | `solver`）、`endCondition`（`sequence` | `battle`）、`paletteUri`、`backgroundUri`、`rounds[]`（1–250 回合的合法 `QueryCommands` 指令）、步进/上限参数，以及可选 `checkpoints[]`（`ready` | `fire` | `summon` | `complete`，通过真实 `Enter` 按键释放）。
- **模板字段（`Template`）**：包含 `partyRoleIds`、`magics`、`enemyTeamId`、`battlefield`、`randomState`、`recover` 与可选 `maxLevel`。其中 `randomState` 是完整 `uint` RNG 续接状态（非种子）；`recover: true` 与 `maxLevel: true` 仅限表现验证使用，绝不应用于真实剧情流程。

### 确定性金图命名空间与报告隔离

- **按 `scenarioName` 隔离金图**：金图目录按 `<goldenDir>/<scenarioName>/<frameName>.png` 命名，新增表现用例必须使用独立 `scenarioName`，避免污染既有规范场景金图；基线生成后须经独立无更新进程在 `0%` 容差下复验像素、SHA256、`DataVersion`、`EventHash` 以及引擎异常、UI 可见性与像素完整性门禁。
- **报告显式降级标记**：诊断包、阶段 JSON、`run-summary.json` 与报告引擎强制记录 `Mode=presentation`、`GameplayEligible=false`，通过结果统一标注为**“表现验证，未走真实流程”**（归入 `presentationPassed`，绝不计入 `gameplayPassed`），不可替代真实剧情通关或人工桌面观感确认。
