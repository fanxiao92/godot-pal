# CI 影子对照与模块证据（#742）

影子期仍以原完整 CI 为准。`ShadowComparison.Compare(planned, candidate, full, evidence, sources)` 是 Pal.Build 的内存入口，返回 `ShadowReport.Json` 和 `ShadowReport.Markdown`。它不读 Git、TRX、环境变量或历史产物，不运行过滤，不修改准入、必需检查或合并结果。仅 PR 预检在执行前从完整计划的影响分析展开一次候选。`verification.shadowPlan` 和步骤摘要给出候选等级及指纹，或无法判定的阶段。其他分项不重复展开，候选指纹不参与正式身份判定。完整计划、检出和规则自检失败仍阻断。

## 从 PR 读报告

工作流中的 `ci-shadow` Job 等四个分项结束，在独立检出中按 run 和 attempt 下载分目录证据。`ci shadow --from <下载目录> --out <新目录>`（`make ci-shadow FROM=... OUT=...`）只适用于该 Actions 上下文。它重新计算同一变更的候选并与已核实的预检指纹逐字比较，预检缺失或不符不补签。先看 Actions Summary 的 `status`、`bound`、`actual.diagnostics` 和 `unverifiedRoots`，再核对 `shadow-<run>-<attempt>` 中唯一的 `ci-shadow.json` 及其 SHA-256。报告生成成功只记 `preview`，绝不能用这个 Job 代替 `ci-gate`。工作流配置尚待真实 PR 验收。

`CiPrEvidence` 在完整回放后接收已核对的 Job。`ci dotnet` 的独立声明来自原有解决方案构建；详见[行身份支持范围](ci-gate.md)。物理根 `sets[].unresolvedDeclarations` 是成功读取的程序集内无法展开的方法数，不是行数；缺程序集证据或逻辑子集不填。`unresolvedRows` 统计没有可靠键的实跑行，索引保留 `null`，不发布原始参数。`expected: null` 表示预期不完整，`declaredKeys` 只表示已知部分。`observedCaseSec` 累计能回放的行；模块 `benefit.matchedRows` 和 `matchedCaseSec` 仅统计本批次中与模块声明匹配的去重行及其时长。两种累计都可能不完整，不能视为全量耗时或提速，也不为准入补证。未获得可独立验证的准入来源，当前模块均保留全量。

`actual.jobs` 按预检、dotnet、Prepare、Game 分列本批命令的 `runId`、`commandStatus`、`commandSec`、必跑、已执行和未验证项。若预检候选不可用，已进入分项回放的报告在顶层 `jobs` 保留同样的信息。`replayed: false` 表示没有可核对的命令结果，实际执行和耗时未知，该分项职责全部未验证；不能以另一 Job 的预检或资源 Lint 抵消。`commandStatus` 不是 Job 终态，`passed` 不代表逐例证明完整，还要检查 `diagnostics` 和 `unverifiedRoots`。命令耗时不可作 Runner 或墙钟。`actual.unadmittedModules` 列出尚未准入的业务模块。

## 哪些证据可以复用

- 已有全量结果能回答“候选会覆盖本次实际运行的哪些用例”。同提交下独立取得的完整 Game 清单还能用来检查另一次真实过滤是否漏行。两者都不能证明生成这份清单的全量运行自身没有遗漏。
- `ci_failure_sha256` 只关联已上传的失败摘要。只有确认同一 PR、提交、运行与尝试、分项范围、进程终态和行证据后，才能进一步分析该行是否命中候选。仅有 `failure.json`、Job 失败或不完整的 TRX 时不得推断为断言失败。诊断回放要求完整的已执行前缀，末项为退出 1 的失败测试项目，失败 TRX 会话、逐行、项目及总计一致，无缺行、跳过、异常中断或运行错误。脱敏前按原件记录 `rowEvidence.completedFailure`，下载后对公开 TRX 独立重算。两侧都必须证明会话完整，不能让被脱敏省略的异常计数、重复摘要或中断记录变成有效证据。断言识别只保留布尔信号：异常栈须指向被测方法，且符合已识别的 xUnit 断言或 GdUnit 相等/不等断言消息格式。未识别的失败为 `UnreliableFailure`；缺少同根完整清单或身份不符均不归因。绝不上传原始消息和堆栈。
- xUnit 的 `RunInfo outcome="Error"` 默认阻止失败归因。仅当整组通知都符合固定版本的无参 `[FAIL]` 格式、与失败定义一一对应，且按项目、类和方法重算的 Fact ID 与定义和执行双 ID 均相符时，才作为行通知而非会话错误处理。公开 TRX 仅保留结论与双 ID，回放复核关联及 `rowEvidence.linkedFactFailures`。不使用显示名推断 Theory 参数；参数通知、混入会话异常、缺失或重复关联仍不归因。这不改变失败状态，不授权跳过。
- 正式门禁仍要求独立预期。不能靠扫描方法数覆盖 xUnit `MemberData` 的运行时数据，也不能把 GdUnit 同方法的多个 `TestCase` 合成一行。证据不足维持全量，不为了生成报告重跑整套测试。

## 同一批次如何接线

1. **#740 → `ShadowCandidate`**：传实际生成的候选 `VerificationPlan`，不是强制全量计划或某个 `partial` Job。按原始影响给 `Group` 分组（普通变更意外回退仍算 Ordinary）；将命中、升级、豁免的原因归为 `Reasons` 代码，不能传路径或原始异常。v2 `Plan.Modules` 为业务名，规则名在文件决策内；模块范围取独立的 `Modules`，每项列该模块独立生效时要跑的全部逻辑集合，含公共基础集合，边界不明确用 Unknown。`Selections` 每项依次是 `Plan.Required` 中的物理检查 ID、全量中承载它的检查 ID、预期逻辑集合 ID。例如一个组合 Game 检查可以有多项，共用 `game:*` 全量检查；不从过滤字符串反猜归属。完整项目检查的展开并集必须等于完整项目。L0 没有测试选择，仍需预检。不要以空集合冒充文档免测。
2. **#743 → `ShadowIdentity`**：分别从计划和实跑证据绑定比较基准、PR head、实测提交（未必等于 head）、Actions run id 和 attempt、`Plan.Version`、候选指纹。三个提交用完整 40 位 Git SHA；数字必须为正，不用 `VerificationRun.RunId` 本地 GUID。指纹由 `candidate.Fingerprint()` 对该候选快照的 Web JSON UTF-8 字节做 SHA-256（大写十六进制，含集合展开、分组和模块，保持原顺序）。以同批预检的 `verification.shadowPlan.candidateSha256` 为准，先核对该份公开摘要的来源和完整执行计划指纹。`failedStage` 非空、候选缺失或指纹不符时不能对照，不在汇总时给旧结果补盖当前指纹，也不能用执行计划指纹替代。所有比较区分大小写。计划生成出错调用 `ShadowReport.PlanFailed(planned, stage, full)`；身份或实跑尚不可得可传 null，未知指纹留空，阶段用 `ShadowPlanningStage`，不带错误正文。
3. **#743 → `ShadowRun`**：在核对独立 Job、退出码、摘要、产物归属和异常后，分别给 `Required`、`Executed`（确实启动，含失败）、实际 `Exemptions` 及 `Unverified`。同名检查只在独立核对后按逻辑 ID 去重，不能用另一个 Job 的成功补缺。原完整 CI 的合并范围用 `FullCi`、原因 `ShadowFullCi`，与本地 `L3` 不等价；没有完整证明用 `Partial` 或 `Unknown`。`Passed` 和 `TestFailures` 分别表示完整成功和已核清的完整失败；中止、取消、矛盾或缺产物按实填。发生异常仍交付可独立确认的失败行，不能将失败摘要等同于空清单。
4. **#741 → `Inventory` 与 `Rows`**：每个需要 TRX 的全量检查以检查 ID 为根集合，另列候选涉及的各逻辑集合。`ShadowSet.Expected` 是独立预期清单，不从实跑行反填。每个 `ShadowKey.Id` 是带项目、定义及参数行身份的全局稳定脱敏键，`Parameterized` 出自可靠行定义；同一行在所有集合使用同一键。每行只交一次，`ShadowRow.Sets` 同时列唯一物理根和所有逻辑归属；同一键重复执行或同集合重复定义不是集合重叠。只用稳定键和逐集合归属对照，不用原始参数、显示名、`executionId`、总数或慢测模块猜测。不能可靠识别则清单标 `Incomplete`/`Ambiguous`；记录可疑失败为 `UnreliableFailure`，仅完整可定位的断言失败为 `Failed`。跳过、未知、中止不算通过。未提供的列表用空数组，缺 ID 用空串，未知状态用 Unknown；不要在强类型集合中注入 null。

`ShadowCandidate.FromFullPlan` 独立保留原候选等级，不从全量运行结果选用例。L1/L2 的并集和每个模块的独立范围都包含业务集合 `Smoke` 及适配器类别 `Category_Smoke`。两者分别核对、共同计入指纹，重叠行按键只计一次；组合检查 ID 只用于对照，不得直接作为类别过滤交给执行器。模块边界未获得独立证明时一律为 `Unknown`，即使全量绿灯也不自动准入。

类别预期取自构建后的程序集；实跑归属先按原始定义确定测试类，再从汇总 Job 的独立干净检出取得该类标签。TRX 未写类别时仍可按类核对；若写了则必须与源码、程序集的完整标签一致。不能用文件内其他类的标签、目录名或预期清单代填。例如 `E2E/E2EScenarioSuite.cs` 中公开的 `E2EHarnessSmokeTests` 仍属 `Category_Smoke`，同文件的本地专用类不进入公开集合。类型重名、标签有歧义、出现方法级额外标签或证据冲突均标为未验证。源码索引不序列化、不提供行数或用例身份，也不替代独立的真实过滤对照。

### 全量职责与集合身份

- `FullCi` 分别取 `VerificationPlan.ForScope` 的 `ci preflight`、`ci dotnet`、`ci prepare`、`ci game` 职责并集；`L3` 用现有 `FromSelection` 的 full 分支独立展开。`Required`、`Executed` 都要各自与规范集合相等，不能仅彼此相等。二者同时缺 `check-ledger` 也会出现在 `actual.omittedRequired` 和 `actual.missing`。v2 `ci dotnet` 包含 `solution-build`，仍须核对实际执行，不能只凭计划补报通过。
- `ShadowSelection.Check` 的 Game 子集仅能归 `game:*`，其他检查只能归同 ID 根。全量根的 `ShadowSet.Id` 就是物理检查；逻辑集合通过独立预期清单的 `ShadowSet.Check` 标明所归候选检查（组合时为整个组合检查）。只有 ID 与检查相同或恰为单一 Game 检查去掉 `game:` 的名称时，才可省略 `Check`。测试检查 ID（含 `game:` 前缀）不能被重新声明为另一检查的集合；组合检查的子集使用独立逻辑 ID，如 `Smoke`，并显式填写整个组合的 `Check`。不要从待核对的 `Selections` 反填该字段。集合 ID 唯一；公共集合只展开一次，多个模块引用同一 ID，不能重复声明。清单中所有集合都必须属于对应根，包括候选未选中的集合。例如 `Menu` 省略 `Check` 时表示 `game:Menu`，其键必须在 `game:*` 根内；只归 `core-unit` 的行即使也声明了 `Menu` 仍属错归，整体不可判定。
- 影响分析、候选计划和模块展开的业务 ID 必须各自唯一且一致。缺项、重名或错配均标 `module-scope-invalid`，不能给出完整对照或待审结论。
- `unverifiedRoots` 列不可判定的物理根。仅影子回放允许 `declaredRows` 取规范顺序的子序列；按检查 ID 匹配，不按数组下标平移。未知、重复、换序或非法声明拒绝整份清单；严格和离线核验不放宽。缺单元清单会阻止整体准入，但只要 Game 根的预期、展开、实跑和失败行都可核实，该行仍可归入命中或漏测。Game 根自身缺证才使该根的失败无法判定；批次不符则全部无法判定。

`bound` 不成立时不做失败归因。`failedInside` 是候选命中，`possibleMisses` 是全量可靠失败在候选之外，`uncertainFailures` 是不可判定。`Passed` 与失败行并存或批次明确为 `Contradictory` 时，失败行只计入 `uncertainFailures`，并进入 `cases.unverified` 键索引，不作模块反例。`cases.outcomes` 仍保留原始逐例状态计数，与归因分开。其他检查未完成时整体仍 `unverified`，已能确认的单例反例保留。`compared` 只表示对照完整，并非跑绿。当前 CLI 保留失败检查的 `verification.unverified`，所以即使已经能判定某条失败的归属，整批仍为 `unverified`，不估算省略数。拟跳过来自候选计划及其逐例差集，不是实际豁免；`game:*` 整体拟跳过不表示其所有子集都未选中。

## 逐模块审查

先看边界明确的普通低风险 L1/L2 变更。每个模块只接受一份同身份 `ShadowEvidence`。各 `Source` 是已核验来源的 SHA-256，供回查原始证据，不是签名或通过声明。`sources` 是由可信宿主提供的内存查询 `ShadowSourceLookup(identity, module)`，只接收已绑定身份和模块；独立核验后返回 `ShadowVerifiedSources(Evidence, Timing)`。它不能由 PR 提交、从报告反序列化、回传请求自带的 `evidence` 或用其生成期望值。宿主应分别从受控登记表、历史复现记录、真实过滤产物、未决台账和本批计时记录提取，先核对来源主体、用途、内容摘要和归属，再按同一确定顺序交付两侧的键、行、集合和编号。未查到返回 null；单项无来源留空，不得推断无漏测。未接查询（含原四参数调用）只作对照，不能获得待审结论。

影子层逐项比较独立记录的批次、模块、对应来源摘要及实际内容：规则和历史键序列、过滤行的键/归属/结果/时长、未决编号、墙钟/Runner/全局和该模块额外成本。即使摘要格式正确，缺独立记录、换项或改动内容也不能凭自报获得证据。各项 `*Bound` 表示来源及内容一致，不替代 `*Proven` 或 `missesReviewed`。真实来源的鉴别及产物载入仍是共享接线责任，不在这里实现网络查询。

| 依据 | 输入和拒绝条件 |
| --- | --- |
| 映射与规则 | `RulesSource` 对应规则测试登记表；`check-map` 必须实跑，`RuleTestKeys` 非空且每个键都在全量实跑中通过。 |
| 历史回归 | `HistorySource` 对应已知回归及其复现记录。`RegressionKeys` 是应捕获的既有回归行，须在本次全量中出现且在模块独立投影内。不能只登记本次已命中的用例。 |
| 真实过滤 | `FilterSource` 对应同批受锁真实过滤结果。`Filtered` 只列该模块的逻辑集合归属（全量根仅在其本身是目标时保留），必须与预期逐键、逐集合完全相同且通过，含参数行。没有实际执行不能拿投影作实跑。 |
| 未决漏测 | `ReviewSource` 对应截至该批次的漏测台账，`OpenMissIssues` 列未决编号。缺台账不等于零未决；本次反例和漏掉的历史回归不能靠空台账清除。 |
| 可量化收益 | `ShadowTiming.Source` 对应计时记录。墙钟、Runner 和完整逐例耗时可用，模块单独投影扣除该模块额外工作量后仍有正收益。 |

任一缺口、身份不符、对照不完整或全量未通过都维持 `retain-full`；`evidence-ready-for-review` 仅表示可以人工审查，不启用减测。反例按模块独立检查，不能因为另一模块在并集中命中就忽略。无固定 PR 数或连续成功次数门槛。

## 读数与交接

- 按[分组基线](research/ci-timing-baseline.md)的 2026-12-08 至 12-23 UTC 首轮成功样本列出 n、P50、P90；样本小，不据此宣称提速。`WallSec` 从触发到最终结论含排队；`RunnerMinutes` 为实际占用的 Job 分钟之和。逐例取 `duration` 秒，全局按唯一键累计，不等于墙钟或 Runner。`measuredFullCaseSec` 是全量累计，`measuredScopeCaseSec` 是本次全量中落入该模块或并集的实测累计，不是另一次过滤的墙钟。
- `ExtraWorkSec` 与 `ModuleExtraWorkSec` 分别是并集与各独立方案实测的额外累计工作秒（含应分摊的共同成本），不能用排队时间代替。估算净工作秒 = 未选行累计秒 − 额外工作秒。模块投影有重叠，不能相加。无测量传 null，不以零补缺；没有实测节省列。
- JSON 保留全部脱敏索引：`cases.index` 实跑行、`sets[].index` 预期键和参数行标记、`cases.failures` 逐例分类、模块五项结论及来源、过滤行、未决编号、命中、跳过及全量回退原因。传入的 `Reasons` 须包含完整公开原因代码；`escalations`、`selectionReason`、`skipReasons` 中非机器标识符的原始说明只输出摘要，不输出路径、参数或错误正文。按 `keySha256` 关联集合、实跑和反例。
- Markdown 从同一 JSON 生成，集合与模块各展示前 24 项，长列表展示总数和前 5 项，标注完整 `ci-shadow.json` 的 SHA-256。集成入口原样按 UTF-8 无 BOM 保存 `ShadowReport.Json`（含结尾换行，不重排），同步提供完整文件、发布 Markdown 并处理发布失败，遵循[验证指南](testing.md)与 [ADR-0021](adr/0021-verification-plan-and-execution.md)。
- 已做本地合成对照：`CiBatchEvidenceTests` 用同一份下载分别走严格汇总和影子 CLI。L1 样例中 12 条 Game 行同时属于 `Smoke`、`Category_Smoke`，合并后只计 12 条；另有 Core、Analyzers、Build、Solver 各一行，共 16 个候选键。核对同名不同类、定义和结果乱序、带参及无参形式。类别冲突、错槽位和自报跳过均不得估算省略数；即使全量匹配也不提供准入或门禁收据。
- 合成 PR 的 L2 样例同时改动 BattleSolver 和 Extract。Solver 集成失败被并集捕获，单独投影 Extract 仍保留反例。已核对缺时长不估算、预检计划失败和指纹冲突不补签、两份清单同漏账本、缺单测清单或取消 Prepare 时保留可靠 Game 反例，以及第 24 行之后的失败键。原件非法或缺失计数、重复摘要、原件与公开件终态冲突均不能证明可归因的断言失败。
- 内存合约测试另核对 Game 错挂单测、重复与错属集合、模块清单不一致、旧 attempt、同格式伪来源、同摘要改动内容，以及超过 24 个集合和模块时完整 JSON 与 Markdown 指纹的对应关系。PR 侧 `ci-shadow` CLI 不接收测试凭据，仅在全量观察 PR 运行时执行；默认分支只读 `workflow_run` 核验入口 `ci verify`（`CiTrustedGovernanceLoader.LoadShadowSourcesAsync`）已接入受保护主干 `.github/ci-governance/shadow/<Module>.json` 内容指纹复核、实时 GitHub 开放 `ci:selection-miss` Issue 交叉核验以及来自 GitHub Actions API 的真实 `WallSec`/`RunnerMinutes` 计时，并通过 `CiTrustedVerificationTests` 回环测试验证开放漏测会阻断准入及 L1 减测。当前主干 `.github/ci-governance/recovery-ledger.json` 已为首批纯 .NET 独立库 `GameplayInventory` 与 `TableData` 登记准入（锚定 PR `#875` 与主干 Run `52785204898`），其余尚未准入模块仍维持 `retain-full`。
- 已单独验证[无版权引擎的定向过滤和重叠集合](research/ci-timing-baseline.md#改造后验收记录745)。仍须在同一干净提交取得完整参照、逐集合核对真实过滤、实跑 PR 影子对照并核验历史漏测台账、收益与来源；不能以模拟样本或回环测试代替真实环境证据。
