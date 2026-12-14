# Scene Exploration E2E Reference

Load this reference when writing, debugging, or converging exploration, dialogue, shop, menu, or cross-scene YAML E2E scenarios.

## 1. Scenario Primitives & Authoritative Sources

All YAML actions drive real input and observe real production boundaries (`Main.UpdateCompleted` and `RenderingServer.FramePostDraw`). Check the live source when adding or verifying step fields:

- **Input & interaction primitives** (`tests/Pal.Game.Tests/E2E/GameplayDriver.cs`):
  - Input: `key_tap`, `key_hold`, `wait`
  - Dialogue & prompts: `advance_dialogue`, `world_confirm`, `advance_ending`, `skip_cutscene`
  - Movement & commerce: `walk_to`, `shop_interact`
  - Menus: `menu_save`, `menu_load`, `menu_use_item`, `menu_equip_item`, `menu_cast_magic`
  - Battles: `battle_attack_rounds`, `world_battle_rounds` (driven via in-process `Pal.BattleSolver` + real menu input)
  - Verification & capture: `checkpoint`, `probe_dump`, `assert`, `capture`
  - There are no synthetic "auto-level" or "auto-party" primitives; scenario changes must compose real world interactions.
- **Schema & phase budgeting** (`tests/Pal.Game.Tests/E2E/YamlScenarioSchema.cs`, `PlaytestRunBudget.cs`):
  - A YAML file may use top-level `args`/`steps`, multi-session `sessions`, or multi-process `phases` (each phase runs in its own Godot process).
  - `battleCapacity` declares the upper bound of accepted battles shared across sessions in a phase; each accepted battle has an independent budget of **250 full Core rounds / 1 hour** observed on `UpdateCompleted`. Exploration time is tracked separately.

## 2. Canonical Scenarios & M12 / M13 Practices

- Check the canonical default scenario list in `pal.ps1` (do not hardcode stale scenario counts or old cache versions).
- **M12 / C1 patterns** (reference existing tracked scenarios under `tests/Pal.Game.Tests/E2E/Scenarios/`):
  - Full-campaign new-game progression (`S0–S2` / `S3–S5`) uses real dialogue, cross-scene transitions, shop purchases, `menu_equip_item`, and clean `Exploring` checkpoints.
  - Cross-process persistence (`world-new-game-cross-scene`, `save-load-restore`) verifies real `menu_save` -> fresh process -> `menu_load` without fabricating save bytes.
- **Diagnostic-only shortcuts**:
  - `--phase <index>`, `--dev-snapshot`, `--resume-from <frame>`, `seed_save`, and legacy `battle_demo_*` are local debugging scopes only.
  - A `--phase` or resumed run never counts as a complete canonical scenario pass (`scopeComplete=false`, `gameplayEligible=false` when phases are missing or mixed).

## 3. Triaging Exploration Failures

1. **Inspect the diagnostic bundle first**: check the failed phase JSON (`e2e-results/<scenario>.phase<N>.json`), `checkpoint-manifest.json`, `probe_dump`, and `L1–L3` fields before changing steps.
2. **Separate functional failure from liveness/timeout**:
   - Observed the expected `UpdateCompleted` boundary but landed in the wrong state/position/flag -> **functional/script defect** (fix the scenario navigation or production bug).
   - Never observed the required production boundary before a wait/run timeout -> **liveness/timeout anomaly**; preserve the exact wait identity, input/update counts, and raw logs, and stop rather than extending waits or retrying blindly.
3. **Preflight coordinates & static guards before GPU runs**:
   - Use pure-.NET `./pal.ps1 inspect` (no Godot lock, no disk writes) to query `--scene-graph <from..to>`, verify walkability + `FindSearchTarget` 13-sample rays via `--walk-check <sceneId> --from x,y --to x,y --interact`, and scan retail script/magic anomalies via `--corpus-audit` before spending GPU time.
   - Never reference `worldBattle.active` or `battle.active` inside a `walk_to` `condition` when `autoBattleOnEncounter: true` (this skips `RunSolvedBattlesAsync` and is rejected statically by `YamlScenarioSchema` and `check-arch`).
4. **Avoid brittle timing**:
   - Anchor steps on observable game state (`assert`, `advance_dialogue`, `walk_to`, `checkpoint`) instead of fixed frame delays.
   - For time-advancing animations (red fade, RNG cutscenes, screen wave, palette/interlaced fades), `wait` for an observable converged or visible state probe (e.g. `storyRedFadeStep >= 32`, `cutscene.rngFramesPresented >= 16`) before `capture` instead of relying on `settleFrames`.
   - Remember that `PAL_WaitForKey` accepts direction keys to advance `WaitingForAdvance` dialogues once the 100ms window elapses; do not send stray directional taps during active dialogues unless intentionally advancing.
5. **Verify after minimal edits**:
   - Record what changed (e.g., corrected target tile, added `world_confirm`, fixed shop buy sequence) before re-running into a fresh `--out` directory.
   - Respect the 3-attempt cap per stable problem ID and stop immediately on crashes, aborts, or timeouts.

## 4. World, Loot, and Path Inspection (Keep Main Context Compact)

- Use `./scripts/Inspect-PalWorld.ps1` instead of ad-hoc `godot --headless` scripts (it enforces the worktree engine lock, `--path src/Pal.Game`, `--quit`, external `.pck` mounting, and hard timeouts):
  - `-Scene <id>` (list objects and `MapId`) / `-Scene <id> -Loot` (list `addItem`/`changeCash` chests and coordinates)
  - `-Map <id> -From "x,y" -To "x,y"` (verify exact isometric BFS walkability and waypoints)
  - `-Script <entry> -Count <n>`, `-Team <id>`, `-Magic <objId>`, `-Item <objId>`
- Delegate multi-scene route or chest surveys to a `research` subagent and return only the distilled coordinate/item table to the main context; avoid reading raw multi-hundred-line dumps into the main window.
