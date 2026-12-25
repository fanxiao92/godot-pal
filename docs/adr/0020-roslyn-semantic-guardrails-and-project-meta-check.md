---
status: Accepted
date: 2026-12-25
---

# ADR-0020：编译期 Roslyn 语义护栏与 MSBuild 工程元检查职责边界

- **现状文档**：架构护栏与验证分层见 [ARCHITECTURE.md](../../ARCHITECTURE.md)、[docs/testing.md](../testing.md)
- **演进关系**：接替早期 `#32` 时期以文本正则扫描纯单测源码的 `UnitBoundaryChecker` 模型，与 [ADR-0018](0018-structured-logging-architecture.md)（纯核心依赖隔离与结构化日志编译期护栏）协同演进。

## 背景

`tools/Pal.Build/Arch/UnitBoundaryChecker.cs` 起源于引入 Roslyn 编译期分析器之前的 `#32`，当时同时承担了 MSBuild 工程结构审查与基于正则的 C# 源码词法扫描（`InspectSourceTokens`）。随着 `#274` 与 `ADR-0018` 引入 `Microsoft.CodeAnalysis.BannedApiAnalyzers` 和自定义 `tools/Pal.Analyzers`，双轨并行暴露出三类结构性问题：

1. **词法正则误杀真实业务**：`InspectSourceTokens` 无法区分符号语义，会把 `FileAttributes.Directory`、同名枚举/成员乃至 `$""` 插值表达式内的普通文本误判为违规磁盘操作（如 `#716` 阻塞案例）；
2. **极窄白名单反复摩擦正常演进**：`AllowedProperties`（仅 6 项）、硬编码共享夹具文件名白名单、把纯单测包表套到生产 CLI `tools/Pal.Extract`，以及扫物理磁盘根目录的 `CheckRootEntries`，反复拦截正当的 MSBuild 属性、共享纯内存夹具、CLI 依赖与本地工作区目录；
3. **防拆除存在真缺口**：`BannedApiAnalyzers` 与 `BannedSymbols.PureDotNet.txt` 的接线强校验仅覆盖 `solver` 分支，漏检 `core` 与 `cli-unit`；3 个纯单测与 4 个集成/构建测试项目未挂载 `Pal.Analyzers`；且缺少对 `.editorconfig` 严重级别与纯 .NET `#pragma warning disable RS0030` 抑制的防绕过守卫。

按第一性原理，**C# 代码语义必须交由编译器（Roslyn）判定**；同时由于**分析器无法证明自己未被拆掉或关闭**，且 NuGet 依赖树、MSBuild 构建副作用与跨目录 `<Compile>` 链接不在 Roslyn 语义域内，仓库仍需一层精简的外部工程元检查。

## 决策

### 1. 两层正交护栏边界（零双轨重叠、不留历史包袱）

- **编译期语义护栏（Roslyn）**：所有 C# API 禁用、符号/特性契约、代码安全与架构边界均由 `Microsoft.CodeAnalysis.BannedApiAnalyzers` + 单一自定义分析器项目 `tools/Pal.Analyzers` 在编译期强制拦截。
- **MSBuild 工程与防拆除元检查（`Pal.Build`）**：彻底废弃 `UnitBoundaryChecker`（移除 `InspectSourceTokens` 正则扫描与冗余独立子命令 `pal test check-boundary`），拆分为两个职责单一的模块并统一收口至 `make check-arch` 与 `make ci-dotnet`：
  - **`ProjectGuardrailChecker`**：专职校验全仓工程拓扑与 Roslyn 护栏防拆除，不再扫描 C# 源码词法，也不再限制正当 MSBuild 属性（如 `LangVersion`、`TreatWarningsAsErrors`、`Deterministic`）。
  - **`RepoHygieneChecker`**：接管根目录白名单并改为**仅校验 Git 已跟踪及未被 `.gitignore` 忽略的根目录条目**，不再因扫描物理磁盘而误杀本地工作区或工具目录。

### 2. 单一 `Pal.Analyzers` 显式挂载与按主题拆类

- **工程挂载矩阵**：全仓保持单一 `tools/Pal.Analyzers` 项目，继续禁止隐式 `Directory.Build.props` / `Directory.Build.targets` / `Directory.Packages.props`，通过各 `.csproj` 显式 `<ProjectReference ... OutputItemType="Analyzer" ReferenceOutputAssembly="false" />` 挂载到**全部生产与测试项目**（补齐现状漏挂的 3 个纯单测与 4 个集成/构建测试项目）。
- **特例禁用符号表**：`BannedApiAnalyzers` 按项目边界选挂对应符号表——纯 .NET 生产与 3 个纯单测挂 `BannedSymbols.PureDotNet.txt`；CLI 工具（`Pal.Extract`、`Pal.Build`、`Pal.BattleSolver.Cli`）挂 `BannedSymbols.Cli.txt`；`Pal.Game` 挂 `BannedSymbols.Game.txt`；集成/构建/游戏测试不挂 `PureDotNet`。
- **内部按主题拆类**：彻底拆除原 1,282 行单体 `PalArchitectureAnalyzer.cs`，保持现有诊断 ID（`PAL0001`–`PAL0016`）不变，按职责拆分为独立小 `DiagnosticAnalyzer` 类：
  - `ArchitectureBoundaryAnalyzer`：`PAL0001`–`PAL0003`
  - `GodotRuntimeAnalyzer`：`PAL0004`–`PAL0009`、`PAL0012`–`PAL0014`
  - `ReliabilityGuardAnalyzer`：`PAL0010`
  - `LoggingContractAnalyzer`：`PAL0015`、`PAL0016`
  - `PureBoundarySuppressionAnalyzer`：`PAL0017`（Batch 1 新增：纯 .NET 工程严禁 `#pragma warning disable RS0030` / `[SuppressMessage(..., "RS0030")]`）
  - 后续 Batch 2 预留 `TestContractAnalyzer` 等独立类（`PAL0018`–`PAL0020`）。

### 3. `ProjectGuardrailChecker` 的精准防线（去过度严格，补真漏洞）

1. **依赖边界**：纯库与纯单测仅允许 `Microsoft.NET.Sdk`；严格限定项目引用图（`Pal.Core` 0 运行时引用、`Pal.BattleSolver` 仅引 `Pal.Core`、纯单测仅引对应被测工程）；纯核心库与纯单测保留轻量纯包白名单以防宿主实现包回流（延续 `ADR-0018`）；**生产 CLI `tools/Pal.Extract` 取消硬编码包白名单**，仅禁止 `Godot*` / `gdUnit4*` / 测试 SDK 包与非授权项目引用。
2. **构建副作用与隐式导入**：禁止自定义 `<Target>`、`<Copy>`、`<Exec>`、`PreBuildEvent`/`PostBuildEvent`、`UsingTask` 与隐式 `Directory.Build.*`。
3. **护栏防拆除与防降级**：全仓按上述矩阵强校验 `BannedApiAnalyzers`、对应 `BannedSymbols.*.txt` 与 `Pal.Analyzers` 挂载；禁止 `<RunAnalyzers>false`、`<RunAnalyzersDuringBuild>false` 及 `<NoWarn>` 屏蔽 `RS0030`/`RS0031`/`PAL*`；校验根目录 `.editorconfig` 维持 `RS0030 = error`、`RS0031 = error`，并禁止子目录 `.editorconfig` 降级上述诊断。
4. **共享测试夹具链接**：废除硬编码文件名白名单与 4 个集成夹具词黑名单（`CliProcess`、`DirectoryLinkFixture`、`MkfFixture`、`CaseSensitiveFileSystemFact[Attribute]`）；纯单测显式 `<Compile Include>` 仅限定无通配符且位于 `tests/Fixtures/` 或 `tests/Pal.Extract.Tests/Fixtures/`，代码纯度由编译期 `RS0030` + `PAL0017` 语义兜底。

### 4. 分批迁移路线与非 Roslyn 边界

- **Batch 1（优先独立合入）**：完成 `ProjectGuardrailChecker` 重构、根目录检查迁入 `RepoHygieneChecker`（Git 边界）、7 个测试项目补挂 `Pal.Analyzers`、`PalArchitectureAnalyzer` 拆类 + `PAL0017`，并在 `Pal.Analyzers.Tests` 补齐 `BannedApiAnalyzers` + `BannedSymbols.PureDotNet.txt` 真实编译正反例测试。
- **Batch 2（后续独立批）**：将 `RepoHygieneChecker` 中真正属于 C# 语义的规则迁入 Roslyn：
  - `game-test-category`（`PAL0018`）：按 `INamedTypeSymbol` 类型级检查所有 `[TestSuite]`（覆盖 `Tests/` 与 `E2E/`）必配 `[TestCategory]`，根除一文件多类漏检；
  - `unsafe-symlink-delete`（`PAL0019`）：在全 `tests/` 挂载 `Pal.Analyzers` 的基础上用语义/控制流规则约束符号链接目录安全删除；
  - `process-privacy`（`PAL0020`）：仅 `Pal.Build` 中 C# 进程敏感成员访问迁 Roslyn，PowerShell / WMI / 外部命令文本扫描仍留 `RepoHygieneChecker`。
- **明确不迁 Roslyn 的规则**：
  - `observer-mount`（`.tscn` 与脚本绑定目前全仓仅 1 个场景，Roslyn 不原生感知 `.tscn`，保留在 `RepoHygieneChecker`）；
  - Batch 3 契约测试仅将纯 C# 成员/特性契约（如 `RepositoryResourceContractTests` 的 `Source.Operands` 与 `[Export]` 断言）列为后续可选迁移；`AssetConsumptionRegistry` 文本锚点与 `reference/sdlpal` C 参考源解析明确不迁 Roslyn；
  - 工程引用、UID 配对、私密路径、Markdown、YAML、Makefile 与工作流等非 C# 规则永久留在 `Pal.Build`。

## 备选方案（Considered Options）

- **在 `Pal.Build` 引入 `Microsoft.CodeAnalysis.CSharp` 改写 `InspectSourceTokens` 为纯语法树扫描**：虽可保留不编译即报错的独立门体验，但纯语法树缺少语义绑定（无法根除同名类型与别名歧义），且与 `BannedSymbols.PureDotNet.txt` 长期双轨维护，故放弃。
- **通过根目录 `Directory.Build.props` 自动向全仓挂载 `Pal.Analyzers`**：可减少 `.csproj` 重复行，但需放开隐式 MSBuild 导入并在元检查器中维护额外的继承审计规则；鉴于本仓 `.csproj` 数量有限，显式挂载更透明且零隐式魔法，故继续禁止 `Directory.Build.*`。

## 后果（Consequences）

- **正面**：彻底根除 `FileAttributes.Directory` 等词法误报；消除每次新增纯内存共享夹具、正当 MSBuild 属性或 `Pal.Extract` CLI 依赖时的检查器摩擦；补齐纯单测与全测试域的 Roslyn 护栏防拆除与防抑制防线；消除 1,282 行单体分析器类。
- **权衡**：未编译的源码片段不再在 `check-arch` 第一阶段即报 API 违规，而由 `make check-arch` 阶段 5（`Pal.Analyzers.Tests` + `dotnet build GodotPal.sln`）、`make unit` 与 `make ci-dotnet` 在编译期以完整语义拦截；原 `UnitBoundaryTests` 中的源码禁用词用例随本决策迁至 `Pal.Analyzers.Tests` 用真实编译验证。
