---
name: change-verify
description: Select and run the right verification tier (T0/T1/T2/T3) for code, asset-prep, or infra changes via ./pal.ps1. Use when deciding which tests to run before committing or updating a PR; delegates T3 GPU E2E execution to e2e-verify.
---

# Change Verification (`change-verify`)

Route every change to the minimum sufficient verification tier through `./pal.ps1`. See [docs/README.md](../../../docs/README.md) for the live verification matrix and hard boundaries.

## 1. T0 / T1 / T2 Selection

- **Preview incremental selection first**:
  ```powershell
  pwsh -NoProfile -NonInteractive -File ./pal.ps1 test affected --explain
  ```
  Rules are driven by `tests/affected-map.psd1` and static `.csproj` reverse `ProjectReference` closures.
- **Run T0 (local fast feedback)**:
  - **Inner-loop iteration**: target a single test project/class with `./pal.ps1 test unit --project <core|analyzers|extract|solver> --filter <ClassOrMethod>` (seconds per cycle) before running the full suite as the final gate.
  - Pure docs -> `test affected` exits `0` (no-op); still run `./pal.ps1 test check-arch` when changing docs, skills, or ledger exporters so links, hygiene, and guardrails are verified.
  - `src/Pal.Core`, `tools/Pal.Extract`, `src/Pal.BattleSolver`, `tools/Pal.SolveBattle`, or `pal.ps1`/`scripts/` -> `./pal.ps1 ci dotnet` (includes syntax, unit boundary, repo hygiene, map self-check, capability ledger check, `PalFrontDoor.Tests.ps1`, and all pure-.NET unit + CLI integration suites).
  - Prepare scripts or native resource profiles -> `./pal.ps1 ci prepare`.
  - **Full Game integration (`Pal.Game.Tests`)**: always use `./pal.ps1 ci game` (runs 4 disjoint serial Godot sessions: `ProfilesPrepare`, `WorldAndCutscene`, `Process`, `Runtime`) rather than single-host `game:*` to stay within the 600s per-host budget.
  - **Multi-ticket serial work**: on intermediate tickets, run `./pal.ps1 test affected` or the targeted layer/category first; reserve full 4-gate runs (`check-arch`, `ci dotnet`, `ci prepare`, `ci game`) for contract-switch milestones, final tickets, and post-rebase integration.
- **Engine & result rules**:
  - Single worktree runs Godot / GdUnit / Prepare serially; cross-worktree concurrency is guarded automatically by `./pal.ps1` worktree `engine` locks and GPU slot locks (see [ADR-0014](../../../docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)). Do not pre-scan global Godot processes before normal runs; inspect PID/Name only when diagnosing a lock timeout or hang.
  - Verify process exit code, `run-summary.json`, and TRX `outcome`/`failed`/`RunInfo` together. Stop immediately on crash, abort, timeout, or missing results.

## 2. T3 Real-GPU E2E

T3 GPU E2E (real-asset scenarios, battle solver convergence loops, and DEBUG/E2E battle presentation verification) is owned by **`e2e-verify`**.

- When a change affects rendering, UI/dialogue layout, audio, battle presentation, save/load, exploration, or `tests/Pal.Game.Tests/E2E/**`, hand off to [`.agents/skills/e2e-verify/SKILL.md`](../e2e-verify/SKILL.md) instead of duplicating its loop here.
- Unit tests, headless `ci game`, GPU pixel checks, and human `L4` desktop review do not substitute for one another.
