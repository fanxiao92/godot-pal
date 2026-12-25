# CI 耗时基线与复核（#738）

## 预检和失败定位

所有 PR 先执行 `preflight`。本地在同一提交用 `make ci-preflight` 复核依赖边界、全仓文档/卫生（含 LFS）和 affected-map 完整性。看 Actions 步骤或摘要中首个 `[boundary:…]`、`[hygiene:…]` 或映射诊断，本地核对 `run-summary.json` 的 `status` / `errorMsg`；预检不启动测试，零 TRX 正常。检出、SDK、编译失败则看对应 Actions 步骤，不能当预检通过。

- 失败时 `prepare`、`game` 不调度。GitHub 可能把 skipped 当作满足保护，故现有必需 `dotnet` 在上游非成功时只执行拒绝步骤，退出 1，不检出、不构建、不测。不要把它改为仅依赖默认的成功条件。
- 成功后三个原有必需 Job 只依赖 `preflight`，仍可并行。独立 Runner 不共享通过声明，`ci dotnet` 保留原检查，`prepare` / `game` 仍安装、导入固定 Godot，执行完整无版权范围。新增的 `Build Pal.Build` 步骤拆出每个 Runner 的工具编译，`--no-build` 只作用于启动该工具，不跳过其内部编译或测试。没有减测或更改分支保护。
- 本地反例：`make unit PROJECT=build FILTER=CiPreflight_ReportsForbiddenDependencyBeforeAnyTestOrBuild` 在临时目录构造禁止的项目引用，核对 CLI 退出 1、`[boundary:project-reference]`、无 TRX 和无后续构建或测试进程。`make unit PROJECT=build FILTER=CiWorkflowContractTests` 核对工作流依赖及必需检查的拒绝路径，不在真实分支制造错误。
- **新工作流待真实 PR 验收**：在获准的 Draft 单独引入断链或禁止的项目引用，记录运行 ID、提交、首个诊断、`dotnet` 失败及后续步骤 skipped、另两项无 Runner；再用修复提交核对三个 Job 的时间区间、退出码、摘要、TRX / RunInfo 和完整范围。两次均记录下述 `l0`、`gap`；取消或异常不算成功，保留现场，不自动重试。静态契约、本地预检都不是远端证据。

## 真实历史样本

UTC **2026-12-08 至 2026-12-23**，目的抽样：下列 5 个已合并 PR 在该窗口的 `ci.yml` / `pull_request` 运行，按实际差异分组，不按标题。#441 只改 Skill 的 Markdown；#645 是战斗表现及对应测试，#702 是 Extract 尾槽及单测；#688 改打包、构建和 CI，#724 改工作流、LFS 和卫生检查。共 19 个 run、20 个 attempt，按触发次数统计，不按 PR 或 SHA 平均（例如 #688 同一提交的 51125059727 取消、51125255319 成功，两次均计成本）。仅首轮成功计算墙钟分位，升序第 `ceil(p × n)` 个。样本小，#441 仍是旧 PowerShell 四段 Game，其余为 .NET；不能由此宣称达标或推断改造收益。

| 分组 | 首轮成功 | 失败 | 取消 | 重跑（另列） | P50 / P90 秒 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 普通业务 | 2 | 0 | 0 | 0 | 956 / 1036 |
| 纯文档 | 1 | 0 | 0 | 0 | 831 / 831 |
| 高风险 | 3 | 5 | 8 | 1 | 1045 / 1051 |

下表单位秒（末列分钟）。排队 = 触发至首个 Job 启动，墙钟 = 触发至最后一个必需检查结束；环境 = 各 Job 的 Set up job、Checkout、SDK、Godot 安装与预热之和。执行列是所有 `Run … ci …` 步骤累计，内含编译与检查；测试进程取 `run-summary.json` 测试步骤累计（含隐式构建、收尾），TRX 会话取 `Times.finish − start` 之和。列有嵌套和并行，**不可相加**。历史无独立预检与编译计时，L0 差值、纯编译耗时均不可追补，不记作零。

| PR | run / attempt 1 | 排队 | 墙钟 | 环境 | 执行 | 测试进程 | TRX 会话 | Runner 分钟 |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| #645 | 50743500100 | 2 | 956 | 146 | 1254 | 1180.48 | 1115.09 | 23.57 |
| #702 | 51259658791 | 2 | 1036 | 168 | 1369 | 1287.59 | 1214.91 | 25.83 |
| #441 | 48011305463 | 3 | 831 | 140 | 1371 | 1166.05 | 1112.89 | 25.45 |
| #688 | 51125255319 | 20 | 1004 | 156 | 1227 | 1163.12 | 1099.96 | 23.27 |
| #724 | 51356344201 | 3 | 1045 | 156 | 1297 | 1230.08 | 1164.50 | 24.52 |
| #724 | [51392265054](https://github.com/fanxiao92/godot-pal/actions/runs/51392265054) | 3 | 1051 | 159 | 1368 | 1286.36 | 1219.93 | 25.75 |

**非首轮成功样本与成本**：Runner 分钟按实际启动 Job 的 `completed_at − started_at` 累计除以 60，不是账单。上表前三个 PR 无其他运行。#724 另取消 51376967036，合计 5187 秒 / **86.45 分钟**。#688 明细如下，首轮累计 13018 秒，另加局部重跑 1076 秒，共 **234.90 分钟**。

- 失败：51096124855、51107075599、51112595463、51121192242、51235359082。
- 取消：51104076924、51106617644、51116480430、51119058408、51125059727、51233210894、51234197289。
- 51235359082 第 2 次尝试成功，从该次启动至结论 1080 秒。API 重列了早于该次启动的 `dotnet`、`prepare`；只计新执行的 `game`，不能按新 Job ID 再加旧耗时。

## 可重复采集

用 `gh run list -w ci.yml -e pull_request --created '2026-12-08..2026-12-23' --limit 500 --json databaseId,attempt,createdAt,conclusion,headSha,headBranch` 列出窗口内运行，以 `gh pr view <编号> --json files,headRefName` 核对 PR 差异和分支，再核对 run 提交。列表的 `conclusion` 是最后一次尝试的结果；对每个已结束的 attempt 单独执行（Bash、`gh`，无需下载日志）：

```bash
id=51392265054; attempt=1
api="repos/fanxiao92/godot-pal/actions/runs/$id/attempts/$attempt"
start=$(gh api "$api" --jq 'if .run_attempt == 1 then .created_at else .run_started_at end | fromdateiso8601') &&
gh api "$api/jobs?per_page=100" --jq "${start} as \$start | "'
  def sec: (.completed_at|fromdateiso8601) - (.started_at|fromdateiso8601);
  def finish: (.completed_at|fromdateiso8601) - $start;
  def one($name): [ .[] | select(.name == $name) ] |
    if length == 1 then .[0] | {elapsedSec:finish, runnerSec:sec} else null end;
  [.jobs[] | select(.conclusion != "skipped")] as $all |
  (.total_count == (.jobs|length) and all($all[]; .started_at and .completed_at and sec >= 0)) as $complete |
  [$all[] | select(.started_at and .completed_at and sec >= 0)
    | select((.started_at|fromdateiso8601) >= $start)] as $jobs |
  [$jobs[] | select(.name=="dotnet" or .name=="prepare" or .name=="game")] as $required |
  ($jobs | one("preflight").elapsedSec) as $l0 |
  {queue: (if $complete and $jobs!=[] then ([$jobs[].started_at|fromdateiso8601]|min)-$start else null end),
   wall: (if ($required|length)==3 and ([$required[].name]|unique|length)==3 then ([$required[]|finish]|max) else null end),
   shadow: ($jobs | one("PR shadow report (not a gate)")), gate: ($jobs | one("ci-gate")),
   runnerMinutes: (if $complete and $jobs!=[] then ([$jobs[]|sec]|add)/60 else null end),
   l0: $l0, gap: (if $l0 then $l0-60 else null end),
   jobs: [$jobs[] | {name,conclusion,seconds:sec,steps:[.steps[] |
     select(.started_at and .completed_at and .conclusion!="skipped") | [.name,sec]]}]}'
```

仅计本次实际启动的 Job。无可计 Job、分页不全或非跳过 Job 缺起止时间、时长为负时，`runnerMinutes` 为 `null`，不当成零或把可见部分当总数。`wall` 要求三项必需检查各一次，取最晚结束；`shadow` 和 `gate` 分列自触发至完成的 `elapsedSec` 和各自占用的 `runnerSec`。`runnerMinutes` 已包含二者及预检，不再叠加。若必需检查或显示名变更，先按当时的实际配置调整筛选。必需项未执行或部分重跑不能混入首轮全绿分位数。`l0` 取触发至预检 Job 结束（含排队和环境），`gap` 为相对 60 秒的有符号差，正数表示超出；缺失时为 `null`。本次本地 `ci preflight` 命令为 12.31 秒，未含 Runner 排队、检出、SDK 或工具编译，不能据此填报远端 `gap`。观察并行任务的后续排队还可用各 `started_at` 减预检 `completed_at`。

按 `jobs[].steps` 分开记环境、`Build Pal.Build`、`Run Pal.Build ci preflight` 和各 CI 执行步骤。对同一 attempt 的三个测试分项产物（新版另核对预检），核对摘要和 TRX 后，仅累计 `run-summary.json` 中 `steps` 带 `total` 的测试进程 `durationSec`，另列 `Build: resource lint`，避免重复计入 `dotnet test` 隐式构建。上表按行对应的三个 Job 合计用例数为 4840、5107、4700、5014、5139、5147（含跳过），仅用于核对所取样本。

## 改造后验收记录（#745）

**本地 .NET 验证，不计入 CI 样本**：#737 集成工作树分别通过 `make unit PROJECT=…` 和 `make integration PROJECT=…` 执行七个项目。各命令退出 0、TRX `Completed`，无失败、超时或中止。按每个项目最近一次完整运行统计，单测 Core 2462、Analyzers 63、Extract 680、BattleSolver 58、Build 515 条均通过；集成 BattleSolver 27 条通过，Extract 333 条通过、2 条 `NotExecuted`（大小写冲突文件无法共存）。七个项目合计 4138 条通过、2 条跳过，非同一批次。Build 最新一次完整运行 5 分 57 秒，515 个 `testId` 和 515 个 `executionId` 各自唯一，定义与结果逐对一致，无 `RunInfo`。本地回放真实 Extract 程序集和已存 TRX，335 行一一对应，只有两条条件 Fact 符合[平台例外](../ci-gate.md)；它们不计通过，不能据此预先批准其他批次。

Core、Analyzers、Extract、BattleSolver 的六份 TRX 共 3625 行（包含上述两条跳过）。本地核对各自程序集静态声明与 TRX 的类型、方法、适配器 ID，未发现未解析、缺失、多余或重复行。Build 另用自身真实程序集和固定输入核对适配器编码。临时 Git 仓库覆盖分叉、复制、重命名、删除及索引与工作区并集；合成收据和 TRX 覆盖失败回放、错行、跨 attempt、跨项目复用会话、缺件、篡改与参数行换序。同一合成 PR 的 `ci:full` 移除、重开、转非草稿、同步及重新加标均保留完整计划；同头同计划的旧 run 收据被拒绝。另用本地 `jq` 核对采集公式的完整、空、缺开始或结束、分页缺项、负耗时及跳过样例，未访问 API。以上不是同一次 CI 批次，不证明真实 Godot、Actions 终态或主干恢复许可。

**本地无版权 headless 定向验证，不计入 CI 样本**：Windows、Godot 4.7.2 Mono、GdUnit4 适配器 3.2.0，工作树基于 `b861e743`，含未提交改动。5 次 `make game` 都启用 `--blame-hang`，退出 0、TRX `Completed`、无失败或跳过。每次均有 1 条 Blame 正常结束通知，计数器 `warning=0`；没有使用真实资源。按源码先选方法，再对照独立的程序集声明和各轮 TRX，不按显示名、结果排序或总数配对。

- `SETS=Battle` 的 3 个方法命中 7 行，分别加 `CATEGORY=Battle` 和 `CATEGORY=Prepare` 后为 4 行和 3 行。按类、方法、槽位和原始定义摘要对照，两个子集无交集、并集与首轮一致。
- `SETS="Menu Mobile"` 的过滤条件包含一个集合外的方法。Menu 实跑 3 行、Mobile 2 行，共享 1 行，实际 4 行且没有集合外执行。以上 4 次共覆盖 11 个不同项目行，其中 8 个参数行。4 份摘要、清单和 TRX 的指纹均一致，均为 `filtered`，差异原因只有 `no-reference`，不构成完整集合匹配。
- 另一次用临时夹具核对单属性无参、单属性带参和双属性 4 行。无参和单属性带参均只输出裸方法名；双属性按声明给出 `:0`、`:1`，即使 TRX 定义顺序相反也不改编号。该次 `testScope.filtered=true`，不计入项目用例。夹具移出后重新构建，正常 Game 测试程序集在 85 个公开套件中读出 1133 个不同声明键，其中 768 个参数行、单属性带参 0 个、未解析 0 个。**这是声明数，不是全套通过数。**
- 前三次 Battle 范围及临时夹具的真实 TRX 另经本地 .NET 夹具回放，核对了脱敏前后指纹、双 ID、方法名摘要和 [Blame 通知关联](../ci-gate.md)。这不是 Actions 上传或真实合并门禁验收。

- **干净提交无版权 Game 完整参照与逐集合对照（`28fae069`，#741）**：在同一干净提交 `28fae069f69d3185b9740a3e5736c49746edba0a` 经 `Makefile` 串行运行无版权 headless 套件（本地独立目录 `.artifacts/737-game-clean-v2/`）：
  - `full`（`--export-manifest`）：`passed`（退出 `0`，`issues: []`），1133/1133 通过（85 个公开套件，含 768 条参数化行），耗时 `1127.46s`。
  - `SETS=Smoke`（`COMPARE_FULL=.../full`）：`passed`（退出 `0`，`issues: []`），`Smoke` `matched`（92/92，含 56 参数行，缺 0 / 多 0），耗时 `126.56s`。
  - `SETS=Menu`（`COMPARE_FULL=.../full`）：`passed`（退出 `0`，`issues: []`），`Menu` `matched`（198/198，含 130 参数行，缺 0 / 多 0），耗时 `240.13s`。
  - `SETS="Menu Mobile"`（`COMPARE_FULL=.../full`）：`passed`（退出 `0`，`issues: []`），`Menu` `matched`（198/198）、`Mobile` `matched`（38/38），交集 20 条去重后实跑 216/216（含 130 参数行），耗时 `278.68s`；`make report FROM=.../union FORMAT=summary` 正确回放为 `FILTERED`。
- **真实 GitHub Actions 高风险 PR 实测（Draft PR #783，#738/#742/#743）**：
  - [`51806923051`](https://github.com/fanxiao92/godot-pal/actions/runs/51806923051)（`28fae069` / attempt 1）：`queue=3s`，`l0=46s`（`gap=-14s`），`wall=1105s`，`runnerMinutes=30.83`。`preflight`/`dotnet`/`prepare`/`game`/`ci-shadow` 均通过，`ci-gate`（`elapsed=1133s`，`runner=26s`）正确拦截 `dotnet/collection-match/build-unit: InvalidEvidence`（复现定位为 `Pal.Build.Tests` 无 `coverlet.collector` 却触发 `--collect:XPlat Code Coverage` 导致两条 VSTest `Warning` 通知）。
  - [`51811589411`](https://github.com/fanxiao92/godot-pal/actions/runs/51811589411)（`23c0a9db` / attempt 1，受测合并提交 `1088c37312da364a8e4f61ad0f502e3261e8da14`）：`queue=3s`，`l0=52s`（`gap=-8s`），`wall=1112s`，`runnerMinutes=28.85`。全部 6 个 Job 通过：`preflight`（49s）、`prepare`（153s，95/95）、`dotnet`（407s，4285/4285）、`game`（1059s，1192/1192）、`ci-gate`（`elapsed=1148s`，`runner=34s`，5572/5572 逐行核验通过）、`ci-shadow`（`elapsed=1142s`，`runner=29s`，`status: compared`，`bound: true`，`gaps: []`，`unverifiedRoots: 0`，5572/5572 匹配、0 未解析行）。

本分支尚无普通业务或纯文档分组的改造后实测样本，也尚未开展主干合并后的 `push main` A/B/C 队列、红灯停合/恢复及默认分支 `ci-trusted-verify.yml` 实机 `workflow_run` 演练。上面的历史普通业务 P50 956 秒、P90 1036 秒只作基线；不能由高风险样本推断改造后是否达到首阶段 P50 ≤ 480 秒或最终 P50 ≤ 300 秒且 P90 ≤ 480 秒。

- 沿用上文分组和最近秩分位数。另开 UTC 窗口，逐条关联 PR、run/attempt、base/head/受测 SHA、最终必需检查及结论。按原始业务风险分组，意外全量回退留在原组。排队计入墙钟；非必需 `ci-shadow`、`ci-gate` 分列完成时间和执行成本，均计入该 PR 的 Runner 总量。PR 和 `push main` 预热现在包含在 Prepare/Game 检查内，不能再加一次独立步骤耗时。失败、取消、部分重跑分别统计。
- 分母分别为全部未知影响决策、全部应报告运行、全部异常跳过或零例反例；分子依次为保守回退、给出可解释报告、错误放行。目标依次 100%、100%、0 次错误放行。按模块列未决漏测 Issue 和审查范围，目标 0；没有台账或分母为零时写“无证据”，不能填达标。另查同提交标签升级、旧结果失效和无人工降级通道。
- 成本列每个 PR 的 Runner 总分钟、重复工作和取消，按组列全量回退数/总数及原因。模块实测节省需同类真实过滤对照，不能把影子中未选行累计当墙钟差。附[影子报告](../ci-shadow.md)、[真实过滤清单](../testing.md)、[新旧门禁对照](../ci-gate.md)、[主干 A/B/C 和恢复演练](../ci-recovery.md)及适用的独立实机结论，区分实证、估算和缺口。只保留脱敏定位信息。

## 读本地 report 和 CI 摘要

“实跑”按命令列出 `verification.executed` 里实际启动的阶段、状态和 `durationSec`。例如 `ci preflight` 和 `ci dotnet` 各自运行的 `unit-boundary`、`repo-hygiene`、`check-map` 分开看；`check-ledger` 是账本检查，`solution-build` 是独立解决方案构建，`resource-lint` 是资源 Lint。只在实际执行时列出这些阶段及各测试。失败项保留已用时间，短路后的必跑项看“未验证”；预览没有实跑阶段，旧摘要没有阶段记录时不从 `steps` 补推。

页首只累计各命令的 `durationSec`，缺值标为“未记录”，不是 CI 墙钟。阶段计时覆盖整个检查，包括可能发生的隐式构建和结果核对；“分步明细”中的 `Build: resource lint`、测试进程，以及 TRX 会话、用例与阶段计时重叠，不能再相加，也不能从差值推断等待或引擎初始化耗时。排队、环境、`Build Pal.Build` 和实际墙钟看上面的 Actions 时间线。

## 慢测复核

在隔离的忽略目录读取同一 run/attempt 的 `ci-game-<id>-<attempt>`，只需 `run-summary.json` 和其中列明的 `trx/` 文件。运行 `make report FROM=.artifacts/ci-game FORMAT=summary`，也可在新 CI 的 Actions 摘要查看。按输入顺序核对命令表中的运行编号和受测提交。只展示 `verification.testedCommit` 中完整、非全零的 40 或 64 位十六进制对象 ID；缺失、非法或没有 `verification` 的旧摘要和直接测试均标为“未知”，不借用当前检出。页首只在所有记录绑定同一合法提交时列出该提交；直接测试的命令状态不代表整批验证通过。报告不转发产物目录、异常正文或用例参数，按运行编号回到对应的本地产物排查。产物过期时标为不可复核，不从旧日志猜测。只共享脱敏统计，不提交原产物、日志或参数。

按 `testId` 关联测试定义，保留 GdUnit 参数序号，剥离参数值。列出耗时最长的五个用例、五个类、五个模块，额外保留未归属模块。模块只按工具命名空间、Mobile 命名空间和 Battle、WorldBattle、NativeBattle、WorldMenu、Audio 类名前缀估算，不是选测映射；缺定义、难以辨认或缺时长单独标明。

以 51392265054 的 `game` 为例：1048 秒中安装 Godot 10 秒、预热 48 秒；`ci game` 步骤 967 秒，测试进程 949.86 秒，TRX 会话 934.661 秒，1133 条用例 `duration` 累计 918.212 秒。最长 `CutsceneTitleAndEndingTests.Ending_0x00A0…` 为 33.166 秒；`WorldBattleCommandsTests` 累计 88.757 秒。Battle 345.812、Menu 58.853、Mobile 36.399、Audio 9.542、未归属 467.606 秒。进程与会话相差约 15.20 秒（构建、宿主启动及收尾等），会话与用例累计差约 16.45 秒（含初始化、调度及等待等，不能断言全是等待）。用例自身也包含等待；并发时累计可超过墙钟。

不要用 GdUnit 的 `UnitTestResult.endTime − startTime` 代替 `duration`：该样本 1133 个区间累计仅 0.309 秒，与 `duration` 相差三个数量级。不能把区间空隙解释为引擎空闲或把首条结果前的时间当成纯初始化。定位等待要回到慢测的实际条件和引擎步骤，不缩短超时或放松断言。
