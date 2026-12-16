---
name: change-verify
description: Select and run the right verification tier (T0/T1/T2/T3) for code, asset-prep, or infra changes via Makefile / Pal.Build. Use when deciding which tests to run before committing or updating a PR; delegates T3 GPU E2E execution to e2e-verify.
---

# Change Verification (`change-verify`)

Route every change to the minimum sufficient verification tier through `Makefile` (backed by `tools/Pal.Build`). See [docs/testing.md](../../../docs/testing.md) for the live verification matrix and hard boundaries.

## 1. T0 / T1 / T2 Selection

- **Preview incremental selection first**:
  ```bash
  make affected ARGS="--explain"
  ```
  Rules are driven by `tests/affected-map.json` and static `.csproj` reverse `ProjectReference` closures.
- **Run T0 (local fast feedback)**:
  - **Inner-loop iteration**: target a single test project/class with `make unit PROJECT=<core|analyzers|extract|solver|build> FILTER=<ClassOrMethod>` (seconds per cycle) before running the full suite as the final gate.
  - Pure docs -> `make affected` exits `0` (no-op); still run `make check-arch` when changing docs, skills, or ledger exporters so links, hygiene, and guardrails are verified.
  - `src/Pal.Core`, `tools/Pal.Extract`, `src/Pal.BattleSolver`, `tools/Pal.BattleSolver.Cli`, `tools/Pal.Build`, or `Makefile` -> `make ci-dotnet` (includes unit boundary, repo hygiene, map self-check, capability ledger check, resource lint guard, and all pure-.NET unit + CLI integration suites).
  - Asset-prep logic or native resource profiles -> `make ci-prepare`.
  - **Full Game integration (`Pal.Game.Tests`)**: use `make ci-game` (runs the full non-`RealAssets`/non-`E2E` `Pal.Game.Tests` suite in a single Godot session with `1200s` / `blame-hang 2m` bounds).
  - **Multi-ticket serial work**: on intermediate tickets, run `make affected` or the targeted layer/category first; reserve full 4-gate runs (`check-arch`, `ci-dotnet`, `ci-prepare`, `ci-game`) for contract-switch milestones, final tickets, and post-rebase integration.
- **Engine & result rules**: Follow the engine-lock, process-privacy, and exit-code + TRX/`run-summary.json` stop-loss invariants in [AGENTS.md](../../../AGENTS.md) (details in [ADR-0014](../../../docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)).

## 2. T3 Real-GPU E2E

T3 GPU E2E (real-asset scenarios, battle solver convergence loops, and DEBUG/E2E battle presentation verification) is owned by **`e2e-verify`**.

- When a change affects rendering, UI/dialogue layout, audio, battle presentation, save/load, exploration, or `tests/Pal.Game.Tests/E2E/**`, hand off to [`.agents/skills/e2e-verify/SKILL.md`](../e2e-verify/SKILL.md) instead of duplicating its loop here.
- Unit tests, headless `ci-game`, GPU pixel checks, and human `L4` desktop review do not substitute for one another.
