# Domain Docs

How the engineering skills should consume this repo's domain documentation when exploring the codebase.

## Before exploring, read these

- **`GLOSSARY.md`** at the repo root, or
- **`GLOSSARY-MAP.md`** at the repo root if it exists: it points at one `GLOSSARY.md` per context. Read each one relevant to the topic.

If any of these files don't exist, **proceed silently**. Don't flag their absence; don't suggest creating them upfront. The `/domain-modeling` skill (reached via `/grill-with-docs` and `/improve-codebase-architecture`) creates them lazily when terms or decisions actually get resolved.

## Reading ADRs (on-demand only)

- **`docs/adr/`** is **strictly on-demand** and must **never** be pre-loaded at session start or scanned unconditionally during routine coding or bug fixes.
- Read an ADR only when:
  1. Your change touches an architectural invariant or considers reversing/modifying a settled design decision; or
  2. A human, code comment, or evergreen doc (`ARCHITECTURE.md` / `docs/design/*.md`) explicitly points you to a specific `ADR-NNNN`.
- When consulting ADRs, start from `docs/adr/README.md` (the single canonical index) and open only the targeted `Accepted` ADR. Do not copy ADR prose into `AGENTS.md` or define domain terms inside ADRs (terms belong in `GLOSSARY.md`).

## File structure

Single-context repo:

```
/
├── GLOSSARY.md
├── docs/adr/
│   ├── README.md
│   ├── 0014-multi-worktree-godot-concurrency-and-external-pck.md
│   └── ...
└── src/
```

## Use the glossary's vocabulary

When your output names a domain concept (in an issue title, a refactor proposal, a hypothesis, a test name), use the term as defined in `GLOSSARY.md`. Don't drift to synonyms the glossary explicitly avoids.

If the concept you need isn't in the glossary yet, that's a signal: either you're inventing language the project doesn't use (reconsider) or there's a real gap (note it for `/domain-modeling`).

## Flag ADR conflicts

If your output contradicts an existing ADR, surface it explicitly rather than silently overriding:

> _Contradicts ADR-0017 (canonical external `.pck` single source of truth), but worth reopening because…_
