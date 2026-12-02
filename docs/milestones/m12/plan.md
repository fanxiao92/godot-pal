# M12 实施计划 · Godot GPU 实机分段 E2E 闭环、AI 驱动扩展契约、Reference Oracle 对照与 C1 余杭镇 P0/P1 清零

M12 交付面向 **C1 余杭镇完整主线闭环**（标题选「新的故事」→ 起床/客栈开场 → 余杭镇探索 → 十里坡/仙灵岛主线与首场真实剧情战斗 → 取药回客栈救婶婶、直至离开余杭镇前）的 Godot GPU 实机分段 E2E 闭环与面向 **C1–C8 全流程演进** 的可插拔驱动架构（`Observation → Policy → Action`）、离线 L1–L3 硬门禁 + L4 AI 语义视觉审阅与仓外 Reference Oracle 双端对照工作流，并将 C1 实玩暴露的 **P0 / P1 缺陷清零**。各实施票记录实际进度与证据。[M12 PRD #373](https://github.com/fanxiao92/godot-pal/issues/373) · [规划地图 #365](https://github.com/fanxiao92/godot-pal/issues/365) · [参考运行器决策 #368](https://github.com/fanxiao92/godot-pal/issues/368) · [核心架构与门禁决策 #369](https://github.com/fanxiao92/godot-pal/issues/369#issuecomment-7358289055) · [终稿决策 #370](https://github.com/fanxiao92/godot-pal/issues/370)

> **独立前置热修（不归属本 PRD）**：桌面包选「新的故事」标题菜单残留与黑屏已归因为主干既有缺陷（[#366](https://github.com/fanxiao92/godot-pal/issues/366)），单开独立热修票 [#372](https://github.com/fanxiao92/godot-pal/issues/372) 直入 `main` 先解除 [M11 PRD #355](https://github.com/fanxiao92/godot-pal/issues/355) 签收阻塞，仅作为 `M12-6`（`S0` 实机跑通）的原生 `blocked_by`。

## 里程碑完成条件

1. **统一 `Observation → Policy → Action` 驱动契约与 AI 扩展闭环。** 将执行输入、画面/状态采样与回放记录的 `GameplayDriver` 与决策源 `IPlaytestPolicy` 解耦；落地 `ScriptedYamlPolicy`（确定性主干 + C1 高层原语）与 `ExternalPolicyBridge`（本地进程外标准 JSON 协议 + `ReplayTrace` 离线复现），测试二进制零云端 LLM SDK/密钥耦合；在 **1 个受控 C1 子段** 验证 `ExternalPolicyBridge` AI 接入与 `ReplayTrace` 离线复现通过 L1–L3 门禁。
2. **C1 余杭镇主线 `S0–S5` 六段实机 GPU 串行接力闭环。** 按 `S0`（标题新游戏/`3.ogv`/梦境/客栈）→ `S1`（余杭镇探索/商店）→ `S2`（十里坡探索/学艺）→ `S3`（仙灵岛前段/迷宫/荷花池）→ `S4`（水月宫与 `WorldBattle` 首场真实剧情战斗/取药）→ `S5`（返程救婶婶至离开余杭镇前）完成全 6 段编排与跑通；每段末尾自动导出实测运行时存档检查点（`PlayerSaveV2` + 可选 `.RPG`），全量验收**强制串行接力**（禁止手写跳关作弊），本地调试支持单段断点续跑；`./pal.ps1` 具备跨进程全局串行锁，强制本地 Godot 与仓外 Reference Oracle 互斥串行。
3. **L1–L3 离线自动硬门禁全绿。**
   - **L1（引擎/脚本硬异常）**：退出码非 0、`Main.Failed`/`WorldLoadFailureTerminal`、Godot `SCRIPT ERROR`/Shader 编译失败/资源缺失、孤儿节点超阈全部 fail-closed；统一 `--filter` 与常规 YAML 模式摘要聚合；
   - **L2（`StateProbe` 业务与真实可见性不变量）**：补齐 `worldBattle.*`/`worldConfirm.*`/`shop.*`/`party.*` 与 `ui.*`/`compositor.*` 探针，强制校验模型状态与 Godot 真实 UI 可见性一致；
   - **L3（GPU 320×200 分区像素体检 + Diagnostic Bundle）**：`nonBlackPixelRatio`、`distinctColorBuckets` 及主视口 vs UI 叠层分区活跃度拦截“主画面全黑 + UI 残留”；合法全黑帧须显式声明 `allowBlackFrame: true`；运行时在 `.artifacts/` 自动产出只读 Diagnostic Bundle（`checkpoint-manifest.json`）。
4. **L4 语义视觉审阅、Reference Oracle 抽检仲裁与 C1 缺陷 P0/P1 清零。** 消费完整 Diagnostic Bundle 完成 L4 审阅，并通过仓外 `PAL_REFERENCE_RUNNER_DIR` 薄封装对照工具完成 C1 **6–8 个里程碑锚点**的画面/状态/音频三维度基线核验与争议仲裁；按 **P0 / P1 / P2 / 豁免（Exempt）** 四级标尺分流：首轮暴露的 **P0 / P1** 动态拆票修复并重跑 L1–L4 复核至 **P0 = 0、P1 = 0** 后锁定本机视觉基线金图（Golden Frame）；**P2** 统一建账入后续打磨清单。
5. **文档治理、全仓护栏与 AI/人工双重签收。** M12-0 落盘本计划、[ADR-0012](../../adr/0012-local-reference-oracle-and-isolation.md)、[ADR-0013](../../adr/0013-segmented-gpu-e2e-driver-and-four-layer-gates.md)、`AGENTS.md` / `reference/README.md` 合规修订、`GLOSSARY.md` `## Verification & Oracle` 术语节与 `docs/testing/verification-matrix.md` 更新；`./pal.ps1 test unit`、`./pal.ps1 test check-arch`（含能力账本零漂移、`Test-UnitBoundary`、`Test-PowerShellSyntax`、`PalFrontDoor.Tests`、`Test-RepoHygiene`）全绿，并完成下方 AI/人工双重签收。

## 工程与版权契约

- **三条不可松动合规红线**（详见 [ADR-0012](../../adr/0012-local-reference-oracle-and-isolation.md) 与 [AGENTS.md](../../../AGENTS.md)）：
  1. **GPLv3 隔离**：仓内 `reference/sdlpal/` 继续保持绝对只读、零编译产物、零运行态，任何 GPLv3 源码或产物永不链接、永不混入 `src/` C# 代码、不随桌面发布包分发；
  2. **版权资产与视觉证据隔离**：原版资产、仓外参考运行器截屏、`godot-pal` 真实资产截屏、Diagnostic Bundle、金图基线与双端对比图仅存本机外置目录或本地 `.artifacts/`（受 `.gitignore` 保护），永不提交 Git、永不上传 GitHub Issue/PR（远端仅回填脱敏文字结论与数值指标）；
  3. **云端 CI 零依赖**：云端 CI 始终零原版资产、零参考运行器、零云端 LLM 密钥。
- **架构与引擎边界**（详见 [ADR-0013](../../adr/0013-segmented-gpu-e2e-driver-and-four-layer-gates.md)）：`src/Pal.Core` 保持纯 .NET 零 Godot 依赖；严禁修改 `src/Pal.Game/Scripts/Resources/` 既有 `.tres` 绑定；本地 Godot / GdUnit / 资源准备与仓外 Reference Oracle 经 `./pal.ps1` 跨进程锁强制全局串行，异常即刻保留现场停止、门内不自动重试。
- **领域术语与验证**：核心验证概念与术语定型于 [GLOSSARY.md](../../../GLOSSARY.md#verification--oracle)；验证档位与护栏见[验证矩阵](../../testing/verification-matrix.md)。

## 实施票与直接依赖

选票时以 GitHub 原生 `blocked_by` 为准；`M12-8` 若在首轮 L4 审阅中发现 P0/P1 实玩缺陷，将动态拆出对应修复子票挂入本 PRD 并设为 `M12-9` 的前置阻塞。

| 实施票 | 可独立验收的交付 | 直接前置（原生 `blocked_by`） |
| --- | --- | --- |
| [M12-0 #374](https://github.com/fanxiao92/godot-pal/issues/374) | 落盘 `docs/milestones/m12/plan.md`、2 份架构 ADR（ADR-0012、ADR-0013）、`AGENTS.md`/`reference/README.md` 合规修订、`GLOSSARY.md` 术语补录与 `docs/testing/verification-matrix.md` 更新 | 无（PRD 获批即可开工） |
| [M12-1 #375](https://github.com/fanxiao92/godot-pal/issues/375) | `pal.ps1` 跨进程全局串行锁、L1 异常捕获与 `--filter` 摘要聚合统一、L2 世界战役与 Godot 真实 UI/合成器可见性探针 | [#374](https://github.com/fanxiao92/godot-pal/issues/374) |
| [M12-2 #376](https://github.com/fanxiao92/godot-pal/issues/376) | L3 GPU 320×200 分区像素体检器（含 `allowBlackFrame: true`）与本地 `.artifacts/` 只读 Diagnostic Bundle 产线 | [#375](https://github.com/fanxiao92/godot-pal/issues/375) |
| [M12-3 #377](https://github.com/fanxiao92/godot-pal/issues/377) | `Observation → Policy → Action` 驱动解耦、`ScriptedYamlPolicy` C1 高层原语与 `Segment Checkpoint` 串行接力/断点续跑 | [#375](https://github.com/fanxiao92/godot-pal/issues/375) |
| [M12-4 #378](https://github.com/fanxiao92/godot-pal/issues/378) | `ExternalPolicyBridge` 进程外 JSON 协议、`ReplayTrace` 离线复现与 1 个受控 C1 子段 AI 闭环验证 | [#377](https://github.com/fanxiao92/godot-pal/issues/377) |
| [M12-5 #379](https://github.com/fanxiao92/godot-pal/issues/379) | 仓外 Reference Oracle（`PAL_REFERENCE_RUNNER_DIR`）薄封装本机对照工具与 L4 结构化审阅报告消费契约 | [#374](https://github.com/fanxiao92/godot-pal/issues/374)、[#376](https://github.com/fanxiao92/godot-pal/issues/376) |
| [M12-6 #380](https://github.com/fanxiao92/godot-pal/issues/380) | 编排并跑通 C1 `S0–S2`（片头/客栈/余杭镇/十里坡）串行接力实机 GPU E2E | [#376](https://github.com/fanxiao92/godot-pal/issues/376)、[#377](https://github.com/fanxiao92/godot-pal/issues/377)、[独立热修 #372](https://github.com/fanxiao92/godot-pal/issues/372) |
| [M12-7 #381](https://github.com/fanxiao92/godot-pal/issues/381) | 编排并跑通 C1 `S3–S5`（仙灵岛/首场真实剧情战斗/救婶婶收束）串行接力实机 GPU E2E | [#380](https://github.com/fanxiao92/godot-pal/issues/380) |
| [M12-8 #382](https://github.com/fanxiao92/godot-pal/issues/382) | 执行 C1 首轮 L4 视觉审阅与 Reference Oracle 6–8 锚点抽检，动态拆分 P0/P1 修复子票并建账 P2 | [#379](https://github.com/fanxiao92/godot-pal/issues/379)、[#381](https://github.com/fanxiao92/godot-pal/issues/381) |
| [M12-9 #383](https://github.com/fanxiao92/godot-pal/issues/383) | C1 实玩缺陷 P0/P1 清零复核、锁定本机金图基线、全仓护栏核查与双重签收报告交付 | [#378](https://github.com/fanxiao92/godot-pal/issues/378)、[#382](https://github.com/fanxiao92/godot-pal/issues/382)（及动态 P0/P1 修复子票） |

## AI / 人工双重签收清单

M12-9 自动化复核完成后，由代理完成 A1–A4 并提交脱敏报告，由维护者完成 H1–H3 并在 [PRD #373](https://github.com/fanxiao92/godot-pal/issues/373) 评论填写最终签收结论。

| 编号 | 责任方 | 签收项 | 验收判据 |
| --- | --- | --- | --- |
| A1 | AI（代理） | C1 `S0–S5` 串行接力 L1–L3 硬门禁全绿 | 全 6 段严格消费前段实测存档检查点，L1 零异常、L2 模型与 UI 真实可见性一致、L3 零未声明黑屏与主画面全黑残留 |
| A2 | AI（代理） | 受控 C1 子段 AI 驱动与 `ReplayTrace` 离线复现 | `ExternalPolicyBridge` 成功驱动至少 1 个受控 C1 子段并录得 `ReplayTrace`，离线回放无需外部模型即可通过 L1–L3 门禁 |
| A3 | AI（代理） | L4 语义审阅 P0/P1 清零与金图锁定 | 最新 Diagnostic Bundle 复核确认 `P0 = 0 / P1 = 0`，所有 P2 均已建账，本机金图基线已锁定于本地忽略目录 |
| A4 | AI（代理） | 全仓测试与原生护栏 | `./pal.ps1 test unit`、`./pal.ps1 test check-arch`（能力账本零漂移、`Test-UnitBoundary`、`Test-PowerShellSyntax`、`PalFrontDoor.Tests`、`Test-RepoHygiene`）全绿 |
| H1 | 人工（维护者） | 本机 Reference Oracle 6–8 锚点对照抽检 | 核验 `PAL_REFERENCE_RUNNER_DIR` 生成的双端并排对照图与音频表现无 P0/P1 偏差 |
| H2 | 人工（维护者） | L4 审阅结论与 P2/豁免项核验 | 确认 P0/P1 清零结论、P2 打磨账本与豁免项判定合理，无遗漏阻断问题 |
| H3 | 人工（维护者） | 版权合规与最终签收 | 确认零原版/派生版权资产或截图进入 Git 与远端 Issue/PR，在本 PRD 评论填写最终签收结论 |

## 范围边界

直接在 M12 覆盖 C2–C8 全 8 章通关验收与长程自主探索策略、云端 CI 接入原版版权资产或外部参考运行包、为 `sdlpal` 维护重型自动化驱动、将 M11 桌面签收与 M12 混为一谈，以及现存 4 张 LRA 编排器工程票（#208、#219、#220、#229）均不在 M12 范围内。
