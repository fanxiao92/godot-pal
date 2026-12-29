# 持续架构巡检与重构闭环（Arch Patrol）

本目录定义 `godot-pal` 的长效架构腐坏治理协议与双角色有界校准资产，对应决策记录见 [ADR-0024](../../adr/0024-continuous-architecture-patrol-and-calibration-loop.md)。

## 1. 词汇边界（仅限本治理工作流）

为保持根目录 [GLOSSARY.md](../../../GLOSSARY.md) 聚焦游戏与运行期领域概念，本工作流专属术语定义如下：

- **识别器（Architecture Scout / `arch-scout`）**：阶段 A 只读巡检角色，负责全仓四维腐坏扫描、跨轮去重、按模板开立 `arch-patrol` 工单、提取校准 PR 与推进基线元工单；**永不直接修改业务代码**。
- **重构器（Refactor Executor / `arch-refactor`）**：阶段 B 实施角色，仅消费维护者标为 `ready-for-agent` 的 `arch-patrol` 工单，按 WIP = 1 在独立 worktree 中完成重构、分层验证、双轴自审与护栏固化评估。
- **校准集（Calibration Sets）**：版本化存放在 `scout/` 与 `refactorer/` 下的有界经验资产，分为 **活跃准则（`playbook.md`）**、**错题集（`false-positives.md`）** 与 **真题集（`true-positives.md`）**。
- **规则毕业（Rule Graduation）**：将校准集中经过多轮验证的稳定经验下沉至可执行门禁（`tools/Pal.Analyzers`、`ProjectGuardrailChecker`、`RepoHygieneChecker`、架构单测）或常青项目真源（[CODING_STANDARDS.md](../../../CODING_STANDARDS.md)、[ARCHITECTURE.md](../../../ARCHITECTURE.md)、`docs/adr/`），并在 CI 通过后从对应 `playbook.md` 摘除（Prune-on-Graduate）。

## 2. 五步闭环与状态机

```text
[1. 识别 (arch-scout)]
  零 token preRunHook 变化门控 -> 全仓四维只读扫描 -> 读 scout 校准集 + 去重 -> 开 arch-patrol + needs-triage 单
        |
[2. 决策 (维护者 grilling)]
  ├─ 误判/噪音 -> 标 wontfix 并留一句理由 -> 永久静音 + 校准 PR 收入 scout/false-positives.md（承重权衡可补 ADR）
  ├─ 大范围/改域模型 -> 标 ready-for-human -> 交互式 /grill-with-docs
  └─ 确认实施 -> 标 ready-for-agent（可补充约束与验收边界）
        |
[3. 重构 (arch-refactor, WIP = 1)]
  认领 -> 独立 git worktree -> 读 refactorer 校准集 -> 分阶段落 Issue 检查点
        |
[4. 验证与自审]
  make affected / make full（必要时显式标明 make e2e）+ /code-review 双轴审查
  （遇崩溃/超时/连续 2 轮失败 -> 保留现场熔断，改标 ready-for-human）
        |
[5. 护栏固化与校准回流 (Latch & Graduate)]
  评估可机械化护栏 -> 落地 Analyzer / check-arch / 单测 -> 合并 PR
  下轮巡检回收新关单与 Review 纠偏 -> 提轻量校准 PR -> 超预算先归并/淘汰/毕业
```

## 3. 双真源职责与标签契约

动态排队与断点一律留在 GitHub Issues（遵循 [issue-tracker.md](../issue-tracker.md) 与 [triage-labels.md](../triage-labels.md)）：

| 标签 | 用途 | 规则 |
| :--- | :--- | :--- |
| `arch-patrol` | 识别器开立的架构/文档/测试/工程腐坏重构单 | 新开固定配 `needs-triage`；与 `ready-for-agent` / `ready-for-human` / `wontfix` 组合流转 |
| `arch-patrol:meta` | 唯一常驻基线元工单 `[Arch Patrol] 巡检状态与基线台账` | 不挂 `arch-patrol` / `needs-triage`；正文维护受控 JSON 块（`lastScannedMainSha`、`lastScannedAt`、`lastCalibratedAt`、`consecutiveFailures`） |

### 去重与冷却规则

每张 `arch-patrol` 单必须包含唯一机器指纹：`<!-- arch-patrol-dedup: <dimension>:<area>:<pattern-slug> -->`。
- 同指纹仍有 `open` 单：跳过不重开（仅在风险显著升级时补充评论）。
- 同指纹曾标 `wontfix`：**永久静音**，不再重提。
- 同指纹曾已修复关闭：**30 天冷却**；冷却后若同类腐坏复发，开单时必须标高优先级并优先提出机械护栏固化方案。

### 限流与熔断阈值

- **变化门控（`preRunHook`）**：`origin/main` 相对 `lastScannedMainSha` 新增 `>= 10` 次提交或变更 `>= 15` 个跟踪文件（或距 `lastScannedAt >= 7 天` 且有新提交）；且未分诊 `arch-patrol` + `needs-triage` 数量 `< 5`；且 `origin/main` 最新 CI 健康、[ci-recovery.md](../../ci-recovery.md) 无停合阻断。
- **开单限流**：单轮巡检最多新开 **3 张**高置信度单。
- **重构熔断**：阶段 B 全局 WIP = 1；单票遇崩溃、超时或连续 **2 轮**验证失败立即停止、保留现场并转 `ready-for-human`。

## 4. 有界校准目录与 CI 硬预算

`RepoHygieneChecker`（`make check-arch`）对下列文件强制执行硬预算，超限直接阻止合入：

| 资产 | 文件 | 硬预算上限 | 说明 |
| :--- | :--- | :--- | :--- |
| 识别器活跃准则 | [scout/playbook.md](scout/playbook.md) | `<= 60 行` 且 `<= 4096 字节` | 高信号识别启发式与避坑准则 |
| 识别器错题集 | [scout/false-positives.md](scout/false-positives.md) | `<= 25 条`（`### ` 节数） | 来自 `wontfix` 与人工驳回的误报样本 |
| 识别器真题集 | [scout/true-positives.md](scout/true-positives.md) | `<= 25 条`（`### ` 节数） | 经维护者采纳合入的高价值发现样本 |
| 重构器活跃准则 | [refactorer/playbook.md](refactorer/playbook.md) | `<= 60 行` 且 `<= 4096 字节` | 实施策略、验证与止损提炼 |
| 重构器错题集 | [refactorer/false-positives.md](refactorer/false-positives.md) | `<= 25 条`（`### ` 节数） | 来自 PR Review 纠偏或回退的失败样本 |
| 重构器真题集 | [refactorer/true-positives.md](refactorer/true-positives.md) | `<= 25 条`（`### ` 节数） | 高质量行为等价重构与护栏固化范例 |

配套模板与入口：
- 人机共用发单模板：[issue-template.md](issue-template.md)（同步对应 GitHub 表单 `.github/ISSUE_TEMPLATE/arch-refactor.yml`）
- 识别器规程：[arch-scout/SKILL.md](../../../.agents/skills/arch-scout/SKILL.md)
- 重构器规程：[arch-refactor/SKILL.md](../../../.agents/skills/arch-refactor/SKILL.md)
- 分层验证真源：[docs/testing.md](../../testing.md)
