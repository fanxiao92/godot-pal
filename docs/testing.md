# 开发、验证分层与本地并发指南

> **受众**：人类维护者 · **真源入口**：根目录 `Makefile`、`tools/Pal.Build`（完整命令与参数以 `make help` 及 `dotnet run --project tools/Pal.Build -- --help` 为准）。

所有本地验证、CI 门禁、外部资产打包与只读巡检统一经根目录 `Makefile` 执行，底层委托跨平台 `.NET 10` 前端 `tools/Pal.Build`。

## 1. 验证分层心智模型

仓库将验证按**依赖复杂度、执行成本与证明范围**分为不同层次；不同层次证明不同维度的事实，互不可替代。

| 验证层级 / 门禁 | 常用入口 | 运行依赖 | 证明什么 |
| --- | --- | --- | --- |
| **静态与架构护栏** | `make check-arch` / `make lint` | 纯 .NET | 依赖拓扑、仓库卫生（断链/私有路径/UID 配对）、`affected-map.json` 自检、能力/消费账本零漂移、Roslyn 分析器与资源 Lint |
| **增量选测** | `make affected` | 按命中层 | 根据 `git diff`、`.csproj` 反向依赖闭包与 `tests/affected-map.json` 选择最小受影响测试集合 |
| **纯 .NET 单元测试** | `make unit` / `make ci-dotnet` | 纯 .NET | `Pal.Core`、`Pal.BattleSolver`、`Pal.Extract`、`Pal.Build`、`Pal.Analyzers` 纯逻辑与 CLI 集成行为（含覆盖率与守卫） |
| **无版权引擎测试** | `make ci-prepare` / `make ci-game`（或 `make game`） | 固定版 Godot headless | 基于 `SyntheticCampaignFixture` 走完 11 必选域离线导入与完整 GdUnit4 游戏测试套件，无需任何真实版权素材 |
| **本地实机 GPU E2E** | `make e2e` | 本地 GPU + 外部只读双 `.pck` | 真实 98 柔情版资产渲染、YAML 端到端剧情/战斗/存读档闭环、运行时消费探针硬门禁（`consumed-assets.json`）及视觉基线比对 |

### PR 快速预检与耗时

`make ci-preflight` 仅检查单元依赖边界、全仓卫生（含 LFS）和映射完整性。预检失败时现有必需 `dotnet` 明确报错，两个引擎 Job 不启动；通过后仍并行运行全部三项原有检查。`make report` 与 CI 摘要按 TRX 展示用例、类和模块慢测。参见[真实分组基线、阶段计时与故障复核方法](research/ci-timing-baseline.md)。

### Git LFS 资源检查

`make check-arch` 和 `make ci-dotnet` 共用仓库卫生检查。PNG、SVG 等游戏资源遵循 `.gitattributes` 的 LFS 规则。CI 仅下载 `src/`、`tests/`、`tools/` 下的构建输入，保留 `reference/` 下的指针。原版及派生资源、外部资产包和版权截图仍不得提交。

- `[hygiene:lfs-storage]` 表示存储检查未通过。无暂存改动时检查当前提交的 LFS 指针格式，有暂存改动时检查索引中的构建资源是否带有指针头。若误把图片内容直接暂存到 Git，确认已安装 Git LFS 后对相应文件执行 `git add --renormalize -- <文件路径>`。
- `[hygiene:lfs-checkout]` 表示构建目录仍有未还原的指针。运行 `git lfs pull --include="src/**,tests/**,tools/**"` 后重新检查。

### 常见改动与推荐验证起点

- **纯文档改动**：`make check-arch`
- **纯 .NET 核心 / 工具 / `Makefile` 改动**：`make ci-dotnet`（影响运行时或资产管线时补跑 `make ci-prepare` 与 `make ci-game`）
- **Godot 客户端或游戏测试改动**：`make lint` + `make ci-prepare` + `make ci-game`；涉及渲染、演出、对话、存读档或 E2E 驱动时补跑 `make e2e`
- **提交前本地全量无版权回归**：`make full`（L3，包含独立解决方案构建和专用资源 Lint）

### 先预览，再执行

```bash
make affected BASE=origin/main OUT=.artifacts/preview ARGS=--explain
make unit PROJECT=build FILTER=AffectedSelectionTests   # 也可只给方法名
make affected BASE=origin/main OUT=.artifacts/selected
make report FROM=.artifacts/selected FORMAT=summary
```

每次指定新的 `OUT`，或省略它让工具自动分配。`ARGS=--json` 输出本机 `PAL_SUMMARY_JSON=` 定位行。已有 `run-summary.json`、`raw` 或 `trx` 的目录拒绝复用；不要把原始日志、私密路径或实料贴进 PR。预览和执行各自读取当前 Git 差异、未跟踪文件及映射，不读上一次的通过声明。

| 入口 | 实际职责 |
| --- | --- |
| `make affected` | L0 检查单元边界、全仓卫生（含 LFS、断链）及映射。空差异和纯文档止于此。按现有映射，L1 执行选中的 .NET、Prepare 或 Smoke；L2 含其他 Game 类别或整个 Game。涉及引擎先做资源 Lint。等级描述本次范围，不代表已准入减测。 |
| `make full` / `make affected ARGS=--all` | L3：L0、能力及资产账本零漂移、独立 `GodotPal.sln` 构建、资源 Lint、五个单元项目（含分析器和 Pal.Build）、Extract / Solver 集成、Prepare 和全量无版权 Game。`test all` 仍是 `test full` 别名。 |
| `make check-arch` | L0、账本、分析器测试（核对 TRX）、解决方案构建；不代替带 `Lint.targets` 和 PAL0007 的专用重建。 |
| `make ci-preflight` | 独立执行 L0 三项预检并记录计划和实跑证据，不运行账本或测试；不向后续 Job 传递本地通过声明。 |
| `make ci-dotnet` | 在自己的检出中独立做 L0、账本、五个单元项目带覆盖率、两个纯 .NET 集成项目；其中包括资源 Lint 契约测试，不代替实际 Lint 重建。 |
| `make ci-prepare` / `make ci-game` | 各自做专用资源 Lint，再分别执行受锁 Prepare / Game；三项 CI 均生成 JUnit 与 Markdown。独立 Job 各自取证，不共享本地结果。 |
| `make unit` / `make integration` / `make game` | `PROJECT`（前两项）、`CATEGORY`（Game）、`FILTER` 用于最小复现，不能代表全量。`make e2e`、`make ui-qa` 仍是本机独立验收。 |

`run-summary.json` 保留原计数、步骤和相对 TRX 路径，增加 `exitCode` 以及 `verification`：`runId`、`testedCommit` 和版本化 `plan` 与实跑结果同卷。`plan` 记录基准、变更及命中理由、当前映射规则标识（`modules`）、等级、选项、必跑项、豁免理由、升级原因与独立验收。固定入口的 `partial` 只承诺本项职责，未跑其他 Job 不等于计划豁免。`executed` 逐项列状态、耗时、异常类型及适用的子进程退出码、TRX 路径和摘要指纹、逐例结果（省去原始参数，保留可用的 TRX 标识）；`unverified` 列出未完整验证的必跑项。`make report` 展示原受测提交而不是当前 HEAD；通过或过滤复现的 TRX 遗失、变更，或与退出码、逐例结果、总数和未验证项矛盾时拒绝输出通过结论。

排障时先看顶层 `exitCode`（Pal.Build 的退出码，不是外层 `make` 的退出码），再核对 `verification.executed` 的最后一项。独立构建、资源 Lint 与测试保留原始退出码；复合检查的 `processes` 分列 Git、MSBuild、两次账本导出和冷缓存导入的阶段与退出码。`git diff --cached --quiet` 的 1 表示检查暂存区；`git grep` 的 1 表示未命中，0 表示发现 LFS 违规，此时原始 0 只记在 `processes`，失败项给出卫生检查编号。进程内检查无需子进程码；空值不代表退出 0。失败时看 `failedPhase` 和原始 `exitCode`。同一命令内冷缓存导入不重复同配置 Lint，独立导入仍先做 Lint。CI 摘要发布失败同样非零退出，保留已执行的结果和 TRX，可写的摘要通道显示失败。

直接运行 Pal.Build 的 `test unit`、`test integration`、`test game` 时，顶层 `passed` 仍表示本次命令成功。`testScope` 记录项目、类别和是否过滤；指定 `--filter` 或 Game 类别时，`report` 显示 `FILTERED`，不表示全量通过。Pal.Build 的命令日志遮蔽 `--filter` 参数，摘要只存其 SHA-256 指纹。回放带 `testScope` 的成功摘要时，逐份核对所列 TRX 的会话结论、运行错误、计数和逐例结果；这不能证明 TRX 未被替换。没有 `testScope` 或 `verification` 的旧摘要仅按原格式展示，不能据此证明过滤范围或会话完整性。与此不同，`test affected` 由 `verification.plan.options` 记录生效的过滤，诊断子集仍列在 `unverified` 中。`make unit` 和部分 `make integration` 目标直调 `dotnet test`，不生成 Pal.Build 摘要。

`preview` 只生成计划，`no-tests` 表示已完成预检且无需测试，`filtered` 表示只跑了诊断子集（`make affected FILTER=...` 不缩小 L3）。三者成功退出均不是全套测试通过。`passed` 仅覆盖所列范围。`error` / `failed` 保留现场，检查失败阶段和未验证项；先核对退出码及下文证据再下结论。设计取舍见 [ADR-0019](adr/0019-verification-plan-and-execution.md)。

## 2. 外部 `.pck` 准备与运行方式

生产客户端与本地实机 GPU E2E 仅消费外部只读双包（`pal-assets.pck` + `pal-audio.pck`），不再依赖本地散文件缓存：

1. **生成外部双包**：设置 `PAL_RAW_DATA_DIR` 指向本地正版 98 柔情版原始归档目录，运行 `make assets-pack`（内部完成增量转换与实料准备全量闭环审计后原子写入 `.artifacts/asset-packs/`）。
2. **核验包状态与闭环**：运行 `make assets-status` 检查 GDPC 结构与原生清单签名；运行 `make assets-audit` 对外部双包执行纯 .NET 实料准备闭环核验。
3. **运行实机 GPU E2E**：只需目标目录存在合法双 `.pck`，**无需设置 `PAL_RAW_DATA_DIR`**。包目录按三层优先级发现（显式覆盖严格 fail-closed，绝不静默回退）：
   - CLI `--assets-pck-dir <dir>`
   - 环境变量 `PAL_ASSETS_PACK_DIR`
   - 默认路径：导出客户端为可执行文件同级目录；开发与测试环境为 `<worktree>/.artifacts/asset-packs`

### UI QA

本机专用。通过 `Pal.Build test ui-qa` 复用 GPU 锁、外部双包、分阶段预算、`FramePostDraw` 与资源消费检查；不进无版权 CI。使用独立存档命名空间，从新游戏正常输入到达各状态。标题和系统槽位只移动光标；物品、商店与装备会走客栈任务和购买流程。测试代码、状态编号和布局合同在 `tests/Pal.Game.Tests/E2E/UiQa{Plan,Audit}.cs`，不是对原版游戏流程的扩展。

```bash
make ui-qa ASSETS_PCK_DIR="<双包目录>"                       # 首次采集全部面板
make ui-qa PANEL=status ARGS="--reject-status <本地错图.png>"  # 已配置双包时；错图漏检即失败
make ui-qa-report FROM=.artifacts/ui-qa/<运行目录名>          # 离线重建，不重新判图或读取新的批准
make ui-qa PANEL=shop ARGS="--strict"                         # 已登记基准后的日常增量检查
```

`OUT` 可指定 `.artifacts/ui-qa/` 下**不存在**的子目录，默认生成独立运行目录。面板改动先选相应 `PANEL`，共用字库、调色板、菜单输入或资源装载变动跑 `all`。单面板的统计只代表该范围。首批 43 个逻辑状态不是 43 张互不相同的图片：例如取消购买后应回到相同的商品画面；存档和读档意图分别校验。

| PANEL | 覆盖 |
|---|---|
| `title` / `menu` | 标题两项和五个空进度槽；游戏内五个入口及金钱框 |
| `status` / `equip` | 姓名、头像、属性、原始装备槽及项目扩展的右上角金钱；空背包、购入装备预览、角色选择与五维 |
| `items` / `magic` | 空物品网格、剧情道具及其预览；单人仙术网格和真气栏 |
| `system` / `slots` | 九项系统设置；存档、读档各五个光标位置 |
| `shop` | 首行、确认否/是、取消返回、切换商品预览 |

**核验顺序**：先看退出码、`run-summary.json` 和 TRX，遵守下文止损规则。再查看 `index.html`、`contact-sheet.png`、`coverage.json` 和 `issues.json`。`e2e.uiQa.status` 才是 UI 结论，外层 `passed` 仅表示当前命令满足采集条件。未到达 `uncovered`、布局或差异异常 `failed` 阻断；没有批准 `pending` 不算通过，`--strict` 时也阻断。仅有匹配的人工批准且检查无误才是 `passed`。中断时保留原始产物；`ui-observations.json` 在驱动输入前登记范围，每次截图后落盘。

**人工确认**：逐项在本机打开原尺寸截图，对照参考布局，检查遮挡、文字与数字、图标、选择高亮和光标。确认正确后，按报告中该项的折叠说明，把 `screenshots/ui-qa/<Id>.png` 手动复制到 `.artifacts/goldens/ui-qa/`，同时手动新建同名 `<Id>.approved.json`。记录字段为 `Version: 1`、`Id`、`Language: zh-Hans`、`ContentIdentity`、`Sha256`，取自该次采集。仅放 PNG 不构成批准；不要自动复制或覆盖已有基准。复核后用新的 `--strict` 采集验证。高亮按真实闪烁周期的第一个色阶截图，每通道容差 2/255，整帧或任一关键区域差异大于 1% 即失败，基准副本与洋红差异图在 `review/`。此入口不支持 `--update-golden`。

**本地视觉接口**：`local-review.json` v1 给出相对路径、截图哈希、目标状态与诊断，供未来本机模型读取；当前不启动模型、不联网、不采纳为批准依据。真实图片、双包、探针、报告及本机路径只留在忽略目录，不入库、不上传。

### 纯 .NET 只读辅助工具

- **静态世界与脚本巡检**：`make inspect ARGS="..."` 零 Godot 锁、零落盘只读查询场景转移图、寻路/交互预检与全剧本语料（需 `--raw-dir` 或 `PAL_RAW_DATA_DIR`）。
- **离线战斗求解**：`make solve-battle ARGS="..."` 脱离客户端快速复现和求解战斗开局，完整契约见 [tools/Pal.BattleSolver.Cli/README.md](../tools/Pal.BattleSolver.Cli/README.md)。

## 3. 本地多 worktree 并发与护栏锁

本地引擎并行以 **git worktree** 为隔离单位（详细权衡见 [ADR-0014](adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)）：

- **单 worktree 串行、跨 worktree 并发**：`Pal.Build` 为每个 worktree 维护独立引擎锁，并在启动 Godot 子进程前将 `user://` 与着色器缓存重定向至 `<worktree>/.artifacts/pal/user-home/`，消除跨 worktree 的日志与存档串扰。
- **Prepare 宿主内串行**：父锁允许子进程重入，不能互斥同一宿主中的兄弟任务。共享 `src/Pal.Game` 的测试类（含直接运行 Editor 和 Pack）须加入同一 `SharedGameProject` xUnit 集合，从构造到 `Dispose` 串行执行。代价是这些类的耗时累加，不限制其他集合或其他 worktree。
- **禁用自包含便携模式**：若 Godot 可执行文件同级存在 `_sc_` 或 `._sc_`，前门会立即 fail-closed 拒绝执行，避免绕过环境变量隔离。
- **三层固定加锁序**（防止死锁与硬件竞态）：
  1. `engine`：worktree 级排他锁（覆盖全部 Godot / GdUnit / Pack 入口）；
  2. `gpuSlot`（默认全局配额 `2`，可通过 `PAL_GPU_CONCURRENCY_LIMIT` 调整，包括 `make e2e` 和 `make ui-qa`）与 `referenceOracle`（全局独占，与全部 `gpuSlot` 双向严格互斥）；
  3. `goldenWrite`：全局独占写锁（仅限 `make e2e ARGS="--update-golden"`，常规只读比对不持锁）。

## 4. 验证结果核对与止损原则

- **三处一致**：验证通过需同时核对进程退出码、`run-summary.json` 与 TRX 的 `outcome`/`failed`/`RunInfo`。
- **异常立即止损**：遇崩溃、超时、中止或缺失结果应保留现场并定位根因，门内不自动重试、不设静默放宽或 quarantine。
- **不可互代**：Unit、headless `ci-game`、GPU 像素比对、战斗表现模式（`GameplayEligible=false`）与人工桌面观感各自证明不同维度，严禁互相替代。
