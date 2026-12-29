# Architecture Scout Playbook（识别器活跃准则）

> 硬预算：`<= 60 行` 且 `<= 4096 字节`（`make check-arch` 强制拦截）。规则成熟后必须毕业至 `Pal.Analyzers` / `check-arch` / `CODING_STANDARDS.md` / ADR，并通过 CI 后从此文件摘除。

## 扫描优先级

1. 优先审查近期高频改动路径（`git log --stat <baseline>..origin/main`），再补充低频但高扇入核心边界。
2. 全仓四维扫描覆盖 `src/`、`tests/`、`tools/`、`docs/`、`.agents/`、`.github/` 与 `Makefile`，但严格尊重 `reference/sdlpal/` 只读边界与版权红线。
3. 涉及 Agent 上下文文档时，直接复用 `context-audit` 四桶分类与五条硬护栏，仅开提案单，不静默删改。

## 高信号准入门槛（宁缺毋滥）

- **必须过删除测试与证据关**：只提有精确 `file:line` 或实测命令支撑、且能明确改善 `locality`、`leverage`、测试性或防漂移的候选。
- **单轮上限**：每轮最多新开 **3 张**高置信度 `arch-patrol` 单；若未分诊单已达 **5 张**，本轮仅做校准回收与基线推进，不新开单。
- **先查已有约束**：开单前必查 `docs/adr/README.md` 与 `scout/false-positives.md`；与活跃 ADR 冲突的候选，仅在摩擦极高时附显式冲突说明，不得装作不知情。
- **不越界锁死设计**：候选单只陈述现状证据、摩擦代价与高层方向，把接口与权衡留给维护者 `grilling`。
- **复发优先固化**：若某 `dedup-key` 曾在过去修复过但冷却期外再次回流，优先直接建议补齐机械门禁（Analyzer / `check-arch` / 架构单测）。

## 毕业与瘦身触发

- 同一条识别启发式连续命中 `>= 2` 次真题且能写成确定性检查 → 在校准 PR 中建议下沉为可执行门禁。
- 接近 60 行或 4 KB 预算 → 合并重叠条目、淘汰过时规则，禁止扩写流水账。
