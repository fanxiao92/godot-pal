---
status: Accepted
date: 2026-12-25
---

# ADR-0023：独立游戏子系统库（`Pal.Gameplay.*`）的仓内目录布局、命名与护栏隔离边界

- **现状文档**：架构护栏与模块边界见 [ARCHITECTURE.md](../../ARCHITECTURE.md)、[GLOSSARY.md](../../GLOSSARY.md)
- **演进关系**：基于 [ADR-0020](0020-roslyn-semantic-guardrails-and-project-meta-check.md) 的 Roslyn 编译期护栏与 `ProjectGuardrailChecker` 工程元检查，为 Release 2.0 四个零相互依赖的独立库（GAS、Inventory、Interaction、Dialogue）确立首库样板。（注：原第五个独立库 `Pal.Gameplay.World` 与大世界区块流送方案已结合 HD-2D 游戏调研废弃，见 `#689` / `#761`，整场场景切换与对象稳定标识/状态持久化由消费项目承接。）

## 决策

仓内四个独立游戏子系统库采用 **`.NET` 标准顶层目录 + `Pal.Gameplay.*` 命名空间 + 编译期零业务耦合护栏** 的统一布局：

1. **目录布局（不新增顶层 `libs/`）**：
   - 纯 .NET 核心库置于 `src/Pal.Gameplay.<Domain>/`（首库为 `src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj`）；
   - 纯 .NET 单元测试置于 `tests/Pal.Gameplay.<Domain>.UnitTests/`（首库为 `tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj`）；
   - 后续 Godot 适配与编辑器插件按 Godot Asset Library 惯例置于 `addons/`，并配独立空白 Godot 无头冒烟工程（物理上不含 `src/Pal.Game` 与其他三库）。
2. **命名与“物理零耦合”边界**：
   - 统一使用 `Pal.Gameplay.*` 作为项目内子系统命名根（如 `Pal.Gameplay.GAS`、`Pal.Gameplay.Inventory`、`Pal.Gameplay.Interaction`、`Pal.Gameplay.Dialogue`；Godot 侧加 `.Godot` 后缀）；
   - “零 `Pal.*` 依赖”的实质约束是**零引用游戏业务工程**（`Pal.Core`、`Pal.Game`、`Pal.BattleSolver`、`Pal.Extract`）、零引用其他三库、纯核零 `GodotSharp`，而非禁用 `Pal.Gameplay.*` 命名品牌。
3. **护栏接入（`ProjectGuardrailChecker`）**：
   - 扩展 `ProjectGuardrailChecker` 新增独立子系统库层级，强校验纯核工程运行期项目引用列表恒为空（`[]`）、仅用 `Microsoft.NET.Sdk` 与纯包白名单，并显式挂载 `tools/Pal.Analyzers`（`ReferenceOutputAssembly="false"`，零运行期耦合）及 `BannedSymbols.PureDotNet.txt`；
   - 全部 `.csproj` 加入根目录 `GodotPal.sln` 统一构建，同时保持单库可独立 `dotnet build` / `dotnet test`。

## 备选方案（Considered Options）

- **新增顶层 `libs/<Name>/` 自包含目录 + `RpgKit.*` 命名**：虽然目录上更像独立子仓，但偏离 .NET 多库仓库（`src/` + `tests/`）与 Godot 插件（`addons/`）主流惯例，且需为仓内已有项目引入一套额外虚构品牌前缀，故放弃。
- **采用扁平两段命名 `Pal.GAS`**：虽更短，但在 `src/` 下与仙剑 1.0 游戏业务工程（`Pal.Core`、`Pal.Game`、`Pal.BattleSolver`）混排，不如 `Pal.Gameplay.*` 一眼区分“通用子系统”与“消费项目本体”。

## 后果（Consequences）

- **正面**：复用现有 `RepoHygieneChecker` 根目录白名单与 `ProjectGuardrailChecker` 治理范围，无需新增顶层目录；四个独立库在命名与项目引用上与游戏本体清晰分层，且后续均可独立打包或抽离。
- **权衡**：维护者需通过 `Pal.Gameplay.*` 前缀与 `ProjectGuardrailChecker` 清单（而非单独的顶层 `libs/` 文件夹）识别独立库归属；每个独立库接入时须同步登记到 `ProjectGuardrailChecker` 的受管项目矩阵。

## 演进说明（2026-12-30 · Spec #852 / #853 表驱动配置库层级）

随 Release 2.0 表驱动配置管线（`#852` / `#853`）落地，在既有「独立纯核心库（`StandaloneLibraryCore`，运行期项目引用恒为空）」之外，于 `ProjectGuardrailChecker` 新增专属「表驱动配置库（`TableDataLibrary` / `TableDataUnitTest`）」护栏层级，专供 `src/Pal.Gameplay.TableData` 与 `tests/Pal.Gameplay.TableData.UnitTests` 使用：

1. **纯 `.NET` 零引擎边界**：强校验仅使用 `Microsoft.NET.Sdk`、零 `GodotSharp`、零三方运行时 NuGet 包、零游戏业务工程引用（严禁引用 `Pal.Core`、`Pal.Game`、`Pal.BattleSolver`、`Pal.Extract`），并显式挂载 `tools/Pal.Analyzers` 与 `Microsoft.CodeAnalysis.BannedApiAnalyzers`。
2. **只读磁盘边界（`BannedSymbols.TableData.txt`）**：在完整保留 `BannedSymbols.PureDotNet.txt`（零 Godot/GdUnit4/进程/墙钟/P/Invoke/全局日志/Console）全部禁令的基础上，为支撑纯 `.NET` 目录加载入口 `TableDataLoader.LoadFromDirectory`，显式禁止 `System.IO.File` / `Directory` 的全部写/删/建/移/改属性重载及 `FileInfo`/`DirectoryInfo`/`FileStream`/`StreamWriter`/`FileSystemWatcher`/`Path.GetTemp*`，仅放行只读表加载（`Directory.Exists`、`File.Exists`、`File.ReadAllBytes`、`File.ReadAllText`）；原有独立核心库仍严格保持 `BannedSymbols.PureDotNet.txt` 零磁盘 I/O 不变。
3. **单向依赖防反转**：`TableDataLibrary` 仅允许单向引用已登记为 `StandaloneLibraryCore` 的独立 `Pal.Gameplay.*` 核心库（用于显式 `ToSpec()` 映射）；所有 `StandaloneLibraryCore` 工程继续强制零运行期项目引用，机械禁止任何独立核心库反向引用 `Pal.Gameplay.TableData`。

## 演进说明（2026-12-30 · Spec #881 / #882 剧情内核库锁定版本包白名单）

随 Release 2.0 剧情脚本内核库（`#881` / `#882`–`#885`）落地，`src/Pal.Gameplay.Narrative` 与 `tests/Pal.Gameplay.Narrative.UnitTests` 登记在既有 `StandaloneLibraryCore` / `StandaloneLibraryUnitTest` 层级中，并在 `ProjectGuardrailChecker` 增设显式锁定版本包白名单机制（`PinnedAllowedPackages`）：

1. **受控锁定版本包白名单**：仅为 `src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj` 放行锁定版本的 `YarnSpinner`（`3.3.2`）与 `YarnSpinner.Compiler`（`3.3.2`），由 `ProjectGuardrailChecker` 机械校验包名与精确版本号（拒绝浮动版本、拒绝未登记的三方运行时 NuGet 包）；其余所有 `StandaloneLibraryCore` 工程（`Pal.Gameplay.GAS`、`Pal.Gameplay.Inventory` 及未获本 ADR 显式演进授权的后续独立核心库）继续强制零三方运行时 NuGet 包。
2. **既有零耦合与纯内存边界不变**：`Pal.Gameplay.Narrative` 同样强制 `Microsoft.NET.Sdk`、运行期项目引用恒为空（`[]`）、零 `GodotSharp`、零 `InternalsVisibleTo`、显式挂载 `tools/Pal.Analyzers` 与 `BannedSymbols.PureDotNet.txt`（零磁盘 I/O，纯内存编译/打标/校验/步进）。
