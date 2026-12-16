---
status: Accepted
date: 2026-12-08
---

# ADR-0015：路线 C 分层混合 UI 渲染与四类码位点阵字库

- **现状文档**：路线 C 索引调色板 UI 与点阵字库现状见 [渲染、字库与音视频管线](../design/rendering-and-audio.md)
- **背景**：早期界面（标题菜单、确认框、对话框、战斗 HUD、探索菜单、商店）存在 CPU 逐像素 `DrawRect(1x1)`、合成色块/血条、`Label`/`ColorRect` 占位以及 `ThemeDB.FallbackFont` 静默回退，无法与原版 98 柔情版 256 色调色板淡入淡出、选中闪烁和 `gpSpriteUI` 切片保持一致。

## 决策

1. **统一采用路线 C 分层混合 UI 渲染管线**：
   - 所有界面切片（`gpSpriteUI` 0..70、`RGM` 头像、`BALL` 物品图标、全屏 `FBP 0/1/2`）均以 8-bit 索引 RG8 纹理（`R = 调色板索引`，`G = Alpha`）上传，与场景和战斗共享唯一的 256×1 GPU LUT（`PalUiLutContext` -> `PalLutPaletteController`），绝不覆写共享 LUT 或 `BackupIndexViewport`。
   - 九宫格框（`0..8` Style 0 / `9..17` Style 1）与单行框（`44..46`）统一由 `PalUiBoxDrawer` + `PalUiBoxLayer` 两遍绘制（6px `color_shift` 阴影 + 前景）。
   - 文字统一由 `PalIndexedTextBuffer`（RG8 离屏缓冲）批量绘制并挂载共享 UI LUT 着色器；选中项写入 `0xF9` 哨兵索引，由着色器 `selected_blink_slot`（`SelectedBlinkClock` 100ms 步进，映射 `0xF9..0xFE`）完成零 CPU 重建闪烁；战斗中毒（`0x3E`）与阵亡（`0x16`）头像经着色器 `mono_color_index` 实现原版单色染色。
2. **四类码位点阵字库与严格 fail-closed**：
   - 运行期所有文本（原版词表、消息文本、数值及桌面系统菜单扩展项）一律经 `PalDialogueFont` 点阵字库查表，缺字直接 fail-closed 抛 `InvalidDataException`。
   - 通过 `BannedSymbols.Game.txt` 在编译期封禁 `Godot.ThemeDB.FallbackFont`、`Godot.Control.GetThemeDefaultFont` 与 `Godot.SystemFont`。
3. **只读 `ScriptDesc` 与桌面扩展分离**：
   - 物品与仙术描述通过 `TriggerEventCollection.EvaluateReadOnlyScriptDesc` 受限只读求值（仅采集 `showDialog`，遇任何状态变更指令立即中止，零世界状态副作用）。
   - 桌面系统菜单保留音频/返回标题/退出扩展功能，但统一走原版视觉并在 `ExplorationMenuSession.SystemItemOrigin` 中显式区分原版 `WORD 11..15` 与桌面扩展项。
