# 数据、事件脚本与世界存读档

> **受众**：人类维护者 · **代码真源**：`tools/Pal.Extract`、`src/Pal.Core/Events`、`src/Pal.Core/Save`、`src/Pal.Core/Dialogue`（实时能力覆盖以代码与 `make check-ledger` 为准）。

## 1. 原版数据表与离线转写边界

原版《仙剑奇侠传 1998 柔情版》（WIN95）的静态数据、场景定义、文本与事件字节码分散在 15 个 MKF 归档及伴生文件（`WORD.DAT`、`M.MSG`）中。本系统采用**离线解析 + 原生打包**的硬隔离：

- **解析唯一归属**：原始 MKF 归档与二进制结构解析只存在于离线工具 `tools/Pal.Extract`；游戏运行时（`Pal.Game` / `Pal.Core`）永不直接读取原始 MKF。
- **词表与消息表分离**：原版短词条（角色、物品、仙术、菜单项名称，存于 `WORD.DAT`）与对白/说明正文（存于 `M.MSG` + `SSS.MKF` 索引）在离线转换后保持分离，分别映射为运行时只读词典与语言消息包（`DialogueLanguagePackage`）。
- **静态数据与运行时状态分离**：离线管线产出只读战役初始数据（对象、场景、物品、仙术、敌人、商店、脚本等），运行时通过不可变基线叠加可变世界状态，确保初始数据永不被污染。

## 2. 事件脚本：忠实低层转写与执行模型

原版事件层不是结构化脚本语言，而是基于全局指令表的低层字节码。系统遵循**反汇编而非反编译**原则：

- **忠实低层转写**：离线工具将每条原始字节码转写为保留原始地址、跳转目标、操作数与顺序后继的具名指令表示，不试图恢复高级 `if`/循环或重构控制流，避免在忠实移植阶段引入语义偏差。全量 opcode 支持状态由 `OpcodeCapability` 与 `CapabilityLedgerExporter` 实时导出（运行 `make check-ledger` 校验），文档不维护静态明细表。
- **双执行入口（`trigger` vs `auto`）**：
  - **触发脚本（`trigger`）**：由玩家调查（Search）、踩踏（Touch）、场景进入或事件调用触发，经 `TriggerScriptSession` 与 `SharedScriptInterpreter` 按步推进，支持可暂停的等待（对话、移动、演出、战斗交接）。
  - **自动脚本（`auto`）**：随场景刷新周期（`ScriptUpdateClock`）持续驱动事件对象的自主移动、巡逻与外观切换，由 `DynamicEventSession` 调度。
- **只读 `ScriptDesc` 求值**：物品与仙术说明复用原版描述脚本，但统一通过 `TriggerEventCollection.EvaluateReadOnlyScriptDesc` 执行受限只读求值——仅采集对话文本，遇任何状态变更指令立即中止，保证零世界状态副作用。
- **纯 .NET 只读巡检**：借助纯核心规则（如 `StaticSceneRules` 与 `FindSearchTarget`），`make inspect` 可在不启动 Godot 的情况下直接离线查询场景转移图、寻路/交互可达性与全剧本语料。

## 3. 世界状态与稀疏增量存读档

多场景世界与存读档的所有权严格收敛在 `Pal.Core`：

- **全局世界容器（`DynamicEventWorld`）**：统一持有当前场景、队伍编成与坐标、角色属性与装备、背包与金钱、全局进度标记以及各场景事件对象的可变状态。场景切换采用两阶段确定性交接与卸载，避免跨场景悬空引用。
- **稀疏增量存档（`PlayerSaveRestorePlan` / `PlayerSaveWorldRestorePlan`）**：
  - 五槽玩家存档仅序列化相对于战役初始基线的稀疏差异与当前运行时状态，不复制整张静态世界数据表。
  - 存盘入口由 `ExplorationSaveGate` 守卫，确保仅在合法探索稳态下允许写入，拒绝在脚本执行中或战斗过渡态落盘。
  - 读档时按确定性恢复计划先重置基线再应用稀疏差异、重建队伍/装备/场景状态，对格式不合法或版本不兼容的旧档实行 fail-closed 拒绝。
- **宿主 I/O 边界**：`Pal.Core` 仅负责存档模型的序列化、校验与恢复计划；物理文件读写由 `Pal.Game` 经 `user://`（在本地开发中受 worktree 级目录隔离保护）完成。
