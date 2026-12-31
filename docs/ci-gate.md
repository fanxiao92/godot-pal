# PR 统一门禁：观察期接线与判据

本分支的 PR 工作流已配置 `ci-gate` 严格汇总和 `ci-shadow` 影子报告，**并行观察，均不替代必需检查**。按 [ADR-0021](adr/0021-verification-plan-and-execution.md) 保留 `preflight` 和原有 `dotnet`、`prepare`、`game`，仍执行完整无版权 L3。两个汇总 Job 分别检出、构建、按 run/attempt 下载四个分项，不重跑测试，也不读取彼此的产物。严格汇总缺证即失败；影子成功只记 `preview`。本地合约和定向引擎结果不证明真实 Actions 终态、最新运行归属或保护迁移，不能授权合入或取代实机验收。

## Pal.Build 接线

1. `CiCommandModule` 的四个分项共用 `CiJobBinding.RunScopeAsync`。仅当前 Actions 工作区内的同名 PR 或 `push main` Job 通过 `VerificationExecutor.StartScopeAsync` 建立绑定分项，核对提交并在首项检查前记录 `ciBinding`，再调用一次 `ExecuteAsync`。PR 绑定 `CiIdentity`；[主干](ci-recovery.md)绑定 `CiMainIdentity`，不可互换。这样即使检查中途失败也保留运行身份。其他调用仍走原分项入口，不能凭本地摘要过门。
2. **仅四个真实分项**沿用三参数 `WriteCiMarkdownSummaryAsync`。#744 统一撤回边界内的 `job receipt` 分支已接入 `CiJobBinding.Publish(context, summary)`：逐字节核对最终 `context.ArtifactsDir/public/run-summary.json` 并检查取消状态之后、`ConfirmUpload` 之前。手动运行、本地调用或已失败分项不发通过收据。成功分项核对公开命令、状态、提交、runId 和绑定步骤，只对这份公开字节计算 SHA-256，输出 `ci_run_id`、`ci_summary_sha256`（大写十六进制）。缺件、旧身份、链接或输出失败时抛出固定安全异常，不回退到原件，由 #744 统一撤回并记录失败。收据和清单都不代表上传成功：工作流还须确认上传步骤成功且返回非空 `artifact-id`；门禁要求上游 Job 终态成功、两项输出齐全并与本次下载的产物匹配。
3. **汇总独立注册**：`CiGateCommand.Register` 将 `ci gate` 交给 `WriteGateSummaryAsync`，`ci shadow` 另行发布[影子报告](ci-shadow.md)。两者各自限定同名 Actions Job；共用来源、正式计划、回放与逐集合判据，不接受外部委托、传入计划或通过声明。报告只返回 `preview` 或错误，既不发通过收据，也不能用参数降级正式门禁。
4. **汇总成功上传清单只有 `run-summary.json` 一项**。#744 发布器在统一异常撤回边界内通过 `PrepareGate` 调用 `renderCheckedGate()`，将核验成功或失败的 Markdown 写入本地 `summary.md` 和 Actions 步骤摘要；`summary.md` 不上传。不得替换执行器传入的 context/summary，也不得在回调返回后复用渲染器。无有效证据却报告成功时，渲染器抛受控异常。发布器负责撤回和改写失败摘要，不保证撤回时再次调用渲染器。汇总不要求本地 TRX，不构造 `VerificationRun`，不调用 `CiJobBinding.Publish`，不放宽分项核验。核验通过不代表上传、Job 或整轮工作流成功。
5. **解析和保全独立接线**：`PalCliApp` 和 `PalCommandExecutor` 已对 `ci gate` 单独复用参数错误脱敏、非零退出、输出目录防复用、路径遮蔽及发布失败合同，不把汇总当作执行分项。解析失败可能在进入门禁前返回，不能补造计划或测试。

严格核验入口：`ci gate --from <绝对下载目录> --out <新输出目录>`。`--from` 必须是 `RUNNER_TEMP` 的直接子目录，不能与输出混用。不提供计划文件、调用者给出的通过结论、减测或手动豁免参数。判定写入 `run-summary.json` 的 `steps`、`counts`；失败经 `PalCommandExecutor` 写 stderr、`errorMsg` 并退出 1。汇总只累计已核实分项。

每次调用独立记录已核实身份、职责、分项与计数。仅在本次 PR、上游收据、回放、逐集合和覆盖核对完成，最终检出仍干净、HEAD 一致且未取消后形成成功证据。影子对照生成前也复核检出。同步渲染只读本次快照，核实原上下文、步骤归属和顺序、计数、退出状态及取消状态；不重跑门禁，不读取任意 `step.name` 或 `errorMsg` 生成展示正文。

进入门禁后，即使计划尚未生成，失败也在 `steps[]` 留下 `name`、受控 `stage` 和 `errorCode`，以及适用的 `job`、`check`。渲染不要求存在计划或身份步骤。例如 `plan / UntrustedCheckout` 表示检出不可信，`collection-match / AmbiguousRow` 表示行身份冲突，`collection-match / MissingRow` 表示缺少预期行。`coverage / MissingChecks` 另有 `missing` 清单。不得从异常正文、文件路径、TRX 名称或外部输入拼接诊断；CLI 参数解析错误仍走共享入口。

## Actions 输入与产物

- 只在 `pull_request` 的 `opened`、`synchronize`、`reopened`、`ready_for_review`、`labeled`、`unlabeled` 调度该门禁。`ci:full` 追加必须立即调度新一轮，不用仅看当前标签的条件过滤事件。没有可信的同一 head 单调升级历史时始终全量，包括移除标签、重开、旧事件重跑。重跑单个 Job 若混用上次 attempt 的上游会被拒绝；不得自动重试。
- 所有分项及门禁用同一 PR 合并提交、独立干净检出、完整历史（`fetch-depth: 0`）、既有 LFS 范围、`persist-credentials: false`。沿用 `ci.yml` 的 checkout/setup-dotnet/upload-artifact 固定版本，以及 `package.yml` 的 `actions/download-artifact@9000827ccba6bdab643e8b6fd33ac0654aef8333`，保持 `contents: read`。不使用 `pull_request_target`，不加密钥或写权限。不要修改 main 队列策略。
- 平台提供 `GITHUB_ACTIONS`、`GITHUB_EVENT_NAME`、`GITHUB_EVENT_PATH`、`GITHUB_REPOSITORY`、`GITHUB_WORKSPACE`、`GITHUB_REF`、`GITHUB_SHA`、`GITHUB_WORKFLOW_REF`、`GITHUB_WORKFLOW_SHA`、`GITHUB_JOB`、`GITHUB_RUN_ID`、`GITHUB_RUN_ATTEMPT`、`GITHUB_OUTPUT`、`GITHUB_STEP_SUMMARY`、`RUNNER_TEMP`。四个分项、影子和门禁都要求 `GITHUB_WORKFLOW_REF` 为 `<仓库>/.github/workflows/ci.yml@refs/pull/<编号>/merge`，`GITHUB_WORKFLOW_SHA`、实际 HEAD 均等于 `GITHUB_SHA`，双亲按顺序等于事件中的 PR base/head。门禁另要求 `GITHUB_JOB=ci-gate`。每个 Job 独立从 base 至受测合并树生成有效计划，绑定其指纹、事件、PR、提交、Actions run/attempt 和本 Job 的 runId。整合可信差异分析时沿用同一计划入口及完整 PR 比较语义，不能用最后一次推送的单提交差异替代。
- 为 `preflight`、`dotnet`、`prepare`、`game` 的实际 Pal.Build 执行步骤设 `id: verify`，仅当命令、证据整理和上传都成功且返回非空 `artifact-id` 时，才将 `steps.verify.outputs.ci_run_id` 和 `steps.verify.outputs.ci_summary_sha256` 原名导出到 Job outputs。预检也要上传摘要。产物命名 `ci-<job>-<github.run_id>-<github.run_attempt>`；用当前工作流的下载动作按本次名称匹配，**不合并目录**。只上传 #744 的 `public/` 内容，不上传工作目录原件。下载到新建的 `--from`，每个同名子目录根部是公开的 `run-summary.json`，适用时含公开 `trx/*.trx`（保留公开版本的相对路径和字节），不再嵌套一层 `public/`。预检仅上传摘要时也须保持此层次。不得从仓库、缓存、本地报告、其他工作流或历史尝试补取缺件。
- 门禁直接 `needs` 上述四个 Job，失败或跳过也调度；保留预检不成功时 `dotnet` 显式失败以及不启动引擎的旧防线。传 `PAL_CI_NEEDS: ${{ toJSON(needs) }}` 和 `PAL_CI_CANCELLED: ${{ job.status == 'cancelled' }}`。按 PR 分组取消被取代的旧运行；上游失败时仍下载可用证据和运行汇总步骤（步骤显式使用 `always() && !cancelled()`，不能 `continue-on-error`）。若整轮取消，不发成功结论，外层须核对工作流最终状态，不能只认曾写出的摘要。取消竞态及同 SHA 的最新有效运行归属不能由进程内的单次快照证明。

## 项目步骤与逐集合证明接口

`ReportCommandModule.ReadBoundResults` 是报告和门禁共同的项目核对入口：按计划顺序核对 `steps`、`verification.executed`、进程退出码、`trx/<name>.trx`、摘要指纹、逐例结果、项目计数和整批总计。绑定步骤必须位于首位；绑定步骤及资源 Lint 计时不能夹带测试计数。原件和公开 TRX 均只允许单一会话汇总、计数及结果集合；同批次跨项目、跨 Job 不得复用原件或公开副本指纹，也不得复用 TRX 的 `TestRun/@id`，即使其余字节不同。会话 ID 与分项 `verification.runId` 分别核对。每份 TRX 通过项目核对后，门禁用同一 XML 文档核对原始行关联、集合归属和平台例外，不重新打开文件。只有共享回放完整返回后才累计 Job，已核对的前几个项目不能抵消后续失败。

绑定分项不能混入 `testScope`、`nativeExitCode` 或 `e2e`。没有跳过的成功会话不接受未知通知、非零警告计数或 `linkedFactFailures=true`。跳过警告本身不授权例外；只认可下述独立证明与逐行关联同时成立的情况。

`ci game` 启用 `--blame-hang`。本地 VSTest 在正常完成时也会留下 `RunInfo outcome="Warning"`，而 `Counters.warning=0`。除信息通知外，只有 `game:*` 的 `Completed` 成功会话允许单条固定通知 `Data collector 'Blame' message: All tests finished running, Sequence file will not be generated.`。原件严格匹配结构和全文，公开 TRX 保留 Warning 并只写固定标记 `PAL_GAME_BLAME_COMPLETE`，再与 `rowEvidence.blameCompleted` 双向核对。重复、混入其他通知、追加文字、把标记当作原文、放到其他项目或只改一侧都不能通过。该标记不证明测试成功，不改变退出码、会话终态或逐行校验。

每份必跑 TRX（包括 .NET、Prepare 和 Game）需要两条独立输入：

- **预期**：PR 和 `push main` 的 `ci dotnet` 在 `solution-build` 成功后、第一项单测前，直接读已有 Debug 测试程序集的元数据，不加载测试程序集，不求值 `MemberData`，不重跑测试。`verification.declaredRows` 逐项目记录程序集指纹、支持的声明、类别及 `unresolved`（未知声明数，不是缺跑行数）。仅在本轮 dotnet 收据及回放末尾总计均核实后使用；缺件、重复键、不可识别或空项目阻止严格通过。当前 L3 逐项目取物理根，影子另展开逻辑集合，不从实跑反填预期。
- **实跑**：`CiCollectionProof.Read` 使用经过回放的 XML 和同一份已核实收据 `verification.executed[i]` 的 `cases`、`rowEvidence`。门禁先将 `rowEvidence` 的 `runId`、`testedCommit`、`stepId`、`originalTrxSha256`、`trxSha256` 分别对照本次运行、受测提交、检查和该步骤的原件/公开指纹，将 `testRunId` 对照公开 TRX 的 `TestRun@id`。再按顺序逐一核对 `results`、`cases`、公开 TRX 的行数及 `testId`、`executionId`，不得重用执行 ID。通用适配器允许同一测试定义关联不同执行；Game 要求一一对应。还要反向检查每条定义和可选的 `TestEntries`：孤立、隐藏、重复或错位的关联均不能通过。公开 `TestMethod.name` 只能是去参后的方法名及适用的槽位。
- 识别器直接读取 `rowEvidence.results[i]` 中的 `className`、`methodName` 和 `methodNameSha256`，不重开摘要。保留 `Move:1` 等方法名；摘要由 #744 对完整原始 `TestMethod.name` 的 UTF-8 字节计算，不能从脱敏方法名或公开 TRX 重算，也不公开原参数。同批键含检查、完整类型、方法和适用的 GdUnit 声明属性索引。多属性的 `:0`、`:1` 等来自适配器对声明的编号，不是 TRX 排序；单属性不补 `:0`。单属性也可能带参。实测 GdUnit4 适配器 3.2.0 对单个 `[TestCase(37)]` 只写裸方法名，无参 `[TestCase]` 也是如此。声明中 `parameterized=true` 而原始定义摘要等于裸方法名摘要时，严格核验报 `MissingCollectionProof`，影子对照保留未解析行，不推断实际参数。原件与公开定义还须按双 ID 一致。此键只比较同提交的声明槽位，不能证明参数值跨提交不变；真实过滤仍须核对 #741 的完整定义摘要。每行仅产生一个 `CiActualRow(ResultIndex, RowKey, SetIds, PlatformException)`，索引从零开始；不得照抄预期清单或 PR 的通过声明。
- **Game**：同类同方法只有一个声明时不允许编号；多个声明的槽位必须从 `:0` 起连续、不重复且全部标为带参。即使声明和实跑都列出 `:0`、`:2`，也不能补出 `:1` 或据此通过。严格核验与影子对照都按独立检出的公开类核对完整类别；TRX 可省略标签，显式标签不能与源码或程序集冲突。离线回放只能核对已给出的信息，不认证检出。
- **xUnit**：对 Fact 和受支持的 `InlineData`，`CiXunitRowId.cs` 在执行前从程序集短名、类型、方法和适用的参数计算 `adapterId`。支持字符串、布尔、字符、整型、浮点、可空值、受限的装箱和整型实参、`int`/`bool` 默认值、一维 `byte[]`/`string[]`、单独的 `params string[]`（含空参数）以及本程序集或同目录固定依赖（`Pal.Core.dll`、`Pal.Gameplay.GAS.dll`、`Pal.Gameplay.Inventory.dll`、`Pal.Gameplay.Interaction.dll`、`Pal.Gameplay.Narrative.dll`、`Pal.Rpg.dll`）元数据可证的 `Int32` 枚举。方法参数 1～64 个，单条最多 64 个实参，显式数组至多 4096 个元素。`MemberData`、`ClassData`、泛型推断、未支持的签名或同一方法内重复 ID 均令整方法未解析。回放还要检查 Fact ID 符合裸方法算法、Theory ID 不得退化为该 ID。实跑键必须同时匹配项目、类型、方法和 TRX `testId`；运行时回退到整方法、缺行、换行或 ID 不符均不能用方法名补签。GdUnit 的 `testId` 只用于同一次运行内关联，不套用此规则。
- **版本依据**：[xUnit 2.9.3 用例标识](https://github.com/xunit/xunit/blob/v2-2.9.3/src/xunit.execution/Sdk/Frameworks/TestMethodTestCase.cs#L215-L248)、[数组编码](https://github.com/xunit/xunit/blob/v2-2.9.3/src/common/XunitSerializationInfo.cs#L564-L585)、[VS 3.1.4 适配器](https://github.com/xunit/visualstudio.xunit/blob/3.1.4/src/xunit.runner.visualstudio/Sinks/VsDiscoverySink.cs#L96-L121)、[VSTest TRX 17.14.1](https://github.com/microsoft/vstest/blob/v17.14.1/src/Microsoft.TestPlatform.Extensions.TrxLogger/Utility/Converter.cs#L293-L308)。仅为适配器 ID 兼容使用其既有编码，不上传参数或编码内容，不用于认证；摘要和产物仍使用 SHA-256。
- 两侧使用相同的稳定 `RowKey`，须区分项目、同名用例及每个参数行；不能仅用显示名、位置或本次 executionId。无法可靠识别时保留未验证行或拒绝整项，不可丢行。逐键核对完整集合归属：必跑 Menu 和 Mobile 却仅报 Menu 会失败；真正重叠时，两侧须对同一稳定键都列出这两个集合，实跑只占一个索引。重复索引、重复键、缺行、多行、集合零通过均拒绝。
- `PlatformException` 默认 `null`。`NotExecuted` 只有在独立清单为该行授权且核对器确认相同的非空例外标识时才接受。当前唯一例外 `extract-temp-case-collision-v1` 限于 `extract-integration` 的 `InspectCliTests.Inspect_rejects_ambiguous_case_insensitive_names` 和 `ExportMapCliTests.Export_map_rejects_case_ambiguous_archives`。两条条件 Fact 齐备，在测试前由声明读取器于继承的临时根写入 `a`、`A`，检查目录项数和回读内容，证实不能共存才标记；探测异常不授权。原件须为 `Completed`，两行均跳过，原因、两条 `[SKIP]` 通知和重算的 Fact ID 一致。公开警告只保留双 ID 关联，回放核对声明、逐行标志及警告。通过行贴标、任意一侧缺证、多余通知均拒绝。平台例外单列、不计通过，影子仍为 `unverified`。
- Job 级跳过另按权威 `Required` 和带非空理由的 `AllowedSkips` 判断，先扣除已证实的共享职责；预检永不豁免。L0 纯文档以及已获受保护主干准入的 L1/L2 计划可按 `VerificationPlan.ForCiJob` 跳过无需运行的 `prepare`/`game`（L0 另跳过 `dotnet`），其余未准入或强制 L3 变更均无减测豁免。

## 现状和启用条件

- `CiGatePlan.CreateAsync` 分别核对事件 PR base 与 `changes.git.baseTip`、head、实际受测合并提交和双亲；计划 `baseCommit` 另指 `mergeBase`，不得用事件 base 替代。PR 侧调度仅从 `baseCommit` 树读取 `.github/ci-governance/recovery-ledger.json`（绝不信任 PR 工作区文件），当全部受影响模块已准入且无 `ci:full` / `unlabeled` 或高风险规则时通过 `VerificationPlan.FromAdmittedCandidate`（与 `ShadowCandidate.FromFullPlan` 共享单一展开实现）生成 L1/L2 计划，由 `preflight` 输出 `ci_fast_path` 与 `ci_run_dotnet`/`ci_run_prepare`/`ci_run_game` 控制下游 Job；任一未准入、故障或未知路径均保守回退完整 L3。
- v2 `ci dotnet` 始终纳入 `solution-build`（产出全部测试项目静态 `declaredRows`）及受影响的 `.NET` 测试目标；L2 `ci game` 按 `GameRegressionSets` 展开业务集合与 `Category_` 并集，由 `CiBatchReplay.RequireComplete` 逐集合独立证明（含重叠去重与零例拒绝）。门禁按权威计划检查分项职责并集；缺项列为未验证，重叠检查仍逐 Job 回放。
- 本地 `CiDotnet_DeclaresBuildCasesBeforeExecutionUsingThePinnedAdapterIds` 用真实 Pal.Build.Tests 程序集读取声明，核对来自既有 TRX 的 Fact 及整数、字符串、布尔 `InlineData` 共 7 个适配器 ID。它使夹具在第一个项目停止，确认未执行的 `build-unit` 仍有独立清单，但不会被记作已通过。`SolveBattle` 的 16 组非法参数现逐行声明，不再依赖运行时数据提供者。
- `CiDotnet_DeclaresTypedInlineRows` 与 `CiDotnet_DeclaresPackedStrings` 用固定输入和独立的 xUnit 序列化器交叉核对可空、枚举、浮点、数组、默认值与可变参数。`PrFailure_RequiresIndependentRowsAndBothNotificationLinksEvenWithFreshReceipts` 覆盖同数换行、重复行、缺行、整方法回退和重新计算指纹后的证据篡改，使用合成批次，不代表 Actions 验收。[真实 GdUnit 定向样本](research/ci-timing-baseline.md#改造后验收记录745)已核对属性顺序、类名、类别过滤和参数行，不代表完整覆盖。VSTest 去重后的方法列表、显示名、总数和执行序号均不足。
- `CiBatchEvidenceTests` 通过临时 Git 合并检出、真实预检与合成的三个分项核对 CLI。正例覆盖四分项汇总、单件上传清单、成对的 Extract 平台例外和同批影子只读对照；反例覆盖错工作流或提交、取消、调包、不完整导入、定义和条目多余、参数形式和槽位冲突、类别冲突、矛盾状态及无来源的平台跳过。它不证明托管环境、真实引擎或最新运行归属。
- 上游失败先拒绝，再按可用的 `ci_failure_sha256` 关联本次下载的失败摘要。`ReadEnvelope` 只核对来源、身份和固定范围，不能授予通过资格。成功路径另验终态、成功收据及完整回放；若同时出现失败指纹也拒绝。失败摘要只能定位批次，不能将安装、上传或汇总故障算作断言失败；影子报告另验失败终态与行信号，不能改变拒绝结论。

## 观察与强制的边界

比较同一次运行的三项旧检查、`ci-gate` 及默认分支只读 `workflow_run` 核验 `ci-verify`（`.github/workflows/ci-trusted-verify.yml`），逐项记录差异，不以影子收益、绿色次数或过期绿灯代替授权。`ci verify` 仅运行在 `refs/heads/main` 干净检出中，不检出 PR 代码，经只读 GitHub API 独立核对 PR 当前 head、最新有效 run/attempt、同一 PR head 的 `ci:full` 单调升级时间线、从 API 下载的四个分项产物、以主干 `tests/affected-map.json` 重算的影响计划、实时开放 `ci:selection-miss` Issue 以及受保护主干治理台账与恢复策略（缺台账报 `RecoveryTrustUnknown` 不放行）。当前首批已为具备影子基线的纯 .NET 独立库 `GameplayInventory` 与 `TableData` 开放 L1 准入（由维护者合入 PR `#875` 与主干全绿 Run `52785204898` 锚定）；L2 Game 模块在补齐影子基线与准入前继续全量 L3 观察。分支保护仍保留旧三项必需检查，迁移到单一必需门禁另需明确授权。
