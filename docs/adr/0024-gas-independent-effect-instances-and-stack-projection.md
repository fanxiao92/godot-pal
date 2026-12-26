---
status: Accepted
date: 2026-12-26
---

# ADR-0024：GAS 效果采用独立效果实例与纯投影生效集/压制模型

- **现状文档**：领域术语见 [GLOSSARY.md](../../GLOSSARY.md)；对应设计入口为 `#785`（GAS 2/3）与上游决议 `#763`。
- **演进关系**：承接 GAS 1/3（`#805`）中极简公式的 `AttributeSet`（`(BaseValue + ΣAdd) × (1 + ΣMultiply)` 与 `Override`）及多来源引用计数的 `GameplayTagSet`，确立 GAS 2/3 效果层与运行态快照的核心结构边界。

## 决策

在 `Pal.Gameplay.GAS` 的效果层中，采用 **「单授予独立效果实例（`ActiveEffectInstance`）+ 纯规则投影（`EffectStackResolver`）」** 模型，将“单条授予的存活生命周期”与“同组多条实例中哪几条当前生效”彻底解耦：

1. **一条实例只代表一次独立授予**：每次成功施加持续效果都会创建一条独立的 `ActiveEffectInstance`（各自携带 `GrantHandle`、`GrantSource`、剩余步数与周期进度），绝不做跨来源的多合一层数槽；`AttributeSet` 与 `GameplayTagSet` 维持 GAS 1/3 的单一职责，不感知效果、时长或叠加规则。
2. **纯投影裁决生效集与压制态**：`EffectStackResolver` 仅依赖两个配置参数——`MaxStacks`（最大生效层数）与 `RefreshDuration`（重施是否刷新同组有限时长实例，绝不改动永久实例）——按确定性顺序（先授予优先）将同组存活实例划分为**生效集**与**压制态**。只有生效集向 `AttributeSet` / `GameplayTagSet` 挂载修饰器与标签并执行周期触发；压制态实例仅独立递减有限步数，待胜出者撤销或到期后自动补位生效。
3. **运行时状态快照不存内部句柄**：导出快照仅按原顺序保留不可推导状态（基础值、未排除的直接授予、存活 `ActiveEffectInstance` 进度与能力授予），不持久化内部内存 `GrantHandle`、不重复写入效果派生的修饰器/标签；恢复时先全量校验、再于单次 `BeginBatch()` 内按原顺序重放并允许宿主穿回外部单真源（如装备）后统一重算裁剪。

## 备选方案（Considered Options）

- **UE GAS 式单槽合栈（`StackCount` + 单一共享计时器）**：适合同质 Buff 叠层刷时长，但无法在「A 永久 + B 3 步、不可叠加」场景下保全 B 的独立寿命（撤销 A 后 B 必须继续走完剩余步数），强行兼容会逼出“有时单条、有时多来源合槽”的双重人格数据结构，故放弃。
- **在 `AttributeSet` 增加 UE `FAggregator` 风格互斥通道**：虽能处理纯属性修饰器互斥，但管不住周期触发（DoT/HoT）层数上限、多属性 Buff 的整体二选一与 `MaxStacks > 1` 的通用上限，还会迫使 GAS 1/3 已定稿的 `AttributeSet` 膨胀并把互斥规则分裂到属性与效果两层，故放弃。

## 后果（Consequences）

- **正面**：`AttributeSet`、`GameplayTagSet`、`ActiveEffectInstance` 与 `EffectStackResolver` 各自维持单一职责；持续修饰器、标签、免疫与周期触发作为一个整体同步生效或压制；同一套极简模型同时覆盖“永久 + 限时互斥补位”与“中毒叠层刷时长”，且不改动 GAS 1/3。
- **权衡**：效果容器需在施加、撤销、到期后根据生效集差集同步挂载/卸载派生修饰器与标签，并严格区分“直接授予”与“效果派生授予”以防快照重复导出；跨重启撤销统一依赖稳定 `GrantSource` 而非旧内存 `GrantHandle`。
