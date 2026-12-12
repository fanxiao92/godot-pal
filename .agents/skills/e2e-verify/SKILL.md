---
name: e2e-verify
description: Run and converge real-GPU T3 E2E scenarios or DEBUG/E2E battle presentation verification via ./pal.ps1 test e2e --gpu. Use for T3 regression loops, battle solver/script adjustments, exploration scenario triage, or battle presentation golden verification; do not use for pure .NET unit tests or headless CI-only runs.
---

# E2E Verification (`e2e-verify`)

Converge real-GPU T3 YAML scenarios and DEBUG/E2E battle presentation checks through `./pal.ps1 test e2e --gpu`.

## Modes & References

Read only the reference needed for the active branch:

- **Battle flow, solver triage, or battle presentation mode** -> [references/battle.md](references/battle.md)
- **Scene exploration, YAML primitives, phases, or checkpoints** -> [references/exploration.md](references/exploration.md)
- **Tier selection, verification matrix, and M13 scope** -> [docs/README.md](../../../docs/README.md)

## Asset Mounting (Prefer External Read-Only `.pck`)

1. **External `.pck` first (no `PAL_RAW_DATA_DIR` or `assets prepare` required)** — per [ADR-0014](../../../docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md):
   - Check `$env:PAL_ASSETS_PACK_DIR`, `<worktree>/.artifacts/asset-packs`, or a user-supplied `--assets-pck-dir <dir>` containing both `pal-assets.pck` and `pal-audio.pck`.
   - Run `./pal.ps1 test e2e --gpu --assets-pck-dir <dir> --scenario <name|path> --out <fresh-dir>` directly (or rely on `PAL_ASSETS_PACK_DIR` / `.artifacts/asset-packs` auto-detection).
2. **Checkpoint `contentIdentity` & golden cache isolation**:
   - Relay checkpoints bind to the active asset pack's `contentIdentity` (`BundleSha256`). When switching `.pck` bundles, regenerate predecessor checkpoints against the active pack; `load_checkpoint` fails fast on mismatch.
   - When regenerating upstream checkpoints (e.g. C1 `S5`) without mutating shared local goldens in `%LOCALAPPDATA%\godot-pal-cache`, scope the run with a temporary `$env:PAL_CACHE_DIR` under `.artifacts/`.
3. **Raw-data fallback**: only require `PAL_RAW_DATA_DIR` and `./pal.ps1 assets prepare` when no external `.pck` directory is available, or when explicitly running `./pal.ps1 assets prepare` / `./pal.ps1 assets audit` (Layer A raw MKF closure audit).

## Convergence Loop

Execute every T3 run serially within a worktree (no conflicting Godot/GdUnit/Prepare processes):

1. **Run** the target scenario via `./pal.ps1 test e2e --gpu [--assets-pck-dir <dir>] --scenario <name|path> --out <fresh-dir>`.
2. **Classify** any failure before touching code or YAML:
   - **Battle** (`battle`): unwinnable/lost fight, solver `not_found_within_scope` / `invalid_input`, replay mismatch, or budget cap.
   - **Exploration** (`exploration`): wrong pathing, missed trigger/dialogue/shop/save boundary, or broken checkpoint handoff.
   - **Engine error** (`engine`): `L1` anomaly, runtime exception, shader/resource error, or native failure.
   - **Visual** (`visual`): `L2` visibility/compositor failure or `L3`/golden pixel diff above tolerance.
3. **Record and fix**: write down the concrete root cause, evidence artifact path, stable problem ID, and the exact change before re-running. **Never re-run without a concrete change.**
4. **Review before full relay**: when convergence modified production or driver C# code, run `/code-review` after per-phase passes and resolve findings before launching the final multi-phase `--scope full` relay.
5. **Re-run** into a fresh `--out` directory and verify exit code, `run-summary.json`, TRX `outcome`/`failed`, and `L1–L3` results together.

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
  - Battle presentation runs (`Mode=presentation`, `GameplayEligible=false`) verify rendering/VFX only and never count as real gameplay passes or replace human `L4` visual review.
  - Real raw/derived assets, exported battle Setup/Data/Result/SolveReport, copyright screenshots, and local absolute paths stay in ignored local directories and are never committed or uploaded.
