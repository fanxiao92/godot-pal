# M13 实施计划 · C2–C8 全通关实机 GPU 分段 E2E 串行接力与逐章 L4 P0/P1 清零

M13 在 [M12 PRD #373](https://github.com/fanxiao92/godot-pal/issues/373) 已完成 **C1 余杭镇（`S0–S5`）实机 GPU 分段 E2E 与 P0/P1 清零**的基础上，复用既有 `GameplayDriver` + `ScriptedYamlPolicy` + `SegmentCheckpointStore` + L1–L4 四层门禁与 `prepare:v4-full` 全量资产缓存，从 **C1 `S5` 实测存档检查点（Scene 22，乘船离开余杭镇）**严格串行接力推进至 **C8 最终战（拜月教主 / 合体水魔兽）与 `0x00A0` 真结局完整播放**，并逐章清零 C2–C8 实玩暴露的全部 P0/P1 缺陷。[M13 PRD #397](https://github.com/fanxiao92/godot-pal/issues/397)

## 里程碑完成条件

1. **中后期驱动与战术底座扩容（M13-0）**：
   - `BattleTactics` 支持基于 `MaxHp` 百分比的治疗阈值、低 MP 自动使用恢复道具及 3 人队伍中后期法术优先级，并附纯 .NET 单元测试；
   - `GameplayDriver` 支持 `walk_to` 遇敌自动托管战斗续行（`autoBattleOnEncounter: true`）、安全探索态 `field_heal` 与 `advance_ending`（`0x00A0` 结局推进断言）。
2. **C2–C8 逐章实机 GPU 分段 E2E 与当章 L4 清零**：
   - 按 `C2（苏州/林家堡/隐龙窟）` → `C3（白河村/鬼阴山/扬州/蟾蜍山）` → `C4（京城/尚书府/蜘蛛森林）` → `C5（蜀山/锁妖塔）` → `C6（圣姑/大理/试炼窟/回魂仙梦）` → `C7（苗疆/巫王宫/祭雨）` → `C8（拜月/合体水魔兽/0x00A0 真结局）` 逐章编排实机 GPU 接力剧本；
   - 中后期 Boss 采用全真实商店买药/换装 + 迷宫遇敌自然练级（仅当单章耗时超 20 分钟时再评估优化路线）；
   - 每章跑通 L1–L3 后立即执行当章 L4 视觉审阅并动态拆票清零当章 P0/P1，再锁定当章本机金图。
3. **C1–C8 端到端零跳关总串联与双重签收**：
   - 最终在同一集成候选上从 `C1-S0` 一路串行接力至 `C8` 真结局播放完成（`ending.completed == true && ending.signalCount >= 1`），L1–L3 全绿、L4 `P0 = 0 / P1 = 0`；
   - 全仓 `./pal.ps1 test unit`、`./pal.ps1 test check-arch`、`tests/PalFrontDoor.Tests.ps1` 全绿。

## 工程与版权契约

- 沿用 [ADR-0012](../../adr/0012-local-reference-oracle-and-isolation.md) 与 [ADR-0013](../../adr/0013-segmented-gpu-e2e-driver-and-four-layer-gates.md) 合规红线：零原版/派生版权资产、零截屏、零本机私密路径进入 Git 或 GitHub Issue/PR；本地 Godot 严格全局串行，门内不自动重试。
- Reference Oracle（`PAL_REFERENCE_RUNNER_DIR`）按维护者决定暂缓，先完成全 8 章自跑 L1–L4 清零与金图锁定，后续统一补做双端对照。

## 实施票与动态拆票节奏

选票以 GitHub 原生 `blocked_by` 为准；后续章节（C3～C8 与总串联签收）按实测进展顺延建票：

| 实施票 | 可独立验收的交付 | 直接前置（原生 `blocked_by`） |
| --- | --- | --- |
| [M13-0 #398](https://github.com/fanxiao92/godot-pal/issues/398) | 落盘本计划并扩容 `BattleTactics` / `GameplayDriver` 中后期能力（百分比治疗、MP 恢复、遇敌续行、`field_heal`、`advance_ending`） | 无 |
| [M13-1 #399](https://github.com/fanxiao92/godot-pal/issues/399) | 消费 `C1-S5` 检查点编排并跑通 C2（苏州/林家堡/隐龙窟）实机 GPU E2E 与当章 L4 P0/P1 清零 | [#398](https://github.com/fanxiao92/godot-pal/issues/398) |
| M13-2 ～ M13-7（按章顺延建票） | C3 白河村/扬州 → C4 京城 → C5 蜀山/锁妖塔 → C6 圣姑/大理/回魂仙梦 → C7 苗疆/祭雨 → C8 拜月/水魔兽/`0x00A0` 真结局逐章实机 GPU E2E 与 L4 清零 | 前序章节验收通过 |
| M13-8（终期建票） | C1–C8 端到端总串联复核、锁定全 8 章本机金图基线与 AI/人工双重签收 | 全部章节 P0/P1 清零 |
