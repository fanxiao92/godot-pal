# 开发、验证分层与本地并发指南

> **受众**：人类维护者 · **真源入口**：根目录 `Makefile`、`tools/Pal.Build`（完整命令与参数以 `make help` 及 `dotnet run --project tools/Pal.Build -- --help` 为准）。

所有本地验证、CI 门禁、外部资产打包与只读巡检统一经根目录 `Makefile` 执行，底层委托跨平台 `.NET 10` 前端 `tools/Pal.Build`。

## 1. 验证档位心智模型（T0–T3）

仓库将验证按**依赖复杂度、执行成本与证明范围**划分为四个档位；不同档位证明不同层次的事实，互不可替代。

| 档位 / 门禁 | 常用入口 | 运行依赖 | 证明什么 |
| --- | --- | --- | --- |
| **静态与架构护栏** | `make check-arch` / `make lint` | 纯 .NET | 依赖拓扑、仓库卫生（断链/私有路径/UID 配对）、`affected-map.json` 自检、能力/消费账本零漂移、Roslyn 分析器与资源 Lint |
| **T0 增量选测** | `make affected` | 按命中层 | 根据 `git diff`、`.csproj` 反向依赖闭包与 `tests/affected-map.json` 选择最小受影响测试集合 |
| **T1 纯 .NET 单元测试** | `make unit` / `make ci-dotnet` | 纯 .NET | `Pal.Core`、`Pal.BattleSolver`、`Pal.Extract`、`Pal.Build`、`Pal.Analyzers` 纯逻辑与 CLI 集成行为（含覆盖率与守卫） |
| **T2 无版权引擎测试** | `make ci-prepare` / `make ci-game`（或 `make game`） | 固定版 Godot headless | 基于 `SyntheticCampaignFixture` 走完 11 必选域离线导入与完整 GdUnit4 游戏测试套件，无需任何真实版权素材 |
| **T3 实机 GPU E2E** | `make e2e` | 本地 GPU + 外部只读双 `.pck` | 真实 98 柔情版资产渲染、YAML 端到端剧情/战斗/存读档闭环、层 C 运行时消费硬门禁（`consumed-assets.json`）及视觉基线比对 |

### 常见改动与推荐验证起点

- **纯文档改动**：`make check-arch`
- **纯 .NET 核心 / 工具 / `Makefile` 改动**：`make ci-dotnet`（影响运行时或资产管线时补跑 `make ci-prepare` 与 `make ci-game`）
- **Godot 客户端或游戏测试改动**：`make lint` + `make ci-prepare` + `make ci-game`；涉及渲染、演出、对话、存读档或 E2E 驱动时补跑 `make e2e`
- **提交前本地全量无版权回归**：`make full`（串行覆盖 `check-map` + `lint` + `unit` + `integration` + `game`）

## 2. 外部 `.pck` 准备与运行方式

生产客户端与 T3 实机 E2E 仅消费外部只读双包（`pal-assets.pck` + `pal-audio.pck`），不再依赖本地散文件缓存：

1. **生成外部双包**：设置 `PAL_RAW_DATA_DIR` 指向本地正版 98 柔情版原始归档目录，运行 `make assets-pack`（内部完成增量转换与层 A 全量闭环审计后原子写入 `.artifacts/asset-packs/`）。
2. **核验包状态与闭环**：运行 `make assets-status` 检查 GDPC 结构与原生清单签名；运行 `make assets-audit` 对外部双包执行纯 .NET 层 A 闭环核验。
3. **运行 T3 E2E**：只需目标目录存在合法双 `.pck`，**无需设置 `PAL_RAW_DATA_DIR`**。包目录按三层优先级发现（显式覆盖严格 fail-closed，绝不静默回退）：
   - CLI `--assets-pck-dir <dir>`
   - 环境变量 `PAL_ASSETS_PACK_DIR`
   - 默认路径：导出客户端为可执行文件同级目录；开发与测试环境为 `<worktree>/.artifacts/asset-packs`

### 纯 .NET 只读辅助工具

- **静态世界与脚本巡检**：`make inspect ARGS="..."` 零 Godot 锁、零落盘只读查询场景转移图、寻路/交互预检与全剧本语料（需 `--raw-dir` 或 `PAL_RAW_DATA_DIR`）。
- **离线战斗求解**：`make solve-battle ARGS="..."` 脱离客户端快速复现和求解战斗开局，完整契约见 [tools/Pal.BattleSolver.Cli/README.md](../tools/Pal.BattleSolver.Cli/README.md)。

## 3. 本地多 worktree 并发与护栏锁

本地引擎并行以 **git worktree** 为隔离单位（详细权衡见 [ADR-0014](adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)）：

- **单 worktree 串行、跨 worktree 并发**：`Pal.Build` 为每个 worktree 维护独立引擎锁，并在启动 Godot 子进程前将 `user://` 与着色器缓存重定向至 `<worktree>/.artifacts/pal/user-home/`，消除跨 worktree 的日志与存档串扰。
- **禁用自包含便携模式**：若 Godot 可执行文件同级存在 `_sc_` 或 `._sc_`，前门会立即 fail-closed 拒绝执行，避免绕过环境变量隔离。
- **三层固定加锁序**（防止死锁与硬件竞态）：
  1. `engine`：worktree 级排他锁（覆盖全部 Godot / GdUnit / Pack 入口）；
  2. `gpuSlot`（默认全局配额 `2`，可通过 `PAL_GPU_CONCURRENCY_LIMIT` 调整，仅限 `make e2e`）与 `referenceOracle`（全局独占，与全部 `gpuSlot` 双向严格互斥）；
  3. `goldenWrite`：全局独占写锁（仅限 `make e2e ARGS="--update-golden"`，常规只读比对不持锁）。

## 4. 验证结果核对与止损原则

- **三处一致**：验证通过需同时核对进程退出码、`run-summary.json` 与 TRX 的 `outcome`/`failed`/`RunInfo`。
- **异常立即止损**：遇崩溃、超时、中止或缺失结果应保留现场并定位根因，门内不自动重试、不设静默放宽或 quarantine。
- **不可互代**：Unit、headless `ci-game`、GPU 像素比对、战斗表现模式（`GameplayEligible=false`）与人工桌面观感各自证明不同维度，严禁互相替代。
