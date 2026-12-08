# Coding Standards

Review-time standards for `/code-review` (Standards axis). Deterministic checks belong in `tools/Pal.Analyzers` (`PAL0001`–`PAL0007`), `BannedApiAnalyzers` (`RS0030`), `scripts/Test-UnitBoundary.ps1`, `scripts/Test-RepoHygiene.ps1`, and CI — this file holds judgement-call rules that no linter enforces.

## Production vs. Test Boundary

- **Test-owned staging in `tests/`**: When tests need temporary copies of samples or fixtures, stage them under `tests/` inside a scoped `IDisposable` that cleans up deterministically and throws (`AggregateException`) on cleanup failure rather than silently swallowing errors with empty `catch { }`.
- **Live-path wiring completeness**: Every new runtime driver, presenter, or player must be instantiated and stepped on the real production main loop / turn path; tests and E2E harnesses observe state and deliver inputs rather than substituting for missing production wiring.

## Architecture & Testing

- **Deterministic timing & completion boundaries**: Verify exact business timing through Core's deterministic explicit-time interfaces; verify engine wiring in `tests/Pal.Game.Tests` at real production completion boundaries (`UpdateCompleted`), and unsubscribe event handlers in `Dispose()` before disposing the runner.
- **Shared test helpers**: Extract repeated input-dispatch, link-cleanup, or project-mount boilerplate into shared helpers (`SceneRunnerInput`, `GameProjectMount`, `GameProjectMount.DeleteDirectoryLink`) instead of duplicating it across test suites.
- **Cross-project sample staging**: Any test in `tests/Pal.Game.Tests` calling `PrepareStoryPackage.Prepare` directly must wrap the call in `using (GameProjectMount.StageSamplesInTestProject())` so `res://Samples/AuthoredBattle` resolves on clean Linux/CI runners.
- **Cross-platform filesystem assertions**: Never assume Windows-only `FileAttributes` bit combinations (e.g., `Normal | ReadOnly` normalizes to `ReadOnly` on Linux), Windows-only `FileShare.Read` writer conflicts (Linux `flock` requires `FileShare.None` for exclusive writer locks), or `Directory.Delete` on symlinks (`File.Delete` on non-Windows via `GameProjectMount.DeleteDirectoryLink`).
- **Bounded diagnostic logging in Godot tests**: Print counts, lengths, or SHA256 digests in `GD.Print(...)` — never serialize full raw `byte[]` file dictionaries to stdout.
- **Standalone Godot observers**: Every `.tscn` observer launched directly via `godot --path tests/Pal.Game.Tests` (outside GdUnit) must mount `src/Pal.Game` via `GameProjectMount.EnsureMounted()` before loading production scenes or resources.
- **Prune `T3Real` and `.godot/imported/` in test project mounts**: `GameProjectMount.EnsureMounted()` must default to excluding `Assets/T3Real/` and packing only `.godot/imported/*` artifacts referenced by packed `*.import` files; only T3/E2E real-asset runners opt in via `EnsureMounted(includeRealAssets: true)` (preferring direct read-only external `.pck` mounting via `ExternalAssetPackMounter` when `--assets-pck-dir` / `PAL_ASSETS_PACK_DIR` / `.artifacts/asset-packs` applies, and tracking loose-asset vs external-pack mount state separately to avoid cross-test contamination). Never run unpruned `SearchOption.AllDirectories` over `src/Pal.Game` where a local `T3Real` junction (~2.6 GB / 146k files) may exist.
- **Real-asset `--scope full` video resilience**: Game/E2E tests targeting real assets must handle optional transcoded `.ogv` cutscenes (`3.ogv` on New Game, `4/5/6.ogv` on ending) by polling `IsVideoPlaying` / `TitleMenuPhase.Playing` rather than assuming a single `Key.Enter` transitions immediately.

## Documentation & Repo Hygiene

- **Keep pointers synchronized**: When moving or deleting files, update every referencing path in `AGENTS.md`, `docs/`, and `tools/` in the same change.
- **Isolate non-Godot fixtures**: Place `.gdignore` in any non-Godot fixture directory under a Godot project root so engine scans never emit stray `.uid` files.

## PowerShell Front-Door & Script Contracts

- **Uniform error persistence**: Every `pal.ps1` command and early-return error path (including argument parsing and `report`) must write `errorMsg` to stderr and persist `run-summary.json` with `status: "error"|"failed"` and exit `1`.
- **Verify TRX outcome alongside exit code**: Test runner wrappers must check both process exit code and TRX `outcome`/`failed` counts; exit `0` alone is not sufficient proof of a completed passing run.
- **Match wrapped script signatures**: When wrapping existing `scripts/*.ps1` entry points (e.g., `assets prepare`), verify and forward every required parameter of each target script rather than assuming a uniform flag set.
- **Tiered cross-worktree lock ordering & no blanket global Godot abort**: All Godot/Prepare/Inspect/E2E/Oracle entrypoints must follow the canonical lock order (`engine` [worktree-scoped] → `gpuSlot` / `referenceOracle` [global Layer 2] → `goldenWrite` / `cacheWrite` [global Layer 3]), delete `.owner.json` sidecars before disposing the exclusive `FileStream`, redirect `user://` to `<worktree>/.artifacts/pal/user-home`, and never add inline blanket `Get-Process godot` aborts that block other worktrees (see [ADR-0014](docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)).
