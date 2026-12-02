# ADR-0010：Windows x64 纯引擎空壳分发与外部原生 `.pck` 资产挂载

- **状态**：Accepted
- **日期**：2026-12-02
- **关联规格**：[M11 规格（PRD）#355](https://github.com/fanxiao92/godot-pal/issues/355)（[规划地图 #350](https://github.com/fanxiao92/godot-pal/issues/350)、[导出与挂载研究 #351](https://github.com/fanxiao92/godot-pal/issues/351#issuecomment-7334227613)、[CI 与产物研究 #352](https://github.com/fanxiao92/godot-pal/issues/352)、[核心决策 #353](https://github.com/fanxiao92/godot-pal/issues/353#issuecomment-7334684833)、[终稿拆分 #354](https://github.com/fanxiao92/godot-pal/issues/354#issuecomment-7334857683)）
- **编号说明**：[ADR-0009](0009-m9-audio-video-and-indexed-lut-rendering.md) 曾注记后续 LRA 沉淀回路落地时顺延使用 `ADR-0010`；经 `#353`/`#354` 决策，本记录正式使用 `ADR-0010`，后续 LRA 沉淀回路落地时再顺延编号。

## 背景

M10 完成 98 柔情版全流程通关与桌面签收后，项目需要向最终用户交付脱离开发环境、解压即用的 Windows x64 桌面发行包，并在 GitHub Actions 中自动化构建与验证发行产物。这一需求同时面临三项刚性约束：

1. **版权隔离红线**：公开仓库、CI 日志与 GitHub Release 产物严禁包含任何原版 `*.MKF` 归档或 `T3Real` 派生资产；用户必须基于本机合法持有的原版数据生成外部资产并与纯引擎包组合运行。
2. **Godot 原生资源依赖链**：实测全量 `T3Real`（`--scope full`）包含 146,616 个文件、约 2,619 MB（其中音频占约 1,815 MB，`World` 含 71,079 张 `.png` 与 71,079 个 `.import`）。即使路线 C 渲染管线不直接渲染 legacy `Texture2D`，Godot `ResourceLoader.Load` 反序列化 `Sprite-*.tres` / `Tiles-*.tres` 时仍立即解析 `ExtResource("*.png")` → 读取 `.import` → 加载 `res://.godot/imported/*.ctex`（约 144,598 个文件、30.45 MB）。缺失 `.godot/imported/*.ctex` 会导致独立 `.exe` 加载场景失败。
3. **运行时契约稳定性**：`src/Pal.Game` 与 `src/Pal.Core` 已建立 `res://Assets/T3Real/...` URI 契约、`NativeContentDependencies.ValidateUri`、`DirAccess.Open`、`PAL0007`（`CacheMode.IgnoreDeep`）及既有 `Scripts/Resources/*.tres` 绑定，且需保持运行时墙后零 MKF、零离线 JSON 的既定边界。

## 决策

### 1. Windows x64 纯引擎空壳分发与零版权审计

- 公开 CI（`.github/workflows/package.yml`，独立于 `main` 必需合并门禁）与本地 `./pal.ps1 package win64` 仅构建与分发**纯引擎空壳便携包**（`.zip` + `SHA256SUMS.txt` + `pck-manifest.txt`，不含任何原版或派生版权资产）。
- `src/Pal.Game/export_presets.cfg` 零本机绝对路径，固定配置 `binary_format/embed_pck=false`（独立 `Pal.Game.pck` 便于机审）、`binary_format/export_console_wrapper=2`（同时产出 GUI 与控制台包装器以支持无头冒烟）与 `exclude_filter="Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*"`。
- 导出后由纯 .NET `GDPC`/Zip 审计器硬断言空壳包零版权泄漏并校验体量上限，同时经 `Pal.Game.console.exe`（带显式超时）执行三项无头 fail-closed / 版本冒烟；具体产物文件清单、审计禁止模式、体量阈值与版本串以 [M11 实施计划](../milestones/m11/plan.md) 与 [PRD #355](https://github.com/fanxiao92/godot-pal/issues/355) 为单源。

### 2. 外部原生 `.pck` 双基础包 + 可选补丁包叠加挂载

- 采用 Godot 官方标准 `ProjectSettings.LoadResourcePack(path, replaceFiles: true)` 在 `GameStartup._Ready()` 调用 `base._Ready()`（`ValidateDefaultLaunchRequiredAssets`）之前挂载外部资产包。
- 本机通过 `./pal.ps1 assets pack --scope full` 无头读取已准备的 `T3Real` 共享缓存，解析 `*.png.import` 的 `dest_files` 并将对应 `src/Pal.Game/.godot/imported/*.ctex` 一并打入 `res://.godot/imported/...`（跳过 `.gdignore`、`.stamps/*`、`cache-manifest.json`），按域拆分为两个必需基础包：
  - `pal-assets.pck`（场景、精灵、对话、数据表、过场视频及 `.godot/imported/*.ctex`，约 0.85 GB）
  - `pal-audio.pck`（全量音频，约 1.82 GB）
- 支持在同目录下按文件名升序自动挂载可选增量覆盖包 `pal-patch-*.pck`，保留 Godot 原生补丁覆盖能力。

### 3. 查找优先级、原生 `.tres` 清单强校验与桌面弹窗门控

- **启用门控**：仅在 `OS.HasFeature("template")` 导出客户端默认启用外部 `.pck` 挂载（Godot 4 已移除 `"standalone"` 标签）；编辑器开发与 GdUnit 测试默认保持直接读取工作区 `res://Assets/T3Real`。
- **路径查找顺序（fail-closed）**：
  1. CLI 参数 `--assets-pck-dir <dir>`（显式指定时，目录无效或缺少必需 `.pck` 立即 fail-closed，不静默回退）；
  2. 环境变量 `PAL_ASSETS_PACK_DIR`（未传 CLI 时检查；显式设置但无效或缺包同样 fail-closed 不回退）；
  3. 均未显式指定时，仅检查可执行文件同级目录（`OS.GetExecutablePath().GetBaseDir()`）这一层，不递归扫描，不探测 `user://packs`。
- **原生 `.tres` 清单校验（零 JSON 红线）**：`pal-assets.pck` 与 `pal-audio.pck` 均为必需包，打包时各写入原生 Godot Resource 清单（`.tres`，独立新增资源类，不修改 `src/Pal.Game/Scripts/Resources/` 既有 `.tres` 绑定），包含整型 `FormatVersion = 1`、`PackKind` 与 `PrepareSignature`。客户端挂载后强校验必需双包与所有带清单的 `pal-patch-*.pck` 的 `FormatVersion`，缺失或不匹配即 fail-closed 并提示重新运行 `./pal.ps1 assets pack`。
- **缺资产弹窗与无头隔离**：在 `GameStartup.ExitOnFailure` 中先 `GD.PrintErr(message)`，仅当 `OS.HasFeature("template") && !PalCutsceneVideoHelper.IsHeadless()` 时弹出 `OS.Alert(message, "godot-pal")`（给出目标放置路径、`PAL_ASSETS_PACK_DIR` / `--assets-pck-dir` 说明与 `./pal.ps1 assets pack` 命令），随后释放资源并以退出码 `1` 退出；编辑器模式与 `--headless` 自动化冒烟绝不弹窗阻塞。
- **用户数据落盘**：存档与桌面设置继续写入 `user://`（Windows 落于 `%APPDATA%\Godot\app_userdata\godot-pal\`），兼容只读解压目录。

## 备选方案与放弃原因

### 方案 B：受控外部散文件目录（放弃）

考虑过直接将 `T3Real` 目录整体复制到 `exe` 旁的外部文件夹，由运行时通过 `user://` 或绝对路径加载。放弃该方案的决定性原因如下：

1. **破坏既有 `res://` 依赖链**：`Sprite-*.tres`、`Tiles-*.tres` 与 `*.png.import` 内部写死了 `ExtResource("res://...")` 与 `res://.godot/imported/*.ctex` 路径。脱离 Godot VFS 挂载改为外部文件路径读取，需要大规模重写资源加载器、`NativeContentDependencies.ValidateUri`、`DirAccess.Open` 及 `PAL0007` 契约，且与既定 `.tres` 绑定不兼容。
2. **海量散文件分发与校验代价过高**：`T3Real --scope full` 含 14.6 万个散文件，加上 `.godot/imported/` 的 14.4 万个 `.ctex`，在 Windows NTFS 上复制、移动、删改与完整性校验极慢且极易产生半残目录状态。

### 方案 C：单一大 `.pck` 包或将资产嵌回 `Pal.Game.pck`（放弃）

- 将资产嵌入 `Pal.Game.pck` 违反版权隔离红线，且无法在公开 CI 构建与审计纯引擎空壳。
- 将全部 `T3Real`（~2.62 GB）打入单一 `.pck` 会超过 2 GB 边界，且任何脚本/数据微调都迫使重打 1.82 GB 音频；按 `pal-assets.pck` 与 `pal-audio.pck` 拆包可独立重建（`--only assets|audio|all`）并支持 `pal-patch-*.pck` 增量覆盖。

## 后果与权衡

- **收益**：
  - **版权边界可机审**：空壳 `.pck` 仅含纯引擎与脚本且由纯 .NET `GDPC`/Zip 审计器硬断言零版权泄漏与体量上限，公开 CI 与 Release 产物完全合规。
  - **零破坏性复用既有运行时**：100% 保留 `res://Assets/T3Real/...` URI、既有 `.tres` 绑定、`PAL0007` 契约与编辑器/GdUnit 开发体验；不引入运行时 JSON 解析。
  - **版本演进可控**：原生 `.tres` 清单 `FormatVersion = 1` 与双必需包 fail-closed 机制杜绝静默缺声或资源格式错配；`pal-patch-*.pck` 为后续增量热修保留原生扩展点。
- **代价与兼容性约束**：
  - **强绑定 `.ctex` 导入产物**：`./pal.ps1 assets pack` 依赖本机已通过 Godot 4.7.2 导入生成的 `.godot/imported/*.ctex`，且跨 Godot 主版本或渲染器变更导致 `.ctex` 不兼容时，需递增 `FormatVersion` 并要求用户重跑 `./pal.ps1 assets pack`。
  - **双步骤分发门槛**：最终用户需先解压纯引擎空壳 `.zip`，再于本机基于合法原版数据生成并放入 `pal-assets.pck` 与 `pal-audio.pck`（脱离仓库的独立图形化打包器留待后续里程碑评估）。
  - **目录查找严格收窄**：仅检查显式覆盖路径或 `exe` 同级一层目录，不支持子目录递归或 `user://packs` 自动发现，以避免多份旧资产包静默串用。
