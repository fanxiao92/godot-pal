# 主干回归、停合与选测恢复（#744）

首期是维护者和代理共同执行的合入流程，不是平台强制冻结。调度与信任边界见 [ADR-0022](adr/0022-ci-impact-and-main-recovery.md)。命令不读写 GitHub，不修改保护、不授权合并，也不把仓库里的开关当作治理记录。本文不是故障通告或恢复批准；当前没有随代码分发的准入、冻结或解冻记录。

## 主干调度与证据

- `push` 到 `main` 使用独立并发组，不取消运行中的 A；同组仅保留一个等待名额，后到的 C 取代等待中的 B。PR 按编号、手动运行按 ref 单独分组。队列不是按提交排序的证明；对照实际 `main` HEAD 与最终受测 SHA。没有无条件夜跑，发布前另行完整验证。
- 预检失败，`dotnet` 明确失败，两个引擎任务不启动。通过后保留 `dotnet`、`prepare`、`game` 三项并行完整检查。按 [ADR-0021](adr/0021-verification-plan-and-execution.md)，分项 `partial` 本身不是 L3。v2 `ci dotnet` 覆盖预检、账本、独立解决方案构建、五个单测及两个集成项目；Prepare 和 Game 各自执行专用资源 Lint。核对 `dotnet` 的 `verification.executed` 中 `solution-build` 状态及退出码，不再用额外的主干 YAML 步骤重复构建。构建 Pal.Build 或执行 Lint 都不能替代该检查。
- 主干四个分项各自在首项执行前核对 `push` 事件的仓库、`refs/heads/main`、非删除及 `after`，校验 `GITHUB_WORKFLOW_REF`、`GITHUB_WORKFLOW_SHA`、干净检出和实际 HEAD。`ciBinding.identity` 绑定这次推送的受测提交、run/attempt 及四个固定分项计划的合并指纹，不借用 PR 的 base/head。Prepare、Game 在身份核对及资源 Lint 后各自受锁导入；仅 `workflow_dispatch` 独立预热，不产生主干凭据。
- 同一次运行、attempt 和受测提交核对每个 Job、步骤、退出码、计划、`unverified`、集合及逐例 TRX。固定 CI 产物命名为 `ci-<job>-<run>-<attempt>`，下载根目录只含已确认的 `run-summary.json`、`trx/*.trx` 和失败时独立生成的 `failure.json`，下载后按[验证指南](testing.md)分目录交给 `report --from`。离线核对拒绝混批，按 `ci dotnet` 的 `verification.declaredRows` 列出逐项缺口；不能证明来源、Actions 终态、当前主干仍是受测提交或修复已覆盖，不得用来解除停合。`originalTrxSha256` 是执行时原件指纹，`trxSha256` 绑定可复核的脱敏副本。打包时核对原件前后指纹，原件计数、定义和 Game 行关联使用同一份 XML；写出的公开副本仍须独立回读并逐例比对。副本只保留会话计数、结论、耗时、安全用例标识等，不替代原始实跑或逐例身份验证。缺失、损坏、`trxOmitted`、身份不明或相互矛盾都不能放行。
- `verification.executed[].rowEvidence` 按原件结果顺序保留运行、提交、步骤、`TestRun.id`、原件和公开 TRX 指纹。`results` 按 `testId` 和 `executionId` 配对定义的 `UnitTest.id` 和 `Execution.id`，保留安全类名、去参且含行号的名称（如 `Move:1`）及完整原始 `TestMethod.name` 属性的 UTF-8 SHA-256，不输出参数。缺失或歧义的行不能用次序、显示名或总数补齐。通用适配器可在同定义下给出不同执行，但每对 ID 都必须能独立关联，不能复用执行 ID。Game 还须按 `GameRegressionEvidence.LinkedRows` 对照原件索引、双向关联与参数定义摘要。
- 公开 TRX、逐例 `cases` 和 Actions 摘要只用唯一关联的原定义投影，不取适配器显示名或其前缀。参数行原后缀保留在 `TestMethod` 和 `rowEvidence`，面向回放的用例名将冒号改为 `_row_`，不能作为身份键。缺失、冲突或无法安全表示时用 `UnverifiedCase` 占位，不据此认定归属。先核对原件与本轮实跑逐例一致，再核对公开 TRX 回读与投影一致；公开摘要使用回读结果，绝不从公开名称反推参数摘要。
- 每次验证使用新的临时输出目录。公开摘要改名、Markdown 发布、逐字节复核及收据步骤全部成功后，才原子写定本轮私有 `ci-upload.sha256` 清单。工作流对照退出状态、文件数、固定路径及指纹，只上传新隔离目录内逐项确认的副本，不扫描 `public` 或上传清单、临时件、撤回件。必需分项成功但缺清单、上传跳过或无产物 ID 都报错。上传动作失败或没有返回 ID 时追加固定失败说明；预检阻断导致未启动的上传不视为上传成功。
- PR 和 `push main` 的成功分项必须给出本次 `ci_run_id` 与 `ci_summary_sha256`，工作流核对 ID 格式及公开摘要字节指纹后才上传。验证步骤失败时，仅在没有成功收据的情况下，工作流只在 `failed` 清单逐件核对通过、上传成功且返回非空产物 ID 后，才导出独立的 `ci_failure_sha256`。它绑定脱敏 `run-summary.json` 字节，不能代替 `ci_run_id` 与 `ci_summary_sha256`，也不证明失败原因。没有摘要时只保留可得诊断，不补造指纹。
- 安装、构建、导入或验证阶段失败，即使来不及生成运行摘要，也尽可能在独立新目录用 `failure.json` 留存首个失败阶段、外层命令退出码、首个可识别的诊断类别和 UTC 观察时间。无可靠退出码为 `null`，未命中固定分类为 `unknown`。它仅供排障，不是运行摘要或通过证据。
- 不发布控制台、进程日志、参数、异常正文、转储、原始 TRX/JUnit/覆盖率、截图、外部包或素材。硬超时、中止、Runner 丢失时不能保证写完摘要或上传；保留 Actions 已有的 run、attempt、SHA、Job、最后一步、时间与终态，明确标注缺失项，不补造、不自行重跑。

## 遇到异常

1. 正常排队和执行不自动停合；仅被更新替代、未启动的等待项不算运行中止。main 失败、确认挂起、崩溃、超时或异常中止，立即停止普通合入，保全脱敏证据。不要重试、弱化验证或用其他任务的绿灯覆盖。由维护者关联本仓库故障 Issue；还没有编号或记录不完整时继续人工停合。
2. 在独立可信记录中逐项保留：Issue、失败 run ID / attempt / 完整 SHA、终态、原因、受影响业务 ID、证据定位。已有测试能在全量报错、确因未选中而遗漏才是 `SelectionMiss`；仅候选集外失败先调查。全量也无法发现是 `CoverageGap`，环境与不稳定分别记 `Environment`、`Stability`，未定记 `Unclassified`。差异分析、计划、执行等公共机制不可信记 `SharedMechanism`，全局禁用增量；当前受测提交没有独立可信 L3 时连恢复修改也不得放行。
3. 确认公共机制失信但没有 main 异常时，使用 `Shadow:SharedMechanism`，不填模块、main 终态、停合或恢复授权。全局禁用增量；没有独立 L3 时 `Blocked`，这不是 main 停合。证明必须与当前 PR、头及受测提交一致，不得复用故障 run 的任何 attempt。独立证明只满足本次完整验证要求，不恢复选测；可信修复须通过 `SelectionRepair.ShadowMiss` 绑定原影子事件，仍须逐模块重新准入。若另有真实 main 异常，下述停合和授权要求同时生效。
4. main 停合期间仅处理明确授权的恢复修改。记录授权审查 ID、关联故障、PR 号、PR 头和实际受测 SHA；换头或受测内容变化要重新授权。多起未决故障须逐一匹配。授权不是解冻，也不绕过其他检查。记录原原因处理审查、对应授权和落入 main 的修复 SHA。核对最新 main 的完整 L3 覆盖该处理。先按完整历史确定公共机制是否仍失信，不依赖事件顺序；失信期间，所有未归档 main 故障（含环境、稳定性问题）都必须由独立可信的最新 main L3 覆盖才能解除。候选 PR 的独立 L3 不能补足普通主干绿灯，两种证明不得共用同一运行。已按当时可信边界审查归档的结论不因此重开；无关、过时、手动或部分绿灯均无效。每起均满足后才恢复普通合入，归档当时主干、run、attempt、处理和审查，不删历史。
5. 停合解除不等于恢复选测。确认漏测立即熔断所涉模块；多模块取并集，任何命中都要求 L3。独立影子对照确认的 `Shadow:SelectionMiss` 不代表 main 异常，不进入 `OpenIncidents`。例如只熔断 Menu，已有可信准入的 Audio 仍按原计划；若同时有真实 main 失败，仍须执行停合。影子故障通过 `SelectionRepair.ShadowMiss` 精确绑定原记录，不编造主干授权或解冻。业务修复、规则修复、回归用例须有可追溯提交，之后重新通过 #742 的真实影子准入，且新结论必须覆盖对应故障的全部修复。公共故障修复后逐模块重新准入。只修规则、删除开关、沿用旧准入都不能复开。无关且已获有效准入的模块不因局部漏测丧失准入。

## 本地只读政策预览

`make ci-recovery ARGS="--affected Menu"` 调用原生 `ci recovery`。此命令只接受增加限制的输入，输出单行决策 JSON 和 `run-summary.json` 的 `steps`，默认写 `.artifacts/ci-recovery/` 下的新目录。`--json` 另输出摘要定位行。以下全是虚构反例，非实际演练或有效证据：

```bash
dotnet run --project tools/Pal.Build -- ci recovery --affected Menu
dotnet run --project tools/Pal.Build -- ci recovery --affected Menu --affected Mobile --incident 100:101:1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa:Failed:SelectionMiss:Menu,Shop
dotnet run --project tools/Pal.Build -- ci recovery --affected Audio --incident 100:101:1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa:TimedOut:SharedMechanism
dotnet run --project tools/Pal.Build -- ci recovery --affected Audio --incident 100:101:1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa:Shadow:SelectionMiss:Menu
dotnet run --project tools/Pal.Build -- ci recovery --affected Audio --incident 100:101:1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa:Shadow:SharedMechanism
```

`--incident` 可重复，格式为 `Issue号:run号:attempt:40位小写SHA:终态:原因[:模块列表]`。终态为 `Failed`、`Hung`、`Crashed`、`TimedOut`、`Aborted`。仅 `SelectionMiss` 必填逗号分隔模块。影子事件用 `Shadow` 代替 main 终态，只接受 `SelectionMiss`（必须有模块）或 `SharedMechanism`（禁止模块）。`--affected` 为本次影响范围，ID 严格区分大小写：`Menu`、`Inventory`、`Shop`、`Dialogue`、`Exploration`、`Battle`、`Mobile`、`Audio`、`SaveLoad`、`Extract`、`BattleSolver`。

依次预期：无可信历史，仅 `preview` / `Unknown`、`requireL3=true`，退出 0 不表示验证通过；停合并仅熔断 Menu、Shop，退出 1；全局 L3 且 `Blocked`，退出 1；影子样例仅熔断 Menu，不产生主干停合，退出 0 仍为 `Unknown`，CLI 不掌握 Audio 准入，故仍要求全量；最后一例全局 `Blocked`，`openIncidents` 为空，退出 1。格式错误、未知 ID、重复故障或伪造授权参数退出 1。CLI 无授权、准入、降级或解除选项。

## 可信接线与待验收项

`CiRecoveryPolicy.Evaluate(affected, observed, trusted, candidate)` 是附加约束，不是合并许可。计划端在业务模块并集确定后、执行前应用 `RequireL3`，不得反向降低已有等级。门禁端对当前提交重新核对，只有 `NoHold` 或精确匹配的 `AuthorizedRecovery` 才能继续核对其他必需证据；`Unknown` 不是许可。不要用 CLI 的预览退出码作主干门禁。

- `TrustedRecoveryState` 只供可信集成进程组装；不反序列化 PR 文件、标签、参数或本机 `passed`。由维护者独立核对完整、不可由待审变更删改的故障历史、授权与归档；缺失或冲突不推断无故障。`RecordedClosure` 只能来自当时核实最新 main 后的归档，禁止用旧绿灯临时补填。
- 空影响默认 L3。仅可信历史无停合、无全局熔断，且 #739/#740 基于完整差异为当前 PR 提供 `TrustedRecoveryState.NoImpact = VerifiedNoImpact(Change, MainHead, ComparisonBase, Run)` 时，核对 PR 号、头、受测提交、当前主干、实际比较基准及 L0 `no-op` 计划后，才不因空模块额外升级。可信来源必须排除浅历史、基准回退与不完整比较；不免除预检，不覆盖其他升级理由。CLI 不接受此凭据。
- 四个分项沿用三参数 `WriteCiMarkdownSummaryAsync`。`CiJobBinding.Publish(context, summary)` 位于共用 `WriteSummaryAsync` 的 `job receipt` 分支，公开摘要逐字节核对和取消检查后、`ConfirmUpload` 前，只绑定最终文件。通过收据发布失败直接抛出安全异常，不改发失败测试收据。统一处理撤回本轮公开目录、保留私有现场并修正本地和 Actions 结论；Actions 步骤摘要从首次写入到清单确认或失败撤回共用同一独占流，禁用托管写缓冲。仅清除能逐字节确认属于本次写入的区段，保留其他写者前后内容。关闭失败保留受控诊断和非零退出，不重试原发布。若新增收据文件须同步扩展清单和工作流精确允许路径，不使用通配上传。
- `ci gate` 是汇总而非第五个执行分项。已由 `CiGateCommand.Register` 接入 `CiCommandModule.WriteGateSummaryAsync`。#743 为每次调用提供独立、同步、无副作用的核验和安全渲染函数；本地及 Actions 均须调用，失败时同样显示受控诊断。汇总不得带本地执行计划、TRX、覆盖率或实机证据，不签分项收据；经核验才可单独确认 `run-summary.json`。`ci-gate` 成功和失败均只允许确认后的单件摘要，不追加 `failure.json`。本分支的 PR 工作流将 `ci-gate` 和 `ci-shadow` 作为两个并行观察 Job；前者只上传 `gate-<run>-<attempt>` 中的确认摘要，后者只上传 `shadow-<run>-<attempt>` 中的脱敏报告。两者均不提供主干恢复授权。门禁仍须拒绝上传失败、取消、缺失或状态矛盾，不能只读 JSON 的 `passed`。
- #742 必须独立确认规则和映射、历史回归、真实过滤及参数化身份、无未解决漏测、可量化收益和审查有效性。`ShadowReadmission.Covered` 表示已核对修复顺序和覆盖关系；旧记录或来源无法确认不提供准入。#743 必须从可信运行核对仓库、事件、ref、基准、PR 头、受测提交、run/attempt、计划版本、必跑集合、退出和 TRX，再提供主干 `VerifiedMainL3` 或精确匹配恢复 PR 的 `IndependentCandidateL3`。`Covered` 还要求核对修复已实际包含，独立证明必须独立于失信机制。这里不实现外部凭据、数据源认证或平台写入；缺乏这些来源时保留完整 CI，不启用减测。
- 本地合成策略测试覆盖：多事件正反顺序、换头、过时或未覆盖的主干证明、普通主干绿灯与独立候选证明不可互代、两种证明复用 run、故障 run 的新 attempt、旧审查和缺回归的模块不得复开。默认分支只读 `workflow_run` 入口 `ci verify`（`.github/workflows/ci-trusted-verify.yml`、`CiTrustedVerifier.cs`、`CiTrustedGovernance.cs`、`GitHubTrustedClient.cs`）已实现生产接线：在不检出 PR 代码的前提下，经只读 GitHub REST API 核对最新有效 run/attempt、PR `head` 历史时间线的 `ci:full` 单调升级、实时开放 `ci:selection-miss` Issue、主干 `refs/heads/main` 受保护台账（`.github/ci-governance/recovery-ledger.json`）中的维护者批准（支持双人 `APPROVED` review，以及单人维护者仓库下经 GitHub API 核验 `merged=true`、`merged_by` 具备 `admin`/`maintain` 权限且 `mergeCommit` 属于 `main` 祖先链的合入记录）、提交祖先关系、主干/独立 L3 运行与产物回放，并在计划端通过 `VerificationPlan.FromAdmittedCandidate` + `ApplyRecovery` 单调执行、在门禁端调用 `CiRecoveryPolicy.Evaluate`。当前主干台账首批已准入纯 .NET 独立库 `GameplayInventory` 与 `TableData`（锚定维护者合入 PR `#875` 与主干 L3 Run `52785204898`），无活跃故障或解冻记录；主干缺少受控台账时仍返回 `RecoveryTrustUnknown` 并保持全量，不放行。`CiTrustedVerificationTests` 与 `CiTrustedL1L2AdmissionTests` 已通过本机回环 HTTP API 端到端验证上述正反路径与不泄密契约。
- 待真实 Actions 记录：A 在运行时连续推送 B/C，交叉启动 PR 和手动运行；核对 A、C 终态及最新 SHA。另演练预检失败、三项并行、红灯停合、非授权拒绝、无关绿灯不解冻、受控恢复、模块与全局熔断、默认分支 `ci-verify` 及重新准入。逐项记录 run/attempt、SHA、观察结果、审查和缺失项。静态检查、本机回环测试及样例不能替代这些真实 Actions 演练。
