---
name: context-audit
description: Audit Agent Context docs (AGENTS.md, CODING_STANDARDS.md, .agents/skills/**, docs/agents/**) for semantic drift, cross-doc conflicts, unknown-knowns, and opportunities to push prose rules into automated gates. Use when `make check-arch` emits an AGENTS.md budget WARN, at milestone/refactor closeout, after a major model upgrade, or when agents repeat the same mistakes or hit conflicting rules.
---

# Agent Context Audit (`godot-pal`)

对 `godot-pal` 的 **Agent 上下文文档**（`AGENTS.md`、`CODING_STANDARDS.md`、`.agents/skills/**`、`docs/agents/**`）执行“先审后改（Audit First, Fix Second）”的语义防漂移体检，并推动可机械校验的规则下沉至**可执行门禁**（编译器、分析器、架构检查与单元测试）。

## 1. 范围与五条硬护栏

1. **写保护边界**：写权限白名单严格锁定 Agent 上下文文档（`AGENTS.md`、`CODING_STANDARDS.md`、`.agents/skills/**`、`docs/agents/**`）。**人类文档**（`README.md`、`ARCHITECTURE.md`、`GLOSSARY.md`、`docs/README.md`、`docs/testing.md`、`docs/design/**`）与 **架构决策记录（`docs/adr/**`）** 严格只读——仅在 Scorecard 末尾附只读健康提示，绝不输出 `delete` 结论或直接改写。
2. **Safety / Irreversible 豁免盾**：版权红线、私密路径脱敏、提交/远端授权边界、进程隐私、验证不可互代与异常止损条款永不因常规消融未触发或 Shift 1 偏好柔化而删除；允许单一归属去重，但必须保留硬约束语义。
3. **Enforce-Before-Delete**：任何归类为 `Mechanically Enforceable` 的规则，在对应的 `Pal.Analyzers`、`BannedApiAnalyzers`、`RepoHygieneChecker` 或单元测试落地并通过 CI 之前，严禁删除文档对应条款。
4. **Evidence-Before-Flag**：每条 `Staleness` 必须附代码/命令实测核验；每条 `Conflict`/`Repetition` 必须列全所有冲突处 `file:line`；每条 finding 必须附可直接审阅的 `proposed rewrite` 或明确删除理由。
5. **Always-Loaded Budget & Single-Home**：`AGENTS.md` 只保留“大多数会话都需要 + 模型无法从代码/工具推断”的菜单项（软巡检阈值 `80 行 / 6 KB`）；其余路由至 `.agents/skills/`、`docs/agents/` 或 `CODING_STANDARDS.md` 并至多留一行指针，同一规则全仓单一归属。

## 2. 两档模式

- **Quick Audit（默认）**：执行 Phase 0 → Phase 1 → Phase 2 → Phase 4，在当前对话直接输出 Scorecard 供维护者审批（不在仓库内堆积历史审计报告文件；跨会话可执行门禁改造项按需附至 GitHub Issue）。
- **Deep Ablation（显式触发）**：仅在存在删留分歧或主力模型跨代升级大瘦身时，在 Phase 2 与 Phase 4 之间追加 Phase 3。

## 3. 执行流程

### Phase 0 — Inventory

- 盘点全部 Agent 上下文文件，统计 Always-loaded（`AGENTS.md` + model-invoked skill descriptions）与 On-demand（`CODING_STANDARDS.md`、Skill 正文、`docs/agents/**`）的行数与字节数。
- 扫描全部 Agent 上下文文件中的 `<!-- TODO(enforce): ... -->` 标记，直接收入待下沉队列。

### Phase 1 — 四桶分类

逐条将 Agent 上下文规则分入四桶：

1. **`Safety / Irreversible`**：受护栏 2 保护，仅做单源去重与清晰度检查。
2. **`Redundant / Stale`**：与代码/命令脱节或重复陈述环境事实 → 核验后标 `delete` 或 `fix`。
3. **`Mechanically Enforceable`**：可由编译器、`Pal.Analyzers`、`BannedApiAnalyzers`、`RepoHygieneChecker` 或单测拦截 → 收入可执行门禁待下沉队列，标明目标门禁与报错提示文案。
4. **`Irreducible Judgment / On-Demand Workflow`**：无法机械校验的判断原则或工作流 → 按 Six Shifts 审校（Shift 1 Rules→Judgment、Shift 2 Examples→Interface、Shift 3 Upfront→Progressive disclosure、Shift 4 Repetition→Single-home、Shift 5 Manual memory→Repo truth、Shift 6 Prose→Rich references）。

### Phase 2 — Static Audit & Unknowns Probe

- **跨文件冲突/重复扫描**：核查 `AGENTS.md` ↔ `CODING_STANDARDS.md` ↔ `.agents/skills/**` ↔ `docs/agents/**` ↔ `Pal.Analyzers` / `RepoHygieneChecker` 之间的隐性冲突与重复。
- **Blind-spot & Git check**：抽样检查近期高频变更目录（`git log --oneline -20`）与构建/CI 配置，寻找未记录的承重事实。
- **Knowledge Quiz（5–10 题）**：拟定新 Agent 安全工作必答题并**仅凭 Agent 上下文文档作答**——答不出为 `Unknown-known` 缺口，答错为 `Staleness`。

### Phase 3 — Targeted Blinded Ablation（仅 Deep Ablation 模式）

1. 针对争议条款设计 **3 条件 × 3 replicates**：`A`（当前基线）/ `B`（精简候选版）/ `C`（移除待测条款的最小对照组），覆盖代表性任务与定向探针。
2. **Pre-registered prune rule**：运行前书面锁定裁决阈值（仅当保留版相对精简版有明确回归保护且无探针退化时保留，否则删除或下沉至按需 Skill）。
3. **Transcript leak audit**：核查执行轨迹，确认 `B`/`C` 未通过残留文档、记忆或工具输出偷看到被移除条款。
4. **独立 Judge 盲评**：隐藏 `A/B/C` 标签，按预定义 rubric 评分并汇总结论。

### Phase 4 — Scorecard、审批与 Latch 闭环

按以下结构在对话中输出 Scorecard，**等待维护者明确审批后再执行修改**：

1. **Context Budget**：Always-loaded 与 On-demand 前→后体积对比（行数 / 字节）。
2. **Top 3–5 Priority Actions**：最高价值改动摘要。
3. **Findings Table**：`file:line | quote | shift/mode | severity (high/medium/low) | proposed rewrite`。
4. **Automated Gate Enforcement Queue**：`Mechanically Enforceable` 条目与 `TODO(enforce)` 清债清单（规则 → 目标门禁 → 状态）。
5. **Unknown-knowns Gaps**：缺失承重事实、建议文案与唯一归属位置。
6. **Deep Ablation Verdict**（若触发）：条件对照、泄漏审计结果与裁决结论。
7. **Human Docs / ADR Read-Only Health Hints**（可选）：只读提示发现的断链或状态疑问，不含 `delete` 提案。

### 审批后落盘与验证（Completion Criterion）

- 仅对审批通过的 Agent 上下文条目执行最小 diff 修改；不顺手重写未标记段落。
- **可执行门禁优先闸**：新增约束优先写进 `Pal.Analyzers` / `BannedApiAnalyzers` / `RepoHygieneChecker` / 单测；若因节奏需先写临时文字止血，必须标注 `<!-- TODO(enforce): <目标门禁> -->`，待门禁落地并通过 CI 后按护栏 3 删文。
- 验证：修改纯文档时运行 `make check-arch`；若同步新增了 Analyzer 或 ArchChecker，运行 `make ci-dotnet` 并核对退出码与 TRX/`run-summary.json` 全部通过。
