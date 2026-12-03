# ADR-0013：分段实机 GPU E2E 可插拔驱动契约与 4 层解耦异常门禁

- **状态**：Accepted
- **日期**：2026-12-03
- **关联规格**：[M12 规格（PRD）#373](https://github.com/fanxiao92/godot-pal/issues/373)（[规划地图 #365](https://github.com/fanxiao92/godot-pal/issues/365)、[根因研究 #366](https://github.com/fanxiao92/godot-pal/issues/366)、[核心架构与门禁决策 #369](https://github.com/fanxiao92/godot-pal/issues/369#issuecomment-7358289055)）

## 背景

在 M11 桌面实测中暴露出「选『新的故事』后标题菜单未隐藏且进入纯黑屏」等既有运行时缺陷（[#366](https://github.com/fanxiao92/godot-pal/issues/366)），既有自动化验证未能捕获的根源在于：

1. 既有 E2E 运行器将输入执行与 YAML 步骤编排紧耦合，且部分章节套件（如 `M10B5`）全程无截帧、无像素体检，`--filter` 过滤模式未统一汇总报告；
2. `StateProbe` 偏向模型层状态，缺少 Godot 真实 UI 节点可见性与合成器状态探针，无法拦截「模型已切态但 UI 残留遮挡」；
3. 单一全黑帧判断难以拦截「主视口全黑 + 局部标题菜单/UI 残留」，且缺少向后续 C1–C8 AI 自主游玩平滑演进的解耦接口。

## 决策

### 1. 统一 `Observation → Policy → Action` 同构驱动契约

- 将实机驱动拆分为职责单一的两层：
  - **GameplayDriver（实机驱动器）**：负责真实输入注入、按生产更新边界等待、320×200 画面截帧、`StateProbe` 采样、L1–L3 检查执行、Diagnostic Bundle 落盘与 `ReplayTrace` 录制；
  - **IPlaytestPolicy（游玩策略）**：接收结构化 `Observation`（帧路径 + `StateProbe` + 当前子目标），输出标准动作指令 `PlaytestAction`。
- 落地两种标准实现，且测试二进制**零云端 LLM SDK / 密钥耦合**：
  1. **`ScriptedYamlPolicy`**：承载确定性分段剧本与 C1 高层原语（地图寻路与 NPC/热区交互、`0x000A` 确认框、商店、`WorldBattle` 真实战斗驱动、过场等待/跳过），作为默认离线可复现主干；
  2. **`ExternalPolicyBridge`**：通过本地进程外标准 JSON 协议（stdin/stdout）对接外部 AI Agent，并自动录制可离线重放的 `ReplayTrace`，使后续回归不依赖外部模型即可复现。

### 2. 分段检查点（Segment Checkpoint）串行接力与全局串行锁

- 将 C1 余杭镇主线按真实脚本边界切分为 `S0–S5` 六段，每段末尾自动导出实测运行时存档检查点（`PlayerSaveV2`，并可选同步导出兼容原版 `.RPG` 供 Reference Oracle 对照）。
- **全量验收强制串行接力**：下一段必须消费上一段实测导出的存档，严禁以手写跳关存档替代接力；本地调试允许从单段缓存检查点断点续跑。
- **`./pal.ps1` 跨进程全局串行锁**：所有本地 Godot / GdUnit / 资源准备与仓外 Reference Oracle 入口通过跨进程互斥锁强制独占串行，消除瞬时进程检测竞态窗口，冲突时 fail-closed。

### 3. 4 层解耦异常门禁（L1–L3 离线自动硬门禁 + L4 独立语义审阅）

- **L1（引擎/脚本硬异常，自动 fail-closed）**：进程退出码非 0、`Main.Failed` / `WorldLoadFailureTerminal`、Godot `SCRIPT ERROR` / Shader 编译失败 / 资源缺失日志、孤儿节点超阈；统一 `--filter` 与常规 YAML 模式的 `run-summary.json` 聚合。
- **L2（`StateProbe` 业务与真实可见性不变量，自动 fail-closed）**：补齐 `worldBattle.*` / `worldConfirm.*` / `shop.*` / `party.*` 及 `ui.*` / `compositor.*` 真实节点可见性探针，强制校验模型状态与 Godot UI 可见性一致。
- **L3（GPU 320×200 分区像素体检与 Diagnostic Bundle，自动 fail-closed）**：以 `nonBlackPixelRatio`、`distinctColorBuckets` 与主视口 vs UI 叠层分区活跃度拦截纯黑屏及“主画面全黑 + UI 残留”；合法全黑转场帧须显式声明 `allowBlackFrame: true` 才豁免；运行时在本地 `.artifacts/` 自动产出只读 Diagnostic Bundle（`checkpoint-manifest.json`）；金图基线仅在首轮 L4 审阅确认 `P0 = 0 / P1 = 0` 后才于本机锁定。
- **L4（AI 语义视觉审阅 + Reference Oracle 仲裁，独立离线阶段）**：与 GPU 执行进程彻底解耦，消费只读 Diagnostic Bundle 输出按 P0/P1/P2/豁免分级的结果报告，存疑项交由 [ADR-0012](0012-local-reference-oracle-and-isolation.md) 的 Reference Oracle 复现仲裁。

## 备选方案与放弃原因

### 方案 B：在 Godot 测试进程内直接调用云端 LLM API 做在线视觉验收（放弃）

- 会将网络波动、API 限流、模型非确定性与凭据管理直接耦合进测试二进制，违背“二态 0/1、离线可复现、门内不自动重试”的验证底线。通过 `ExternalPolicyBridge` + `ReplayTrace` 与解耦的 L4 Diagnostic Bundle，既保留 AI 探索与语义审阅能力，又守住核心测试的完全离线与确定性。

### 方案 C：仅靠单一长脚本从开局跑到 C1 结尾而不做分段检查点（放弃）

- 单条超长剧本在定位中后段缺陷时排障成本极高，且难以局部断点调试与逐段对接 Reference Oracle；`S0–S5` 串行接力检查点同时兼顾“全量防作弊连续性”与“本地单段可调试性”。

## 后果与权衡

- **收益**：离线 L1–L3 硬门禁可在每次 GPU 回归中稳定拦截引擎报错、UI/模型脱节与分区黑屏；`Observation → Policy → Action` 为 C2–C8 演进提供统一接口；L4 审阅与 Reference Oracle 解耦保持测试二进制纯净。
- **代价**：新增跨进程锁、L3 分区像素统计与 Diagnostic Bundle 产线增加了一定工程维护面，且分段剧本需随原版脚本实际触发边界精准编排；本地 GPU 与 Reference Oracle 严格串行会拉长单次全量 C1 验收耗时，但换取了确定性与零竞态。
