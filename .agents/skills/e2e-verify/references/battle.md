# Battle E2E & Presentation Reference

Load this reference when triaging real-flow battle failures, running the offline solver, or executing DEBUG/E2E battle presentation verification. Full solver CLI options, near-miss schema, equipment plan rules, and batch manifest schema live in [tools/Pal.BattleSolver.Cli/README.md](../../../../tools/Pal.BattleSolver.Cli/README.md).

## 1. Exporting Battle Setup & Canonical Data

- During real E2E gameplay, `GameplayDriver.Battles.cs` exports each accepted `TriggerBattleRequest` into the run's ignored directory as `battles/<request-id>/battle-setup.json` alongside its canonical fixed-data companion `data-<hash>.json`.
- When running with `--battle-export-directory <dir>` (must reside under `.artifacts`), `BattleSetupExporter` writes `battle-000001.json` and the matching `data-<hash>.json`.
- Canonical fixed data comes from `BattleDataRepository.ExportJson` / `ImportJson` (content hash + `DataVersion` verified); arbitrary campaign JSON cannot substitute for it.
- Keep all exported `Setup`, `Data`, `Result`, and `SolveReport` files in local ignored directories; never commit or upload them.

## 2. Running the Offline Solver & Reading Reports

Full CLI flags, budgets, `nearMisses` schema, `--equipment-plan` rules, and batch manifest schema live in [tools/Pal.BattleSolver.Cli/README.md](../../../../tools/Pal.BattleSolver.Cli/README.md). Common invocations and triage gotchas:

```bash
make solve-battle ARGS="--input <battle-setup.json> [--data <data.json>] [--equipment-plan <plan.json>] [--goal win|lose|win-or-escape|continue-game] --summary --quiet --out <report.json>"
make solve-battle ARGS="--batch <manifest.json> --out <fresh-directory>"
```

- **Gotchas**: `not_found_within_scope` can still exit `0` — always inspect `conclusion`, `scope`, `replay`, and `nearMisses` (and never override a scenario's required outcome to fake a pass). Search never proves "impossible to win", and `--equipment-plan` is hypothetical only (never mutates the real game world).

## 3. Adjusting Scenarios When `not_found_within_scope`

When a real-flow battle cannot be solved within scope:

1. **Reproduce offline first**: run `make solve-battle ARGS="--input <battles/<id>/battle-setup.json> --summary --quiet --out <report.json>"` before re-running GPU E2E. Iterate offline until `conclusion=found` and `verified=true` (seconds per run instead of minutes on GPU).
2. Check `nearMisses` and `originalEquipment` to identify the real bottleneck (healing/MP shortage, missing wine/invisibility consumables, missing equipment, under-leveled party, or party composition).
3. Optionally test a hypothetical `--equipment-plan` offline to confirm whether a shop purchase or gear swap makes the fight solvable.
4. Update the **real YAML scenario** using only legitimate player actions before the fight:
   - Walk to a reachable shop or chest (`make inspect ARGS="--scene <id>"`) to acquire consumables/equipment.
   - Equip gear or use recovery items via real menus (`menu_equip_item`, `menu_use_item`).
   - Train/level up legitimately or adjust party setup in-world.
5. Record the exact scenario change and re-run E2E from the real flow. **Never** edit battle data, formulas, RNG, or solver logic to cheat, and never use presentation-mode `Recover` to bypass a hard gameplay fight.

## 4. Battle Presentation Mode (`#431`, DEBUG / E2E Only)

Architecture spec, `#if DEBUG` isolation, the two mutually exclusive routes, `BattlePresentationPlan` / `Template` schema, and `GameplayEligible=false` report rules live in [docs/design/battle-and-solver.md](../../../../docs/design/battle-and-solver.md#4-战斗表现模式431debug--e2e-only). Operational discipline:

- **Invocation**: Pass Main presentation flags inside the YAML scenario's `args` array (all JSON paths must live under `.artifacts`) and run:
  ```bash
  make e2e SCENARIO=<case.yaml> OUT=<fresh-run> ARGS="--scope full"
  ```
- **Golden bootstrap & verification**: Always use a dedicated new `scenarioName` (never overwrite canonical gameplay goldens). Bootstrap the baseline once with `--update-golden`, then run a **second fresh GPU process without `--update-golden`** at `0%` tolerance and verify `0%` diff, exact PNG SHA256 equality, `DataVersion`, `EventHash`, and engine-anomaly / UI-visibility / pixel-integrity checks.
- **Anti-cheat boundary**: `recover: true` and `maxLevel: true` are presentation-only; presentation passes (`presentationPassed`) never count as real gameplay passes (`gameplayPassed`).
