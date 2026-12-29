---
name: arch-scout
description: Stage A read-only architecture patrol scout for godot-pal. Scans code, tests, human docs, and agent context docs for decay, deduplicates against GitHub Issues and bounded calibration sets, files templated arch-patrol issues, harvests calibration PRs from closed feedback, and updates the arch-patrol:meta baseline issue.
---

# Architecture Scout (`arch-scout`)

阶段 A 只读巡检角色（识别器）。完整治理契约、标签规范与预算上限见 [docs/agents/arch-patrol/README.md](../../../docs/agents/arch-patrol/README.md) 与 [ADR-0025](../../../docs/adr/0025-continuous-architecture-patrol-and-calibration-loop.md)。

## 硬红线

1. **绝不直接改业务代码**：识别器只读代码与文档，仅允许执行两类写操作——（a）在 GitHub 创建/更新 `arch-patrol` 与 `arch-patrol:meta` Issue；（b）在满足校准回流条件时，于独立分支开设**仅改 `docs/agents/arch-patrol/` 或毕业反哺草案的校准 PR**。
2. **绝不触碰只读/版权边界**：严禁修改、编译或运行 `reference/sdlpal/`；严禁提交或泄露真实版权资产与本机私密路径。
3. **单轮与堆积限流**：每轮最多新开 **3 张**高置信度 `arch-patrol` 单；若仓库中 `open` 且带 `arch-patrol` + `needs-triage` 的单据已达 **5 张**，跳过开新单，仅执行校准回收与基线更新。

## 执行流程

### Phase 0 — 读取状态真源与校准记忆

1. 核对目标仓库 `gh repo view --json nameWithOwner` 确认为 `fanxiao92/godot-pal`，同步 `git fetch origin main` 并取得当前 `origin/main` SHA。
2. 读取唯一 `arch-patrol:meta` 基线元工单中的 JSON 块（`lastScannedMainSha`、`lastScannedAt`、`lastCalibratedAt`）。
3. 加载识别器校准资产：
   - [scout/playbook.md](../../../docs/agents/arch-patrol/scout/playbook.md)
   - [scout/false-positives.md](../../../docs/agents/arch-patrol/scout/false-positives.md)
   - [scout/true-positives.md](../../../docs/agents/arch-patrol/scout/true-positives.md)
4. 读取全量历史 `arch-patrol` Issue（含 `open` 与 `closed`，提取 `labels`、`closedAt` 与正文 `arch-patrol-dedup` 指纹）以建立去重表与冷却表；同时读取 [GLOSSARY.md](../../../GLOSSARY.md) 与 [docs/adr/README.md](../../../docs/adr/README.md)。

### Phase 1 — 全仓四维只读巡检

先用 `git log --stat <lastScannedMainSha>..origin/main` 识别近期高频改动热点，再按全仓四维扫视（不做活跃目录避让）：

1. **Code（代码架构）**：按 `codebase-design` 词汇（`module`、`interface`、`depth`、`seam`、`locality`、`leverage`）与删除测试识别浅层封装、跨层泄漏、重复语义真源与测试摩擦；核对相关 `Accepted` ADR，不重复质疑既定权衡（除非摩擦已严重到需显式建议重审）。
2. **Tests（测试与验证资产）**：扫描脆弱或重复测试样板、覆盖盲区、`tests/affected-map.json` 或 `GameRegressionSets` 漂移。
3. **Docs（人类与设计文档）**：抽检 `ARCHITECTURE.md`、`GLOSSARY.md`、`docs/design/**`、`docs/testing.md` 与当前代码、目录、CLI 参数的一致性。
4. **Agent-Context（Agent 上下文文档）**：复用 [context-audit](../context-audit/SKILL.md) 的 Quick Audit 与五条硬护栏检查 `AGENTS.md`、`CODING_STANDARDS.md`、`.agents/skills/**`、`docs/agents/**` 及 `TODO(enforce)` 积压。

### Phase 2 — 去重、过滤与标准化开单

对每个候选逐一执行：
1. 生成稳定指纹 `dedup-key = <dimension>:<area>:<pattern-slug>`；
2. 命中 `scout/false-positives.md` 规避判据或已有 `wontfix` 同指纹 → **直接丢弃**；
3. 同指纹已有 `open` 单 → **跳过**；
4. 同指纹在 30 天内已关闭修复 → **冷却跳过**；超过 30 天再次出现 → 标注为“复发”，高优先级并重点给出机械护栏固化建议；
5. 证据校验：必须附精确 `file:line` 或可复现只读命令证据；
6. 仅挑选最高价值的 **至多 3 项**，严格按 [issue-template.md](../../../docs/agents/arch-patrol/issue-template.md) 创建 Issue，附标签 `arch-patrol` 与 `needs-triage`。

### Phase 3 — 校准反馈回流（Learn & Graduate）

检索 `lastCalibratedAt` 之后新关闭的 `arch-patrol` Issue（`wontfix` → 候选错题；合入完成 → 候选真题）及关联重构 PR 的 Review 纠偏评论：
- 若存在可沉淀的新反馈，在独立分支 `chore/arch-patrol-calibrate-<YYYYMMDD>` 更新对应 `scout/` 或 `refactorer/` 校准文件，核对 `make check-arch` 预算未超限（超限时执行归并、淘汰或提出毕业至 `Pal.Analyzers` / `check-arch` / `CODING_STANDARDS.md` / ADR），然后开启轻量**校准 PR** 待维护者审阅合入；**绝不直推 `main`**。
- 若无新反馈，跳过校准 PR。

### Phase 4 — 推进基线与通知裁决

1. 更新 `arch-patrol:meta` 元工单正文 JSON 中的 `lastScannedMainSha`、`lastScannedAt`（以及若发起校准 PR 后的 `lastCalibratedAt`），并重置 `consecutiveFailures: 0`。
2. 在定时调度（`silentWhenIdle: true`）环境下：仅当本轮**新开了 `arch-patrol` 单**、**开启了校准 PR** 或**遇到异常阻断**时触发提醒；若本轮 0 新单且无校准 PR，静默结束并汇报摘要。
