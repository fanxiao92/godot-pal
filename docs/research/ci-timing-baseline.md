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
  [.jobs[] | select(.conclusion != "skipped" and .started_at and .completed_at)
    | select((.started_at|fromdateiso8601) >= $start)] as $jobs |
  ([$jobs[] | select(.name=="preflight") | (.completed_at|fromdateiso8601)-$start][0]) as $l0 |
  {queue: (if $jobs==[] then null else ([$jobs[].started_at|fromdateiso8601]|min)-$start end),
   wall: (if $jobs==[] then null else ([$jobs[].completed_at|fromdateiso8601]|max)-$start end),
   runnerMinutes: ([$jobs[]|sec]|add // 0)/60, l0: $l0, gap: (if $l0 then $l0-60 else null end),
   jobs: [$jobs[] | {name,conclusion,seconds:sec,steps:[.steps[] |
     select(.started_at and .completed_at and .conclusion!="skipped") | [.name,sec]]}]}'
```

只对确有执行的 Job 统计；未启动即取消时不推算墙钟。`l0` 取触发至预检 Job 结束（含排队和环境），`gap` 为相对 60 秒的有符号差，正数表示超出；缺失时为 `null`。本次本地 `ci preflight` 命令为 12.31 秒，未含 Runner 排队、检出、SDK 或工具编译，不能据此填报远端 `gap`。观察并行任务的后续排队还可用各 `started_at` 减预检 `completed_at`。

按 `jobs[].steps` 分开记环境、`Build Pal.Build`、`Run Pal.Build ci preflight` 和各 CI 执行步骤。对同一 attempt 的三个产物，核对摘要和 TRX 后，仅累计 `run-summary.json` 中 `steps` 带 `total` 的测试进程 `durationSec`，另列 `Build: resource lint`，避免重复计入 `dotnet test` 隐式构建。上表按行对应的三个 Job 合计用例数为 4840、5107、4700、5014、5139、5147（含跳过），仅用于核对所取样本。

## 慢测复核

在隔离的忽略目录读取同一 run/attempt 的 `ci-game-<id>-<attempt>`，只需 `run-summary.json` 和其中列明的 `trx/` 文件。运行 `make report FROM=.artifacts/ci-game FORMAT=summary`，也可在新 CI 的 Actions 摘要查看。核对原 run 和提交，离线报告页首的 Git 提交是当前检出，不能作为历史身份。产物过期时标为不可复核，不从旧日志猜测。只共享脱敏统计，不提交原产物、日志或参数。

按 `testId` 关联测试定义，保留 GdUnit 参数序号，剥离参数值。列出耗时最长的五个用例、五个类、五个模块，额外保留未归属模块。模块只按工具命名空间、Mobile 命名空间和 Battle、WorldBattle、NativeBattle、WorldMenu、Audio 类名前缀估算，不是选测映射；缺定义、难以辨认或缺时长单独标明。

以 51392265054 的 `game` 为例：1048 秒中安装 Godot 10 秒、预热 48 秒；`ci game` 步骤 967 秒，测试进程 949.86 秒，TRX 会话 934.661 秒，1133 条用例 `duration` 累计 918.212 秒。最长 `CutsceneTitleAndEndingTests.Ending_0x00A0…` 为 33.166 秒；`WorldBattleCommandsTests` 累计 88.757 秒。Battle 345.812、Menu 58.853、Mobile 36.399、Audio 9.542、未归属 467.606 秒。进程与会话相差约 15.20 秒（构建、宿主启动及收尾等），会话与用例累计差约 16.45 秒（含初始化、调度及等待等，不能断言全是等待）。用例自身也包含等待；并发时累计可超过墙钟。

不要用 GdUnit 的 `UnitTestResult.endTime − startTime` 代替 `duration`：该样本 1133 个区间累计仅 0.309 秒，与 `duration` 相差三个数量级。不能把区间空隙解释为引擎空闲或把首条结果前的时间当成纯初始化。定位等待要回到慢测的实际条件和引擎步骤，不缩短超时或放松断言。
