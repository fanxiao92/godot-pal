# 文档导航

项目概览、技术基线与 `./pal.ps1` 常用命令见根目录 [README.md](../README.md)；当前态三段管道、物理模块拓扑与编译期机械护栏见根目录 [ARCHITECTURE.md](../ARCHITECTURE.md)；代码派生的实时指令/模块支持状态见 [`sdlpal` 对位与能力账本](generated/capabilities-ledger.md)。文档按职责归类，动态任务进度与远端状态以 GitHub Issues 与实时 CI 为准。

## 测试与验证：`testing/`（4 篇）

- [验证矩阵](testing/verification-matrix.md)：**唯一当前态权威入口** —— 层（Layer）与档（Tier）术语、改动 → 档位 → `./pal.ps1` 命令 → 证据速查表、双平台覆盖边界与 T3 显式触发规则。
- [Game 测试分层与 SceneRunner](testing/game-test-layers.md)：新增、迁移或排查 `tests/Pal.Game.Tests` 用例时的生命周期、输入、更新边界与隔离规则。
- [时序与外部调度延迟](testing/time-boundaries.md)：改动业务时间、输入更新边界、断言变异或排查调度偶发时必读。
- [合并保护操作说明](testing/merge-protection.md)：`main` 分支经典合并保护的当前配置（`dotnet` / `prepare` / `game`）与受控修改/回读守则。

测试失败分类与异常停止顺序见 [测试异常处理规则](agents/test-diagnostics.md)。

## 架构决策记录：`adr/`

- [ADR-0001：原版事件采用忠实低层转写](adr/0001-faithful-event-transcription.md)
- [ADR-0002：第一阶段采用 Unit-only 默认反馈与测试合并门槛](adr/0002-unit-only-first-stage.md)（`Superseded by ADR-0005`）
- [ADR-0003：Unit 默认反馈信任原生工具，不重复构建审计框架](adr/0003-native-unit-feedback.md)（`Superseded by ADR-0005`）
- [ADR-0004：数据层与脚本层分层转写](adr/0004-data-and-script-layers.md)
- [ADR-0005：M7 验证基建重构与四档分层模型](adr/0005-m7-verification-infrastructure.md)
- [ADR-0006：游戏测试拆出 `tests/Pal.Game.Tests` 并切回官方 GdUnit4 包](adr/0006-split-game-tests-and-official-gdunit.md)
- [ADR-0007：T3 真实资源 GPU 端到端回归与仓库外共享缓存](adr/0007-t3-gpu-e2e-and-shared-asset-cache.md)
- [ADR-0008：原生 Harness、模块拓扑与编译期架构机械护栏](adr/0008-native-harness-and-architecture-guardrails.md)
- [ADR-0009：M9 音视频离线合成、路线 C 索引调色板离屏渲染与 WIN95 演出基线](adr/0009-m9-audio-video-and-indexed-lut-rendering.md)
- [ADR-0010：Windows x64 纯引擎空壳分发与外部原生 `.pck` 资产挂载](adr/0010-windows-shell-export-and-external-pck-assets.md)
- [ADR-0011：外部原生资产瘦身（运行期 RIX/OPL2 实时合成、剥离 Legacy 纹理与压缩 `.res`）](adr/0011-external-asset-size-optimization.md)
- [ADR-0012：仓外本机参考运行器（Reference Oracle）与 GPLv3 / 版权隔离边界](adr/0012-local-reference-oracle-and-isolation.md)
- [ADR-0013：分段实机 GPU E2E 可插拔驱动契约与 4 层解耦异常门禁](adr/0013-segmented-gpu-e2e-driver-and-four-layer-gates.md)
- [ADR-0014：战斗随机数改用原版公式，并随战斗开局数据导出状态](adr/0014-original-lcg-battle-random-and-snapshot-state.md)
- [ADR-0015：战斗逻辑与表现分离，逻辑只认“战斗开局数据”](adr/0015-battle-consumes-battle-setup-only.md)

领域术语见根目录 [GLOSSARY.md](../GLOSSARY.md)。

## 实施计划：`milestones/`

开始或回溯某个里程碑时，结合对应 GitHub Issue 正文与评论阅读：

- [M0 工程骨架与工具链](milestones/m0/plan.md)（已交付）
- [M1 场景资源提取](milestones/m1/plan.md)（已交付）：附 [完整静态资源包 v1](milestones/m1/extract-scene.md)、[地图切片契约](milestones/m1/export-map.md)
- [M2 Godot 场景构建与探索](milestones/m2/plan.md)（已交付）：附 [M2 分层验收记录](milestones/m2/acceptance.md)、[框架兼容性记录](milestones/m2/framework-compatibility.md)
- [M3 独立真实 NPC 对话](milestones/m3/plan.md)（已交付）：附 [M3 分层验收](milestones/m3/acceptance.md)
- [M4 首个必经剧情战](milestones/m4/plan.md)（已交付）
- [M5 数据与脚本全量转换](milestones/m5/plan.md)（已交付）：附 [opcode 清单](milestones/m5/opcode-inventory.md)
- [M6 完整战斗、菜单与存读档](milestones/m6/plan.md)（已交付并合入 `main`）：附 [M6-C 存档保留矩阵](milestones/m6/m6c-save-matrix.md)
- [M8 全场景运行时](milestones/m8/plan.md)（已交付并合入 `main`）：正常新游戏开局、全场景 `trigger`/`auto`、两阶段切场、`PlayerSaveV2` 与战斗内脚本闭环
- [M9 音视频与演出闭环](milestones/m9/plan.md)（已完成实施待评审与人工签收，PRD [#305](https://github.com/fanxiao92/godot-pal/issues/305)）：RIX/SFX 音频、路线 C 索引 LUT/离屏波浪屏缓冲、FBP/RNG/可选 AVI 过场、标题主菜单与结局、`FIRE.MKF`/`0x0092` 法术特效、合体技/敌方法术解封与 165 条具名 Opcode 运行时 `❌` 清零
- [M10 全流程通关与桌面签收](milestones/m10/plan.md)（[PRD #327](https://github.com/fanxiao92/godot-pal/issues/327)）涵盖全量战役准备、八章主线回归、长跑与人工桌面通关验收。
- [M11 Windows x64 纯引擎便携发行包与空壳出包 CI](milestones/m11/plan.md)（[PRD #355](https://github.com/fanxiao92/godot-pal/issues/355)）涵盖纯引擎空壳导出、外部原生 `.pck` 打包与挂载、独立 `package.yml` CI 与人工桌面双击签收。
- [M12 Godot GPU 实机分段 E2E、AI 驱动契约与 C1 P0/P1 清零](milestones/m12/plan.md)（已交付并合入 `main`，[PRD #373](https://github.com/fanxiao92/godot-pal/issues/373)）涵盖 `Observation → Policy → Action` 驱动解耦、L1–L3 离线硬门禁 + L4 语义视觉审阅、仓外 Reference Oracle 对照与 C1 余杭镇 `S0–S5` 串行接力闭环。
- [M13 C2–C8 全通关实机 GPU 分段 E2E 与逐章 L4 P0/P1 清零](milestones/m13/plan.md)（[PRD #397](https://github.com/fanxiao92/godot-pal/issues/397)）复用 M12 底座从 `C1-S5` 严格串行接力至 `C8` 最终战与 `0x00A0` 真结局完整播放，并逐章清零 P0/P1 缺陷。

M7（agent 适配与验证基建，已交付并合入 `main`）规格与叶票归档见 GitHub Issue [#249](https://github.com/fanxiao92/godot-pal/issues/249)；原生 Harness 整备见 [#270](https://github.com/fanxiao92/godot-pal/issues/270)。

## 有效格式契约与可行性：`design/`（6 篇）

仅保留仍为当前态真源的格式契约与项目可行性基线（历史切片过程稿与 M6 就绪度核对稿已归档至 [历史文档归档索引](archive/README.md)）：

- [背景与可行性](design/feasibility.md)
- [数据层 schema](design/data-schema.md)
- [事件格式契约](design/events-schema.md)
- [现代战斗数据](design/modern-battle-data.md)
- [战斗图像 schema](design/battle-image-schema.md)
- [战斗求解器与战斗开局数据](design/battle-solver.md)

引擎逻辑的只读参考源码导航见 [reference/README.md](../reference/README.md)。

## 自动生成文档：`generated/`

- [`sdlpal` 对位与能力账本](generated/capabilities-ledger.md)（由 `./pal.ps1 test check-ledger` 零漂移校验，严禁手改）

## Agent 工作流：`agents/`

由根目录 [AGENTS.md](../AGENTS.md) 按条件触发进入：

- [执行环境契约](agents/execution-environment.md)
- [Issue 工作流](agents/issue-tracker.md) 与 [Triage 标签](agents/triage-labels.md)
- [领域文档规则](agents/domain.md)
- [单任务执行与有界纠正](agents/task-execution.md)
- [多票协调与恢复](agents/large-task-handoffs.md)
- [测试异常处理规则](agents/test-diagnostics.md)

评审期 Standards 规则见根目录 [CODING_STANDARDS.md](../CODING_STANDARDS.md)。

## 历史归档：`archive/`

仅在排障或追溯历史阶段过程稿时按需查阅，完整分类见 [历史文档归档索引](archive/README.md)：

- [M0 初始交付记录](archive/README.md#目录分类)：`m0/`（4 篇）
- [早期总览与切片过程设计稿](archive/README.md#目录分类)：`design/`（15 篇）
- [M6 切片就绪度核对稿](archive/README.md#目录分类)：`m6-readiness/`（6 篇）
