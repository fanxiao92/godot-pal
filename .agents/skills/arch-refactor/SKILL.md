---
name: arch-refactor
description: Stage B architecture refactor executor for godot-pal. Claims one ready-for-agent arch-patrol issue at a time in an isolated git worktree, resumes via GitHub Issue stage checkpoints, runs layered verification and dual-axis code review, evaluates guardrail latching, and fails closed after 2 consecutive verification failures.
---

# Refactor Executor (`arch-refactor`)

阶段 B 重构实施角色（重构器）。完整治理契约、断点协议与熔断红线见 [docs/agents/arch-patrol/README.md](../../../docs/agents/arch-patrol/README.md) 与 [ADR-0024](../../../docs/adr/0024-continuous-architecture-patrol-and-calibration-loop.md)。

## 硬红线

1. **人工闸门不可绕过**：仅允许认领同时带有 `arch-patrol` + `ready-for-agent`、无未关闭 blocker、且经维护者确认的工单；严禁处理 `needs-triage`、`ready-for-human` 或 `wontfix` 单。
2. **全局单轨（WIP = 1）与工作区隔离**：同时最多推进 1 张在途 `arch-patrol` 重构单；必须在基于最新 `origin/main` 创建的独立 git worktree 与分支 `refactor/<issue>-<slug>` 中作业（遵守 [ADR-0014](../../../docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md) 并发隔离），绝不污染其他工作区，绝不向 `main` 直推或自动合并 PR。
3. **Fail-Closed 熔断**：单票遇引擎崩溃、超时、未知退出码、不可解冲突，或连续 **2 轮**验证失败，立即保留现场停机、在 Issue 评论写明根因/现场分支/失败计数，移除 `ready-for-agent` 改标 `ready-for-human`，绝不死循环重试或放宽断言。
4. **主干健康前置**：执行前核对 `origin/main` 最新 CI 与 [docs/ci-recovery.md](../../../docs/ci-recovery.md)；若主干处于故障停合状态，立即停止不开展普通重构。

## 阶段状态机与断点续跑

所有进度必须以结构化评论持久化在目标 GitHub Issue 上，格式：

```markdown
<!-- arch-patrol-checkpoint: {"stage":"<Plan|Implement|Verify|Review|Latch|PROpened|Blocked>","branch":"refactor/<n>-<slug>","headSha":"<sha>","attempt":1} -->
**阶段检查点**：`<stage>` · 分支 `refactor/<n>-<slug>` (`<short-sha>`)
- 已完成：<摘要>
- 验证证据：<命令、退出码、TRX/summary 摘要或“待执行”>
- 下一步：<明确动作>
```

### Phase 0 — 认领或恢复断点

1. 检查是否已有归属自己且未关闭的 `arch-patrol` 进行中单；若有，读取最新 `arch-patrol-checkpoint` 评论与对应分支/worktree，从断点继续。
2. 否则按优先级选出第 1 张未认领且无 open blocker 的 `arch-patrol` + `ready-for-agent` 单，立即 `gh issue edit <n> --add-assignee @me` 抢占。
3. 读取 Issue 全部评论（特别是维护者 `grilling` 裁决）、关联 ADR、[GLOSSARY.md](../../../GLOSSARY.md) 以及重构器校准资产：
   - [refactorer/playbook.md](../../../docs/agents/arch-patrol/refactorer/playbook.md)
   - [refactorer/false-positives.md](../../../docs/agents/arch-patrol/refactorer/false-positives.md)
   - [refactorer/true-positives.md](../../../docs/agents/arch-patrol/refactorer/true-positives.md)

### Phase 1 — Plan（隔离建树与最小范围锁定）

1. `git fetch origin main`，创建独立 worktree 与分支 `refactor/<n>-<slug>`。
2. 列出本次改动精确文件清单、行为等价边界、预期验证层与潜在护栏固化点；写 `Plan` 检查点评论。

### Phase 2 — Implement（小步行为等价实现）

1. 严格按 `Plan` 与维护者裁决实施最小改动，不顺手修改范围外代码；遵守 [CODING_STANDARDS.md](../../../CODING_STANDARDS.md)。
2. 同步补齐或更新对应测试与文档，并按逻辑拆分提交（如将“结构重构”与“新增机械护栏”拆为独立 commit）；写 `Implement` 检查点评论。

### Phase 3 — Verify（分层验证与证据核对）

1. 按 [docs/testing.md](../../../docs/testing.md) 与 [change-verify](../change-verify/SKILL.md) 预览并执行验证计划：
   - 先跑 `make affected BASE=origin/main` 与必要静态检查（`make check-arch` / `make lint`）；
   - 高风险或触及共享核心/工具链时升级 `make full`；
   - 触及渲染、演出、对话、存读档或 E2E 驱动时，按 [e2e-verify](../e2e-verify/SKILL.md) 执行实机 `make e2e` 或在 PR 明确标注未验证项并设为 Draft。
2. 同时核对进程退出码与 TRX/`run-summary.json`；失败达 2 轮或遇异常退出直接触发熔断（写 `Blocked` 检查点并改标 `ready-for-human`）。通过后写 `Verify` 检查点评论。

### Phase 4 — Dual-Axis Review & Guardrail Latch

1. 运行双轴代码审查（Standards 对照 `CODING_STANDARDS.md`，Spec 对照 Issue 裁决），修复所有高/中风险发现并重跑受影响验证；写 `Review` 检查点评论。
2. **护栏固化（Latch Check）**：显式回答“此次腐坏能否下沉为 `tools/Pal.Analyzers`、`ProjectGuardrailChecker`、`RepoHygieneChecker` 或架构单测？”
   - 可机械化且成本合理 → 在本 PR（独立逻辑提交）一并落地门禁与正反单测；
   - 暂无法机械化 → 写明具体理由并确认已覆盖必要的巡检信号。写 `Latch` 检查点评论。

### Phase 5 — Push & Open PR

1. 推送特性分支 `refactor/<n>-<slug>` 并创建 PR（关联 `Closes #<n>`），正文写明：改动摘要、实跑验证证据/计划豁免/未验证项、双轴审查结论、以及护栏固化结论。
2. 写入 `PROpened` 检查点评论并结束本轮，等待维护者审查合入。
