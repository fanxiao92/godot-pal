# Battle E2E & Presentation Reference

Load this reference when triaging real-flow battle failures, running the offline solver, or executing DEBUG/E2E battle presentation verification. Full solver CLI options, near-miss schema, equipment plan rules, and batch manifest schema live in [tools/Pal.SolveBattle/README.md](../../../../tools/Pal.SolveBattle/README.md).

## 1. Exporting Battle Setup & Canonical Data

- During real E2E gameplay, `GameplayDriver.Battles.cs` exports each accepted `TriggerBattleRequest` into the run's ignored directory as `battles/<request-id>/battle-setup.json` alongside its canonical fixed-data companion `data-<hash>.json`.
- When running with `--battle-export-directory <dir>` (must reside under `.artifacts`), `BattleSetupExporter` writes `battle-000001.json` and the matching `data-<hash>.json`.
- Canonical fixed data comes from `BattleDataRepository.ExportJson` / `ImportJson` (content hash + `DataVersion` verified); arbitrary campaign JSON cannot substitute for it.
- Keep all exported `Setup`, `Data`, `Result`, and `SolveReport` files in local ignored directories; never commit or upload them.

## 2. Running the Offline Solver & Reading Reports

Run through the front door (see [tools/Pal.SolveBattle/README.md](../../../../tools/Pal.SolveBattle/README.md) for full flags and schema):

```powershell
# Single battle (use --summary --quiet --out <report.json> to avoid flooding stdout with full JSON)
pwsh -NoProfile -NonInteractive -File ./pal.ps1 solve-battle `
  --input <battle-setup.json> [--data <data.json>] [--equipment-plan <plan.json>] `
  [--goal win|lose|win-or-escape|continue-game] --summary --quiet --out <report.json>

# Batch solve (each item carries its own input/data/goal/budget/equipmentPlan)
pwsh -NoProfile -NonInteractive -File ./pal.ps1 solve-battle `
  --batch <manifest.json> --out <fresh-directory>
```

- **Goals**: `win`, `lose`, `win-or-escape`, `continue-game`. Default goal follows the accepted `BattleSource` (Story without loss branch -> `win`; Story with loss branch -> `continue-game`; Encounter -> `win-or-escape` unless explicitly overridden by the scenario). Never override a scenario's required outcome to fake a pass.
- **Conclusions**: `found`, `not_found_within_scope`, `invalid_input`. Both single and batch runs can exit `0` on `not_found_within_scope`, so always inspect `conclusion`, `scope`, `replay`, and `nearMisses`. Search never proves "impossible to win".
- **Budgets**: Default CLI search budget is beam 16 / 1000 nodes / 5000 ms / 30 rounds. In-game E2E bounds each accepted battle to at most **250 full Core rounds / 1 hour** (`PlaytestRunBudget`), with per-search cap up to 5000 ms. Do not confuse search budget with CLI (15s), CI (15m), or short Game test limits.
- **Near-miss & Equipment Reading**:
  - `nearMisses` keeps up to 3 distinct real trajectories; inspect `scope` stop reason, remaining enemy HP, first KO state, `damageShortfallHp`, survival gap, and resource exhaustion. `damageShortfallHp` is not an exact attack-stat delta; first-KO state is an observation, not proven sole cause; `null` exhaustion does not mean infinite resources.
  - `originalEquipment` reflects exported bag/worn/cash facts; `equipment` reflects the hypothetical state after applying `--equipment-plan` (ordered `{roleId, slot, itemId}` array, `slot` 0–5, `itemId=0` unequip, explicit `storeId` to hypothesize buying a missing copy at real store price). Store quotes do not prove story reachability, and equipment plans do not mutate the real game world.

## 3. Adjusting Scenarios When `not_found_within_scope`

When a real-flow battle cannot be solved within scope:

1. **Reproduce offline first**: run `./pal.ps1 solve-battle --input <battles/<id>/battle-setup.json> --summary --quiet --out <report.json>` before re-running GPU E2E. Iterate offline until `conclusion=found` and `verified=true` (seconds per run instead of minutes on GPU).
2. Check `nearMisses` and `originalEquipment` to identify the real bottleneck (healing/MP shortage, missing wine/invisibility consumables, missing equipment, under-leveled party, or party composition).
3. Optionally test a hypothetical `--equipment-plan` offline to confirm whether a shop purchase or gear swap makes the fight solvable.
4. Update the **real YAML scenario** using only legitimate player actions before the fight:
   - Walk to a reachable shop or chest (`Inspect-PalWorld.ps1 -Scene <id> -Loot`) to acquire consumables/equipment.
   - Equip gear or use recovery items via real menus (`menu_equip_item`, `menu_use_item`).
   - Train/level up legitimately or adjust party setup in-world.
5. Record the exact scenario change and re-run E2E from the real flow. **Never** edit battle data, formulas, RNG, or solver logic to cheat, and never use presentation-mode `Recover` to bypass a hard gameplay fight.

## 4. Battle Presentation Mode (`#431`, DEBUG / E2E Only)

Battle presentation mode enters a battle directly from JSON/template to verify battle rendering, late-game spells, summons, cooperative skills, bosses, and battlefields without map or story traversal.

- **Build isolation**: Compiled only under `#if DEBUG` (absent from `Release` and `ExportRelease` builds;发行 builds reject all presentation flags with exit `1`).
- **Actual invocation**: There is no dedicated `pal` subcommand or `--script`/`--profile` flag. Pass Main arguments inside the YAML scenario's `args` array and run:
  ```powershell
  pwsh -NoProfile -NonInteractive -File ./pal.ps1 test e2e --gpu --scenario <case.yaml> --scope full --out <fresh-run>
  ```
- **Two mutually exclusive Main argument routes**:
  1. **Captured basis (+ optional template)**: `--battle-presentation-setup <setup.json>` + `--battle-presentation-data <canonical-data.json>` + `--battle-presentation-plan <plan.json>` (preserves exported world context).
  2. **Native template (authored-empty context)**: `--battle-presentation-native-template <plan.json>` (optional `--battle-presentation-native-world <res://...WorldManifest.tres>`). Requires `nativeContext: "authored-empty"` and `template` in the plan; uses initial roles/equipment/inventory/cash with empty world flags/events. Scripts requiring live world/scene context must use Route 1.
- **Path & Plan invariants**:
  - JSON paths resolve relative to `ProjectSettings.GlobalizePath("res://")` (the `Pal.Game` project root) and must contain an `.artifacts` path component.
  - `BattlePresentationPlan` (`camelCase`, strict unknown-member rejection): `formatVersion: 1`, `inputSource` (`handwritten` | `solver`), `endCondition` (`sequence` | `battle`), `paletteUri`, `backgroundUri`, `rounds[]` (1–250, legal `QueryCommands` commands using current stable slots), `stepMilliseconds`, `maxUpdates`, `maxReplayTransitions`, and optional `checkpoints[]` (`ready` | `fire` | `summon` | `complete`; released by real `Enter` input via `key_tap`).
  - `Template` (`partyRoleIds`, `magics`, `enemyTeamId`, `battlefield`, `randomState`, `recover`, optional `maxLevel`): `randomState` is the full `uint` RNG **continuation state** (`OriginalBattleRandom.FromState`), not a seed. `recover: true` and `maxLevel: true` (level 99 / 999 stats for presentation authoring) are presentation-only and never apply to real gameplay runs.
- **Deterministic golden verification**:
  - Golden directories are namespaced by **`scenarioName`** (`<goldenDir>/<scenarioName>/<frameName>.png`), not `version`. Always use a dedicated new `scenarioName` for new presentation cases so existing canonical goldens are untouched.
  - Run a first fresh GPU process with `--update-golden` only to bootstrap the new scenario baseline, then run a **second fresh GPU process without `--update-golden`** at `0%` tolerance and verify `0%` diff, exact PNG SHA256 equality, `DataVersion`, `EventHash`, and `L1–L3` checks.
- **Report scope**:
  - `DiagnosticBundleWriter`, phase JSON, `run-summary.json`, and `TestReport.psm1` record `Mode=presentation`, `GameplayEligible=false`, and label passes as **“表现验证，未走真实流程”** (`e2e.verificationCounts.presentationPassed`, excluded from `gameplayPassed`). Mixed or unknown scopes are never counted as gameplay passes.
