---
status: Accepted
date: 2026-12-30
---

# ADR-0028：独立子系统库以纯 .NET Library 交付、静态校验收口至 Luban 与唯一合集 Sample 验收策略

- **现状文档**：工具链全景见 [docs/design/modern-rpg-toolchain.md](../design/modern-rpg-toolchain.md)；系统架构与边界见 [ARCHITECTURE.md](../../ARCHITECTURE.md)。
- **演进关系**：承接 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 的纯 .NET 零耦合独立库布局与 [ADR-0026](0026-modern-rpg-toolchain-narrative-dsl-and-luban-pipeline.md) 的 Luban 表驱动配置管线，全面取代 [ADR-0027](0027-standalone-library-godot-addon-layout-and-mirror-sync.md)（独立子系统库顶层 `addons/` 插件、构建前镜像同步与单库空白 Godot 冒烟工程架构）。

## 决策

在当前单项目演进阶段，为避免“独立库 × 空白 Godot 测试工程 × 独立 Demo × 工具链适配器”导致的 $N \times M$ 工程膨胀与双轨配置负担，确立以下四项交付与清理决策：

1. **全仓独立子系统库统一以纯 .NET Library 交付，不拆建顶层独立库 `addons/` 插件**：
   - 全部独立子系统库（`Pal.Gameplay.GAS`、`Pal.Gameplay.Inventory`、`Pal.Gameplay.Interaction`、`Pal.Gameplay.Narrative`）统一以 `src/Pal.Gameplay.<Domain>/` 纯 .NET Library + `tests/Pal.Gameplay.<Domain>.UnitTests/` 纯 .NET 单元测试交付，遵守 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 全部物理零耦合护栏；
   - 不在仓库顶层维护独立子系统库 `addons/<addon_name>/` 插件或单库空白 Godot 冒烟测试工程（`tests/Pal.Gameplay.<Domain>.GodotTests/`）；项目侧高 ROI 编辑器工具（配装预览、战斗回放、Scene Indexer、Cue 舞台预览、DevTools）按需直接落在消费 Godot 工程内部。待未来切入第二个消费项目、产生真实跨项目插件分发需求时，再参考 [ADR-0027](0027-standalone-library-godot-addon-layout-and-mirror-sync.md) 历史方案评估独立 `addons/` 包装层。
2. **配置加载、投影与跨表静态校验统一收口至 Luban 工具链（`Pal.Gameplay.TableData`）**：
   - GAS 属性/效果/能力、物品/装备目录及跨表外键（如失效 `ItemId` / `TagId` / 文本键 / `CueId` 引用）的离线静态校验统一由 Luban 表驱动配置管线（`Pal.Gameplay.TableData`）负责；
   - 技能配置采用“Luban 表声明数据与参数 + 消费侧通过 `GasTableMapper.ToSpec` / `TableDatabase.ToGasSpec` 注入可选 `executorResolver` 绑定特异 C# 执行回调（`AbilityExecutionCallback` 委托，可直接适配 `IAbilityExecutionHandler.Execute`） + `CueId` 指向 Godot 原生 Cue 预设”三层分工，彻底消除手工 `.tres` 数值表单与独立库自造诊断面板；
   - 独立库内部的纯 .NET 校验器继续作为 `ToSpec()` 投影双保险与单元测试契约保留。
3. **多组件整合与 F5 交互验收统一收口至唯一综合示例工程 `samples/Pal.Rpg.Demo/`**：
   - 不再为每个独立库单独建立独立 Demo 工程（原单库 GAS Demo `#834` 关闭收口）；顶层 `samples/` 下以唯一综合示例工程 `samples/Pal.Rpg.Demo/`（`#866`）统一承载 `Pal.Gameplay.TableData`、`Pal.Gameplay.GAS`、`Pal.Gameplay.Inventory` 及后续子系统库的集成编排、按 F5 实机交互验收与纯 1.0 物理隔离。
4. **同步下线清理存量 GAS 插件与专属脚手架（全仓零历史特例）**：
   - 不为历史已合入的 `addons/pal_gameplay_gas/` 与 `tests/Pal.Gameplay.GAS.GodotTests/` 保留例外豁免；连同顶层 `addons/` 目录白名单、`ProjectTier.StandaloneLibraryGodotSmokeTest`、`SyncStandaloneAddonMirror` 校验器、`gas-godot` 专属构建入口、CI/影响分析特判与相关过时术语一并彻底移除，使四个独立子系统库在结构、护栏与验证口径上完全一致。

## 备选方案（Considered Options）

- **延续 [ADR-0027](0027-standalone-library-godot-addon-layout-and-mirror-sync.md) 为每个独立库新建 `addons/`、独立空白 Godot 冒烟工程与独立 Demo**：4 个独立库叠加配表与跨库组合后，会衍生出大量 `.csproj`、镜像同步目标、runsettings、护栏矩阵项与编辑器表格 UI，形成 $N \times M$ 维护负担，且与 Luban 统一校验和综合示例工程 `Pal.Rpg.Demo` 高度重叠，故放弃。
- **原地保留已合入的 `addons/pal_gameplay_gas/` 与 `tests/Pal.Gameplay.GAS.GodotTests/` 作为历史样板**：虽可避免一次清理改动，但会在全仓持续保留一套与 Luban 冲突的 `.tres` 双轨配置模型、30+ 处 `Pal.Build`/CI/护栏专属特判以及每次 `ci game` / `full` 必跑的额外无头 Godot 冒烟开销，造成长期历史负担与口径分裂，故放弃。
- **删去 `.tres` 模型但保留顶层 `addons/pal_gameplay_gas/` 改接 `Pal.Gameplay.TableData` 做独立试跑面板**：会导致 GAS Addon 反向依赖 `Pal.Gameplay.TableData`、继续维持整套 `SyncStandaloneAddonMirror` 与单库空白冒烟工程脚手架，且功能与 `samples/Pal.Rpg.Demo/`、`#798` 配装预览、`#801` 战斗回放及 `#849` 运行期 DevTools 明显重叠，故放弃。

## 后果（Consequences）

- **正面**：
  - 四个独立子系统库（GAS / Inventory / Interaction / Narrative）100% 口径统一，全仓零历史特例与零双轨配置源；
  - 清除 `Pal.Build` / `Makefile` / `affected-map.json` 中 30+ 处 `gas-godot` 与镜像同步专属逻辑，缩减无头 CI 开销与护栏维护面；
  - `Pal.Gameplay.TableData` 补齐 `executorResolver` 后，覆盖纯数据技能与特殊机制 C# Handler 技能的完整闭环。
- **权衡**：
  - 需执行一次跨目录与构建工具的清理变更，同步更新相关护栏单测与文档；
  - 未来若要将某个独立库打包分发给第二个外部 Godot 项目，届时再按实际需求补建薄 Godot `addons/` 包装层。
