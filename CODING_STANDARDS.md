# Coding Standards

Review-time standards for `/code-review` (Standards axis). Deterministic checks belong in `tools/Pal.Analyzers` (`PAL0001`–`PAL0015`), `BannedApiAnalyzers` (`RS0030`), `tools/Pal.Cli/Arch/UnitBoundaryChecker.cs`, `tools/Pal.Cli/Arch/RepoHygieneChecker.cs`, and CI — this file holds judgement-call rules that no linter enforces.

## Production vs. Test Boundary

- **Test-owned staging in `tests/`**: When tests need temporary copies of samples or fixtures, stage them under `tests/` inside a scoped `IDisposable` that cleans up deterministically and throws (`AggregateException`) on cleanup failure rather than silently swallowing errors with empty `catch { }`.
- **Live-path wiring completeness**: Every new runtime driver, presenter, player, or menu binding must be instantiated and stepped on the real production main loop / turn path; tests and E2E harnesses observe state and deliver inputs rather than substituting for missing production wiring.

## Core & Script Semantics

- **Single semantic owner across World and Battle executors**: When `DynamicEventSession` (world) and `BattleScriptState` (battle) execute the same retail opcode rule (e.g. `0x0075 setParty` slot normalization or range clamping), share one pure helper in `Pal.Core` rather than duplicating the logic in both interpreters.
- **Keep save/restore closures synchronized in one place**: When expanding persisted role metadata or restore-closure tables (`PlayerSave*`, `NativeWorldManifest`, `Main.Story`), centralize the closure assembly helper instead of mirroring identical loops across world and story host files.

## Architecture & Testing

- **Deterministic timing & completion boundaries**: Verify exact business timing through Core's deterministic explicit-time interfaces; verify engine wiring in `tests/Pal.Game.Tests` at real production completion boundaries (`UpdateCompleted`), and unsubscribe event handlers in `Dispose()` before disposing the runner.
- **Idempotent per-frame step resolvers**: Never re-invoke state-mutating `Resolve*` helpers inside a per-frame `Step*` or `_Process` loop while a transition or pause is in flight; cache the resolved spec or plan once per pause sequence or phase.
- **Shared test helpers**: Extract repeated input-dispatch, link-cleanup, or project-mount boilerplate into shared helpers (`SceneRunnerInput`, `GameProjectMount`, `GameProjectMount.DeleteDirectoryLink`) instead of duplicating it across test suites.
- **Cross-project sample staging**: Any test in `tests/Pal.Game.Tests` calling `PrepareStoryPackage.Prepare` directly must wrap the call in `using (GameProjectMount.StageSamplesInTestProject())` so `res://Samples/AuthoredBattle` resolves on clean Linux/CI runners.
- **Cross-platform filesystem assertions**: Never assume Windows-only `FileAttributes` bit combinations (e.g., `Normal | ReadOnly` normalizes to `ReadOnly` on Linux), Windows-only `FileShare.Read` writer conflicts (Linux `flock` requires `FileShare.None` for exclusive writer locks), or `Directory.Delete` on symlinks (`File.Delete` on non-Windows via `GameProjectMount.DeleteDirectoryLink`).
- **Bounded diagnostic logging in Godot tests**: Print counts, lengths, or SHA256 digests in `GD.Print(...)` — never serialize full raw `byte[]` file dictionaries to stdout.
- **Standalone Godot observers**: Every `.tscn` observer launched directly via `godot --path tests/Pal.Game.Tests` (outside GdUnit) must mount `src/Pal.Game` via `GameProjectMount.EnsureMounted()` before loading production scenes or resources.
- **Prune `T3Real` and `.godot/imported/` in test project mounts**: `GameProjectMount.EnsureMounted()` must default to excluding `Assets/T3Real/` and packing only `.godot/imported/*` artifacts referenced by packed `*.import` files; only T3/E2E real-asset runners opt in via `EnsureMounted(includeRealAssets: true)`. Never run unpruned `SearchOption.AllDirectories` over `src/Pal.Game` where a local `T3Real` junction (~2.6 GB / 146k files) may exist.
- **Real-asset `--scope full` video resilience**: Game/E2E tests targeting real assets must handle optional transcoded `.ogv` cutscenes (`3.ogv` on New Game, `4/5/6.ogv` on ending) by polling `IsVideoPlaying` / `TitleMenuPhase.Playing` rather than assuming a single `Key.Enter` transitions immediately.

## E2E Harness & Scenario Authoring

- **Share menu-driver state machines**: Reuse common list-lookup, directional navigation, and dialogue-advance helpers across `GameplayDriver` menu actions (`menu_use_item`, `menu_equip_item`, `menu_cast_magic`) instead of duplicating polling loops per action.
- **Keep action fields single-purpose**: Give distinct semantic roles (e.g. caster slot vs. target slot) distinct YAML/step fields rather than overloading one field with dual meaning.
- **Review code changes before long full-chapter GPU relays**: When a chapter ticket modifies C# production or driver code, run `/code-review` after per-phase convergence and fix findings before launching the final multi-phase `--scope full` relay.

## Documentation & Repo Hygiene

- **Keep pointers synchronized**: When moving or deleting files, update every referencing path in `AGENTS.md`, `docs/`, and `tools/` in the same change.
- **Isolate non-Godot fixtures**: Place `.gdignore` in any non-Godot fixture directory under a Godot project root so engine scans never emit stray `.uid` files.

## `Makefile` & `Pal.Cli` Front-Door Contracts

- **Uniform error persistence**: Every `Pal.Cli` command and early-return error path (including argument parsing and `report`) must write `errorMsg` to stderr and persist `run-summary.json` with `status: "error"|"failed"` and exit `1`.
- **Verify TRX outcome alongside exit code**: Test runner wrappers must check both process exit code and TRX `outcome`/`failed` counts; exit `0` alone is not sufficient proof of a completed passing run.
- **Zero shell dialect in `Makefile`**: All `Makefile` recipes must invoke `dotnet` (directly or via `tools/Pal.Cli`) without bash/cmd/PowerShell-specific syntax so Windows, Linux, and macOS behave identically.
- **Keep CLI docs aligned with implemented flags**: When adding or changing targets or flags in `Makefile`, `tools/Pal.Cli`, `tools/Pal.SolveBattle`, or `tools/Pal.Extract`, update usage strings and companion `README.md`/skill references in the same change.

## Structured Logging & Privacy (ADR-0018)

- **Separate protocol output from diagnostic logs**: Never route machine-parsed contracts (`PAL_SUMMARY_JSON=`, `PAL_GAME_READY:`, `PAL_WORLD_MANIFEST_LOADED:`, `PAL_WORLD_LOAD_FAILED:`, `PAL_PREPARE_*`, CLI stdout JSON/Markdown, or contracted stderr `errorMsg` lines) through `ILogger` / Serilog; keep them on explicit `TextWriter` or `ProtocolOutput`. Conversely, do not emit ad-hoc diagnostic prose onto stdout protocol channels.
- **Single logger category & dedicated `*Log` helpers**: Use `ILogger<TSelf>` per class with `LogLevel` + `[LoggerMessage]` `EventName` and strongly typed properties instead of `Pal.Summary.*` categories, `BeginScope`, or global numeric `EventId` ranges. Declare `[LoggerMessage]` methods inside dedicated non-`GodotObject` `internal static partial class *Log` types (never nested inside `Godot.Node` subclasses).
- **Redact host paths & bound payloads**: Pass any host filesystem path logged at runtime through `LogPathRedactor` (`<worktree>/...`, `<external-assets>/...`, `<home>/...`, preserving `res://` / `user://`) so private user directories never leak into logs or CI artifacts. Log counts, lengths, resource IDs, or SHA-256 digests rather than binary buffers (`PAL0015`) or unbounded collections.
- **Keep hot search loops silent**: Solver and simulation hot loops (e.g. `BattleSolver` internal `BattleSession.StartHeadless` runs) must explicitly pass `NullLoggerFactory.Instance` so per-step logging stays allocation-free.
