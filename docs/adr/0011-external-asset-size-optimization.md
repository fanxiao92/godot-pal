# ADR-0011：外部原生资产瘦身（运行期 RIX/OPL2 实时合成、剥离 Legacy 纹理与压缩 `.res`）

- **状态**：Accepted
- **日期**：2026-12-03
- **演进关系**：演进 [ADR-0009](0009-m9-audio-video-and-indexed-lut-rendering.md)（BGM 离线 WAV → 运行期 RIX/OPL2 实时合成）与 [ADR-0010](0010-windows-shell-export-and-external-pck-assets.md)（`FormatVersion = 1 → 2`、`prepare:v3 → v4`、剥离 `.png`/`.ctex` 依赖）。

## 背景

M11（[ADR-0010](0010-windows-shell-export-and-external-pck-assets.md)）交付外部 `.pck` 双基础包分发后，实测全量 `T3Real --scope full` 打包产出达 **2.66 GB / 217,683 个文件**（`pal-audio.pck` 1,815.17 MB + `pal-assets.pck` 850.25 MB），远高于原版仙剑 98 体积。实测定位出三大膨胀根因：

1. **BGM 离线展开无压缩 PCM（1,796.97 MB）**：86 首 RIX BGM 在离线阶段被预渲染为 22.05 kHz 16-bit 无压缩 PCM（其中 40 首撞满 600s 上限达 25.23 MB/首），而 363 条 SFX 仅占 17.96 MB。
2. **非渲染文本预览纹理与海量散图（493.77 MB / 215,232 文件）**：
   - `FireEffects`/`EnemySprites`/`FighterSprites`/`SummonSprites`/`EffectSprite`/`ItemBitmaps` 为每帧写出纯文本 RGBA8 `Textures/*.tres`（合计 377.45 MB / 1,995 文件）；
   - `World` 仍拷贝并导入 71,079 张 `.png` + `.import` + `.godot/imported/*.ctex`（合计 116.32 MB / 213,237 文件），尽管路线 C 离屏 LUT 管线与 UI 已完全消费权威 `PalFrame.Indices`/`Alpha`。
3. **文本 `.tres` 展开大数组（~300 MB）**：`World`（Maps/Tiles/Sprites/EventArchive/Scenes）与战斗/特效精灵以纯文本 `.tres` 序列化，且 Godot `PckPacker`（`GDPC`）为无压缩归档。

## 决策

### 1. 运行期 RIX/OPL2 实时合成 BGM + 压缩二进制 SFX（零外部编码器依赖）

- 将仓内干净室纯 .NET `Opl2Synth` 与 `RixSequencer` 从 `tools/Pal.Extract` 迁入 `src/Pal.Core/Audio/`，新增无每帧分配的流式播放器 `RixStreamPlayer`，在 `Pal.Core` 保持零 Godot 依赖且与既有 2-pass 渲染逐样本一致。
- 离线 `export-audio`（`formatVersion = 2`）与 `PrepareAudio` 对 BGM 校验原始 RIX 字节流后打包为压缩原生资源 `PalRixTrack.res`（`ResourceSaver.SaverFlags.Compress`）；363 条短音效保持 `AudioStreamWav` 并启用 `SaverFlags.Compress` 存为 `.res`。
- `PalAudioHost` 对 RIX BGM 驱动 Godot 原生 `AudioStreamGenerator`（`BufferLength = 0.4f`，预分配 512 帧 `Vector2[]` 分块 `PushBuffer()`，切歌/停止时清理重建）；`PalAudioManifest` 与 `PalAudioHost` 向后兼容既有 `FormatVersion = 1` 合成 WAV 测试夹具。

### 2. 剥离 Legacy `Textures/*.tres` 与 `World` `.png`/`.import`/`.ctex` 依赖链

- `PalFrame.Texture` 保留字段定义以兼容 M1–M3 历史测试夹具；运行时加载校验（`NativeMapValidation`、`NativeWorldManifest`、`NativeExplorationProfile`、`ActiveSceneScope`）强制校验权威 `Indices`/`Alpha` 维度，仅在 `Texture != null` 时追加校验其尺寸。
- `PrepareFireEffects`（5 域）与 `PrepareItemBitmaps` 停止生成 `Textures/*.tres`；`PrepareWorld` 与 `scripts/Prepare-World.ps1` 停止拷贝 `.png` 并移除冗余 `--editor --import` 进程，变为单进程直接写出原生资源。

### 3. 大体积原生资源启用 `ResourceSaver.SaverFlags.Compress` 保存 `.res`

- `World`（`Maps`/`Tiles`/`Sprites`/`Scenes`/`GlobalEventObjects`/`EventArchive`）、6 个战斗/特效/道具 `Sprites` 域、`Cutscenes`（`Rng`/`Fbp`/`Sprites`）与 `Audio`（`Bgm`/`Sfx`）统一使用 `ResourceSaver.SaverFlags.Compress`（Godot 4 ZSTD）保存二进制 `.res`；顶层清单（`WorldManifest.tres`、`PalAudioManifest.tres`、`PalCutsceneManifest.tres`、`*.manifest.tres`）保留文本 `.tres` 便于人工审计。

### 4. 共享缓存与外部包版本隔离

- `scripts/pal/T3Assets.psm1` 共享缓存升级至 **`prepare:v4`**（与 `v3` 物理隔离）。
- `ExternalAssetPackPolicy.SupportedFormatVersion` 递增为 **`2`**，旧 `FormatVersion = 1` 的外部 `.pck` 启动时 fail-closed 并提示重新执行 `./pal.ps1 assets pack`。

## 后果与权衡

- **收益**：
  - 全量外部资产包从 **2,665.42 MB / 217,683 文件** 实测压降至 **76.78 MB / 2,445 文件**（`pal-assets.pck` 60.74 MB / 1,994 条目 + `pal-audio.pck` 16.04 MB / 451 条目；总包体降幅 **97.1%**，总条目数降幅 **98.9%**）；
  - 彻底消除 7.1 万张 `.png` 导入与 BGM 离线预渲染耗时，显著加速 `./pal.ps1 assets prepare --scope full` 与 `./pal.ps1 assets pack --scope full`；
  - 零 `.ctex` 强绑定，消除跨 Godot 版本导入缓存漂移风险；BGM 零 600s 截断且零外部编码器依赖。
- **代价**：
  - 需维护 `Pal.Core.Audio.RixStreamPlayer` 与 `PalAudioHost` 的 `AudioStreamGenerator` 推流路径，并继续以 Windows 桌面人工签收覆盖真实声卡听感；
  - 既有 `FormatVersion = 1` 外部 `.pck` 需重新执行 `./pal.ps1 assets prepare` 与 `./pal.ps1 assets pack` 生成 `FormatVersion = 2`。
