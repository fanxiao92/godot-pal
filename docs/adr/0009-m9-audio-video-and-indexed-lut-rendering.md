# ADR-0009：M9 音视频离线合成、路线 C 索引调色板离屏渲染与 WIN95 演出基线

- **状态**：Accepted
- **日期**：2026-11-29
- **关联规格**：[M9 规格（PRD）：音视频与演出闭环 #305](https://github.com/fanxiao92/godot-pal/issues/305)（路线图 [#297](https://github.com/fanxiao92/godot-pal/issues/297)、研究 [#298](https://github.com/fanxiao92/godot-pal/issues/298)/[#299](https://github.com/fanxiao92/godot-pal/issues/299)/[#300](https://github.com/fanxiao92/godot-pal/issues/300)/[#301](https://github.com/fanxiao92/godot-pal/issues/301)、架构定型 [#302](https://github.com/fanxiao92/godot-pal/issues/302)、原型验证 [#304](https://github.com/fanxiao92/godot-pal/issues/304) `prototype/m9-lut-offscreen@9c280bc`、终稿拆分 [#303](https://github.com/fanxiao92/godot-pal/issues/303)）
- **编号说明**：[ADR-0008](0008-native-harness-and-architecture-guardrails.md) 曾为 [#229](https://github.com/fanxiao92/godot-pal/issues/229) 预留 `ADR-0009` 编号；经 `#302`/`#303` 决策，本记录正式使用 `ADR-0009`，后续 LRA 沉淀回路落地时顺延使用 `ADR-0010`。

## 背景

M8（全场景运行时，PR `#296`）合入 `main` 后，探索、剧情脚本、存读档与战斗主体逻辑已打通，但 165 条具名脚本指令中仍残留 15 条音视频、调色板/屏效、过场与结局相关 `❌` 及若干 M8 占位过渡：

1. **音频**：原版 98 柔情版使用 `MUS.MKF`（86 首 AdLib RIX FM 音乐）与 `Sounds.mkf`（363 段 WAV/PCM 音效，含 59 段 8-bit unsigned），缺乏离线合成与运行时状态机；
2. **调色板与屏效**：当前 `Pal.Game` 在切调色板时于 CPU 重建 RGBA 纹理，无法支撑 10ms/25ms 高频调色板渐变、`0x0071` 仅作用于背景层的波浪扭曲、`0x0073`/`0x009B` 原版 16 阶 6 相交错索引像素渐变与 `0x00A6`/`0x008E` 屏缓冲备恢复；
3. **过场、标题与结局**：`RNG.MKF` 差分动画、`FBP.MKF` 全屏图、可选 `1..6.avi` 过场视频、98 柔情版标题主菜单与 `0x00A0` 结局编排尚未接入；
4. **法术特效与 `0x0092`**：`DATA.MKF` chunk 10（`lpEffectSprite`）与 `FIRE.MKF` 特效、合体技/敌方法术数值通道及 `0x0092` 施法演出挂起协议尚未闭环。

## 决策

### 1. 干净室纯 .NET RIX/OPL2 离线合成器与音频原生资源形态

- 在 `tools/Pal.Extract` 内实现**纯 .NET 干净室（clean-room）RIX 定序器 + YM3812 OPL2 FM 合成器**（基于公开 YM3812 硬件规格与 RIX 结构，零 GPL 源码移植、零外部二进制依赖），采用 2-pass 无缝循环渲染输出 22.05 kHz 16-bit 单声道 PCM。
- `Sounds.mkf`（363 段，59 段 8-bit unsigned 升为 16-bit signed）与 `MUS.MKF`（86 首 BGM）在离线准备阶段统一落盘为二进制 Godot `AudioStreamWav` `.res`（仅存本机忽略缓存，永不入库）。
- 5 条音频脚本指令（`0x0043`/`0x0045`/`0x0047`/`0x0077`/`0x00A3`）、标题/读档/切场/战斗 BGM 切换与战斗 20+ 处隐式音效统一由 `Pal.Core` 显式时间状态机驱动；T1/T3 在 `--audio-driver Dummy` 下断言可观测状态，真实听感归 Windows 桌面人工签收。

### 2. 路线 C 8-bit 索引离屏合成 + 256×1 LUT Shader 与 Headless 备份守卫

- 锁定**路线 C（混合方案）**，经原型 `prototype/m9-lut-offscreen@9c280bc`（Godot 4.7.2 `gl_compatibility`，Windows GPU 11/11 全绿、Headless 2/2 全绿）验证：
  - 场景、战斗、FBP、RNG 全程在 8-bit 索引空间离屏合成（`BgIndexViewport` → `WaveShader` → `CompositeIndexViewport` → 最终 320×200 显示四边形查 `256×1 RGBA8 LUT`），零改动既有 `src/Pal.Game/Scripts/Resources/*.tres`（直接消费 `PalFrame.Indices`/`Alpha` 构造 `RG8/R8` 索引纹理，每步渐变仅更新 1 KB LUT）；
  - UI 与对话框维持现行 `_activePalette[index]` 实时查表，零破坏既有 M2/M3/Story 测试；
  - 地图背景与精灵/前景遮挡瓦片 `Cover` 拆层隔离，`PAL_ApplyWave`（`0x0071`）仅作用于背景层，精灵、`Cover` 与 UI 零位移；
  - `0x0073`/`0x009B` 按原版 16 阶 6 相交错索引低 4 位混合与战斗动态色移（`0..10`）在 GPU 索引空间精确执行，无需 CPU 回读或 RGBA 近似；
  - **`--headless` 备份守卫**：`--headless`（dummy 渲染器）下调用 `SubViewport.GetTexture().GetImage()` 会触发 Godot 原生 `ERROR: Parameter "t" is null. (texture_storage.h:110)`，正式实现 `0x00A6 backupScreen` 必须显式守卫 headless（或采用 `SubViewport` `UpdateMode.Once` 纯 GPU 备份），确保 T1 headless 零报错；
  - 严格按原版规则约束 `0x008B setPalette`（不持久化、仅当 `!NeedToFadeIn` 时立即应用且固定昼半区）与 `0x0053`/`0x0054`（受 `NeedToFadeIn` 门控），并由 `Pal.Core` 提供统一显式时间步进契约替代 `Main.World.cs` 既有 6 条 60ms 占位过渡。

### 3. WIN95 过场基线、RNG 差分字节码与可选 AVI 降级

- 运行时统一采用 **WIN95（98 柔情版）语义**：`0x0076` 清黑屏，`0x0096`/`0x00A4`/`0x00A5` 保留具名执行并遵循 WIN95 行为，`0x00A0` 编排数据化 `PAL_EndingScreen`；**正式排除 SDLPAL 专属 `PAL_AdditionalCredits()`**（GPLv3 致谢屏）。
- `RNG.MKF` 离线解包为二进制差分字节码 `PalRngMovie.res`，由 `Pal.Core` 维护唯一 64 KB 8-bit 索引画布并支持 `0x003B–0x003D(RngWord!=0)` 对话背景备份与重绘恢复；FBP 保持 320×200 8-bit 索引资源并汇入路线 C LUT 管线。
- `1..6.avi` → `.ogv` 作为独立可选外部 `ffmpeg` 外挂步骤输出至本机忽略目录；未安装 `ffmpeg`、缺原始 AVI 或 `--headless` 运行时自动返回 `false`，无缝回退至内建 RNG/FBP/Splash 过场。
- 常规入口新增 98 柔情版标题主菜单，同时零破坏保留 `--world-manifest` 自动化直达；`0x00A0` 结局完成后常规模式返回标题主菜单，自动化测试宿主接收“结局已完成”信号并停止（不调用 `GetTree().Quit()`）。

### 4. 独立音视频清单资源与 WIN95 法术演出契约

- 音频与过场分别落盘为独立原生清单资源 **`PalAudioManifest.tres`** 与 **`PalCutsceneManifest.tres`**，不塞入 `PalWorldManifest`，防止世界主清单膨胀并保持离线准备解耦。
- 法术特效（`FIRE.MKF`、`F.MKF` 召唤精灵、`DATA.MKF` chunk 10 `lpEffectSprite`）与 `0x0092` 统一遵循 WIN95 时序：`wSound` 帧 0 触发、`(wSpeed + 5) * 10` ms 可变帧率时钟、`0x0092` 严格 `InBattle` 门控 + 1-based 槽位校验 + 结构化演出段挂起/完成回执；同步在 M9-B 解封合体技（`cooperativeMagic`）与敌方法术（`magicId`）数值通道。
- T3 仓库外共享缓存升级至 **`prepare:v3`**（与 `v2` 物理隔离），将 `mus.mkf`/`sounds.mkf`/`rng.mkf` 纳入原料哈希，区分 `--scope default`（按需子集）与 `--scope full`（全量资产）。

## 后果与权衡

- **收益**：彻底保持三段单向管道（运行时墙后零 MKF/JSON/外部二进制依赖）、零改动既有 `Scripts/Resources/*.tres` 资产绑定、零 GPL 许可证污染；高频调色板淡变与波浪/震屏/交错渐变在 `gl_compatibility` 下逐像素精确且延迟低于 0.02 ms/次；`Pal.Core` 保持纯 .NET 确定性显式时间步进。
- **代价**：需维护仓内干净室 OPL2 合成器与 3 份路线 C 索引/波浪/LUT 着色器；本机全量音频缓存约 129 MB（位于仓外忽略目录）；真实听感与最终视觉观感仍依赖 Windows 桌面人工签收，不能仅靠 `--audio-driver Dummy` 替代。
