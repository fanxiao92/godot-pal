---
status: Accepted
date: 2026-12-30
---

# ADR-0028：独立子系统库以纯 .NET Library 交付、静态校验收口至 Luban 与唯一合集 Sample 验收策略

- **现状文档**：工具链全景见 [docs/design/modern-rpg-toolchain.md](../design/modern-rpg-toolchain.md)；系统架构与边界见 [ARCHITECTURE.md](../../ARCHITECTURE.md)。
- **演进关系**：承接 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 的纯 .NET 零耦合独立库布局与 [ADR-0026](0026-modern-rpg-toolchain-narrative-dsl-and-luban-pipeline.md) 的 Luban 表驱动配置管线，取代 [ADR-0027](0027-standalone-library-godot-addon-layout-and-mirror-sync.md) 中“将顶层 `addons/` 插件与单库空白 Godot 冒烟工程推广至后续全部独立库”的条款。

## 决策

在当前单项目演进阶段，为避免“独立库 × 空白 Godot 测试工程 × 独立 Demo × 工具链适配器”导致的 $N \times M$ 工程膨胀与重复造轮子，确立以下四项交付与验收决策：

1. **现阶段以纯 .NET Library 交付，暂不逐库拆建 Godot `addons/` 插件**：
   - 自 `Pal.Gameplay.Inventory` 起，后续独立子系统库（含 `Interaction`、`Narrative` 等）均以 `src/Pal.Gameplay.<Domain>/` 纯 .NET Library + `tests/Pal.Gameplay.<Domain>.UnitTests/` 纯 .NET 单元测试交付，遵守 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 全部物理零耦合护栏；
   - 不再为每个独立库新建顶层 `addons/<addon_name>/` 插件或独立的单库空白 Godot 测试工程（`tests/Pal.Gameplay.<Domain>.GodotTests/`）；待实际切入第二个消费项目、产生真实跨项目复用需求时，再评估抽离为独立 Godot `addons/`。
2. **配置加载、投影与跨表静态校验统一收口至 Luban 工具链**：
   - 数值、物品/装备目录及跨表外键（如失效 `ItemId` / `TagId` / 文本键引用）的离线静态校验统一由 Luban 表驱动配置管线（`Pal.Gameplay.TableData`，`#852`/`#857`）负责；
   - 消费侧运行期假定运行于已通过 Luban 离线门禁的可信配置环境，独立子系统库不再各自重复建设手工 `.tres` 数值表单、独立 JSON 外部引用扫描器或编辑器内独立诊断 UI 面板（库内已有的纯 .NET 校验器继续作为 `ToSpec()` 投影双保险与单测契约保留）。
3. **多组件整合与 F5 交互验收统一收口至唯一综合示例工程 `samples/Pal.Rpg.Demo/`**：
   - 不再为每个独立库单独建立独立 Demo 工程；顶层 `samples/` 下以唯一综合示例工程 `samples/Pal.Rpg.Demo/`（`#866`）统一承载 `Pal.Gameplay.TableData`、`Pal.Gameplay.GAS`、`Pal.Gameplay.Inventory` 及后续子系统库的集成编排、按 F5 实机交互验收与纯 1.0 物理隔离。
4. **存量 GAS 插件与测试工程原地保留（不回退）**：
   - 已合入主干的 `addons/pal_gameplay_gas/` 与 `tests/Pal.Gameplay.GAS.GodotTests/` 保持现状、继续受既有 `ProjectGuardrailChecker` / `RepoHygieneChecker` 与 `make gas-godot` 监管，不做额外回退返工；仅停止将该插件/空白冒烟工程样板向 `Inventory` 及后续独立库复制。

## 备选方案（Considered Options）

- **延续 [ADR-0027](0027-standalone-library-godot-addon-layout-and-mirror-sync.md) 为每个独立库新建 `addons/`、独立空白 Godot 冒烟工程与独立 Demo**：4 个独立库叠加配表与跨库组合后，会衍生出大量 `.csproj`、镜像同步目标、runsettings、护栏矩阵项与编辑器表格 UI，形成 $N \times M$ 维护负担，且与 Luban 统一校验和综合示例工程 `Pal.Rpg.Demo` 高度重叠，故放弃继续推广。
- **在 Inventory Addon 内自建独立纯数据 JSON 适配器、外部引用诊断面板与免启游戏底部 Dock 面板**：既与 `Pal.Gameplay.TableData`（`#857`）及 Luban 外键校验重复，又在纯 .NET 单测已覆盖全部容器规则的前提下引入额外编辑器 UI 维护成本，故放弃。
- **立即回退并删除已合入的 `addons/pal_gameplay_gas/` 与 `tests/Pal.Gameplay.GAS.GodotTests/`**：已有代码稳定通过 CI 且保留了一份完整的 Godot Addon + 镜像同步参考样板，回退会带来无谓的护栏与测试改动成本，故选择原地保留、仅对新增独立库转向。

## 后果（Consequences）

- **正面**：
  - 显著控制解决方案与顶层工程数量，避免 $N \times M$ 项目及脚手架膨胀；
  - 静态配置校验唯一收口在 Luban 离线导表门禁，消除各库自造诊断面板与多套校验口径的漂移；
  - 研发与验证精力集中到纯 .NET 核心单测 + `Pal.Rpg.Demo` 真实多库整合场景，反馈闭环更短。
- **权衡**：
  - 仓库中会并存历史样板 `addons/pal_gameplay_gas/`（遵循 `ADR-0027`）与后续以纯 .NET Library 交付的 `Pal.Gameplay.Inventory` 等库，维护者需通过本 ADR 理解这一有意为之的历史边界；
  - 未来若要将某个独立库打包分发给第二个外部 Godot 项目，届时需按实际需求补建薄 Godot `addons/` 包装层。
