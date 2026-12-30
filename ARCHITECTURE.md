# Architecture

本文档面向人类维护者，提供 `godot-pal` 的高层架构鸟瞰、模块边界、关键不变量与横切机制。按子系统深入阅读请见 [docs/README.md](docs/README.md)。

## 1. Bird's Eye View

`godot-pal` 采用**两阶段完全隔离**的架构：离线转换阶段与游戏运行时阶段之间隔着一道不可逾越的硬墙。

```text
[阶段一 · 离线转换与打包]
本地原始 MKF 归档 (PAL_RAW_DATA_DIR)
  ──▶ Pal.Extract (解析数据/脚本/图像/音频)
  ──▶ Godot Headless 导入 (12 域原生资源)
  ──▶ 实料准备全量闭环审计 (CampaignClosureAuditor)
  ──▶ 外部只读双包: pal-assets.pck + pal-audio.pck (虚拟根 res://Assets)

====================== 硬边界（运行时零 MKF 依赖）======================

[阶段二 · 游戏运行时]
外部只读双 .pck ──▶ Pal.Game (外壳 / 索引调色板分层渲染 / 音频播放 / 存档 I/O)
                        ↕ 命令与不可变状态快照
                    Pal.Core (纯 .NET 确定性规则 / 事件 VM / 战斗 / 音频合成)
```

运行时只通过单一虚拟根 `res://Assets` 消费打包后的原生资源，游戏代码中不包含任何原始 MKF 解析逻辑。无版权自动化测试则通过纯代码合成的 `SyntheticCampaignFixture` 复现与生产一致的 11 必选域契约，实现离线 CI 与实机资产的正交解耦。

## 2. Codemap

- **`src/Pal.Core`**：纯 .NET 核心领域库。承载多场景世界状态（`DynamicEventWorld`）、`trigger`/`auto` 脚本解释器（`SharedScriptInterpreter` / `TriggerScriptSession`）、经典战斗状态机（`ClassicBattleSession` / `BattleSession`）、原版 LCG（`OriginalBattleRandom`）、跨场景稀疏增量存档（`PlayerSaveRestorePlan`）、RIX/OPL2 实时音频合成（`RixSequencer` / `Opl2Synth`）、RNG 过场解码及路径脱敏（`LogPathRedactor`）。
- **`src/Pal.Gameplay.GAS`**：独立纯 .NET 游戏能力子系统库（`GameplayTag` / `GameplayTagSet` / `GameplayTagQuery` / `GameplayTagCatalog`、`AttributeSetDefinition` / `AttributeSet`、`AbilitySystem`），零 `GodotSharp` 与游戏业务工程依赖，作为独立子系统库布局与护栏样板（见 [ADR-0023](docs/adr/0023-standalone-gameplay-library-layout-and-guardrails.md)）。
- **`addons/pal_gameplay_gas/`**：`Pal.Gameplay.GAS` 的薄 Godot 适配插件（自定义 `.tres` 资源包装、显式根只读加载器、编辑器无关两层静态校验器、`GasPlaygroundSession` 免启试跑控制器与 `GasEditorPlugin` 底部面板），仅依赖 `Pal.Gameplay.GAS` 与 Godot API，严禁复用写 GAS 数值公式或引用游戏业务工程（历史样板原地保留，见 [ADR-0027](docs/adr/0027-standalone-library-godot-addon-layout-and-mirror-sync.md) 与 [ADR-0028](docs/adr/0028-standalone-library-delivery-and-unified-sample-demo.md)）。
- **`src/Pal.Gameplay.Inventory`**：独立纯 .NET 库存子系统库（纯依赖反转物品契约 `IInventoryItem` / `InventoryItemStack`、与容器解耦的物品目录与离线校验、稳定槽位容器与复合操作一致性），零 `GodotSharp`、零游戏业务工程及零跨库依赖；自本库起独立子系统库现阶段以纯 .NET Library 交付、由 `samples/Pal.Rpg.Demo/` 统一承担多组件整合验收（见 [ADR-0023](docs/adr/0023-standalone-gameplay-library-layout-and-guardrails.md) 与 [ADR-0028](docs/adr/0028-standalone-library-delivery-and-unified-sample-demo.md)）。
- **`src/Pal.Gameplay.Narrative`**：独立纯 .NET 剧情脚本内核库（基于锁定版本 `YarnSpinner` / `YarnSpinner.Compiler` `3.3.2` 的纯内存多文档合批编译、不可变节点元数据导出与内置 `Utility.TagLines` 稳定文本键打标、游戏无关命令/查询/动态绑定 Schema 注册表、两层离线静态校验管线、单线程拉取式 `NarrativeStepper`、三态 Skip 及动态绑定 `FailLoud`/`SafeFallback` 失败策略），零 `GodotSharp`、零游戏业务工程及零跨库依赖（见 [ADR-0023](docs/adr/0023-standalone-gameplay-library-layout-and-guardrails.md) 与 [ADR-0028](docs/adr/0028-standalone-library-delivery-and-unified-sample-demo.md)）。
- **`src/Pal.BattleSolver`**：纯 .NET 离线战斗求解库。复用 `Pal.Core` 无头战斗执行器进行确定性束搜索、生成近失轨迹诊断与离线装备换装假设推演。
- **`src/Pal.Game`**：Godot .NET 运行时客户端。唯一命令行入口为 `GameStartup`；负责外部双 `.pck` 挂载与 11 域启动硬校验、320×200 索引调色板分层渲染（`PalLutPaletteController` / `PalUiBoxDrawer` / `PalIndexedTextBuffer`）、点阵字库渲染（`PalDialogueFont`）、音频输出、输入映射与 E2E 驱动。
- **`tools/Pal.Build`**：跨平台统一工程前端。封装测试分层编排、多 worktree 并发护栏锁、架构与仓库卫生检查（`ProjectGuardrailChecker` / `RepoHygieneChecker`）、固定版 Godot 管理、资产打包/审计、纯 .NET 只读世界巡检与 Win64 空壳打包。
- **`tools/Pal.Extract`**：离线资产与数据工具链。解析原版 98 柔情版 15 个 MKF 归档与词表/消息表，执行忠实低层脚本转写、实料准备闭环审计（`Win95AssetBaseline` / `CampaignClosureAuditor`）以及能力与资产消费账本实时导出（`CapabilityLedgerExporter` / `AssetConsumptionRegistry`）。
- **`tools/Pal.BattleSolver.Cli`**：离线战斗求解命令行包装器，对外契约见 [tools/Pal.BattleSolver.Cli/README.md](tools/Pal.BattleSolver.Cli/README.md)。
- **`tools/Pal.Analyzers`**：Roslyn 编译期护栏分析器，将核心边界规则（如禁用 `OS.GetCmdlineArgs`、禁用原始二进制日志载荷、禁止 Godot 节点生命周期误用）固化为编译错误。
- **`tests/`**：按依赖严格分层的测试套件——纯 .NET 单元与集成测试（`Pal.Core.UnitTests`、`Pal.Gameplay.GAS.UnitTests`、`Pal.Gameplay.Inventory.UnitTests`、`Pal.Gameplay.Narrative.UnitTests`、`Pal.BattleSolver.*`、`Pal.Extract.*`、`Pal.Build.Tests`、`Pal.Analyzers.Tests`）、离线准备测试（`Pal.Prepare.Tests`）、独立 GAS 插件无版权 Godot 测试工程（`tests/Pal.Gameplay.GAS.GodotTests/`）以及独立 GdUnit4 游戏测试工程（`Pal.Game.Tests`）。

## 3. Architectural Invariants

以下是单读局部代码不易察觉、但全仓强制执行的架构不变量：

1. **纯核心零引擎依赖**：`Pal.Core`、`Pal.BattleSolver`、独立游戏子系统库（`Pal.Gameplay.*`，如 `Pal.Gameplay.GAS`）及其纯 .NET 单元测试项目严禁引用 `GodotSharp` 或任何具体日志实现包（仅允许 `Microsoft.Extensions.Logging.Abstractions`）；`Pal.Gameplay.*` 纯核库额外禁止任何游戏业务工程引用与 `InternalsVisibleTo`，由 `ProjectGuardrailChecker`（工程拓扑与护栏防拆除）配合编译期 `RS0030`/`PAL0002`/`PAL0003`/`PAL0017` 在 CI 机械校验（见 [ADR-0020](docs/adr/0020-roslyn-semantic-guardrails-and-project-meta-check.md) 与 [ADR-0023](docs/adr/0023-standalone-gameplay-library-layout-and-guardrails.md)）。
2. **生产零原始 MKF 与零静默回退**：生产客户端以规范的外部只读双 `.pck`（`res://Assets`）纯引擎空壳模式为唯一可分发形态，并支持仅限本地个人自用的内嵌现代资产模式（`--embed-assets`，`#678`，严禁分发）；两种模式下 `Main` 启动时均硬校验全部 11 个必选资源域，缺字、缺包、显式覆盖路径不存在或清单异常一律 fail-closed，绝不静默回退至系统字体、占位纹理或旧格式分支。
3. **单一入口与确定性战斗边界**：生产客户端仅 `GameStartup` 读取命令行参数且只接受 `--assets-pck-dir`（由 `PAL0013` 编译期锁死）；战斗核心仅消费显式构造的 `BattleSetup` 与规范固定数据（`BattleDataRepository`），战斗表现层与核心状态机解耦。
4. **版权与参考源隔离**：仓库永不提交任何原版/派生素材、外部 `.pck` 或导出战斗快照；`reference/sdlpal/` 仅作只读规格参考，永不编译、永不进入构建或 CI 链路。
5. **非自包含与可复现执行**：本地引擎执行禁止 Godot `_sc_`/`._sc_` 自包含模式，确保多 worktree 间 `user://` 与着色器缓存严格隔离。

## 4. Cross-Cutting Concerns

- **三层防遗漏资产闭环**：通过实料准备全量审计（本地实料 100% 准备核验）、零版权静态消费账本（无版权 CI 账本校验与编译期封禁）与运行时脱敏消费探针（实机 E2E 必达门禁）防止原版资产遗漏或占位回流。详见 [docs/design/assets-and-pck.md](docs/design/assets-and-pck.md) 与 [ADR-0016](docs/adr/0016-three-layer-asset-closure-guardrails.md)。
- **双通道结构化日志**：机器协议输出（`ProtocolOutput` / `TextWriter`）与人类诊断日志（`ILogger<T>` + `[LoggerMessage]` + `Serilog` 组合根 + `GodotLogEventSink`）物理隔离，配合 `LogPathRedactor` 与 `PAL0015`/`CA2254`/`CA1848` 守住隐私与热路径零分配。详见 [ADR-0018](docs/adr/0018-structured-logging-architecture.md)。
- **多 worktree 并发护栏锁**：以 git worktree 为并发隔离单位，通过固定三层加锁序（worktree 引擎锁 → GPU 槽位池 / Reference Oracle 互斥锁 → 金图写锁）和进程级 `user://` 重定向实现安全并发。详见 [docs/testing.md](docs/testing.md) 与 [ADR-0014](docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)。
- **机械化防漂移护栏**：全仓工程元检查与护栏防拆除（`ProjectGuardrailChecker`）、仓库卫生与死链（`RepoHygieneChecker`）、测试影响映射（`affected-map.json`）、能力/资产账本（`make check-ledger`）及 Roslyn 编译期分析器（`Pal.Analyzers` + `BannedApiAnalyzers`）共同构成自动化真源门禁。详见 [ADR-0020](docs/adr/0020-roslyn-semantic-guardrails-and-project-meta-check.md)。
