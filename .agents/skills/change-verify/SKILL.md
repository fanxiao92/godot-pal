---
name: change-verify
description: Select and run the right verification scope (incremental affected tests, pure-.NET unit/CI tests, copyright-free headless Godot tests, or local real-GPU E2E) via Makefile / Pal.Build. Use when deciding which tests to run before committing or updating a PR; delegates real-GPU E2E execution to e2e-verify.
---

# Change Verification (`change-verify`)

Route every change to the minimum sufficient verification tier through `Makefile` (backed by `tools/Pal.Build`). See [docs/testing.md](../../../docs/testing.md) for the live verification matrix and hard boundaries.

## 1. Selecting Non-GPU Verification

- **Before committing or pushing**, check the comparison base and intended working tree, then preview:
  ```bash
  make affected ARGS="--explain"
  ```
  Rules are driven by `tests/affected-map.json` and static `.csproj` reverse `ProjectReference` closures. Preview does not execute checks. Use a fresh `OUT` per invocation; compare `run-summary.json` → `verification.plan`, `executed`, and `unverified`. `make full` runs L3 including the independent solution build, resource lint, .NET, Prepare, `gas-godot` (`Pal.Gameplay.GAS.GodotTests`), and Game.
  Execute `make affected` for the actual plan and its static checks. For high risk or uncertain scope use L3. Once L3 covers the required checks, do not mechanically repeat the individual commands. Re-evaluate changed inputs; remote jobs decide and execute independently. A preview, filtered result or shadow report never grants coverage.
- **Fast local feedback & copyright-free gates**:
  - **Inner-loop iteration**: reproduce with `make unit PROJECT=<core|gas|inventory|narrative|tabledata|analyzers|extract|solver|build> FILTER=<ClassOrMethod>`, `make gas-godot FILTER=<ClassOrMethod>`, or `make game FILTER=<ClassOrMethod>`. Add a regression for every automatable bug; where possible record the same case failing before and passing after.
  - Pure docs -> `make affected` runs preflight only (`no-tests` on success); still run `make check-arch` when changing docs, skills, or ledger exporters for the additional ledger, analyzer and solution checks.
  - `src/Pal.Core`, `src/Pal.Gameplay.GAS`, `src/Pal.Gameplay.Inventory`, `src/Pal.Gameplay.Narrative`, `src/Pal.Gameplay.TableData`, `tabledata/**`, `tools/Pal.Extract`, `src/Pal.BattleSolver`, `tools/Pal.BattleSolver.Cli`, `tools/Pal.Build`, or `Makefile` -> `make ci-dotnet` (includes unit boundary, repo hygiene, map self-check, capability ledger check, `check-tabledata`, resource lint contract tests, and all pure-.NET unit + CLI integration suites).
  - `addons/pal_gameplay_gas/**` or `tests/Pal.Gameplay.GAS.GodotTests/**` -> `make gas-godot` (supports `FILTER=<ClassOrMethod>`; mirrors `addons/pal_gameplay_gas` into the standalone Godot smoke project and runs headless GdUnit4 tests with the engine lock; also run `make check-arch` when adding/removing `.cs` / `.cs.uid` pairs or docs).
  - Asset-prep logic or native resource profiles -> `make ci-prepare`.
  - **Full Game integration (`Pal.Gameplay.GAS.GodotTests` + `Pal.Game.Tests`)**: use `make ci-game` (runs resource lint, `gas-godot`, and the full non-`RealAssets`/non-`E2E` `Pal.Game.Tests` suite with `1200s` / `blame-hang 2m` bounds).
- **Handoff**: report the tested revision, checks actually run and their evidence, plan exemptions and reasons, and every unverified item. For device-dependent fixes record reproduction, platform and outcome. Keep the PR in Draft until required evidence is available. Before merge, check [main incidents and recovery](../../../docs/ci-recovery.md); only explicitly authorized recovery changes may proceed during a hold.
- **Engine & result rules**: Follow the engine-lock, process-privacy, and exit-code + TRX/`run-summary.json` stop-loss invariants in [AGENTS.md](../../../AGENTS.md) (details in [ADR-0014](../../../docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)).

## 2. Real-GPU E2E

Real-GPU E2E (real-asset scenarios, battle solver convergence loops, and DEBUG/E2E battle presentation verification) is owned by **`e2e-verify`**.

- When a change affects rendering, UI/dialogue layout, audio, battle presentation, save/load, exploration, or `tests/Pal.Game.Tests/E2E/**`, hand off to [`.agents/skills/e2e-verify/SKILL.md`](../e2e-verify/SKILL.md) instead of duplicating its loop here.
- Unit tests, headless `ci-game`, GPU pixel checks, target-device input and human visual review do not substitute for one another. Presentation-only battles are not story completion. Real assets stay in local read-only packs; review logs and uploads for private paths, assets and screenshots.
