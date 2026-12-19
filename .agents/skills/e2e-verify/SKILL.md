---
name: e2e-verify
description: Run and converge real-GPU E2E scenarios or DEBUG/E2E battle presentation verification via `make e2e` (`Pal.Build test e2e --gpu`). Use for real-GPU regression loops, battle solver/script adjustments, exploration scenario triage, or battle presentation golden verification; do not use for pure .NET unit tests or headless CI-only runs.
---

# E2E Verification (`e2e-verify`)

Converge real-GPU YAML E2E scenarios and DEBUG/E2E battle presentation checks through `make e2e` (`Pal.Build test e2e --gpu`).

## Modes & References

Read only the reference needed for the active branch:

- **Battle flow, solver triage, or battle presentation mode** -> [references/battle.md](references/battle.md)
- **Scene exploration, YAML primitives, phases, or checkpoints** -> [references/exploration.md](references/exploration.md)
- **UI panel acceptance, known-bad screenshots or manual baselines** -> [UI QA](../../../docs/testing.md#ui-qa). Run `make ui-qa PANEL=<panel>` in a fresh output directory; check `e2e.uiQa.status` separately from capture success. `make ui-qa-report FROM=<run>` is offline only. Leave all approvals to the human reviewer.
- **Verification layering and local concurrency guide** -> [docs/testing.md](../../../docs/testing.md)

## Asset Mounting (Canonical External Read-Only `.pck`)

1. **Canonical external `.pck` only** — per [ADR-0014](../../../docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md) and [ADR-0017](../../../docs/adr/0017-canonical-external-pck-single-source-of-truth.md):
   - Resolution priority (fail-closed, no cross-tier fallback): `--assets-pck-dir <dir>` -> `$env:PAL_ASSETS_PACK_DIR` -> `<worktree>/.artifacts/asset-packs` containing both `pal-assets.pck` and `pal-audio.pck`.
   - Run `make e2e SCENARIO=<name|path> OUT=<fresh-dir> [ARGS="--assets-pck-dir <dir>"]` directly.
2. **Checkpoint `contentIdentity` & golden cache isolation**:
   - Relay checkpoints bind to the active asset pack's `contentIdentity` (`BundleSha256`). When switching `.pck` bundles, regenerate predecessor checkpoints against the active pack; `load_checkpoint` fails fast on mismatch.
   - When regenerating upstream campaign relay checkpoints without mutating shared local goldens in `%LOCALAPPDATA%\godot-pal-cache`, scope the run with a temporary `$env:PAL_CACHE_DIR` under `.artifacts/`.
3. **Generating or auditing packs**: require `PAL_RAW_DATA_DIR` only when generating packs via `make assets-pack` (which embeds raw-asset closure auditing before writing `.pck`) or auditing packs via `make assets-audit`.

## Convergence Loop

Execute every real-GPU E2E run serially within a worktree (no conflicting Godot/GdUnit/Prepare processes):

1. **Run** the target scenario via `make e2e SCENARIO=<name|path> OUT=<fresh-dir> [ARGS="--assets-pck-dir <dir>"]`.
2. **Classify** any failure before touching code or YAML:
   - **Battle** (`battle`): unwinnable/lost fight, solver `not_found_within_scope` / `invalid_input`, replay mismatch, or budget cap.
   - **Exploration** (`exploration`): wrong pathing, missed trigger/dialogue/shop/save boundary, or broken checkpoint handoff.
   - **Engine error** (`engine`): engine/script anomaly, runtime exception, shader/resource error, or native failure.
   - **Visual** (`visual`): UI visibility/compositor drift or pixel-integrity / golden pixel diff above tolerance.
3. **Record and fix**: write down the concrete root cause, evidence artifact path, stable problem ID, and the exact change before re-running. **Never re-run without a concrete change.**
4. **Review before full relay**: when convergence modified production or driver C# code, run `/code-review` after per-phase passes and resolve findings before launching the final multi-phase `--scope full` relay.
5. **Re-run** into a fresh `--out` directory and verify exit code, `run-summary.json`, TRX `outcome`/`failed`, and engine-anomaly / UI-visibility / pixel-integrity checks together.

## Bounded Retry & Hard Stops

- **Max 3 fix attempts per stable problem ID**:
  - When a fix resolves the issue, continue down the remaining scenarios/phases.
  - When the same stable problem still fails after 3 substantive attempts, **stop and hand off to a human** with all 3 attempts' causes, changes, and raw artifacts. Do not rename the problem ID to reset the counter.
- **Immediate hard stop (0 automatic retries)**:
  - Crash, abort, timeout, unknown exit code, missing/corrupt TRX or `run-summary.json`, or incomplete output -> preserve the exact command, commit, raw logs, and partial artifacts, then **stop immediately**.
  - `aborted=0` or `timeout=0` counters do not override a timeout/abort message in TRX `RunInfo` or non-zero process exit.
  - Do not widen timeouts, relax assertions/tolerances, add quarantine lists, or splice partial passes into a full pass.
- **Legitimate player actions only for battle failures**:
  - When a real-flow battle cannot be won, adjust the scenario strictly through real player actions (buying items/equipment at shops, equipping items, legitimate leveling, adjusting party setup).
  - Modifying battle data/formulas/logic, injecting cheats, or using presentation-mode `Recover` to claim real gameplay passes is strictly forbidden.
- **Scope honesty**:
  - Battle presentation runs (`Mode=presentation`, `GameplayEligible=false`) verify rendering/VFX only and never count as real gameplay passes or replace human desktop visual review.
  - Real raw/derived assets, exported battle Setup/Data/Result/SolveReport, copyright screenshots, and local absolute paths stay in ignored local directories and are never committed or uploaded.
