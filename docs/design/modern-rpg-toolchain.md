# 现代 RPG 工具链与事件系统架构总览（Release 2.0）

> **受众**：人类维护者与代理 · **权威决策**：[ADR-0023](../adr/0023-standalone-gameplay-library-layout-and-guardrails.md)、[ADR-0026](../adr/0026-modern-rpg-toolchain-narrative-dsl-and-luban-pipeline.md)、[ADR-0028](../adr/0028-standalone-library-delivery-and-unified-sample-demo.md) · **规划地图**：GitHub Issues `#689` / `#761`。

本文档描述 `godot-pal` 面向现代 HD-2D RPG 开发的**核心子系统库、事件/叙事脚本体系、表驱动数据管线与高 ROI 编辑器提效插件**的整体边界与协作方式。

---

## 1. 设计原则与三层硬隔离

系统坚持**离线创作层 → 纯 .NET 确定性逻辑核 → Godot 表现外壳与提效插件**的三层隔离：

```text
[离线 / 编辑期创作层]
  ├── Luban 表驱动源表（.xlsx / CSV 数值表 + JSON 嵌套多态结构）──▶ 强类型 C# + 确定性 JSON + ref/path 校验
  ├── 纯文本剧本 DSL（.story：对白/分支/选项/走位/并行块）      ──▶ 纯 .NET 静态编译器 + IR
  └── Godot 原生空间与视听资产（.tscn 点位 / AnimationPlayer / Cue 预设）
            │
            ├── Scene Indexer 导出只读 Actor/Marker/Portal/Cutscene 清单喂给剧本编译器
            ▼
[纯 .NET 10 确定性逻辑核（零 GodotSharp 依赖）]
  ├── 四个零耦合独立库（Pal.Gameplay.*）：GAS / Inventory / Interaction / Narrative
  ├── 配表数据与显式投影库：Pal.Gameplay.TableData（单向引用独立库，零游戏业务依赖）
  └── 消费项目核心：角色养成推演 / BattleSession + EncounterDirector / 事件编排与存档
            │
            │ 单向只读事件流 / 异步动作请求 + 单调回执令牌
            ▼
[Godot 运行时与开发期提效插件]
  ├── 运行时：场景舞台、UI 壳（局部强类型 event）、ICueSink、AnimationPlayer
  └── 项目侧工具与合集示例：唯一综合示例 samples/Pal.Rpg.Demo/、配装预览、战斗回放、
            Cue 舞台预览、Scene 拓扑叠加层、#if DEBUG 章节书签与实时状态检查器
```

核心不变量：
1. **源格式顺应内容本质**：叙事/日常调度用纯文本剧本、重过场用 `AnimationPlayer`、海量数值用 Luban 结构化数据表（`.xlsx`/CSV + JSON）、空间/视听用 Godot 原生资产。
2. **可视化工具优先做“只读视图、校验器、预览台、调试器”**：避免在图形编辑器上重复造低效的源码录入轮子。
3. **确定性与离线可验**：全部逻辑核、跨表外键、场景点位断链与剧本编译均可在不启动游戏客户端的前提下离线验证。

---

## 2. 模块与工具矩阵

### 2.1 四个独立纯 .NET 子系统库（`Pal.Gameplay.*`）

遵循 [ADR-0023](../adr/0023-standalone-gameplay-library-layout-and-guardrails.md) 与 [ADR-0028](../adr/0028-standalone-library-delivery-and-unified-sample-demo.md)，全仓统一纯 .NET Library 交付，彼此零依赖、零引用游戏业务、纯核零 `GodotSharp`：

| 独立库 | 核心职责 | 配置数据来源 | 集成验收与项目侧配套工具 |
| :--- | :--- | :--- | :--- |
| `Pal.Gameplay.GAS` | 标签、属性集、效果实例与压制、能力、多来源输入锁 Tag | Luban 生成数据 → 显式 `ToSpec(executorResolver)`（支持按 `abilityId` 绑定游戏侧 C# 执行器） | 集成验收收口至综合示例 `Pal.Rpg.Demo` 与项目侧 DevTools / 战斗回放 |
| `Pal.Gameplay.Inventory` | 物品目录、稳定槽位容器、原子复合操作（含 `TryExchange`）、装备槽与静默快照 | Luban 生成数据 → 显式 `ToSpec()`（离线外键与静态校验归 Luban 工具侧） | 集成验收收口至综合示例 `Pal.Rpg.Demo` 与项目侧配装预览 / DevTools |
| `Pal.Gameplay.Interaction` | 主动调查与接触候选过滤、确定性排序、`Request / Session` 受管生命周期与离线静态校验 | Godot 场景节点所见即所得内联配置（`SceneInteractableNode` + `SceneInteractionOptionConfig` → 显式 `ToSpec()`）；显示文案、奖励与数值归 Luban 表驱动 | 集成验收收口至综合示例 `samples/Pal.Rpg.Demo`（`[Tool]` 原生编辑期告警、2D 交互验收舞台与 `make demo-verify` 无头自检）与后续 Scene Indexer 静态扫描 |
| `Pal.Gameplay.Narrative` | 纯文本剧本 DSL 编译器、不可变 IR、双层校验、`parallel`、步进 VM、`#line:id` | 纯文本 `.story` + 游戏注册 Schema + Scene Index | 只读流程图预览、无头剧本试跑/回放、诊断行号跳转、`AnimationPlayer` 过场衔接 |

#### 场景交互配置职责分界：Godot Editor 所见即所得 vs Luban 表驱动

遵循 [ADR-0026](../adr/0026-modern-rpg-toolchain-narrative-dsl-and-luban-pipeline.md) 与 [ADR-0028](../adr/0028-standalone-library-delivery-and-unified-sample-demo.md)，交互系统的静态配置不建立独立 `.tres` 表单体系，也不将空间摆放数据倒灌进表格，而是按内容本质划分为三层明确归属：

| 归属层 | 承载载体 | 负责内容 | 校验与运行方式 |
| :--- | :--- | :--- | :--- |
| **Godot Editor 所见即所得** | 场景内 `[Tool]` **场景交互宿主**（`SceneInteractionHost`）与**场景交互节点**（`SceneInteractableNode` + 内联 `SceneInteractionOptionConfig` 子资源） | 空间坐标与朝向、专用交互物理层触发区（`Area2D`）、场景内唯一 `InteractableId`、内联**交互行为**静态声明（`OptionId`、`AllowedSources`、`Priority`、`CompletionMode`）、`DefaultOptionId` 与 `CandidatePriority` | 显式 `ToSpec()` 复用纯 `.NET` `InteractableSpecValidator`，通过 Godot 原生 `_GetConfigurationWarnings()` 实时标黄报错；宿主负责同场景大小写不敏感查重与容错注册 |
| **Luban 表驱动配置管线** | `tabledata/` 源表与 `Pal.Gameplay.TableData` 生成的只读强类型配置 | 面向玩家的显示名称与提示文案（经 `l10n.TbText` **稳定文本键**解析）、宝箱奖励与掉落表、物品/技能数值、任务或解锁前置参数 | 离线 Luban 管线统一校验跨表外键（`ref`）、枚举/数值范围、文本键完整性与确定性 JSON 零漂移 |
| **游戏运行时逻辑层** | 非序列化委托与业务控制器（如 `DynamicOptionProvider`、探索/剧情调度器） | 运行期动态条件过滤（如锁门提示、踏板原地转真、宝箱已开状态）、空间传感器显式拉取时机、请求复验后的审批/拒绝及 `External` 会话完成/取消回执 | 严格遵守**空间传感器拉取边界**；物理回调绝不直接发请求或跑剧情，场景卸载统一经 `Clear()` 清空且单调句柄永不归零 |

### 2.2 四块高 ROI 开发期提效工具

1. **Luban 表驱动配表管线（`Pal.Gameplay.TableData`）**：
   - 跨平台 Luban（`v5.3.0`）随仓托管于 `tools/Luban/` 并挂入 `Makefile` / `tools/Pal.Build`，源表置于顶层 `tabledata/`（与 1.0 版权保护区 `data/` 物理隔离）。
   - **`.xlsx` / CSV** 承载扁平与数值/公式密集大表（物品、技能数值、敌人、成长曲线、商店、文本主表 `l10n.TbText`），保留公式与多 Sheet 调优体验；本地通过 `.gitattributes` + `Pal.Build tabledata textconv` 审阅完整公式与注释差异。
   - **JSON** 作为嵌套/多态结构的默认源格式（GAS 复合效果、遭遇战与 `EncounterDirector` 6 钩子规则、掉落池）。
   - 离线自动生成只读强类型 C#（`cs-dotnet-json`）与确定性 JSON 导出物一并入库，由 CI 双跑校验字节级确定性与零漂移，并强制执行跨表外键（`ref`）、枚举/范围、稳定文本键与资源 `path` 校验。
2. **Godot Scene Indexer 与视口拓扑叠加层**：
   - 扫描关卡场景中的 `ActorAnchor`、`NamedMarker`、`ScenePortal`、`AnimationPlayer`，导出只读场景空间索引供 `Narrative` 编译器离线查断链。
   - Editor 视口可开关叠加显示触发区、点位名称、传送门去向箭头与断链红标。
3. **Cue / VFX / 音频固定舞台预览插件**：
   - 将命中、受击、脚步、环境反馈抽象为强类型 `CueId` 预设（VFX、SFX 音池+随机音高、震屏、顿帧、运镜、伤害飘字时机）。
   - 在 Godot Editor 固定 2D/HD-2D 舞台一键连播并热调参数，免进游戏验证打击感。
4. **DevTools 与声明式章节书签插件（`#if DEBUG` 隔离）**：
   - 生产构建零残留。
   - 支持声明式 **Chapter Bookmark**，一键把场景、队伍、GAS 属性/Tag、背包与剧情 Flag 重置到任意章节或 Boss 战前状态。
   - 支持运行期实时检视与改写 GAS、背包、剧情 Flag 及测试开关。

### 2.3 中后期系统轻量前置挂点（暂不提前扩库）

- **本地化（i18n）与配音（VO）**：`Narrative` 首版自动生成稳定 `#line:id`，Luban 数值文本字段强制走稳定文本 Key。
- **任务追踪（Quest）**：由游戏侧强类型 Story Flag 与阶段结构驱动，后续按需叠加任务列表 UI。
- **商店与掉落（Shop / Loot）**：配置已纳入 Luban 表结构，运行时逻辑保持为消费项目轻量规则。
- **UI 焦点与导航栈**：保留统一 Modal Stack 边界，防止多弹窗与输入锁穿透。

---

## 3. 事件与剧本核心契约

### 3.1 探索期剧本（`Pal.Gameplay.Narrative`）

- **单一源格式 + 重过场委托**：95% 对白、分支、选项、走位、转身、表情、给物、写标记、切场、进战写在同一份纯文本 `.story` 文件中；5% 复杂多轨演出通过 `<<cutscene id>>` 调用 Godot `AnimationPlayer` 并等待回执。
- **并发汇合**：语言原生提供 `parallel { ... }` 块，所有并发子动作回执到齐后再推进下一指令。
- **强类型 Schema 与双层校验**：
  - 游戏向编译器注册强类型 `CommandSchema` / `QuerySchema`（含参数类型、外部引用域 `ActorRef/MarkerRef/ItemRef/TagRef/CutsceneRef` 与允许上下文 `Exploration`/`Battle`）。
  - **静态期**：强校验语法、参数个数与类型、上下文白名单、跳转断链及所有**字面量 ID**；动态绑定（`$self`、`$party_leader`、`$arg`）标记为 `RuntimeResolved`，静态期仅校验其声明类型，不查静态表、杜绝误报。
  - **运行期**：动态绑定解析失败时，`DEBUG`/测试构建 fail-loud 立即报错；发布构建安全跳过非致命演出指令或优雅中止并释放输入锁，绝不卡死玩家。
- **控制权、无回滚与 Skip Cutscene**：
  - 复用 GAS 多来源 Tag（`Input.Block.Exploration`）锁定输入，交接至战斗/切场时严格“先挂新来源、再撤旧来源”，全解锁时清空残留按键缓冲。
  - 不做通用脚本回滚事务，不做跨战斗暂停/恢复调用栈；异步动作携带单调递增令牌防重复与过期回执。
  - IR 首版区分**纯演出指令**与**必执行状态/终态指令**，玩家按跳过长过场时，VM 快进跳过台词/动画/等待，只执行状态变更并瞬移演员至终态点位。

### 3.2 战斗内导演（`EncounterDirector`）与事件派发分层

- **6 个确定性触发钩子**：`OnBattleStart`、`OnRoundStart`、`OnRoundEnd`、`OnHpBelow`、`OnBeforeAction`、`OnUnitDefeated`，配合纯状态条件与 `Once` 标记，直接作为 Luban 结构化数据挂在遭遇配置上。
- **内外严格分层的事件机制**：
  1. **战斗核内部**：严禁静态全局 EventBus 与散装多播 C# `event`。由单场 `BattleSession` 在钩子点**显式、同步、按确定性顺序**调用归属本场的 `EncounterDirector` 实例（零静态共享状态，保障千场多线程并发模拟与逐回合哈希回放）。
  2. **动作二分**：逻辑动作（施加/移除 GAS Effect 或 Tag、换 AI/形态、召唤增援、强制胜负撤退）并入确定性战斗管线；演出动作（调用 `Narrative` 战斗受限只读子集、切 BGM、发 Cue）仅写入单向只读 `BattleEvent` 流，无头批量模拟直接跳过表现耗时。
  3. **表现层内部**：Godot 战斗舞台的 HUD、飘字、镜头、音频联动按需使用战斗会话级强类型 C# `event`，随场景销毁自动释放。
