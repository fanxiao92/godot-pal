# ADR-0017：外部 `.pck` 单一真相源与无版权最小合成测试替身架构

- **状态**：Accepted
- **日期**：2026-12-12
- **关联规格**：[M15 父规格 #453](https://github.com/fanxiao92/godot-pal/issues/453)（实施子票 [#454](https://github.com/fanxiao92/godot-pal/issues/454)、[#455](https://github.com/fanxiao92/godot-pal/issues/455)、[#456](https://github.com/fanxiao92/godot-pal/issues/456)、[#457](https://github.com/fanxiao92/godot-pal/issues/457)、[#458](https://github.com/fanxiao92/godot-pal/issues/458)）
- **演进关系**：统一收口早期外置资产包瘦身、散文件准备切片与测试替身的多轨演进（承接并取代历史阶段性方案，不恢复已归档旧 ADR 与根目录 `GLOSSARY.md`/`ARCHITECTURE.md`），并与 [ADR-0014](0014-multi-worktree-godot-concurrency-and-external-pck.md)（多 worktree 并发护栏锁）、[ADR-0015](0015-route-c-layered-ui-and-four-class-bitmap-font.md)（路线 C UI 渲染与零回退字库）及 [ADR-0016](0016-three-layer-asset-closure-guardrails.md)（三层防遗漏资产闭环护栏）共同构成当前唯一权威架构基线。

## 背景

在 M1–M14 增量演进过程中，仓库曾先后保留了多条历史资产与运行路径：

1. 早期 M2/M3/M4、独立对话、Story/Dynamic 切片及静态 `samples/` 样例与正式全战役世界主机并存，导致运行时存在多套 CLI 入口、大量分支与静默降级/回退路径；
2. 外部资产包与本地散文件缓存（`src/Pal.Game/Assets/T3Real` 目录链接、`assets prepare --scope default|full`、`FormatVersion` 兼容分支）双轨并行，增加了多 worktree 同步与打包审计的维护成本；
3. 游戏集成测试分散依赖静态 `.tres` 夹具、目录链接挂载与各测试内联世界构造器，难以统一验证 11 域生产资产契约。

为彻底消除“多入口、多格式、静默回退、旧切片残留”的长期维护负担，M15 将运行期与测试期资产体系一次性收敛至**双轨正交的单一真相源**：生产/实机只认外部 `.pck`，无版权自动化测试只认 `SyntheticCampaignFixture`。

## 核心领域术语

- **正式外部资产包（Canonical Asset Packs）**：由 `./pal.ps1 assets pack` 从用户本地正版《仙剑奇侠传 1998 柔情版》（WIN95）原始归档离线提取、转换并打包生成的只读双包（`pal-assets.pck` + `pal-audio.pck`）。包内资源统一挂载于单一虚拟根 `res://Assets/Pal`，严格遵守 12 域白名单（11 个必选域 + 条件可选 `CutsceneVideos`），不含 `*.import` 散文件与旧版 `FormatVersion` 分支；默认输出至 worktree 忽略目录 `.artifacts/asset-packs/`，永不入库、永不上传。
- **无版权最小合成测试替身（Synthetic Test Fixtures）**：由 `tests/Pal.Game.Tests` 中的 `SyntheticCampaignFixture` 在测试隔离目录下纯代码合成的零版权最小全战役数据集（覆盖全部 11 个必选资源域与完整 71 帧 `UiSprite` 契约，并可复用生产打包器 `PackExternalAssets.Pack` 产出临时双 `.pck`）。用于支撑离线无版权 CI（`ci game` / `ci prepare`）在无任何真实版权素材条件下走完与生产一致的加载、渲染与业务路径。

## 决策

### 1. 统一虚拟根 `res://Assets/Pal` 与 12 域白名单

- 外部资产包内全部原生资源统一位于 `res://Assets/Pal/`，原生包清单位于 `res://Assets/Pal/Packs/pal-{assets,audio}.manifest.tres`，移除 `FormatVersion` 历史版本字段与兼容分支。
- `PackExternalAssets` 强制执行 12 域白名单（`pal-assets.pck` 含 `World`、`Dialogue`、`Cutscenes`、`CampaignData`、`UiSprite`、`EffectSprite`、`FireEffects`、`FighterSprites`、`EnemySprites`、`ItemBitmaps` 及条件域 `CutsceneVideos`；`pal-audio.pck` 含 `Audio`），拒绝任何非白名单目录或 `*.import` 残留（fail-closed）。

### 2. 单一离线准备与打包管线

- 退役面向用户的 `assets prepare` 与 `--scope default|full`，彻底消除 worktree 内 `src/Pal.Game/Assets/T3Real` 目录链接。
- `./pal.ps1 assets pack [--out-dir <dir>] [--only assets|audio|all]` 在内部暂存目录（`$LOCALAPPDATA/godot-pal-cache/staging/<rawHash>/`）完成增量转换后，强制执行层 A `CampaignClosureAuditor` 闭环审计；审计通过后才原子写出 `.pck`（默认 `.artifacts/asset-packs/`）。
- `CutsceneVideos` 采用“先扫描源 AVI（`1..6.avi`）、无源合法跳过、有源缺 `ffmpeg` 或转码失败立刻 fail-closed”的明确契约。
- `./pal.ps1 assets audit [--assets-pck-dir <dir>]` 改为纯 .NET GDPC 直读审计，直接核验外部双 `.pck` 索引与清单对 `PAL_RAW_DATA_DIR` 的 100% 闭环覆盖；`./pal.ps1 assets status [--assets-pck-dir <dir>]` 核验目标 `.pck` 完整度与签名。

### 3. 生产客户端单一入口与三层 `.pck` 发现

- `GameStartup` 成为生产客户端唯一命令行入口，仅接受 `--assets-pck-dir <dir>`；传入任意其他未知参数立刻 fail-closed。编译期护栏 `PAL0013` 禁止 `Pal.Game` 运行时在 `GameStartup` 与 `Editor` 之外调用 `OS.GetCmdlineArgs()`、`OS.GetCmdlineUserArgs()` 或 `Environment.GetCommandLineArgs()`。
- `GameSceneConfiguration` 收敛为单一必填 `AssetRootUri`（默认 `res://Assets/Pal`）及其 12 域派生只读属性，彻底移除旧 `FromArguments` 与分散 URI 开关。
- `ExternalAssetPackPolicy` 统一全部入口（导出客户端、Godot 编辑器/开发运行、`Inspect-PalWorld.ps1`、T3 E2E、实料 Soak）的三层 `.pck` 发现优先级（显式覆盖严格 fail-closed，绝不跨层静默回退）：
  1. CLI `--assets-pck-dir <dir>`
  2. 环境变量 `PAL_ASSETS_PACK_DIR`
  3. 默认位置：导出模板（`template`）为可执行文件同级目录；非导出环境为 `<worktree>/.artifacts/asset-packs`。

### 4. 生产零回退与 11 域启动硬校验

- `Main._Ready` 无条件校验 `AssetRootUri` 下全部 11 个必选资源域（6 个核心清单/字库/语言/战役数据 + `UiSprite/Sprites/9.res` + `EffectSprite/Sprites/10.res` + `FireEffects`/`FighterSprites`/`EnemySprites`/`ItemBitmaps` 非空目录）；缺失即输出统一诊断 `Startup failed (mode=..., assets-root=...): <detail>` 并附修复提示。
- 彻底清零生产代码中的静默占位、本地回退 LUT、合成占位精灵、旧 RGBA8 纹理兼容分支与非法状态容错（保留原版 98 数据合法的 0 字节 MKF 块跳过语义）。

### 5. 旧切片全面退役、5 场景规范 E2E 与防回流护栏

- 全面删除 M2/M3/M4、Story/Dynamic 独立切片、静态 `samples/`、`src/Pal.Game/Samples/`、`src/Pal.Core/Legacy/`、`tests/Pal.Game.Tests/Tests/Fixtures/` 及 6 个旧 E2E YAML，将唯一边界断言上移至基于 `SyntheticCampaignFixture` 的 `Pal.Game.Tests` 或合入 5 个规范 T3 GPU E2E 场景（`world-new-game-cross-scene`、`m9a-rendering-and-audio`、`m9b-title-cutscene-and-ending`、`c1-yuhang-s0-s2`、`c1-yuhang-s3-s5`）。
- 静态护栏锁死防回流：
  - `Pal.Analyzers`：`PAL0013` 锁死命令行读取；清零已退役的 `PAL0011`、`PAL0001` Legacy 子规则与 `PAL0008` 退役白名单项；
  - `Test-UnitBoundary.ps1`：移除根目录 `samples` 白名单；
  - `Test-RepoHygiene.ps1`：永久封禁退役目录、退役 `Prepare-*.ps1` 脚本及退役契约字面量；
  - 层 B `AssetConsumptionRegistry`：禁止任何 `Consumed` 锚点指向 `Legacy/`、`Samples/` 或 `Editor/`，维持 7 个正式 UI 视图零豁免；
  - 导出壳纵深防御：`export_presets.cfg` 与 `ShellPackageAuditor` 持续保留 `Assets`/`Samples`/`Editor` 禁入约束。

## 后果与权衡

- **收益**：客户端、编辑器、巡检脚本与 T3 E2E 共享唯一资产契约与启动路径，消除所有散文件回退与版本分叉；新 worktree 仅需复制约 77 MB 双 `.pck` 即可开箱运行全部实机测试；无版权 CI 与真实实料彻底解耦且共享同一 11 域结构约束。
- **约束**：本地实机运行与 T3 GPU E2E 必须先通过 `./pal.ps1 assets pack` 生成（或同步）外部双 `.pck`，不再支持直接从散文件缓存启动。
