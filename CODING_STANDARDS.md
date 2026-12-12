# Coding Standards

Review-time standards for `/code-review` (Standards axis). Mechanical rules belong in `tools/Pal.Analyzers` (`PAL0001`–`PAL0012`), `BannedApiAnalyzers` (`RS0030`), `scripts/Test-UnitBoundary.ps1`, `scripts/Test-RepoHygiene.ps1`, and CI — this file holds judgement-call rules that linters cannot enforce.

## Core & Script Semantics

- **Single semantic owner across World and Battle executors**: When `DynamicEventSession` (world) and `BattleScriptState` (battle) execute the same retail opcode rule (e.g. `0x0075 setParty` slot normalization or range clamping), share one pure helper in `Pal.Core` rather than duplicating the logic in both interpreters.
- **Keep save/restore closures synchronized in one place**: When expanding persisted role metadata or restore-closure tables (`PlayerSave*`, `NativeWorldManifest`, `Main.Story`), centralize the closure assembly helper instead of mirroring identical loops across world and story host files.
- **Live-path wiring completeness**: Every new runtime driver, presenter, or menu binding must execute on the real production loop; tests and E2E harnesses observe state and deliver inputs rather than substituting for missing production wiring.

## E2E Harness & Scenario Authoring

- **Share menu-driver state machines**: Reuse common list-lookup, directional navigation, and dialogue-advance helpers across `GameplayDriver` menu actions (`menu_use_item`, `menu_equip_item`, `menu_cast_magic`) instead of duplicating polling loops per action.
- **Keep action fields single-purpose**: Give distinct semantic roles (e.g. caster slot vs. target slot) distinct YAML/step fields rather than overloading one field with dual meaning.
- **Review code changes before long full-chapter GPU relays**: When a chapter ticket modifies C# production or driver code, run `/code-review` after per-phase convergence and fix findings before launching the final multi-phase `--scope full` relay.

## Front-Door Scripts & Documentation

- **Keep CLI docs aligned with implemented flags**: When adding or changing flags in `pal.ps1`, `tools/Pal.SolveBattle`, or `tools/Pal.Extract`, update usage strings and companion `README.md`/skill references in the same change.
- **Prefer PowerShell here-strings for multi-line inline scripts**: In `pwsh`, pipe `@' ... '@ | python -` (or use `./pal.ps1 inspect`) rather than complex single-line `python -c "..."` quoting.
