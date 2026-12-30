---
status: Accepted
date: 2026-12-29
---

# ADR-0026：现代 RPG 工具链架构——统一纯文本剧本 DSL、Luban 表驱动配表与战斗导演分层

- **现状文档**：系统工具链全景与模块契约见 [docs/design/modern-rpg-toolchain.md](../design/modern-rpg-toolchain.md)；独立子系统库护栏见 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 与 [ARCHITECTURE.md](../../ARCHITECTURE.md)。
- **演进关系**：基于 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 确立的四独立纯 .NET 子系统库布局与零游戏耦合护栏，从第一性原理重新确立 Release 2.0 的创作源格式与研发提效工具链：以 `Pal.Gameplay.Narrative` 取代原纯对话节点图定位的 `Pal.Gameplay.Dialogue` 槽位；将数值/关系配置从手工 `.tres` 表单迁移至 Luban 表驱动配表管线（`Pal.Gameplay.TableData`）；补齐战斗内 `EncounterDirector`、场景点位索引、Cue 舞台预览与开发期章节书签工具链。

## 决策

围绕“单人 + AI Agent 协同开发现代 HD-2D RPG”的核心研发效率与确定性测试不变量，确立以下五项长期架构决策：

1. **创作源格式顺应内容本质，数据与表现分流**：
   - **95% 叙事与日常事件调度**（对白、条件、选项、角色走位/转身/表情、给扣物、写标记、切场景、进战斗）统一采用**纯文本剧本 DSL** 作为单一源格式，彻底消除“对话系统”与“事件脚本系统”两张皮；节点图降级为 Godot Editor 内的**只读流程图预览与试跑面板**，不再作为可腐烂的源格式。
   - **5% 复杂多轨过场演出**（多人卡点走位、运镜曲线、光影粒子）不自造 Timeline，直接复用 Godot 原生 `AnimationPlayer`，剧本通过异步过场指令等待其完成回执。
   - **海量数值与关系密集型配置**（GAS 技能/效果/属性数值、物品/装备、角色成长、敌人、遭遇战与战斗导演规则、商店/掉落）统一采用 **.NET 10 原生 Luban 表驱动配表管线**（跨平台工具随仓托管于 `tools/Luban/` 并挂入 `Makefile` / `tools/Pal.Build`），按数据形状混用数据源：**扁平数值/公式/多 Sheet 大表优先用 `.xlsx`（简单扁平表亦可用 CSV），复杂嵌套/多态结构默认用 JSON**；离线生成只读强类型 C#（`Pal.Gameplay.TableData`）与确定性 JSON 导出物一并入库，配合本地 `.xlsx` `textconv`、入库导出 JSON Diff、双跑字节级确定性 CI 门禁及跨表 `ref` 外键、枚举/范围、稳定文本键与资源 `path` 校验，取代海量手工 `.tres` 数值表单。
   - **空间与视听表现资产**（关卡 `.tscn`、Sprite/Shader/VFX、Cue 预设、AnimationPlayer 过场）保留在 Godot 原生资产体系。

2. **独立纯 .NET 库 `Pal.Gameplay.Narrative` 与双层校验契约**：
   - 将原 `Pal.Gameplay.Dialogue` 独立库槽位升级为 **`Pal.Gameplay.Narrative`**（遵守 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 全部零耦合与无头独立验收护栏）。
   - 库仅提供：极简强类型剧本 DSL 编译器、不可变 IR、原生 `parallel { ... }` 并发汇合块、确定性步进 VM、自动稳定 `#line:id` 文本键（为未来 i18n/配音预留）、以及 Godot 只读流程图/试跑插件。
   - 游戏侧向编译器注册强类型 `CommandSchema` / `QuerySchema`（含参数类型、外部引用域及 `Exploration`/`Battle` 上下文白名单），并实行**双层校验**：
     - **静态编译期**：强制校验语法、参数个数与类型合约、上下文白名单、跳转断链与所有**字面量 ID**（配合 Godot **Scene Indexer** 导出的只读 `Actor/Marker/Portal/Cutscene` 点位清单实现离线跨场景断链检查）；`$self` / `$party_leader` / `$arg` 等动态目标标记为 `RuntimeResolved`，仅静态校验其声明类型，杜绝误报。
     - **运行期解析**：动态引用解析失败时，`DEBUG`/测试构建 fail-loud 报错定位；发布构建按策略跳过非致命演出指令或优雅中止并释放输入锁，绝不卡死玩家。

3. **统一剧本的控制权锁定、无回滚提交与长过场跳过（Skip Cutscene）**：
   - 剧本运行期复用 `Pal.Gameplay.GAS` 多来源 `GameplayTag`（`Input.Block.Exploration`）管控探索输入锁；向战斗/切场交接时严格“先挂新来源、再撤旧来源”，全解锁时清残留按键缓冲。
   - 不建设通用脚本回滚事务与跨战斗暂停/恢复调用栈；所有异步动作带单调递增回执令牌防重入与过期回执；状态变更一经执行即生效不回滚。
   - 在 IR 首版显式区分**纯演出指令**与**必执行状态/终态指令**，使长过场天然支持一键跳过（VM 快进跳过台词/动画/等待，仅执行必执行状态变更并瞬移演员至终态点位）。

4. **战斗内 `EncounterDirector` 与内外分层事件派发**：
   - 战斗内事件不混用探索地图事件引擎，而是作为 Luban 结构化规则挂在遭遇配置上，首版收敛为 6 个确定性钩子（`OnBattleStart`、`OnRoundStart`、`OnRoundEnd`、`OnHpBelow`、`OnBeforeAction`、`OnUnitDefeated`）与 `Once` 标记。
   - **严格事件分层**：
     - **战斗核内部**：禁止使用静态全局 EventBus（破坏多线程并行批量模拟）与散装多播 C# `event`（执行顺序隐式脆弱、易重入）；由单场 `BattleSession` 实例在钩子点**显式、同步、按确定性顺序**调用归属本场的 `EncounterDirector` 实例；逻辑动作（GAS Effect/Tag、召唤、换 AI/形态、强制胜负撤退）并入确定性管线，演出动作（调用 `Narrative` 战斗受限只读子集、切 BGM、发 Cue）仅写入事件流，无头模拟跳过表现耗时。
     - **战斗核 → 表现层**：保持单向只读 `BattleEvent` 流。
     - **表现层内部**：Godot 战斗 HUD/音频/特效联动按需使用战斗会话级的强类型 C# `event`，随场景销毁自动释放。

5. **补齐四块高 ROI 开发期提效插件（生产零残留隔离）**：
   - **Luban 配表与静态校验管线**（数据提效）；
   - **Godot Scene Indexer 与视口拓扑叠加层**（离线空间点位静态校验 + 视口可视化触发区/Marker/传送门连线与断链红标）；
   - **Cue / VFX / 音频固定舞台预览插件**（免进游戏一键热调技能命中、震屏、顿帧、音效与飘字节奏）；
   - **DevTools 与声明式章节书签插件**（严格 `#if DEBUG` 隔离，一键重置场景/队伍/GAS/背包/Flag 至任意章节或 Boss 战前快照，并支持运行期实时状态检视与修改）。

## 备选方案（Considered Options）

- **坚持以 Godot `GraphEdit` 节点图作为对话源格式、并在外层另建一套事件序列系统**：在写长台词与高频“对白 + 走位 + 镜头”交织戏时需在两套工具间反复切换，节点图含坐标与连线 GUID 易产生 Git 合并冲突，AI Agent 难以高精度直接编辑，且自研维护手感良好的图形编辑器成本极高，故放弃作为源格式（保留为只读可视化视图）。
- **直接集成第三方叙事引擎（Yarn Spinner / Ink）或 Godot GDScript 插件（Dialogic / Dialogue Manager）**：GDScript 插件与仓库纯 C# / `.NET 10` 纯核边界割裂；Yarn Spinner / Ink 虽成熟，但命令参数默认弱类型字符串，原生缺少 `parallel` 演出汇合块、战斗上下文白名单与跨 Luban/Scene Indexer 的编译期强类型校验，二次魔改与上游版本耦合成本高于自研约千行级极简纯 .NET DSL。
- **所有数值配置继续手工维护为 Godot `.tres` 文件**：在 10 条数据时直观，但在上百条技能、物品、敌人、成长曲线下极难横向对比调平衡，且 AI 批量编辑 `.tres` 易破坏 `ExtResource`/UID 引用；改用 Luban 表驱动源表（`.xlsx` / CSV + JSON）配入库导出 JSON 与本地 `textconv`，可兼得表格公式调优、纯文本 PR Diff、AI 友好与工业级跨表外键校验。
- **全仓强制禁用 `.xlsx`、仅允许 CSV + JSON**：虽然避免了二进制源表，但 CSV 缺失电子表格公式、多 Sheet、筛选冻结与 Luban 复合列展开能力，在成长曲线与经济数值平衡期反而削弱了 Luban 的核心生产力；借助入库导出 JSON 提供 100% 生效数据的纯文本 PR 审阅面与双跑字节级确定性门禁，并辅以本地 `.xlsx` `textconv` 驱动即可兼得两者优势。
- **战斗内使用全局静态 EventBus 或多播 C# `event` 驱动战中脚本**：全局静态总线会破坏离线多线程并发千场强度模拟的零共享状态前提，多播 `event` 的订阅顺序隐式依赖与回调重入风险会破坏确定性哈希回放，故改为归属单场战斗实例的显式同步 `EncounterDirector` 派发。

## 后果（Consequences）

- **正面**：叙事与事件调度合二为一，人类编写与 AI 协同效率大幅提升；Luban + Scene Indexer + 双层剧本校验把大量运行期才能发现的断链、拼写错误和数值外键错误前移到离线编译/CI 期；Cue 舞台预览与章节书签大幅压缩迭代反馈回路；战斗核保持 100% 确定性与线程安全。
- **权衡**：需要维护一套精简的 `Pal.Gameplay.Narrative` 词法/语法编译器（须严守语法克制，防止膨胀为通用编程语言），并引入 Luban 作为离线构建期导表工具；既有的 GAS 3/3、Inventory 3/3 与原 Dialogue 设计单需同步对齐本架构决策。
