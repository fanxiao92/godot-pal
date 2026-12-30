# godot-pal

《仙剑奇侠传 1998 柔情版》（WIN95）的跨平台桌面重新实现，基于 Godot .NET 与 C# 从头构建。

## 1. 项目简介与边界

- **忠实移植优先**：以还原原版 98 柔情版的数据语义、事件脚本、战斗公式、320×200 索引调色板渲染与 RIX/OPL2 音频为第一目标；忠实还原与现代桌面扩展（如音频/退出系统菜单、无障碍打包）显式分离。
- **参考而非 fork**：`reference/sdlpal/` 中的 C 源码仅作只读规格参考（公式、opcode 与数据语义以此为准），永不编译、永不运行。
- **版权与隐私边界**：仓库不含任何原版游戏数据、派生资源、外部 `.pck` 资产包或版权截图；运行游戏与实机测试需用户自备本地正版 98 柔情版原始数据，所有派生包与导出产物仅存放在本地忽略目录。

## 2. 技术栈与本地环境要求

| 项目 | 基线要求 |
| --- | --- |
| 语言与运行时 | C# / `.NET 10`（SDK 版本以 `global.json` 为准） |
| 游戏引擎 | Godot `.NET 4.7.2-stable`（标准非自包含版，禁用 `_sc_`/`._sc_` 便携模式） |
| 构建资源 | 安装 Git LFS。项目 SVG 图标、Android PNG 图标等资源按 `.gitattributes` 跟踪。若克隆时跳过了 LFS 下载，运行 `git lfs pull --include="src/**,tests/**,tools/**"` 补齐构建文件。 |
| 统一任务入口 | 仓库根目录 `Makefile`（底层委托跨平台 CLI `tools/Pal.Build`） |
| 原版数据前置 | 本地正版 98 柔情版（WIN95）原始 MKF 归档目录（通过环境变量 `PAL_RAW_DATA_DIR` 指定） |
| 可选过场转码 | 若原版数据包含过场 `AVI`（`1..6.avi`），打包时需本机可用 `ffmpeg` |

## 3. 快速开始

### 安装固定版 Godot

```bash
# 定位已安装的 Godot 4.7.2-stable mono，或自动下载到本地隔离目录
make godot-locate
make godot-install
```

### 准备共享缓存与外部双 `.pck` 资产包

将 `PAL_RAW_DATA_DIR` 指向本地原始 98 柔情版数据目录，运行离线提取、导入与闭环审计：

```bash
make assets-stage   # 准备并闭环审计 12 域共享本地现代资产缓存（供打包与本地内嵌共用）
make assets-pack    # 输出只读外部双包（默认生成至 .artifacts/asset-packs/）
make assets-status  # 校验外部双包就绪状态
```

### 运行与打包游戏

- **Godot 编辑器 / 命令行开发运行**：确保 `.artifacts/asset-packs/` 下已生成 `pal-assets.pck` 与 `pal-audio.pck`（或通过 `PAL_ASSETS_PACK_DIR` / `--assets-pck-dir <dir>` 指定路径），直接运行 `src/Pal.Game`。
- **导出 Windows x64 发行包**：
  - 纯引擎空壳包：`make package-win64`（可选 `PREPARE_ASSETS=1`），将 `pal-assets.pck` 与 `pal-audio.pck` 放置于可执行文件同级目录即可启动。
  - 本地自用内嵌包（严禁分发）：先运行 `make assets-stage`，再执行 `make package-win64 EMBED_ASSETS=1`。
- **导出 Android arm64-v8a APK**：
  - 先运行只读环境巡检：`make android-doctor`（校验 JDK 17、Android SDK 36 与 Godot 导出模板）。
  - 纯引擎空壳 APK：`make package-android`（可选 `SIGNING=debug|release`、`VERSION_CODE=<正整数>`；将双包通过 `adb push` 放入设备 `/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs/`）。
  - 本地自用内嵌 APK（严禁分发）：先运行 `make assets-stage`，再执行 `make package-android EMBED_ASSETS=1`（同样支持 `SIGNING=debug|release` 与 `VERSION_CODE=<正整数>`）。

### 常用构建与验证入口

```bash
make help          # 查看完整任务目录与变量说明
make check-arch    # 架构边界、仓库卫生、账本零漂移与分析器守卫
make unit          # 运行全部纯 .NET 单元测试
make unit PROJECT=build FILTER=AffectedSelectionTests  # 最小复现：指定类或方法
make affected ARGS=--explain  # 只预览计划，未执行检查
make affected      # 先预检，再执行命中项；纯文档不跑测试
make gas-godot     # 运行独立 Pal.Gameplay.GAS.GodotTests 无版权 Godot 插件测试（支持 FILTER=...）
make full          # L3：架构检查、解决方案构建、资源 Lint、.NET、Prepare、gas-godot、无版权 Game
make ui-qa PANEL=status ASSETS_PCK_DIR=<双包目录>  # 本机 GPU，移除 PANEL 跑全部 UI 状态
make ui-qa-report FROM=.artifacts/ui-qa/<运行目录名>  # 只重建本机 HTML 和 JSON
```

提交前按[验证指南](docs/testing.md)核对影响计划、实际结果与未验证项。PR 在干净检出中独立执行完整无版权检查；[影子报告](docs/ci-shadow.md)只观察、不减测。本分支的 PR 工作流并行运行 `ci-shadow` 和[严格汇总](docs/ci-gate.md) `ci-gate`，并配有默认分支只读 `workflow_run` 核验工作流 `ci-trusted-verify.yml`（`make ci-verify`），均只作观察与核验，不替换原有必需检查。`make ci-shadow`、`make ci-gate` 与 `make ci-verify` 仅适用于各自的 Actions 上下文。`make ci-recovery ARGS="--affected Menu"` 仅[预览恢复限制](docs/ci-recovery.md)，不能授权合入。

UI 截图只保存在本机。采集成功不代表验收通过；[人工确认与增量回归](docs/testing.md#ui-qa)说明基准登记和 `--strict` 用法。更多验证分层、多 worktree 并发规则与本地实机 GPU E2E 说明见 [docs/testing.md](docs/testing.md)。

## 4. 仓库模块结构

| 目录 | 职责 |
| --- | --- |
| `src/Pal.Core` | 纯 .NET 游戏核心逻辑（场景、事件 VM、战斗、存档、音频合成、日志脱敏），零 Godot 依赖 |
| `src/Pal.Gameplay.GAS` | 独立纯 .NET 游戏能力子系统库（标签、属性、`AbilitySystem`），零 Godot 与业务工程依赖 |
| `addons/` | 独立 Godot 插件（如 `addons/pal_gameplay_gas/`：GAS 自定义资源、静态校验器、免启试跑器与编辑器底部面板） |
| `src/Pal.Gameplay.Inventory` | 独立纯 .NET 库存子系统库（纯依赖反转物品契约、物品目录、稳定槽位容器与复合操作），零 Godot 与业务工程依赖 |
| `src/Pal.Gameplay.Narrative` | 独立纯 .NET 剧情脚本内核库（基于 Yarn Spinner 3 的纯内存合批编译、节点元数据导出、行键打标、游戏无关 Schema 注册、两层静态校验、拉取式 `NarrativeStepper`、三态 Skip 与动态绑定失败策略），零 Godot 与业务工程依赖 |
| `src/Pal.BattleSolver` | 纯 .NET 离线战斗求解库（束搜索、近失轨迹诊断、装备换装推演），零 Godot 依赖 |
| `src/Pal.Game` | Godot .NET 运行时客户端（320×200 索引调色板分层渲染、UI、音频输出与场景宿主） |
| `tools/Pal.Build` | 跨平台统一前端 CLI（测试编排、并发护栏锁、架构/卫生检查、Godot 管理、打包与巡检） |
| `tools/Pal.Extract` | 纯 .NET 离线 MKF 解析、数据/事件转写、资产审计与能力/消费账本导出工具 |
| `tools/Pal.BattleSolver.Cli` | 离线战斗求解命令行入口（详见 [tools/Pal.BattleSolver.Cli/README.md](tools/Pal.BattleSolver.Cli/README.md)） |
| `tools/Pal.Analyzers` | Roslyn 编译期架构与日志护栏分析器（`PAL0001`–`PAL0017`） |
| `tests/` | 分层测试工程（纯 .NET 单元/集成测试、离线准备测试、独立 GAS 插件测试 `Pal.Gameplay.GAS.GodotTests` 与独立 GdUnit4 游戏测试 `Pal.Game.Tests`） |
| `docs/` | 面向维护者的文档目录、验证指南、核心子系统设计与架构决策记录（ADR） |

## 5. 深入阅读

- [ARCHITECTURE.md](ARCHITECTURE.md) — 系统鸟瞰图、模块边界、架构不变量与横切机制
- [docs/README.md](docs/README.md) — 完整文档导航（核心子系统设计、验证指南与 ADR 索引）
- [GLOSSARY.md](GLOSSARY.md) — 项目统一领域术语表
