# 渲染、字库与音视频管线

> **受众**：人类维护者 · **代码真源**：`src/Pal.Game/Shaders`、`src/Pal.Game/Scripts`、`src/Pal.Core/Audio`、`src/Pal.Core/Cutscene`、`src/Pal.Core/Dialogue`（相关架构权衡见 [ADR-0015](../adr/0015-route-c-layered-ui-and-four-class-bitmap-font.md)）。

## 1. 路线 C 索引调色板与分层混合渲染

原版 98 柔情版运行在 320×200、256 色索引调色板模式下，大量淡入淡出、昼夜变色、选中闪烁与中毒/阵亡染色都依赖调色板查表（LUT）。`Pal.Game` 采用**路线 C 分层混合渲染管线**在现代 GPU 上忠实复现这一语义：

- **8-bit 索引纹理（RG8）**：所有地图瓦片、角色与敌人精灵、特效、UI 切片（`gpSpriteUI` 0..70）、头像（`RGM`）、物品图标（`BALL`）与全屏背景（`FBP`）均以 `RG8` 索引纹理上传（`R = 调色板索引`，`G = Alpha`），消除早期 RGBA8 烘焙与占位色块分叉。
- **唯一共享 256×1 GPU LUT**：场景、战斗与全部 UI 共享同一份 256×1 GPU 调色板查找表（`PalUiLutContext` -> `PalLutPaletteController`），从而天然保持全局淡入淡出与场景调色板动画同步；任何 UI 子视图严禁覆写共享 LUT 或破坏 `BackupIndexViewport`。
- **统一 UI 框体与着色器特效**：
  - 九宫格框与单行框统一由 `PalUiBoxDrawer` + `PalUiBoxLayer` 两遍绘制（6px `color_shift` 阴影 + 前景）。
  - 文字由 `PalIndexedTextBuffer` 离屏批量绘制并挂载共享 UI LUT 着色器；选中项写入 `0xF9` 哨兵索引，由着色器 `selected_blink_slot`（`SelectedBlinkClock` 100ms 步进，映射 `0xF9..0xFE`）零 CPU 重建完成原版闪烁。
  - 战斗中毒（`0x3E`）与阵亡（`0x16`）头像经着色器 `mono_color_index` 实现原版单色染色。

## 2. 四类码位点阵字库与严格 Fail-Closed

为确保全游戏文本与原版 16×16/点阵视觉一致且杜绝跨平台系统字体漂移，文本渲染实行严格 fail-closed 契约：

- **统一查表**：运行期全部文本——覆盖原版词表、消息正文、数值以及桌面系统菜单扩展项四类码位——一律经 `PalDialogueFont` 点阵字库查表绘制；缺字直接抛出 `InvalidDataException` 中止，绝不静默回退。
- **编译期封禁默认字体**：通过 `BannedSymbols.Game.txt` 封禁 `Godot.ThemeDB.FallbackFont`、`Godot.Control.GetThemeDefaultFont` 与 `Godot.SystemFont`。
- **原版与桌面扩展显式分层**：桌面系统菜单保留音频控制、返回标题与退出等现代扩展项，但视觉统一走原版路线 C 框体与点阵字库，并在 `ExplorationMenuSession.SystemItemOrigin` 中明确区分原版词表项与桌面扩展项。

## 3. RIX/OPL2 实时音频合成管线

原版音乐采用 RIX 格式驱动 OPL2 调频合成芯片。相比离线预渲染为大型音频文件，本系统在 `Pal.Core/Audio` 中直接实现纯 .NET 实时合成，将外置音频包控制在紧凑体积内并保持确定性可测：

- **核心合成链**：`RixSequencer` 解析原版音乐事件流并驱动 `Opl2Synth` 生成 PCM 采样，经 `RixStreamPlayer` 供给 `Pal.Game` 音频输出。
- **状态机与脚本意图**：`AudioStateMachine` 管理 BGM 切换、淡入淡出、战斗切曲与静音状态；事件脚本与战斗层仅发出 `ScriptAudioIntent` / `BattleSfxModels` 意图，不直接操作 Godot 音频节点。
- **音效资产**：原版音效与 RIX 曲目经离线管线统一归档至独立外部包 `pal-audio.pck`（`Audio` 域），与视觉资源包 `pal-assets.pck` 解耦。

## 4. 演出、过场与结局链路（FBP / RNG / AVI）

- **全屏索引静图（`FBP`）**：标题、背景与剧情静图作为索引数据挂载于共享 LUT 管线，完整支持原版淡入淡出与调色板变换。
- **逐帧字节码动画（`RNG`）**：`Pal.Core/Cutscene` 提供纯 .NET 的 `RngBytecodeDecoder` 与 `IndexedCanvas64K`，逐帧解码原版过场动画并输出索引画布；结局演出由 `EndingSequenceSession` 统一编排。
- **条件可选视频过场（`CutsceneVideos`）**：针对 98 柔情版可选的 `1..6.avi` 过场，离线打包采取明确契约——先扫描本地源目录，无源 `AVI` 时合法跳过该域；若存在源 `AVI` 但本机缺失 `ffmpeg` 或转码失败，则立刻 fail-closed 中止打包。
