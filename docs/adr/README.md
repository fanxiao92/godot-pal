# 架构决策记录（ADR）

本目录收录 `godot-pal` 中**难以逆转、无上下文令人费解、且经过真实方案权衡**的架构决策记录（Architecture Decision Records）。

- **与常青文档的边界**：ADR 仅记录“当初为什么这样选”，实施完毕即作为历史快照冻结；系统当前实现与操作说明见 [ARCHITECTURE.md](../../ARCHITECTURE.md)、[docs/design/](../README.md) 与 [GLOSSARY.md](../../GLOSSARY.md)。
- **三态状态机**：每份 ADR 顶部通过 YAML frontmatter 声明 `status`（仅允许 `Accepted` / `Superseded` / `Deprecated`）与 `date`（`YYYY-MM-DD`）。`Superseded` 必填 `superseded_by: ADR-NNNN`，`Deprecated` 必填 `deprecated_reason`。
- **原地保留、编号永不复用**：退役的 ADR 原地保留在 `docs/adr/NNNN-*.md`（不搬迁至子目录，避免 Issue/PR/代码注释断链），仅从此索引的“活跃 ADR”区移至“历史 ADR”区。

## 活跃 ADR（Accepted）

| 编号 | 决策主题 | 拍板日期 | 对应现状文档 |
| :--- | :--- | :--- | :--- |
| ADR-0014 | [多 git worktree 并行运行本地 Godot、独立只读 `.pck` 挂载与分级护栏锁](0014-multi-worktree-godot-concurrency-and-external-pck.md) | 2026-12-07 | [ARCHITECTURE.md](../../ARCHITECTURE.md)、[testing.md](../testing.md) |
| ADR-0015 | [路线 C 分层混合 UI 渲染与四类码位点阵字库](0015-route-c-layered-ui-and-four-class-bitmap-font.md) | 2026-12-08 | [rendering-and-audio.md](../design/rendering-and-audio.md) |
| ADR-0016 | [三层防遗漏资产闭环护栏架构](0016-three-layer-asset-closure-guardrails.md) | 2026-12-08 | [assets-and-pck.md](../design/assets-and-pck.md) |
| ADR-0017 | [外部 `.pck` 单一真相源与无版权最小合成测试替身架构](0017-canonical-external-pck-single-source-of-truth.md) | 2026-12-12 | [assets-and-pck.md](../design/assets-and-pck.md) |
| ADR-0018 | [统一结构化日志架构、双通道解耦与编译期护栏](0018-structured-logging-architecture.md) | 2026-12-15 | [ARCHITECTURE.md](../../ARCHITECTURE.md) |
| ADR-0019 | [正式基础包全索引禁用文本资源，顶层清单统一为压缩 `.res`](0019-compressed-external-pack-manifests.md) | 2026-12-25 | [assets-and-pck.md](../design/assets-and-pck.md) |
| ADR-0020 | [编译期 Roslyn 语义护栏与 MSBuild 工程元检查职责边界](0020-roslyn-semantic-guardrails-and-project-meta-check.md) | 2026-12-25 | [ARCHITECTURE.md](../../ARCHITECTURE.md)、[testing.md](../testing.md) |
| ADR-0021 | [分级验证计划、入口职责与单次执行去重](0021-verification-plan-and-execution.md) | 2026-12-24 | [testing.md](../testing.md) |
| ADR-0022 | [确定性影响分析、影子证据与主干全量回归](0022-ci-impact-and-main-recovery.md) | 2026-12-25 | [影子对照](../ci-shadow.md)、[门禁](../ci-gate.md)、[恢复](../ci-recovery.md) |
| ADR-0023 | [独立游戏子系统库（`Pal.Gameplay.*`）的仓内目录布局、命名与护栏隔离边界](0023-standalone-gameplay-library-layout-and-guardrails.md) | 2026-12-25 | [ARCHITECTURE.md](../../ARCHITECTURE.md)、[GLOSSARY.md](../../GLOSSARY.md) |
| ADR-0024 | [GAS 效果采用独立效果实例与纯投影生效集/压制模型](0024-gas-independent-effect-instances-and-stack-projection.md) | 2026-12-26 | [GLOSSARY.md](../../GLOSSARY.md) |
| ADR-0025 | [持续架构巡检、双 Bot 有界校准与护栏固化闭环](0025-continuous-architecture-patrol-and-calibration-loop.md) | 2026-12-29 | [arch-patrol/README.md](../agents/arch-patrol/README.md) |
| ADR-0026 | [现代 RPG 工具链架构——统一纯文本剧本 DSL、Luban 表驱动配表与战斗导演分层](0026-modern-rpg-toolchain-narrative-dsl-and-luban-pipeline.md) | 2026-12-29 | [modern-rpg-toolchain.md](../design/modern-rpg-toolchain.md) |
| ADR-0028 | [独立子系统库以纯 .NET Library 交付、静态校验收口至 Luban 与唯一合集 Sample 验收策略](0028-standalone-library-delivery-and-unified-sample-demo.md) | 2026-12-30 | [modern-rpg-toolchain.md](../design/modern-rpg-toolchain.md)、[ARCHITECTURE.md](../../ARCHITECTURE.md) |

## 历史 ADR（Superseded / Deprecated）

| 编号 | 决策主题 | 拍板日期 | 退役状态与替代说明 |
| :--- | :--- | :--- | :--- |
| ADR-0027 | [独立子系统库 Godot Addon 单真源布局与空白冒烟工程构建前镜像同步机制](0027-standalone-library-godot-addon-layout-and-mirror-sync.md) | 2026-12-29 | `Superseded`（由 ADR-0028 取代；已合入主干的 `addons/pal_gameplay_gas/` 与 `tests/Pal.Gameplay.GAS.GodotTests/` 原地保留，不再向后续独立库推广） |
