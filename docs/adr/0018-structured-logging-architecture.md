# ADR-0018：统一结构化日志架构、双通道解耦与编译期护栏

- **状态**：Accepted
- **日期**：2026-12-15
- **关联规格**：[结构化日志架构父规格 #499](https://github.com/fanxiao92/godot-pal/issues/499)（设计脉络 [#489](https://github.com/fanxiao92/godot-pal/issues/489)，决策子票 [#490](https://github.com/fanxiao92/godot-pal/issues/490)–[#494](https://github.com/fanxiao92/godot-pal/issues/494)、[#496](https://github.com/fanxiao92/godot-pal/issues/496)–[#498](https://github.com/fanxiao92/godot-pal/issues/498)；分阶段实施子票 [#500](https://github.com/fanxiao92/godot-pal/issues/500)、[#501](https://github.com/fanxiao92/godot-pal/issues/501)、[#502](https://github.com/fanxiao92/godot-pal/issues/502)、[#503](https://github.com/fanxiao92/godot-pal/issues/503)）
- **演进关系**：建立全仓库（`Pal.Core`、`Pal.BattleSolver`、控制台 CLI 主机与 `Pal.Game` Godot 主机）统一的结构化日志基线；与 [ADR-0014](0014-multi-worktree-godot-concurrency-and-external-pck.md)（多 worktree `user://` 隔离）、[ADR-0016](0016-three-layer-asset-closure-guardrails.md)（三层资产闭环）及 [ADR-0017](0017-canonical-external-pck-single-source-of-truth.md)（单一命令行入口 `--assets-pck-dir` 与外部 `.pck` 单一真相源）正交协作，不新增任何命令行参数或环境变量。

## 背景

在全战役核心逻辑（`Pal.Core` / `Pal.BattleSolver`）、离线工具链（`Pal.Cli` / `Pal.Extract` / `Pal.SolveBattle`）及 Godot 客户端（`Pal.Game`）演进过程中，仓库一直缺乏统一的结构化日志基础设施：

1. **协议输出与诊断日志混杂**：CLI 工具与 Godot 运行时同时通过裸 `Console.Write*` / `GD.Print*` 输出机器解析契约（如 `PAL_SUMMARY_JSON=`、`PAL_GAME_READY:`、`PAL_WORLD_LOAD_FAILED:`、`PAL_PREPARE_*:`）和面向排障的诊断文本，导致日志等级调整或格式改造极易破坏下游脚本与测试断言；
2. **纯 .NET 核心缺少可观测性**：`Pal.Core` 与 `Pal.BattleSolver` 无标准化日志抽象，无法在不破坏纯内存确定性边界的前提下输出状态机迁移、脚本执行、存读档恢复、战斗求解等结构化事件；
3. **跨主机配置与隐私风险**：若直接引入未经约束的第三方 Godot Sink 或默认双写日志文件，将引发 `--headless` ANSI/BBCode 污染、`Godot.SourceGenerators` 传递泄漏、与 Godot 原生 `user://logs/godot.log` 重复落盘，以及在日志或 CI 产物中意外暴露本机私密路径或原始二进制载荷（`byte[]`）的风险。

为在保持纯 .NET 隔离、零回退启动契约与低开销热路径的前提下建立长期可维护的可观测体系，仓库确立**双物理通道解耦 + `ILogger<T>` 统一抽象 + Serilog 组合根宿主 + 编译期护栏**架构。

## 核心领域术语

- **`ProtocolOutput` / `TextWriter`（通道 1：协议与数据输出）**：面向机器解析或固定契约的原始输出通道，永久与 `ILogger` / Serilog 解耦，不受日志级别、模板或配置文件影响。CLI 主机通过显式 `TextWriter` 输出结构化载荷（JSON、`PAL_SUMMARY_JSON=`、路径、Markdown、`--help`）与契约 `stderr` 错误行；`Pal.Game` 通过薄封装 `ProtocolOutput` 输出既有机器标记（`PAL_GAME_READY:`、`PAL_WORLD_MANIFEST_LOADED:`、`PAL_WORLD_LOAD_FAILED:`、`PAL_PREPARE_*`、`PAL_PACK_EXTERNAL_ASSETS:` 及启动/准备失败 `stderr` 诊断）。
- **`ILogger<T>`（通道 2：统一结构化日志）**：全仓库唯一的诊断日志接口。每个类型仅使用单一类别（`TSelf` 完整类型名），通过 `LogLevel` 分层（`Debug` 记录细粒度步骤，`Information` 记录粗粒度里程碑与摘要）并配合 `[LoggerMessage]` 源码生成强类型事件名与结构化参数；禁止拆设 `Pal.Summary.*` 第二类别、禁止 `BeginScope`、禁止全局数字 `EventId` 号段。
- **`GodotLogEventSink`**：`src/Pal.Game` 内维护的薄 `ILogEventSink`（约 50 行），将 `Verbose`/`Debug`/`Information` 纯文本路由至 `GD.Print`（绝不使用 `GD.PrintRich` 或 ANSI 转义码），`Warning` 路由至 `GD.PushWarning`，`Error`/`Fatal` 路由至 `GD.PushError`，天然接入 Godot 编辑器着色与 `ERROR:` 失败门禁。
- **`LogPathRedactor`**：位于 `Pal.Core` 的纯 .NET 确定性路径脱敏与相对化原语，将本机绝对路径规范化为 `<worktree>/...`、`<external-assets>/...` 或 `<home>/...`，同时原样保留 Godot 虚拟路径 `res://...` 与 `user://...`，防止用户私密目录泄漏至日志或 CI 产物。

## 决策

### 1. 双物理通道解耦与结构化分层

- **通道 1（协议/数据输出）**：所有机器契约输出与失败错误行继续经显式 `TextWriter`（CLI）或 `ProtocolOutput`（`Pal.Game`）原样写出；其中 `PAL_WORLD_LOAD_FAILED:` 与 `GameStartup.ExitOnFailure` 等关键失败点同时额外发射一条 `ILogger` `Error` 结构化日志。
- **通道 2（统一结构化日志）**：统一使用 `Microsoft.Extensions.Logging.ILogger<T>`。所有 `[LoggerMessage]` 声明集中在独立的 `internal static partial class *Log` 辅助类中（非 `GodotObject`，绝不嵌套于 `Node` 子类内部），彻底规避 `Godot.SourceGenerators` 与 `Microsoft.Extensions.Logging.Generators` 的重叠冲突。
- **单类别零号段原则**：每个类仅持有一个 `ILogger<TSelf>`；事件分层依靠 `LogLevel` + `[LoggerMessage]` 的 `EventName` 与强类型参数（如 `SceneId`、`BattleId`、`Round`、`ScriptEntry`、`ElapsedMs`、`Count`、`Outcome`），不引入 `Pal.Summary.*` 类别、`BeginScope` 或全局数字 `EventId`。

### 2. 分层依赖拓扑与双层包白名单

- **纯核心库与纯单元测试**（`Pal.Core`、`Pal.BattleSolver`、`Pal.Core.UnitTests`、`Pal.BattleSolver.UnitTests`、`Pal.Extract.UnitTests`）：仅允许引用 `Microsoft.Extensions.Logging.Abstractions`（`10.0.16`，随包内置源码生成器），严禁引入任何 Serilog 或具体实现包。
- **CLI 组合根宿主**（`Pal.Cli`、`Pal.Extract`、`Pal.SolveBattle`）：在各自 `Program.cs` 组合根装配 `Serilog`（`4.4.2`）、`Serilog.Extensions.Logging`（`10.0.0`）、`Serilog.Sinks.Console`、`Serilog.Settings.Configuration`、`Microsoft.Extensions.Configuration.Json`（按需 `Serilog.Sinks.File`）。`tools/Pal.Extract` 的库类型保持仅依赖 `Microsoft.Extensions.Logging.Abstractions`，将 Serilog 宿主装配严格限定于 `Program.cs`；`UnitBoundaryChecker` 将包白名单拆分为**纯核心层**与 **`Pal.Extract` CLI 宿主层**两级，防止实现包反向渗入纯库。
- **Godot 宿主**（`src/Pal.Game`）：在 `GameStartup` / `Editor` 组合根装配 `Serilog`、`Serilog.Extensions.Logging`、`Serilog.Settings.Configuration`、`Microsoft.Extensions.Configuration.Json`、`Serilog.Sinks.File`（仅 opt-in）与自研 `GodotLogEventSink`。

### 3. 纯库注入边界与热路径零开销

- 纯库采用尾置可选参数 `ILoggerFactory? loggerFactory = null`（缺省回落 `NullLoggerFactory.Instance`）并向下游会话转发，聚焦 7 处有状态边界：`DynamicEventWorld`/`DynamicEventSession`、`TriggerScriptSession`、`ClassicBattleLifecycleSession`/`BattleSession`/`ClassicBattleSession`、`PlayerSaveRestorePlan`/`PlayerSaveWorldRestorePlan`/`ExplorationSaveGate`、`BattleDataRepository`、`AudioStateMachine`/`RixStreamPlayer`、`BattleSolver`。
- 轻量 UI 会话（`ExplorationSession`、`ExplorationMenuSession`、`ExplorationShopSession`、`DialogueDisplaySession`、`EndingSequenceSession`）与纯数学/查表核保持零日志依赖。
- `BattleSolver` 内部所有无头推演调用（`BattleSession.StartHeadless`）必须显式传入 `NullLoggerFactory.Instance`，确保高频搜索热路径零分配且静默。

### 4. 主机默认配置、单配置文件与 Fail-Safe 策略

- **CLI 主机默认行为**：仅向 `stderr` 输出纯文本结构化日志（最低级别 `Information`，非 TTY 无 ANSI，默认不写文件）；支持同级可选 `appsettings.logger.json` 覆盖，文件缺失静默走默认，JSON 非法时向 `stderr` 告警并回落默认配置。
- **`Pal.Game` 默认行为**：默认仅挂载 `GodotLogEventSink`（最低级别 `Information`），持久化复用 Godot 原生 `user://logs/godot.log`（天然享受 ADR-0014 多 worktree 隔离与 Win64 只读安装目录安全）。
- **唯一配置文件路径**：`Pal.Game` 仅读取 `ProjectSettings.GlobalizePath("user://appsettings.logger.json")`，不新增任何环境变量（如 `PAL_LOG_DIR`/`PAL_LOGGER_CONFIG`）或 `GameStartup` CLI 参数（`--assets-pck-dir` 仍为唯一参数），且绝不随 Win64 zip 分发。文件缺失静默走默认；配置损坏时经 `GodotLogEventSink` 输出 `Warning` 并回落默认，永不阻塞启动。若用户通过该文件 opt-in 启用 `Serilog.Sinks.File`，相对路径一律基于 `user://` 物理目录解析，推荐基线为按日滚动（`RollingInterval.Day`）、单文件上限 `524288000` 字节（500 MB）、`rollOnFileSizeLimit: true`、`retainedFileCountLimit: 10`、`shared: true`。
- **释放生命周期**：遵守 `PAL0012`，`Pal.Game` 组合根不得在 `Node._ExitTree()` 内直接调用 `loggerFactory.Dispose()`，而通过独立刷新释放辅助方法在 `ExitOnQuitRequested`、`ExitOnFailure` 与 `Dispose(bool)` 中有序刷盘。
- **`L1LogAnomalyScanner` 契约不变**：继续扫描合并后的 stdout/stderr 文本中的 8 项固定异常模式。

### 5. 编译期护栏与隐私脱敏

- **`PAL0015 = error`**（`Pal.Analyzers`）：全局禁止向 `ILogger` 扩展方法或 `[LoggerMessage]` 声明传入原始二进制载荷（`byte[]`、`ReadOnlyMemory<byte>`、`Memory<byte>`、`ReadOnlySpan<byte>`、`Span<byte>` 以及值类型为 `byte[]` 的字典），并禁止消息模板中出现 `{@...}` 对象解构语法；自修复指引明确要求改用计数、长度、资源 ID 或 SHA-256 摘要。
- **官方日志分析器**：全仓库 `.editorconfig` 启用 `CA2254 = error`（禁止非常量消息模板），`src/Pal.Core` 与 `src/Pal.BattleSolver` 额外启用 `CA1848 = error`（强制使用 `[LoggerMessage]` 源码生成，保证零装箱与低分配）；遵守仓库无 `Directory.Build.props` 约束。
- **分阶段 `BannedSymbols` 封禁**：
  - 阶段 1（`#500`）：在 `BannedSymbols.PureDotNet.txt`、`BannedSymbols.Game.txt` 与新建 `BannedSymbols.Cli.txt` 中封禁静态全局日志器 `Serilog.Log` 以及 `System.Diagnostics.Debug` / `System.Diagnostics.Trace`；
  - 阶段 3（`#502`）：在纯库与 CLI 符号表封禁 `System.Console`（仅 `Program.cs` 协议入口窄范围豁免）；
  - 阶段 4（`#503`）：在 `BannedSymbols.Game.txt` 封禁 `GD.Print*`、`GD.PushWarning`、`GD.PushError` 与 `System.Console`（仅 `GodotLogEventSink` 与 `ProtocolOutput` 窄范围豁免）。
- **路径脱敏**：所有面向日志的主机绝对路径必须经 `LogPathRedactor` 规范化后输出；单元测试使用共享 `FakeLoggerFactory` 断言结构化日志级别、类别、消息与属性。

## 否决方案

1. **采用社区 Godot Serilog Sink（`Serilog.Sinks.GodotConsole`、`Serilog.Sinks.Godot`）**：在 `#490` 否决。前者在 `--headless` 下无条件调用 `GD.PrintRich` 并输出 ANSI/BBCode 导致多行截断与门禁污染；后者会引入 `GodotSharp`/`Godot.SourceGenerators` 传递依赖污染与硬编码前缀。
2. **`Pal.Game` 默认开启 `Serilog.Sinks.File`**：`#492` 初期曾评估，但在 `#496` 被取代。默认双写会与 Godot 原生 `user://logs/godot.log` 重复落盘并增加轮转维护负担，改为默认仅走 `GodotLogEventSink`、按需通过 `user://appsettings.logger.json` opt-in。
3. **双日志类别（`Pal.Summary.*`）、`BeginScope` 与全局数字 `EventId` 号段**：在 `#494`/`#497` 否决。在单机客户端与本地 CLI 场景下徒增样板代码，改用 `LogLevel` + `[LoggerMessage]` `EventName` + 强类型属性表达层次。
4. **引入完整 DI 容器（`Microsoft.Extensions.DependencyInjection`）或拆分 `Pal.Extract.Core` 程序集**：在 `#489`/`#494` 否决。显式尾置可选 `ILoggerFactory?` 注入配合将 Serilog 宿主装配限定于 `tools/Pal.Extract/Program.cs` 即可保持最简工程拓扑与零破坏兼容性。

## 后果与权衡

- **收益**：彻底隔离机器协议输出与人类排障日志；`Pal.Core` 与 `Pal.BattleSolver` 在零第三方实现依赖和零热路径分配开销下具备完整结构化可观测能力；编译期 `PAL0015`/`CA2254`/`CA1848`/`RS0030` 与运行时 `LogPathRedactor` 形成端到端隐私、性能与边界防线。
- **约束**：新增日志点需在独立 `*Log` `static partial class` 中编写 `[LoggerMessage]` 模板（核心库强制 `CA1848 = error`）；生产代码不得直接调用静态 `Serilog.Log`、`Debug`/`Trace`，且在阶段 3/4 完成后禁止绕过 `ProtocolOutput`/`TextWriter` 与 `ILogger<T>` 直接输出到控制台或 `GD.Print*`。
