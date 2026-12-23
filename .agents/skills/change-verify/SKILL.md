---
name: change-verify
description: Select and run the right verification scope (incremental affected tests, pure-.NET unit/CI tests, copyright-free headless Godot tests, or local real-GPU E2E) via Makefile / Pal.Build. Use when deciding which tests to run before committing or updating a PR; delegates real-GPU E2E execution to e2e-verify.
---

# Change Verification (`change-verify`)

Route every change to the minimum sufficient verification tier through `Makefile` (backed by `tools/Pal.Build`). See [docs/testing.md](../../../docs/testing.md) for the live verification matrix and hard boundaries.

## 1. Selecting Non-GPU Verification

- **Preview incremental selection first**:
  ```bash
  make affected ARGS="--explain"
  ```
  Rules are driven by `tests/affected-map.json` and static `.csproj` reverse `ProjectReference` closures. Preview does not execute checks. Use a fresh `OUT` per invocation; compare `run-summary.json` → `verification.plan`, `executed`, and `unverified`. `make full` runs L3 including the independent solution build, resource lint, .NET, Prepare and Game.
- **Fast local feedback & copyright-free gates**:
  - **Inner-loop iteration**: target a single test project/class with `make unit PROJECT=<core|analyzers|extract|solver|build> FILTER=<ClassOrMethod>` (seconds per cycle) before running the full suite as the final gate.
  - Pure docs -> `make affected` runs preflight only (`no-tests` on success); still run `make check-arch` when changing docs, skills, or ledger exporters for the additional ledger, analyzer and solution checks.
  - `src/Pal.Core`, `tools/Pal.Extract`, `src/Pal.BattleSolver`, `tools/Pal.BattleSolver.Cli`, `tools/Pal.Build`, or `Makefile` -> `make ci-dotnet` (includes unit boundary, repo hygiene, map self-check, capability ledger check, resource lint contract tests, and all pure-.NET unit + CLI integration suites).
  - Asset-prep logic or native resource profiles -> `make ci-prepare`.
  - **Full Game integration (`Pal.Game.Tests`)**: use `make ci-game` (runs the full non-`RealAssets`/non-`E2E` `Pal.Game.Tests` suite in a single Godot session with `1200s` / `blame-hang 2m` bounds).
  - **Multi-ticket serial work**: on intermediate tickets, run `make affected` or the targeted layer/category first; reserve full 4-gate runs (`check-arch`, `ci-dotnet`, `ci-prepare`, `ci-game`) for contract-switch milestones, final tickets, and post-rebase integration.
- **Engine & result rules**: Follow the engine-lock, process-privacy, and exit-code + TRX/`run-summary.json` stop-loss invariants in [AGENTS.md](../../../AGENTS.md) (details in [ADR-0014](../../../docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)).

## 2. Real-GPU E2E

Real-GPU E2E (real-asset scenarios, battle solver convergence loops, and DEBUG/E2E battle presentation verification) is owned by **`e2e-verify`**.

- When a change affects rendering, UI/dialogue layout, audio, battle presentation, save/load, exploration, or `tests/Pal.Game.Tests/E2E/**`, hand off to [`.agents/skills/e2e-verify/SKILL.md`](../e2e-verify/SKILL.md) instead of duplicating its loop here.
- Unit tests, headless `ci-game`, GPU pixel checks, and human desktop visual review do not substitute for one another.
