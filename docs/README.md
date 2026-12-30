# 文档目录

本目录面向人类维护者，按阅读意图组织系统的常青架构、核心子系统设计、开发验证指南与架构决策记录（ADR）。实时 CLI 参数、命令白名单与能力覆盖以代码和 `make help` / `dotnet run --project tools/Pal.Build -- --help` 为准。

## 1. 系统总览与领域词汇

- [README.md](../README.md) — 项目定位、技术栈基线、外部 `.pck` 准备与快速开始
- [ARCHITECTURE.md](../ARCHITECTURE.md) — 系统鸟瞰图、模块边界、架构不变量与横切机制
- [GLOSSARY.md](../GLOSSARY.md) — 统一领域术语表

## 2. 核心子系统设计

- [数据、事件脚本与世界存读档](design/data-and-script.md) — 原版 MKF 数据表映射、忠实低层脚本转写、事件 VM 与稀疏增量存档边界
- [战斗系统、离线求解器与表现验证](design/battle-and-solver.md) — `Pal.Core` 战斗状态机与原版 LCG、`BattleSetup` 边界、离线求解与 `#431` 战斗表现模式架构
  - 离线求解器完整 CLI 契约见 [tools/Pal.BattleSolver.Cli/README.md](../tools/Pal.BattleSolver.Cli/README.md)
- [渲染、字库与音视频管线](design/rendering-and-audio.md) — 索引调色板分层渲染与共享 256×1 LUT、四类点阵字库、RIX/OPL2 实时合成与 FBP/RNG/AVI 演出链路
- [外部 `.pck` 与三层资产闭环](design/assets-and-pck.md) — 单一虚拟根 `res://Assets`、12 域离线打包管线与三层防遗漏资产闭环护栏
- [现代 RPG 工具链与事件系统架构总览（Release 2.0）](design/modern-rpg-toolchain.md) — 四独立库（含 `Narrative` 纯文本剧本 DSL）、Luban 表驱动配表、战斗 `EncounterDirector` 与开发期提效插件全景

## 3. 开发与验证指南

- [开发、验证分层与本地并发指南](testing.md) — 验证分层心智模型、改动选测参考、外部双 `.pck` 运行方式与多 worktree 并发护栏锁
- [配表实操约定（TableData Authoring Guide）](tabledata-authoring.md) — `.xlsx`/CSV 与 JSON 混用分工、本地 `.xlsx` 差异审阅、枚举别名与开集分类、联合主键、稳定文本键、资源路径校验与 `ToSpec()` 映射
- [PR 影子对照](ci-shadow.md)、[严格门禁判据](ci-gate.md)、[主干停合与恢复](ci-recovery.md) — 区分报告生成、验证范围和合入授权。
- **实时代码派生账本**：能力账本与资产消费账本由代码真源实时导出（不提交静态漂移副本），运行 `make check-ledger` 校验零漂移与双向对齐。

## 4. 架构决策记录（ADR）

- [架构决策记录索引（docs/adr/README.md）](adr/README.md) — 唯一权威 ADR 索引，按“活跃 ADR（Accepted）”与“历史 ADR（Superseded / Deprecated）”分区维护。

## 5. 审计与风险追踪报告

- [CI 耗时基线与复核](research/ci-timing-baseline.md) — PR 分组、预检短路、Runner 成本与 TRX 慢测分析。
- [独立纯 .NET 子系统库影子准入证据基线](research/ci-shadow-evidence-standalone.md) — `GameplayInventory` 与 `TableData` 影子准入台账的边界、规则、实跑与零漏测基线。
- [`#595` 忠实度修复结果与剩余 Release 风险双向汇总报告](research/spec-595-audit-summary.md) — 原 50 组、13 组补查、复判差异、`V-01`–`V-83`、`H-195`–`H-206` 与 B01–B12 修复/待决/实机交接的脱敏双向对账。
