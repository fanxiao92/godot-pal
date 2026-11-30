# M9 执行计划：音视频与演出闭环（M9-A 渲染与音频底座 → M9-B 过场演出、标题结局与法术特效闭环）

## 1. 权威、基线与范围

- **跟踪入口**：[#297](https://github.com/fanxiao92/godot-pal/issues/297)（M9 wayfinder 路线图，研究结论见 `#298`/`#299`/`#300`/`#301`，架构定型见 `#302`，原型验证见 `#304`，终稿决策见 `#303`）· [#305](https://github.com/fanxiao92/godot-pal/issues/305)（M9 规格 PRD，直接作为全部 12 张实施叶票的原生父 Issue）。
- **交付状态**：**M9-1～M9-12 已在集成分支 `integration/m9-audio-video-cutscene` 全部实施完成（待代码评审与人工 5 分钟观感/听感签收后合入 `main`）** —— 执行基线为 `main@031765e`（M8 全场景运行时 PR `#296` 已合入 `main`）。
- **里程碑编排**：
  - **M8（已合入）**：全场景运行时（正常新游戏、全场景切换与 `trigger`/`auto` VM、`PlayerSaveV2`、战斗脚本闭环）；
  - **M9（本阶段）**：音视频与演出闭环（清零 165 条具名 Opcode 运行时 `❌`，打通 RIX/SFX 音频、路线 C 索引调色板与 320×200 离屏波浪/屏缓冲、FBP/RNG/可选 AVI 过场、98 柔情版标题主菜单与 `0x00A0` 结局编排、`FIRE.MKF`/`DATA.MKF` chunk 10 法术特效、`0x0092` 施法演出与合体技/敌方法术数值解封）；
  - **M10**：整体通关验证与签收。
- **核心架构红线（见根目录 [ARCHITECTURE.md](../../../ARCHITECTURE.md)）**：
  - 严守三段单向管道：运行时墙后零 MKF、零离线 JSON、仅消费 Godot 原生资源（`AudioStreamWav` `.res`、`PalRngMovie.res`、`PalAudioManifest.tres`、`PalCutsceneManifest.tres` 等），严禁改动 `src/Pal.Game/Scripts/Resources/` 既有 `.tres` 绑定；
  - `src/Pal.Core` 保持纯 .NET 零 Godot 依赖，淡变、音频与演出时钟由显式时间接口驱动，通过编译期 `RS0030` + `PAL0001`–`PAL0003` 与 `./pal.ps1 test check-ledger` 零漂移门禁；
  - 严禁改动冻结的 M3/M4 历史切片（`Pal.Core.Legacy` 等）；正式排除 SDLPAL 专属 `PAL_AdditionalCredits()`（GPLv3 致谢屏）；
  - 真实原版数据、派生音视频资产、版权截图与本机私密路径永不提交、永不上传；`reference/sdlpal/` 只读参考，干净室 RIX/OPL2 合成器零 GPL 源码移植。

## 2. 两阶段范围与完成条件

| 阶段 | 范围 | 独立完成条件 |
| :--- | :--- | :--- |
| **M9-A**（M9-1～M9-6） | `docs/adr/0009-*.md` 与 `GLOSSARY.md` 4 条领域术语落盘；`Pal.Core` 全 10 条调色板/屏效/屏缓冲指令（`0x0035`/`0x0053`/`0x0054`/`0x0071`/`0x0080`/`0x008B`/`0x008C`/`0x00A6` + `0x008E` 升级）与统一显式时间淡变契约；`Pal.Extract` 纯 .NET 干净室 RIX/OPL2 合成器与 `Sounds.mkf`/`MUS.MKF` 离线导出；`Pal.Core` 5 条音频指令（`0x0043`/`0x0045`/`0x0047`/`0x0077`/`0x00A3`）+ 标题/读档/战斗 BGM + 战斗 20+ 隐式音效；`Pal.Game` 路线 C 索引 `RG8/R8` + 256×1 LUT Shader 与 320×200 离屏波浪/屏缓冲接线（含 headless 备份守卫与 `Main.World.cs` 6 条占位过渡迁移）；`PalAudioManifest` + `AudioStreamWav` `.res` 与播放宿主；T3 `prepare:v3` 共享缓存底座与首批音视频/屏效 GPU 验收 | T0/T1 全绿（`dotnet`/`prepare`/`game` + `check-arch` + `check-ledger`）；T3 `prepare:v3` 真实资源 GPU 回归全绿（既有 6 场景零退化 + 新增 M9-A 屏效与音频状态探针场景）+ 人工 5 分钟审阅 `contact-sheet.png` 与桌面听感签收 |
| **M9-B**（M9-7～M9-12） | `RNG.MKF` 差分字节码与过场 FBP/`mgo` 精灵提取 + Core 唯一 64 KB 索引缓冲 + `0x0036`/`0x0037`/`0x0076`/`0x0096`/`0x00A0`（数据化 `PAL_EndingScreen`）/`0x00A4`/`0x00A5` + `0x003B–0x003D(RngWord!=0)` 对话联动；`DATA.MKF` chunk 10（`lpEffectSprite`）提取、法术视觉元数据投影、**合体技与敌方法术数值阻断解封**与 `0x0092` WIN95 结构化挂起契约；`PalCutsceneManifest` + 可选 `ffmpeg` AVI→OGV 优雅降级 + 98 柔情版标题主菜单/结局宿主；`FIRE.MKF`/`F.MKF` 召唤/`lpEffectSprite` 准备与 `PalStoryBattleView` 统一 Y-Sort/动态色移/持久背景烤入；M9-B 全量 T3 GPU E2E 回归；能力账本最终核对（165 条具名 Opcode 运行时 `❌` 清零）与 PRD 收口 | T0/T1 全绿（`check-arch` + `check-ledger` 零漂移，`Core:trigger` 与 `Core:auto` 适用项 `❌ = 0`）；T3 全量 GPU 回归全绿（含标题主菜单、RNG+对话、法术特效/合体技/敌方法术/`0x0092` 与结局完成信号）+ 人工审阅与听感签收 |

## 3. 已锁定的 6 项关键契约

1. **音频离线合成与运行时状态机**：
   - `tools/Pal.Extract` 实现纯 .NET 干净室 RIX 定序器 + YM3812 OPL2 合成器（2-pass 无缝循环、22.05 kHz 16-bit 单声道 PCM，零 GPL 源码移植、零外部二进制依赖）与 `Sounds.mkf`（363 段，含 59 段 8-bit unsigned 升 16-bit signed）；
   - 离线准备产物统一落盘为二进制 `AudioStreamWav` `.res`，挂载于独立 `PalAudioManifest.tres`（不塞入 `PalWorldManifest`）；
   - 5 条音频 Opcode + 标题/读档/切场/战斗 BGM + 战斗 20+ 处隐式音效统一由 `Pal.Core` 显式时间状态机驱动；T1/T3 在 `--audio-driver Dummy` 下断言可观测状态，真实听感归人工签收。
2. **路线 C 索引调色板与 320×200 离屏波浪/屏缓冲（经原型 `prototype/m9-lut-offscreen` `9c280bc` 验证 GPU 11/11、Headless 2/2 全绿）**：
   - 场景、战斗、FBP、RNG 全程在 8-bit 索引空间离屏合成（`BgIndexViewport` → `WaveShader` → `CompositeIndexViewport` → 最终 320×200 显示四边形查 `256×1 RGBA8 LUT`），零改动既有 `Scripts/Resources/*.tres`；UI/对话框维持现行 `_activePalette[index]` 查表；
   - 地图背景与精灵/前景 `Cover` 拆层，确保 `PAL_ApplyWave`（`0x0071`）仅作用于背景层而精灵/`Cover`/UI 零位移；
   - `0x00A6 backupScreen` 必须带 `--headless` 备份守卫（或改用 `SubViewport` `UpdateMode.Once` 纯 GPU 备份），规避 dummy 渲染器 `texture_storage.h:110` 报错；
   - `0x008B` 不持久化且仅昼半区，`0x0053`/`0x0054` 受 `NeedToFadeIn` 门控；`0x0073`/`0x009B` 按原版 16 阶 6 相交错像素渐变实现；`Main.World.cs` 既有 6 条 60ms 占位过渡统一迁入新 LUT 管线。
3. **WIN95 过场基线、RNG 差分字节码、可选 AVI 与标题/结局入口**：
   - 统一采用 **WIN95（98 柔情版）语义**（`0x0076` 清黑屏，`0x0096`/`0x00A4`/`0x00A5` 保留具名执行并遵循 WIN95 行为，`0x00A0` 编排数据化 `PAL_EndingScreen`），正式排除 `PAL_AdditionalCredits()`；
   - `RNG.MKF` 离线解包为二进制差分字节码 `PalRngMovie.res`（挂于独立 `PalCutsceneManifest.tres`），由 `Pal.Core` 维护唯一 64 KB 8-bit 索引画布并支持 `0x003B–0x003D(RngWord!=0)` 对话背景备份/重绘恢复；
   - `1..6.avi` → `.ogv` 为独立可选 `ffmpeg` 外挂步骤，缺失、`ffmpeg` 不存在或 `--headless` 时自动返回 `false` 回退内建 RNG/FBP/Splash；
   - 新增 98 柔情版标题主菜单作为常规启动入口，零破坏保留 `--world-manifest` 自动化直达；`0x00A0` 结局演完后正常游玩回标题，自动化测试宿主收“结局已完成”信号并停止（不调用 `GetTree().Quit()`）。
4. **法术特效（`FIRE.MKF`）、合体技/敌方法术解封与 `0x0092`**：
   - 统一采用 WIN95 时序：`wSound` 帧 0 触发、`(wSpeed + 5) * 10` ms 可变帧率时钟、`0x0092` 严格 `InBattle` 门控 + 1-based 槽位校验 + 结构化演出段挂起/回执；
   - `Pal.Extract` 补齐 `DATA.MKF` chunk 10（`lpEffectSprite`），`BattleDataProjector` / `ClassicBattleSession` 投影全量法术视觉字段并**解封 `cooperativeMagic` 与敌方 `magicId` 数值阻断**；
   - `PalStoryBattleView` 升级统一 `sortY = pos.Y + sLayerOffset` Y-Sort、`wKeepEffect == 0xFFFF` 持久背景烤入，并复用路线 C 管线驱动 `0..10` 动态色移、战场波浪与震屏。
5. **领域模型与架构决策记录（由 M9-1 落盘）**：
   - 新增 `docs/adr/0009-m9-audio-video-and-indexed-lut-rendering.md` 记录上述 4 项硬权衡；
   - 向根目录 [GLOSSARY.md](../../../GLOSSARY.md) 精简增补 4 条跨模块领域术语：**索引调色板渲染**、**屏效隔离层**、**差分过场动画**、**法术演出段**。
6. **分层验证矩阵与 T3 `prepare:v3`（遵循 [verification-matrix.md](../../testing/verification-matrix.md)）**：
   - **T0/T1（Linux CI）**：100% 合成夹具覆盖 RIX/WAV/MKF 音频导出、RNG/FBP 差分画布、法术特效与 Y-Sort、全部 15 条剩余 `❌` 与 `⚠️` 升级指令、`--audio-driver Dummy` 状态探针与 `check-arch`/`check-ledger` 零漂移；
   - **T3（本地 Windows GPU）**：共享缓存升至 `prepare:v3`（与 `v2` 目录隔离），将 `mus.mkf`/`sounds.mkf`/`rng.mkf` 纳入原料哈希；`--scope default` 按需准备 T3 场景子集、`--scope full` 准备全量 86 BGM + 363 SFX + 全量过场/法术；AVI→OGV 可选外挂不阻断。

## 4. 实施叶票与依赖拓扑

全部 12 张 `ready-for-agent` 实施叶票均挂在 M9 父规格（PRD [#305](https://github.com/fanxiao92/godot-pal/issues/305)）下并绑定原生 GitHub `blocked_by` 依赖：

- **M9-A（渲染与音频底座闭环）**：
  1. **M9-1**（[#306](https://github.com/fanxiao92/godot-pal/issues/306)）：落盘 `ADR-0009`/`GLOSSARY` 与 `Pal.Core` 调色板/屏效/屏缓冲状态机闭环（无前置依赖）
  2. **M9-2**（[#307](https://github.com/fanxiao92/godot-pal/issues/307)）：`Pal.Extract` 纯 .NET 干净室 RIX/OPL2 合成器与 `Sounds.mkf`/`MUS.MKF` 离线音频导出（无前置依赖，可与 M9-1/M9-3 并行）
  3. **M9-3**（[#308](https://github.com/fanxiao92/godot-pal/issues/308)）：`Pal.Core` 音频状态机闭环（5 条音频 Opcode + 标题/读档/战斗 BGM + 战斗 20+ 隐式音效）（无前置依赖，可与 M9-1/M9-2 并行）
  4. **M9-4**（[#309](https://github.com/fanxiao92/godot-pal/issues/309)）：`Pal.Game` 路线 C 索引 `RG8/R8` + 256×1 LUT Shader 与 320×200 离屏波浪/屏缓冲宿主接线（依赖 `#306`）
  5. **M9-5**（[#310](https://github.com/fanxiao92/godot-pal/issues/310)）：`Pal.Game` 音频原生资源管线（`PalAudioManifest` + `AudioStreamWav` `.res`）与播放宿主接线（依赖 `#307`、`#308`）
  6. **M9-6**（[#311](https://github.com/fanxiao92/godot-pal/issues/311)）：M9-A T3 `prepare:v3` 共享缓存底座与音频/调色板/屏效 GPU E2E 验收（依赖 `#309`、`#310`）
- **M9-B（过场演出、标题结局与法术特效闭环）**：
  7. **M9-7**（[#312](https://github.com/fanxiao92/godot-pal/issues/312)）：`Pal.Extract` + `Pal.Core` 过场资产提取与 RNG/FBP/结局脚本执行器闭环（依赖 `#306`）
  8. **M9-8**（[#313](https://github.com/fanxiao92/godot-pal/issues/313)）：`Pal.Extract` + `Pal.Core` `DATA.MKF` chunk 10 提取、法术视觉投影、合体技/敌方法术数值解封与 `0x0092` 契约（依赖 `#306`、`#308`）
  9. **M9-9**（[#314](https://github.com/fanxiao92/godot-pal/issues/314)）：`Pal.Game` `PalCutsceneManifest`、RNG/FBP/可选 AVI→OGV 过场与标题主菜单/结局宿主接线（依赖 `#309`、`#310`、`#312`）
  10. **M9-10**（[#315](https://github.com/fanxiao92/godot-pal/issues/315)）：`Pal.Game` `FIRE.MKF` 法术特效管线、`PalStoryBattleView` Y-Sort/动态色移与 `0x0092` 战斗演出闭环（依赖 `#309`、`#310`、`#313`）
  11. **M9-11**（[#316](https://github.com/fanxiao92/godot-pal/issues/316)）：M9-B 全量 T3 GPU E2E 回归（标题主菜单、RNG/FBP 过场、法术特效与结局闭环验收）（依赖 `#311`、`#314`、`#315`）
  12. **M9-12**（[#317](https://github.com/fanxiao92/godot-pal/issues/317)）：M9 能力账本最终核对（165 条具名 Opcode `❌` 清零）、文档导航更新与 PRD 收口（依赖 `#316`）

## 5. 交付与验收收口摘要

- **状态**：M9-1（`#306`）～M9-12（`#317`）已在集成分支 `integration/m9-audio-video-cutscene` 全部实施完成，待 `/code-review`（Standards + Spec）与人工 5 分钟 `contact-sheet.png` 观感及桌面听感签收后合入 `main` 并关闭 PRD `#305`。
- **能力账本最终核对（[capabilities-ledger.md](../../generated/capabilities-ledger.md)）**：
  - 离线提取转写（`Pal.Extract`）：**165 / 165**（`100.0%`，`⚠️ = 0`，`❌ = 0`）
  - `Pal.Core` `trigger` 执行器：**164 / 164**（`100.0%`，`⚠️ = 0`，`❌ = 0`）
  - `Pal.Core` `auto` 执行器：**156 / 156**（`100.0%`，`⚠️ = 0`，`❌ = 0`；含 M9-12 补齐 `0x0026`/`0x0027` 共享商店挂起）
  - M8 历史桩与受限项全部升级为 `✅`：`0x0043`（`PalAudioHost`）、`0x0045`、`0x0047`、`0x0077`、`0x0092`（`PalStoryBattleView` WIN95 施法演出）、`0x00A3`、`0x008E`（`PalOffscreenCompositor` 屏缓冲恢复）及 `0x003B`–`0x003D`（含 `RngWord != 0` 背景联动）；全部 12 项 `reference/sdlpal` 核心模块对位行 `❌ = 0`、`⚠️ = 0`。
- **T0 / T1 自动化验证（集成分支 M9-11 基线 `aadc0d1` 及 M9-12 复验）**：
  - `./pal.ps1 test check-arch`：**6/6 PASS**（含 `check-ledger` 零漂移、`Test-RepoHygiene.ps1 -AllDocs`、`Test-UnitBoundary.ps1` 与编译期 `RS0030` / `PAL0001`–`PAL0003` 护栏）；
  - `./pal.ps1 ci dotnet`：**2729+ passed, 0 failed, 2 skipped**（`PalFrontDoor` 25/25；M9-12 新增 `OpcodeCapabilityClosureTests` 与 `CapabilityLedgerExporterTests` 断言）；
  - `./pal.ps1 prepare`：**176/176 passed, 0 failed**；
  - `./pal.ps1 ci game`：**1115/1115 passed, 0 failed**（`ProfilesPrepare` 774 + `Runtime` 341）。
- **T3 本地 Windows GPU 真实资源回归（`prepare:v3`，`default` 子集，基线 `aadc0d1`）**：
  - **9/9 scenarios、13/13 phases、35/35 GPU frames PASS**（0 failed，覆盖全部 6 个 M8 场景零退化 + 1 个 M9-A 音频/调色板/屏效场景 + 2 个 M9-B 标题主菜单/RNG+FBP 过场/法术特效/结局场景）；
  - **人工签收**：5 分钟 `contact-sheet.png` 桌面观感与真实音频输出听感待用户审阅签收。
- **版权与隐私合规**：全程零原版游戏数据、零派生音视频资产、零版权截图与零本机私密路径入库。
