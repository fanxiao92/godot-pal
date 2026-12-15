# 文档与验证导航

本页承接当前仓库的精简工程导航：验证矩阵、M13 范围与后续计划，以及活跃 Skill 与代码真源入口。实时接口、命令白名单与能力覆盖以代码和 `make help` / `dotnet run --project tools/Pal.Cli -- --help` 为准。

## 1. 验证矩阵

所有本地验证、CI 门禁、资源准备、打包与报告均经仓库根目录 `Makefile`（底层委托 .NET 10 跨平台 CLI `tools/Pal.Cli`）执行。

| 档位 / 层 | 入口命令 | 依赖 | 证明范围 |
|---|---|---|---|
| **编译期资源 Lint** | `make lint` | 纯 .NET | 强制挂载 `tools/Pal.Cli/Lint.targets` 与 `Pal.Analyzers` 重建 `Pal.Game` + `Pal.Game.Tests`（不启动 Godot 引擎） |
| **架构与护栏** | `make check-arch` | 纯 .NET | Unit 边界、仓库卫生（含断链与 `.cs.uid` 配对）、`affected-map.json` 自检、实时能力账本零漂移、编译器护栏（`Pal.Analyzers`） |
| **T0 增量选测** | `make affected`（可加 `ARGS="--explain"`） | 按命中层 | 依据 `tests/affected-map.json` 与 `.csproj` 反向依赖闭包选测 |
| **T1 单元测试** | `make unit`（可选 `PROJECT=core\|analyzers\|extract\|solver\|cli`、`FILTER=...`） | 纯 .NET | 直接调用 `dotnet test --settings tests/unit.runsettings` 运行纯 .NET 单元测试与 `Pal.Cli.Tests` |
| **T1 / T2 `dotnet`** | `make ci-dotnet` | 纯 .NET | 边界/卫生/映射/账本/资源 Lint 守卫 + Core/Analyzers/Extract/BattleSolver/Cli Unit（含覆盖率）与 Extract/BattleSolver CLI Integration |
| **T1 / T2 `prepare`** | `make ci-prepare`（或 `make integration PROJECT=prepare`） | 固定版 Godot headless | `tests/Pal.Prepare.Tests` 离线资源准备与 Godot 原生导入 |
| **T1 / T2 `game`** | `make ci-game`（或 `make game`） | 固定版 Godot headless + GdUnit4 | 单会话覆盖全量非 `RealAssets`/非 `E2E` 的 `Pal.Game.Tests`，保持 `1200s` / `blame-hang 2m` 上限 |
| **T3 GPU E2E** | `make e2e`（`SCENARIO=<name>`、`PHASE=<idx>`） | 本地 GPU + 外部只读双 `.pck`（`--assets-pck-dir` / `PAL_ASSETS_PACK_DIR` / `.artifacts/asset-packs`，**无需 `PAL_RAW_DATA_DIR`**） | 真实原版资源渲染、YAML 端到端闭环（默认 canonical 5 场景，以 `TestOrchestrator.cs` 为准）、层 C `all` 运行时消费硬门禁（`consumed-assets.json`）或 DEBUG/E2E 战斗表现模式；完整循环见 [`e2e-verify`](../.agents/skills/e2e-verify/SKILL.md) |
| **外部资产打包与状态** | `make assets-pack` / `make assets-status` | `pack` 需本地原始 MKF（`PAL_RAW_DATA_DIR`）；`status` 仅需目标 `.pck` 目录 | `pack` 内部增量暂存 → 强制层 A 闭环审计 → 输出外部双 `.pck`（默认 `.artifacts/asset-packs/`）；`status` 校验 GDPC 结构、原生清单与签名 |
| **离线原生资产准备** | `make assets-prepare` | 本地原始 MKF（`PAL_RAW_DATA_DIR`）+ 固定版 Godot headless | 12 域离线原生资产增量提取、导入与同步（含层 A 实料审计），或通过 `--domain <name>` 运行单域安全准备 |
| **层 A 实料审计** | `make assets-audit`（可选 `ASSETS_PCK_DIR=<dir>`） | 本地原始 MKF（`PAL_RAW_DATA_DIR`）+ 外部双 `.pck` | 纯 .NET GDPC 直读核对 98 柔情版 15 个 MKF 归档注册、固定归档逐块 `Audited`/`Exempt` 与索引池 100% 准备闭环（仅 `assets-pack`/`assets-prepare`/`assets-audit` 需要 `PAL_RAW_DATA_DIR`） |
| **Win64 离线打包** | `make package-win64`（可选 `VERSION=<ver>`、`PREPARE_ASSETS=1`） | 固定版 Godot + Export Templates | 构建、校验并执行 3 项 headless 冒烟测试的 Windows x64 离线打包流水线 |
| **纯 .NET 静态查询** | `make inspect ARGS="..."`（`--scene-graph` / `--walk-check --interact` / `--corpus-audit`） | 本地原始 MKF（`--raw-dir` 或 `PAL_RAW_DATA_DIR`） | 零 Godot 锁、零落盘只读查询场景转移图、复用 `Pal.Core` `StaticSceneRules` 预检寻路与 `FindSearchTarget` 13 点射线、扫描全剧本 `setParty`/`setStateRange`/法术绑定语料 |

**改动 → 必跑层速查**：
- 纯文档 / Skill：`make check-arch`（若改动 CLI/导出器，补跑 `make ci-dotnet`）。
- `src/Pal.Core/**`、`src/Pal.BattleSolver/**`、`tools/**`、`Makefile`：`make ci-dotnet` + 受影响下游（涉及运行时/准备时补跑 `make ci-prepare` / `make ci-game`）。
- `src/Pal.Game/**` 或 `tests/Pal.Game.Tests/**`：`make ci-prepare` + `make ci-game`；影响渲染、演出、对话、存读档或 E2E 驱动时按 [`e2e-verify`](../.agents/skills/e2e-verify/SKILL.md) 跑 T3 GPU。

**硬底线**：
- 本地 Godot / GdUnit / Pack 按 git worktree 隔离并发（单 worktree 严格串行，GPU 槽位配额默认 `2`，金图刷新/Reference Oracle 全局互斥，详见 [ADR-0014](adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)）；常规跨 worktree 执行直接依赖 `Pal.Cli` 分级护栏锁，仅在锁超时或卡死排障时检查未知 Godot 进程（严格仅采集 PID/Name 并暂停确认）。
- 测试结果同时核对进程退出码、`run-summary.json` 与 TRX `outcome`/`failed`/`RunInfo`；崩溃、中止、超时或缺失结果立即保全停止，门内不自动重试、不设 quarantine。
- Unit、headless `ci-game`、GPU 像素比对与人工 `L4` 观感互不替代；真实原始/派生资源、导出战斗数据与版权截图永不提交或上传。

## 2. M13 范围与后续计划

- **已集成范围**：M12 / C1 真实主链场景（如余杭镇至离港阶段 `S0–S2` / `S3–S5`、跨 process `menu_save`/`menu_load`、真实商店与换装）及 `#422` 战斗逻辑与表现分离、离线求解器（`Pal.BattleSolver` / `make solve-battle`）与 DEBUG/E2E 战斗表现模式（`#431`）已纳入当前主线。
- **待推进范围**：
  - C2–C8 后续真实剧情章节的完整端到端流程仍待后续推进，需经真实玩家操作（探索、对白、购买、换装、合法练级与求解器真实菜单战斗）逐章验证。
  - `#431` 战斗表现模式仅用于独立验证后期法术、合体技、Boss 与战场画面，报告标注“表现验证，未走真实流程”（`GameplayEligible=false`），**不可替代真实流程通关或人工 `L4` 观感确认**。
  - 暂停中的本地 M13 未提交工作树保持隔离，不在常规验收任务中读用或修改。

## 3. 活跃文档、Skill 与代码真源导航

- [AGENTS.md](../AGENTS.md) — 仓库核心工程硬约束。
- [CODING_STANDARDS.md](../CODING_STANDARDS.md) — `/code-review` Standards 轴的判断性审查规则（确定性规则见 `Pal.Analyzers` 与 `tools/Pal.Cli/Arch/RepoHygieneChecker.cs`）。
- [`.agents/skills/e2e-verify/SKILL.md`](../.agents/skills/e2e-verify/SKILL.md) — T3 GPU E2E 收敛循环与战斗表现模式入口：
  - [战斗与表现参考](../.agents/skills/e2e-verify/references/battle.md)
  - [场景探索参考](../.agents/skills/e2e-verify/references/exploration.md)
- [`.agents/skills/change-verify/SKILL.md`](../.agents/skills/change-verify/SKILL.md) — T0/T1/T2 选层与 T3 委托入口。
- [tools/Pal.SolveBattle/README.md](../tools/Pal.SolveBattle/README.md) — 离线战斗求解器 CLI、近失报告、显式换装计划与批量清单契约。
- [ADR-0014](adr/0014-multi-worktree-godot-concurrency-and-external-pck.md) — 多 git worktree 并行运行本地 Godot、独立只读 `.pck` 挂载与分级护栏锁。
- [ADR-0015](adr/0015-route-c-layered-ui-and-four-class-bitmap-font.md) — 路线 C 分层混合 UI 渲染、共享 256×1 LUT 与点阵字库严格 fail-closed。
- [ADR-0016](adr/0016-three-layer-asset-closure-guardrails.md) — 三层防遗漏资产闭环护栏架构（层 A 实料审计 `make assets-audit`、层 B 零版权消费账本、层 C 运行时探针）。
- [ADR-0017](adr/0017-canonical-external-pck-single-source-of-truth.md) — 外部 `.pck` 单一真相源（`res://Assets/Pal`）、生产零回退与无版权最小合成测试替身（`SyntheticCampaignFixture`）架构及核心领域术语。
- [ADR-0018](adr/0018-structured-logging-architecture.md) — 统一结构化日志架构（`ProtocolOutput`/`TextWriter` 与 `ILogger<T>` 双通道解耦、`GodotLogEventSink`、`LogPathRedactor` 与 `PAL0015`/`CA2254`/`CA1848` 编译期护栏）。
- **实时能力账本与资产消费账本**：静态 `docs/generated/capabilities-ledger.md` 与 `docs/generated/asset-consumption-ledger.md` 保持缺席，分别由 `tools/Pal.Extract/CapabilityLedgerExporter.cs` 与 `AssetConsumptionRegistry.cs` 从代码真源实时导出；运行 `make check-ledger` 一次性校验零漂移与双向对齐（`ARGS="--update"` 仅在显式需要落盘时使用）。
