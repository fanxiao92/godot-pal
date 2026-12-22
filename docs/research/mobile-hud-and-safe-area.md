# 调研：Godot 4.7.2 原生高清 HUD 与 320×200 像素画布共存及 Android 安全区 API

- **关联 Issue**：[#652](https://github.com/fanxiao92/godot-pal/issues/652)（地图 [#651](https://github.com/fanxiao92/godot-pal/issues/651)）
- **调研分支**：`research/mobile-hud-and-safe-area`（基于 `origin/main`）
- **目标技术栈**：Godot `4.7.2` + `.NET 10`（C#）、`GL Compatibility`（GLES3）、Android 10+（API 29–36）横屏（Sensor Landscape）
- **调研日期**：2026-12-22

---

## 核心结论速览

1. **高清 HUD + `320×200` 像素画布共存方案**：推荐**方案 1——根 `Window` 切为 `stretch/mode="disabled"`（物理像素 1:1）+ 独立 `GameSubViewport (320×200)` 承载原版游戏渲染树 + `TextureRect`（`TextureFilter=Nearest`）显式布局控制器 + 根级原生高清 HUD `CanvasLayer`/`Control`**。
   - **零破坏 Route C LUT 渲染**：`PalOffscreenCompositor`、`PalDialogueDisplay`、`PalStoryBattleView`、`PalMenuView`、`PalTitleMenuOverlay` 与 4 个着色器（`pal_final_lut` / `pal_ui_lut` / `pal_wave_index` / `pal_index_write`）全部留在 `320×200` 逻辑空间内，零修改。
   - **桌面端严格整数缩放保真**：由布局控制器按 `k = max(1, min(floor(W/320), floor(H/200)))` 与奇像素偏左上居中计算目标矩形，完整复现现有 `1280×800` 默认窗口（4× 无黑边）及 `901×701 -> (131, 151, 640, 400)` 整数缩放行为；同时在移动端天然利用全面屏左右黑边。
   - **E2E 截屏与像素断言天然解耦**：由 `Main` 暴露 `GameViewport`（指向 `GameSubViewport`），`YamlE2ERunner` / `GameplayDriver` / `M10B5ChapterRegressionTests` 直接读取该 `320×200` 离屏纹理，无论窗口多大或是否开启高清 HUD 预览，截屏永远是不含黑边、不含 HUD 的纯净 `320×200` 帧。
   - **关键坑点防护**：在 `GL Compatibility` 下不要用 `SubViewportContainer(Stretch=true)` 包裹 `GameSubViewport`（避免强改 `Size` 与覆写内层 `UpdateMode`）；销毁时必须主线程先解绑 `TextureRect.Texture = null` 并停用 `GameSubViewport`；外层高清 HUD 文本不可触碰 `BannedSymbols.Game.txt` 封禁的 `ThemeDB.FallbackFont`/`SystemFont`（应使用打包矢量字体资源或自定义绘制）。
2. **Android 10+（API 29–36）安全区与多点触控**：
   - **安全区**：在 `stretch/mode="disabled"` 下，`DisplayServer.GetDisplaySafeArea()` 返回的物理像素矩形与根 Viewport **1:1 零换算误差**；必须按左/右/上/下四边独立计算 inset，监听 `GetTree().Root.SizeChanged` + 首帧 `CallDeferred` 重算，并叠加 ≥ 8–12 dp 的最小圆角/手势条余量（Android 15/16 API 35–36 强制 Edge-to-Edge）。
   - **触控控件选型**：选用**自定义 `Control`**（而非 `TouchScreenButton`），在 `_Input`/`_GuiInput` 中按手指 `Index` 独立追踪 `InputEventScreenTouch` 与 `InputEventScreenDrag`，同时处理 `InputEventScreenTouch.Canceled` 及焦点丢失/切后台通知以防卡键。
   - **`emulate_mouse_from_touch`**：保持默认 **`true`**（让右上角设置面板的标准 `Control` 控件开箱即用），但在自定义多点触控游戏 HUD 的鼠标预览分支中**显式忽略 `event.Device == InputEvent.DeviceIdEmulation`（`-1`）**，防止移动端单次点击双触发。
   - **DPI 与多尺寸适配**：Android 上 `DisplayServer.ScreenGetScale()` 不可靠（常返回 `1.0`），应以 `DisplayServer.ScreenGetDpi() / 160f`（按物理 dp）叠加「短边占比上限」双重钳制虚拟控件尺寸，兼顾 6.5" 手机与 11" 平板。

---

## 问题 1：原生高清 HUD 与 `320×200` 像素画布共存架构调研

### 1.1 `Pal.Game` 现有渲染、窗口与测试硬约束（一手源码核查）

| 维度 | 一手源码位置 | 现状与约束 |
| :--- | :--- | :--- |
| 窗口与缩放配置 | `src/Pal.Game/project.godot:8-15`<br>`tests/Pal.Game.Tests/project.godot:11-18` | `viewport_width=320`, `viewport_height=200`, `window_width_override=1280`, `window_height_override=800`, `stretch/mode="viewport"`, `stretch/aspect="keep"`, `stretch/scale_mode="integer"`, `renderer/rendering_method="gl_compatibility"`, `default_texture_filter=0`（Nearest）。 |
| 根场景与窗口约束 | `src/Pal.Game/Scenes/Main.tscn:5-6`<br>`src/Pal.Game/Scripts/GameStartup.cs:50`<br>`src/Pal.Game/Scripts/Main.cs:402-439` | 根节点为 `Node2D`（`GameStartup : Main`）；`_Ready()` 设置 `GetWindow().MinSize = new Vector2I(320, 200)`；F11 通过 `DisplayServer.WindowSetMode` 切换全屏/窗口并恢复 `1280×800`。 |
| Route C 离屏合成管线 | `src/Pal.Game/Scripts/Rendering/PalOffscreenCompositor.cs:47-50,82,95,147,168-178`<br>`src/Pal.Game/Shaders/pal_final_lut.gdshader:16-60` | 内部自带 3 个 `320×200` `SubViewport`：`BgIndexViewport`（`UpdateMode.Always`）→ `WaveShader` → `CompositeIndexViewport`（`UpdateMode.Always`）→ `BackupIndexViewport`（`UpdateMode.Once` 纯 GPU 备份）→ `FinalDisplay`（`TextureRect`，`320×200`，挂 `pal_final_lut.gdshader`，使用 `textureSize(TEXTURE, 0)` 与 `texelFetch` 做 256×1 LUT 查找、6 相位交错淡入淡出和纵向抖动）。 |
| 游戏内所有 UI 与视频层 | `src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs:20,83-95`<br>`src/Pal.Game/Scripts/UI/PalMenuView.cs:27,92-129`<br>`src/Pal.Game/Scripts/Cutscene/PalTitleMenuOverlay.cs:16,69-93`<br>`src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs:45-55`<br>`src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs:218-228` | 所有游戏内 UI（对白、探索菜单、商店、标题菜单、确认框、战斗 HUD）和 `VideoStreamPlayer`（`ZIndex=10`，挂于 `compositor` 下）均直接以 `320×200` 坐标绘制，通过 RG8 纹理 + `pal_ui_lut.gdshader` 共享 256×1 LUT。 |
| 桌面整数缩放单测 | `tests/Pal.Game.Tests/Tests/ViewportTests.cs:18-37`<br>`tests/Pal.Game.Tests/Tests/WorldWindowRecoveryTests.cs:156,185-186` | 显式断言 `window.GetVisibleRect().Size == (320, 200)`、`ContentScaleMode == Viewport`、`ContentScaleAspect == Keep`、`ContentScaleStretch == Integer`，以及 `901×701` 窗口下 `GetFinalTransform()` 缩放 `(2, 2)`、原点 `(131, 151)`；`1000×400` 窗口下原点 `(180, 0)`。 |
| E2E 截屏与像素断言 | `tests/Pal.Game.Tests/E2E/YamlE2ERunner.cs:231,511,757`<br>`tests/Pal.Game.Tests/E2E/GameplayDriver.cs:531-536`<br>`tests/Pal.Game.Tests/E2E/M10B5ChapterRegressionTests.cs:243-244`<br>`tests/Pal.Game.Tests/E2E/L3PixelInspector.cs:37-38,53-56`<br>`tests/Pal.Game.Tests/E2E/GoldenComparator.cs:30-31` | E2E 截屏直接调用 `main.GetViewport().GetTexture().GetImage()`，`L3PixelInspector` 与 `GoldenComparator` 硬要求精确 `320×200` 图像并按 `320×200` 分区统计（`y: 0..100` 上半区、`y: 140..200` 对白区等）。若根 Viewport 变为高分辨率且含黑边/HUD，直接截根 Viewport 会立即破坏所有金图与 L3 分区指标。 |
| 测试输入注入与焦点 | `tests/Pal.Game.Tests/Tests/SceneRunnerInput.cs:17`<br>`tests/Pal.Game.Tests/Tests/FullscreenAndKeyConsistencyTests.cs:464`<br>`tests/Pal.Game.Tests/Tests/WorldDialogueHandoffTests.cs:35` | 测试经 `main.GetViewport().PushInput(input)` 注入按键；`WorldDialogueHandoffTests` 检查 `main.GetViewport().GuiGetFocusOwner() == display`。 |
| 编译期 Analyzer 边界 | `tools/Pal.Analyzers/BannedSymbols.Game.txt:9-12`<br>`docs/adr/0015-route-c-layered-ui-and-four-class-bitmap-font.md:19` | 禁止在 `Pal.Game` 调用 `ViewportTexture.GetImage()`（避免 `--headless` dummy 渲染器崩溃）；封禁 `ThemeDB.FallbackFont`、`Control.GetThemeDefaultFont`、`SystemFont`。 |

> **为什么现有 `stretch/mode="viewport"` + `aspect="keep"` + `scale_mode="integer"` 无法满足需求？**
> 在 Godot 4 的 `viewport` 拉伸模式下，根 `Window`（即根 `Viewport`）的渲染缓冲区本身被锁定为 `320×200`，由引擎在最终呈现阶段放大到窗口居中区域并填充黑边。这意味着：
> 1. 任何挂在根 Viewport 下的 HUD 节点都只能以 `320×200` 的粗糙像素渲染，无法实现原生高清触控控件与清晰中文设置面板；
> 2. 宽屏左右黑边位于根 Viewport 可视矩形之外，根本无法在黑边区域放置虚拟摇杆或按钮。

---

### 1.2 可行方案横向对比

| 评估维度 | 方案 1（推荐）：根 `disabled` + 独立 `GameSubViewport (320×200)` + `TextureRect` 显式布局 + 根级高清 HUD | 方案 2：根 `canvas_items` + `aspect="expand"` + `GameSubViewport (320×200)` + 根级高清 HUD | 方案 3：运行时动态切换根 `Window.ContentScaleMode`（桌面 `viewport` 无壳，移动/预览切 `disabled` + `SubViewport`） |
| :--- | :--- | :--- | :--- |
| **原生高清 HUD 与宽屏黑边利用** | **优秀**：根 Viewport 1:1 等于物理屏幕，HUD 占满全屏（含宽屏左右黑边），按物理 dp 锐利渲染。 | **良好**：`expand` 暴露左右黑边，HUD 按参考高度（如 720p）自动缩放；但在平板上易按高度等比放得过大，仍需 DPI 修正。 | **良好**：移动端与预览模式下同方案 1。 |
| **现有 Route C LUT Shader 影响** | **零影响**：`GameSubViewport` 固定 `320×200`，`pal_final_lut` / `pal_ui_lut` / `pal_wave_index` / `pal_index_write` 与 `BackupIndexViewport` 原样工作。 | **零影响**（`GameSubViewport` 内部相同）。 | **高风险**：动态切换时若对含 3 个内部 `SubViewport` 的 `PalOffscreenCompositor` 做 reparent，在 `GL Compatibility` 下易触发 `ViewportTexture` 失效或黑屏。 |
| **桌面端严格整数缩放** | **完全保真**：布局控制器精确计算 `k = max(1, min(floor(W/320), floor(H/200)))`，`TextureRect` 按整数倍尺寸 `(320*k, 200*k)` + `Nearest` 绘制，零非整数采样误差。 | **被破坏**：非整数窗口（如 `901×701`）下根 `Window` 的 `canvas_items` 变换矩阵含非整数缩放因子，导致内嵌 `320×200` 画布二次非整数重采样，像素宽度不均；需反算逆矩阵强行抵消。 | **完全保真**（桌面默认不走 `SubViewport`），但开启桌面预览开关时行为跳变。 |
| **`window_width/height_override` 与 `MinSize`** | **完全兼容**：`1280×800` 默认窗口即为 4× 无黑边；`MinSize=(320,200)` 与 F11 全屏保持原样。 | **需重设基准**：`viewport_width/height` 需改为高清参考值（如 `1280×800`），且需核对全屏切换后的 `ContentScale` 重算。 | **完全兼容**，但两套分支配置易漂移。 |
| **`GetDisplaySafeArea()` 坐标换算** | **零换算误差（1:1 物理像素）**：直接用于根级 `MarginContainer` / `Control` 偏移。 | **需矩阵反算**：必须用 `window.GetFinalTransform().AffineInverse()` 将物理像素转回逻辑坐标，易产生亚像素取整偏差。 | 移动端同方案 1。 |
| **E2E 截屏与像素断言** | **最佳**：`Main` 暴露 `GameViewport` 指向 `GameSubViewport`，截屏永远纯净 `320×200`，不受窗口尺寸、黑边或 HUD 预览干扰；仅需更新 `ViewportTests` 与 `WorldWindowRecoveryTests` 两处白盒几何断言。 | 同方案 1（需通过 `GameViewport` 截屏）。 | **割裂**：桌面与预览/移动端截屏源和节点拓扑不一致，桌面测试无法覆盖移动端渲染路径。 |
| **输入坐标与焦点路由** | **清晰可控**：逻辑输入（键盘/触控虚拟按键）经统一输入抽象层分发；若未来支持画面直接点选，通过 `GameDisplayRect.GetGlobalRect()` 线性映射即可精确反算 `320×200` 坐标。 | 需先经根 Viewport 变换再映射 `GameDisplayRect`。 | 双拓扑下焦点与事件传播路径不同，排障成本高。 |

---

### 1.3 方案 1 的关键工程细节与坑点清单

1. **避免 `SubViewportContainer(Stretch=true)` 的两个引擎坑点**：
   - **坑点 A（`SubViewport.Size` 被强行改写）**：当 `SubViewportContainer.Stretch = true` 时，Godot 会按 `floor(container.Size / StretchShrink)` 覆盖子 `SubViewport.Size`。若容器尺寸并非 `320×200` 的精确整数倍（例如移动端等比填满高度或窗口拖动中），`SubViewport` 内部逻辑分辨率会偏离 `320×200`，直接破坏所有硬编码 `320×200` 坐标的 UI 与 `pal_final_lut`！
   - **坑点 B（`GL Compatibility` 下 `UpdateMode` 强制覆盖与嵌套渲染顺序）**：Godot 源码中 `SubViewportContainer` 会干预子 `SubViewport` 的 `RenderTargetUpdateMode`；在 `GL Compatibility`（单线程 OpenGL ES 3.0 管线）下，`PalOffscreenCompositor` 内部已有 3 个 `SubViewport`（`BgIndexViewport`、`CompositeIndexViewport`、`BackupIndexViewport`），外层再包一层即形成 **2 层嵌套 `SubViewport`**。
   - **推荐做法**：将 `GameSubViewport` 作为独立子节点（不放进 `SubViewportContainer`），显式设置：
     - `Size = new Vector2I(320, 200)`
     - `Disable3D = true`
     - `TransparentBg = false`
     - `RenderTargetUpdateMode = SubViewport.UpdateMode.Always`
     - `CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest`
     并用同级 `TextureRect`（`Texture = GameSubViewport.GetTexture()`、`StretchMode = StretchModeEnum.Scale`、`TextureFilter = TextureFilterEnum.Nearest`、`MouseFilter = MouseFilterEnum.Ignore`）显示。
   - **验证要求**：`PalOffscreenCompositor` 内部的 `BgIndexViewport` 与 `CompositeIndexViewport` 已是 `UpdateMode.Always`（`PalOffscreenCompositor.cs:82,95`），规避了嵌套 `UpdateMode.WhenVisible` 剔除黑屏问题；但仍需在后续原型票中于 **真实 GPU（GL Compatibility）+ `--headless` 模式** 实测确认 2 层嵌套渲染顺序（无首帧黑屏/延迟一帧）与 `BackupIndexViewport`（`UpdateMode.Once`）正常触发。

2. **销毁顺序与 .NET GC 终结器防崩**：
   - 参考 `PalOffscreenCompositor.DetachOffscreenResources()`（`PalOffscreenCompositor.cs:450-504`），在 `_ExitTree()` 和 `NotificationPredelete` 时，必须在 Godot 主线程先将 `GameDisplayRect.Texture = null`、把 `GameSubViewport.RenderTargetUpdateMode = Disabled`，防止后台 GC 线程终结 `ViewportTexture` 时触碰主树导致原生崩溃。

3. **桌面整数居中公式精确对齐**：
   - `ViewportTests.cs:31` 断言 `901×701` 窗口下 `640×400` 画布原点为 `(131, 151)`（奇像素偏左上：`ceil((901 - 640) / 2.0) = 131`，`ceil((701 - 400) / 2.0) = 151`）。
   - 显式布局公式：`originX = (winW - targetW + 1) / 2`、`originY = (winH - targetH + 1) / 2`（整数除法），即可与 Godot 原生 `integer` 居中像素级一致。

4. **输入事件与 `GuiGetFocusOwner` 兼容**：
   - 如果把 `Main` 保留在根树下、仅把 `Main` 的渲染子节点（`MapScene`、`PalOffscreenCompositor`、`PalDialogueDisplay`、`PalMenuView`、`PalShopView`、`PalTitleMenuOverlay`、`PalConfirmDialogView`、`PalStoryBattleView`）挂进 `GameSubViewport`，则：
     - `Main._Input` 仍在根 Viewport 直接接收物理键盘、蓝牙键盘与测试 `main.GetViewport().PushInput(...)`，零转发延迟；
     - **唯一需留意处**：`PalDialogueDisplay` 是 `Control`（`WorldDialogueHandoffTests.cs:35` 检查 `main.GetViewport().GuiGetFocusOwner() == display`），若 `display` 移入 `GameSubViewport`，其焦点归属变为 `GameSubViewport.GuiGetFocusOwner()`，测试断言应改为查询 `main.GameViewport.GuiGetFocusOwner()`，且 `PalDialogueDisplay._GuiInput` 不再依赖根焦点（事实上后续统一逻辑输入抽象层后，对白推进将由逻辑动作驱动而非裸焦点）。

5. **编译期字体边界（`BannedSymbols.Game.txt`）**：
   - `BannedSymbols.Game.txt:10-12` 封禁了 `ThemeDB.FallbackFont`、`Control.GetThemeDefaultFont`、`SystemFont`。
   - 移动端原生高清 HUD（`OK`/`Back` 图标或文字）与右上角「移动端设置面板」属于**外壳层高清 UI**，如需清晰中文字体，应通过**随包开源矢量字体资源（`FontFile` `.ttf`/`.otf`）**或自定义矢量绘制加载，不触碰被封禁的系统字体回退 API，严格守住 ADR-0015 对游戏内 320×200 点阵字库的编译期红线。

---

## 问题 2：Godot 4.7.2 Android 10+（API 29–36）横屏沉浸模式、安全区与触控 API

### 2.1 横屏沉浸模式、Edge-to-Edge 与 `DisplayServer.GetDisplaySafeArea()`

1. **Android 导出预设与 API 35–36 演进**：
   - Godot 4.5–4.7 的 Android 导出预设提供 `screen/immersive_mode`（隐藏系统状态栏与导航栏）和 `screen/edge_to_edge`（允许内容延展到系统栏与挖孔下方）。
   - 自 **Android 15（API 35）与 Android 16（API 36）**起，系统对 `targetSdk >= 35` 应用强制启用 Edge-to-Edge，窗口内容默认绘制在状态栏、手势条和前置摄像头挖孔下方。即使开启 `immersive_mode = true`，物理挖孔与系统边缘手势区依然存在，HUD 交互控件必须主动避让。
2. **`DisplayServer.GetDisplaySafeArea()` 行为与边界**：
   - **签名与返回值**：`Rect2I DisplayServer.GetDisplaySafeArea()`，在 Android 端由 `DisplayServerAndroid` / Java 层通过 `WindowInsetsCompat` 汇总系统栏与 `DisplayCutout` 计算得到。
   - **坐标系**：始终为**物理窗口像素**。配合方案 1 的根 `Window` `stretch/mode="disabled"`，安全区坐标可直接与 `DisplayServer.WindowGetSize()` 做四边差值计算，**无需任何缩放矩阵逆变换**：
     ```csharp
     Rect2I safeArea = DisplayServer.GetDisplaySafeArea();
     Vector2I windowSize = DisplayServer.WindowGetSize();
     int leftInset = Math.Max(0, safeArea.Position.X);
     int topInset = Math.Max(0, safeArea.Position.Y);
     int rightInset = Math.Max(0, windowSize.X - safeArea.End.X);
     int bottomInset = Math.Max(0, windowSize.Y - safeArea.End.Y);
     ```
   - **横屏关键坑点**：
     - **非对称挖孔与 180° 旋转**：Sensor Landscape 下，设备顺时针/逆时针旋转 180° 时，摄像头挖孔会在左侧（`leftInset > 0`）和右侧（`rightInset > 0`）之间切换。**必须独立应用四边 inset**，不能假设对称或只在顶部；且必须订阅 `GetTree().Root.SizeChanged`（以及首帧 `CallDeferred` 重算，规避 Android 启动首帧或沉浸模式切换瞬间 insets 尚未稳定的问题）。
     - **圆角与手势条余量**：Android `DisplayCutout` 不一定涵盖大曲率屏幕圆角（`RoundedCorner`）及沉浸模式隐藏后底部边缘手势触发区，工程上应在四边 inset 基础上叠加 **≥ 8–12 dp 的最小视觉/防误触安全边距**。
     - **桌面端回退行为**：桌面平台上 `GetDisplaySafeArea()` 返回屏幕工作区（受任务栏影响，且属于桌面全局坐标而非窗口局部坐标），因此在桌面端预览模式切勿直接使用其返回值，应使用窗口全矩形 `(0, 0, winW, winH)` 或显式可配置的模拟安全区（如模拟左侧 48px 挖孔）用于调试。
   - **`DisplayServer.GetDisplayCutouts()`**：返回 `Array<Rect2>` 列出每个独立挖孔矩形；对于本项目「左右两侧放置虚拟控制 + 右上角齿轮」的 HUD 布局，`GetDisplaySafeArea()` 已足够清晰且不易在多挖孔/折叠屏设备上误算。

### 2.2 多点触控事件（`InputEventScreenTouch` / `InputEventScreenDrag`）与防卡键

- **事件语义**：
  - `InputEventScreenTouch`：代表单根手指按下（`Pressed == true`）或抬起（`Pressed == false`），携带唯一手指槽位 `Index`（`int`）、`Position`（当前 Viewport 坐标）以及 **`Canceled`（`bool`）**。
  - `InputEventScreenDrag`：手指按住滑动时持续触发，携带同一 `Index`、`Position`、`Relative`、`Velocity`。
- **并发多点追踪契约**：
  - 左手虚拟四向盘与右手 `OK`/`Back` 必须各自记录当前绑定的 `activeFingerIndex`（如左手 `Index = 0` 拖动保持行走，同时右手 `Index = 1` 点击 `OK` 触发交互或加速对白），绝不混用全局单点状态。
  - **滑出不脱手**：四向盘一旦捕获某 `Index`，后续该 `Index` 的 `InputEventScreenDrag` 即使超出初始绘制圆环也应继续按相对圆心向量计算四向输入（支持大拇指在四方向间连续滑动切换），直到收到该 `Index` 的抬起或取消事件。
- **防卡键三道防线**：
  1. 处理 `InputEventScreenTouch.Canceled == true`（系统三指截屏、边缘返回手势接管、通知弹窗、来电打断时 Android 会下发 `ACTION_CANCEL`，Godot 映射为 `Canceled = true`），立即释放对应 `Index`；
  2. 监听节点 `_Notification` 中的 `NotificationApplicationFocusOut`、`NotificationWMWindowFocusOut`、`NotificationApplicationPaused`，强制清空所有活跃触控槽位；
  3. 隐藏或禁用 HUD（如进入设置面板）时，同步清空所有按住的方向/按钮状态。

### 2.3 `TouchScreenButton` vs 自定义 `Control`

| 维度 | `TouchScreenButton` | 自定义 `Control`（推荐） |
| :--- | :--- | :--- |
| 节点基类与布局 | 继承自 `Node2D`，**无锚点、无容器布局**，多分辨率/安全区定位全靠手工算 `Position`/`Scale` | 继承自 `Control`，原生支持 Anchors、`MarginContainer` 安全区与响应式布局 |
| 多点触控能力 | 原生多点（仅限单按钮按压） | 在 `_Input`/`_GuiInput` 中按 `Index` 追踪 `ScreenTouch`/`ScreenDrag`，支持**真多点 + 四向连续滑动/死区** |
| 与统一输入层解耦 | `Action` 直接耦合 `InputMap`，难以在探索/菜单/战斗/对白间做统一逻辑输入抽象与状态隔离 | 直接向本项目统一逻辑输入抽象层发射语义动作（`Up/Down/Left/Right/Confirm/Cancel`），无版权测试可直接注入合成事件 |
| 桌面端预览调试 | 需额外开启 `emulate_touch_from_mouse`（会干扰标准鼠标 UI） | 同一控件同时处理 `ScreenTouch`/`ScreenDrag`（真机）与非模拟 `MouseButton`/`MouseMotion`（桌面预览），零冲突 |
| 视觉与动效 | 仅支持 `TextureNormal`/`TexturePressed` 两态贴图 | 支持高清矢量 `_Draw()`、动态透明度/缩放、按下高亮与大拇指指向反馈 |

**结论**：虚拟四向控制与 `OK`/`Back` 按钮采用**自定义 `Control`** 实现；右上角齿轮与「移动端设置面板」直接使用标准 Godot `Control` 控件树（`Button`、`HSlider`、`CheckButton`、`OptionButton`）。

### 2.4 `emulate_mouse_from_touch` 的机制与推荐配置

- **官方机制**：项目设置 `input_devices/pointing/emulate_mouse_from_touch` 默认值为 **`true`**。开启时，Godot 会将屏幕触摸自动合成为 `InputEventMouseButton` / `InputEventMouseMotion`，并为其标记 **`event.Device == InputEvent.DeviceIdEmulation`（常量值 `-1`）**。
- **为什么不能全局关闭**：
  - 标准 Godot `Control` 控件（如右上角「移动端设置面板」里的滑块 `HSlider`、复选框 `CheckButton`、下拉框与关闭按钮）依赖鼠标事件驱动；若关闭 `emulate_mouse_from_touch`，这些标准设置面板控件将无法响应触摸点击。
- **为什么会引发双触发坑点**：
  - 若自定义触控 HUD 同时监听 `InputEventScreenTouch`（移动端）和 `InputEventMouseButton`（桌面端预览调试），在真机上一次点击会先触发 `ScreenTouch`，紧接着再触发 `Device == -1` 的模拟 `MouseButton`，造成单次点击触发两次 `Confirm`/`Cancel`！
- **推荐配置与铁律**：
  1. 保持 `input_devices/pointing/emulate_mouse_from_touch = true`；
  2. 所有自定义游戏触控 HUD 控件在处理 `InputEventMouseButton` / `InputEventMouseMotion` 时，**首行强制过滤 `if (mouseEvent.Device == InputEvent.DeviceIdEmulation) return;`**；
  3. 仅在原生触控（`InputEventScreenTouch` / `InputEventScreenDrag`）和桌面真实鼠标（`Device != -1`）两条完全互斥的通道上驱动虚拟按键，并在命中后调用 `AcceptEvent()` / `SetInputAsHandled()` 防止事件穿透。

### 2.5 不同屏幕比例与 DPI 缩放（手机 vs 折叠屏 vs 平板）

- **Android DPI API 实情**：
  - `DisplayServer.ScreenGetDpi()` 返回设备物理 DPI（Android 基准 `mdpi = 160 dpi`，现代手机常见 `320–560 dpi`，平板常见 `220–320 dpi`）。
  - `DisplayServer.ScreenGetScale()` 在 Android 平台上并不像 macOS/iOS 那样返回像素密度倍率，通常保持 `1.0f`，**不可用于计算 Android 触控控件物理尺寸**。
- **推荐的物理尺寸 + 屏幕比例双重钳制策略**：
  - 定义密度换算因子：`float dpScale = OS.HasFeature("android") ? Math.Clamp(DisplayServer.ScreenGetDpi() / 160f, 1.0f, 4.0f) : Math.Clamp(windowSize.Y / 720f, 0.75f, 2.5f);`
  - 虚拟控件按人体工学物理尺寸设计（如 `OK`/`Back` 直径 `56–64 dp`，四向盘外径 `136–156 dp`，右上角设置齿轮 `44–48 dp`），再乘以用户设置面板中的「HUD 缩放倍率（如 `0.8×–1.3×`）」，最后用 `Math.Min(dpTargetPx, windowSize.Y * maxShortSideRatio)`（如四向盘不超过短边 36%、单按钮不超过短边 16%）做上限钳制：
    - **全面屏手机（如 20:9 `2400×1080`, ~405 dpi）**：`320×200`（16:10）画布居中时左右各有约 `336 px` 黑边，四向盘与 `OK`/`Back` 自然落在左右黑边与边缘区域，几乎不遮挡核心游戏画面；
    - **平板（如 16:10 `2560×1600`, ~270 dpi）**：受物理 dp 钳制，按钮保持舒适大拇指大小而不会暴涨成巨无霸，半透明叠在四角边缘；
    - **桌面预览（`1280×800`）**：按窗口高度参考比例缩放，开发者可在桌面直接验证布局与交互。

---

## 一手参考出处

### 仓库源码与 ADR
1. `src/Pal.Game/project.godot`（L8–L15，现有 `320×200` viewport 整数缩放配置）
2. `tests/Pal.Game.Tests/project.godot`（L11–L18，测试工程独立配置）
3. `src/Pal.Game/Scripts/Rendering/PalOffscreenCompositor.cs`（L47–L179, L415–L521，Route C 三 `SubViewport` 管线与主线程资源解绑）
4. `src/Pal.Game/Shaders/pal_final_lut.gdshader`（L16–L60）与 `src/Pal.Game/Shaders/pal_ui_lut.gdshader`（L16–L42）
5. `src/Pal.Game/Scripts/GameStartup.cs`（L50，`MinSize`）、`src/Pal.Game/Scripts/Main.cs`（L402–L439，全屏切换与桌面设置）
6. `src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs`、`src/Pal.Game/Scripts/UI/PalMenuView.cs`、`src/Pal.Game/Scripts/Cutscene/PalTitleMenuOverlay.cs`、`src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs`、`src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs`（L218–L228）
7. `tests/Pal.Game.Tests/Tests/ViewportTests.cs`（L18–L37）、`tests/Pal.Game.Tests/Tests/WorldWindowRecoveryTests.cs`（L156, L185–L186）
8. `tests/Pal.Game.Tests/E2E/YamlE2ERunner.cs`（L231, L511, L757）、`GameplayDriver.cs`（L531–L536）、`M10B5ChapterRegressionTests.cs`（L243–L244）、`L3PixelInspector.cs`（L37–L56）
9. `docs/adr/0015-route-c-layered-ui-and-four-class-bitmap-font.md` 与 `tools/Pal.Analyzers/BannedSymbols.Game.txt`（L9–L12）

### Godot 4 官方文档与引擎源码
1. Godot Docs — *Multiple resolutions*（`stretch/mode`: `disabled` / `canvas_items` / `viewport`, `scale_mode`: `integer` / `fractional`）
2. Godot Docs — *SubViewport* / *SubViewportContainer*（`stretch`, `stretch_shrink`, `handle_input_locally`, `render_target_update_mode`）
3. Godot Docs — *DisplayServer*（`get_display_safe_area`, `get_display_cutouts`, `screen_get_dpi`, `screen_get_scale`, `window_get_size`）
4. Godot Docs — *Exporting for Android*（`screen/immersive_mode`, `screen/edge_to_edge`, Target SDK 35/36）
5. Godot Docs — *InputEvent* / *InputEventScreenTouch* / *InputEventScreenDrag* / *TouchScreenButton*（`DEVICE_ID_EMULATION = -1`, `canceled`, `input_devices/pointing/emulate_mouse_from_touch`）
6. Godot Engine Source — `platform/android/display_server_android.cpp` & `WindowInsetsCompat` safe area mapping
