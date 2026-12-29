---
status: Accepted
date: 2026-12-29
---

# ADR-0025：持续架构巡检、双 Bot 有界校准与护栏固化闭环

- **现状文档**：总契约、状态机、毕业规则与校准集见 [docs/agents/arch-patrol/README.md](../agents/arch-patrol/README.md)；双角色规程见 [arch-scout](../../.agents/skills/arch-scout/SKILL.md) 与 [arch-refactor](../../.agents/skills/arch-refactor/SKILL.md)；验证与护栏边界见 [testing.md](../testing.md) 与 [ADR-0020](0020-roslyn-semantic-guardrails-and-project-meta-check.md)。
- **演进关系**：延续 [ADR-0014](0014-multi-worktree-godot-concurrency-and-external-pck.md) 的多 worktree 并发隔离、[ADR-0020](0020-roslyn-semantic-guardrails-and-project-meta-check.md) 的机械门禁优先原则，以及 [context-audit](../../.agents/skills/context-audit/SKILL.md) 的 Enforce-Before-Delete 与 Single-Home 思想，将原本只能人工临时触发的交互式架构评审演进为跨会话、可中断续跑、低噪音、防回退的长效工程治理闭环。

## 决策

建立以 **五步闭环（识别 → 决策 → 重构 → 验证 → 护栏固化）** 为核心的持续架构巡检与重构机制：

1. **两段解耦与人工闸门（Scout ≠ Refactorer）**：
   - **阶段 A（识别器 `arch-scout`）** 仅执行全仓四维只读巡检（代码架构、测试与验证资产、人类与设计文档、Agent 上下文文档），按标准化模板在 GitHub 开立带 `arch-patrol` + `needs-triage` 标签的重构单，**永不直接修改业务代码**。
   - **阶段 B（重构器 `arch-refactor`）** 仅消费经维护者通过 `grilling` 确认并标为 `ready-for-agent` 的单据，按全局 WIP = 1 在独立 git worktree 与 `refactor/<issue>-<slug>` 分支上实施、跑分层验证与 `/code-review` 双轴审查、评估护栏固化并开启 PR（绝不自动合入 `main`）。一期先启用阶段 A 自动巡检、阶段 B 人工触发；待噪音收敛后二期开启阶段 B 自动认领。
2. **动静分离的双真源（GitHub Issues 管动态状态，Git 仓库管有界校准知识）**：
   - 排队、去重指纹（`arch-patrol-dedup`）、30 天冷却、`wontfix` 永久静音、巡检基线（唯一 `arch-patrol:meta` 元工单）与阶段 B 断点检查点全部落在 **GitHub Issues**，不在仓库内提交高频易变的待办台账文件。
   - 两个 Bot 的专业经验（活跃准则 `playbook.md`、错题集 `false-positives.md`、真题集 `true-positives.md`）版本化存放于 `docs/agents/arch-patrol/{scout,refactorer}/`，由维护者通过轻量**校准 PR** 审阅合入，拒绝静默改写本机 `soul.md` 或私有记忆导致经验漂移与跨机不可见。
3. **硬预算与规则毕业反哺（防 `soul.md` 爆炸 + 单调防回退）**：
   - 由 `RepoHygieneChecker`（`make check-arch`）对校准知识施加编译前硬预算：每个 `playbook.md` 不超过 **60 行 / 4 KB**，每个 `false-positives.md` 与 `true-positives.md` 不超过 **25 条**，超限即红灯，倒逼归并、淘汰或毕业。
   - 成熟规则必须走 **毕业反哺（Graduation）**：能机械拦截的优先下沉至 `tools/Pal.Analyzers`、`ProjectGuardrailChecker`、`RepoHygieneChecker` 或架构单测；无法机械化的反哺至 `CODING_STANDARDS.md`、`ARCHITECTURE.md` 或新 ADR。落地并通过 CI 后立刻从对应 Bot 的 `playbook.md` 摘除（Prune-on-Graduate）。
4. **变化门控与 Fail-Closed 止损**：
   - 定时巡检通过宿主调度器的零 token 前置检查脚本（存放于宿主应用数据目录，不污染仓库根目录白名单）执行门控：仅当 `origin/main` 相对基线达到变化阈值、未分诊堆积未超限且主干健康时才唤起 LLM。
   - 阶段 B 严格遵守异常止损：单票遇崩溃、超时或连续 2 轮验证失败立即保留现场停机、写明断点评论并改标 `ready-for-human`，绝不死循环重试或放宽断言。

## 备选方案（Considered Options）

- **直接定时调用交互式 `/improve-codebase-architecture`**：该技能面向单次人工对话（输出临时 HTML 并停下来等待人工挑选候选），缺乏跨轮去重、基线记录、断电续跑与护栏固化机制，定时空转会产生大量一次性噪音。
- **阶段 A 发现后直接无人值守改代码提 Draft PR**：架构深化属于设计判断，未经维护者分诊与校准直接改代码会产生高噪音 PR 与误判返工，且难以沉淀结构化错题集。
- **将 Bot 记忆与错题集放在本机 `soul.md` 或 `cindy_memory`**：无法随仓库经 PR 审查、无法由 `make check-arch` 强制预算约束，且跨电脑、跨模型（Codex / Claude Code / Antigravity）与 CI 不可见。
- **在仓库内提交 `docs/arch-backlog.json` 维护动态待办与断点**：每轮巡检和检查点都会产生额外 Git 提交并与主干冲突；改用 GitHub Issues + 单条 `arch-patrol:meta` 元工单可彻底消除仓库状态噪音。

## 后果（Consequences）

- **正面**：识别与重构职责、权限与校准记忆完全解耦；任何中断/换机/换模型都可从 GitHub Issue 检查点无损续跑；`RepoHygieneChecker` 硬预算从机制上杜绝 Bot 规则无限膨胀；护栏固化机制让重复腐坏逐步转为编译期与 `make check-arch` 拦截。
- **权衡**：维护者需要在关闭 `wontfix` 误报单或审阅重构 PR 时留下一句简要理由，并定期点合轻量校准 PR；定时门控脚本依赖 `gh` CLI 访问 `fanxiao92/godot-pal` 的元工单与主干状态（离线或 API 异常时按 fail-closed 跳过/告警）。
