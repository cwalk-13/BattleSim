# CLAUDE.md

Guidance for Claude Code working in this repository.

## What this is

BattleSim is a **pure, headless, deterministic C# library** that turns a fully-specified roster + seed
into a battle outcome and a reproducible state hash. One entry point:
`BattleSim.Resolve(BattleSetup) → BattleResult`. It is the battle half of a 9 Kings-style autobattler;
the meta game, the roster→battle seam, and rendering are **out of scope** and live elsewhere.

`docs/battlesim-spec.md` is the source of truth. Read it before writing sim code.

## Current status — read first

- **Slices 0–4 are built, green & reviewed** (plus the fixed-point `Fx` v2 swap, pulled in before Slice 3).
  Solution `BattleSim.slnx` (the .NET 10 XML solution format), library `src/Autobattler.Battle`, a minimal
  runner `src/Autobattler.Battle.Cli`, xUnit tests `tests/Autobattler.Battle.Tests`, and GitHub Actions CI
  (`.github/workflows/ci.yml`). `dotnet build` / `dotnet test` are clean (74 tests); all **6** determinism
  gates + the invariant fuzz pass.
- **Slice 1 landed real melee combat** — the §4 tick loop (retarget → move → attack → death → end-check):
  per-unit `UnitStats`, sticky targeting, advance-to-range `Free2D` movement, flat-damage melee via
  `pendingDamage` + tick-start HP snapshot, integer cooldowns, a death phase that resolves mutual kills,
  §11 win/lose/draw + `PlayerLifeDamage`, and `BattleResult` with `UnitFate`s. The per-unit hash layout is
  `{x, y, hp, cooldown, targetSlot, alive}`; the first battle-result goldens are pinned (see `GoldenHashTests`).
- **Slice 2 landed ranged + projectiles + AoE** — the `AttackKind.Projectile` branch spawns homing,
  guaranteed-hit projectiles resolved on a computed arrival tick (`ceil(dist / projectileSpeed / dt)`) in a
  new projectile-resolve phase (point or `SplashRadius` AoE, enemies by ascending slot); orphan ⇒ fizzle,
  dead shooter's shot still lands. Projectiles are **not hashed**, so the melee goldens are unchanged.
- **Fixed-point `Fx` v2 landed** (`long` raw at scale 2^16; integer ops + integer `sqrt`; doubles only at the
  authoring boundary). The sim path has **no `double`**, so the hash doesn't depend on FP codegen at all.
  ⚠ **The Slice-2 "GC-correlated double/FP divergence" is RETRACTED** — the real, single cause was a .NET 10
  ARM64 JIT defect miscompiling an inline `i % 2` record-ctor argument in `Scenarios.MakeSetup` (stored
  `Team = -1`). Mitigation: **hoist arithmetic into a named local before any ctor/method arg in a hot/tiered
  loop** (the JIT-SHAPE GUARD); guarded permanently by the single-threaded **Gate 6**. Minimal repro in
  `repro/dotnet10-jit-ctor-arg-corruption/`. The old sequential-execution band-aid is gone (parallel is clean).
- **Slice 3 landed structures** — a second SoA (towers / castle): static, space-occupying (`Radius` disc that
  units clamp out of), targetable/damageable; armed towers (`Weapon != null`) attack enemy units; a destroyed
  `IsCastle` castle ends the battle (§11). `targetSlot` is an encoded handle (`[0,n)`=unit, `[n,n+m)`=structure,
  `-1`=none). The hash appends a per-structure `{hp, alive}` block **after** the per-unit block — **empty at
  m=0, so the Slice-1/2 goldens are unchanged**. Mid-battle spawning (spec §14) is now **decided IN** → Slice 6
  (`docs/battlesim-summoning-spec.md`); `SpawnSpec` not added yet.
- **Slice 4 landed the movement abstraction + Free2D hardening** — movement is behind `IMovementStrategy`
  (`Movement.cs`: `Free2D` v1, `Lane` / `Side1D` constrained stubs, selected by `BattleParams.Movement` via a
  switch). The **placeholder jitter is gone**; the real sim-stream consumer is a **default-off** ruleset
  damage-variance knob `BattleParams.DamageVariancePct` (off ⇒ flat damage, zero sim draws). The separation
  nudge was **fixed** (it was inverted — pulled same-team units together; now pushes apart). The three goldens
  re-pinned for the jitter removal; no hash-layout change.
- **Still NOT built (next slices):** the spatial grid + sudden-death ramp + `UnitCeiling` + full
  `resolve setup.json → result.json` CLI (**Slice 5**), and mid-battle spawning (**Slice 6**, decided IN —
  `docs/battlesim-summoning-spec.md`). Queries are still naive O(n²)/O(n·m); the grid must stay byte-identical
  to the naive reference (grid ≡ naive equivalence test).
- **Engine kernel copied in.** `src/Autobattler.Battle/Pcg32.cs` is a **verbatim copy** of the engine's
  `src/TabletopEngine.Core/Rng.cs` (only the namespace changed — copied, never referenced). The KAT
  matches the engine: `Pcg32Tests.MatchesEngineRng` compares it against a pristine copy of the engine
  file kept as a test oracle. If the engine's `Rng.cs` ever changes, **re-copy** `Pcg32.cs` and the
  oracle — don't hand-edit them.
- **Per-slice history lives in `docs/build-log.md`** — each completed slice appends what it changed, decided,
  and flagged for the next agent. Read it next to this status before starting a slice.

## The docs — what to read when

| File | Use it for |
| --- | --- |
| `docs/battlesim-spec.md` | The build contract (v1.1): types, determinism rules, loop order, outcome rules. **The authority.** |
| `docs/battlesim-build-plan.md` | The slice-by-slice plan: deliverables, tests, definition of done. |
| `docs/build-log.md` | The running per-slice history — what each completed slice actually changed, decided, and flagged. Read it after the spec + plan to see where the last slice left off; append an entry when a slice lands (see Workflow). |
| `docs/battlesim-spike-code.md` | The proven skeleton to start Slice 0 from. A clean starting point, not the exact throwaway bytes. |
| `docs/autobattler-background.md` | The "why" (architecture rationale). Background; not required to build. |
| `docs/9-kings-reference.md` | The **reproduction target** — what 9 Kings *does*, to measure fidelity against. Not a build spec; see the authority rule below. |

When the spec and another doc disagree, **the spec wins** — then raise the discrepancy rather than guessing.

`docs/9-kings-reference.md` is the **reproduction target, not a build spec.** The specs (`docs/battlesim-spec.md`,
`docs/battlesim-summoning-spec.md`, the build plan) are authoritative for *what we build*; you measure fidelity
against the reference, you never build from it. Its **§A divergences are binding** — never reintroduce a 9 Kings
mechanic listed there (especially in-battle player input), however central it is to the real game. Its **§B items
are open questions to resolve, not defaults to the game**: where the reference and a spec genuinely conflict on
something *not* in §A, stop and surface it rather than silently picking either the game or the spec (that's how
the §11 win-condition issue was caught — see §B.1).

## Tech stack & conventions

- **C# / .NET 10.** Namespace `Autobattler.Battle` (change only deliberately).
- **Struct-of-Arrays (SoA):** flat parallel arrays for units/structures, not objects — the performance
  pattern from day one. Pre-allocate the unit SoA to `UnitCeiling` so spawning is an append, not a realloc.
- **HP and damage are `long`** (roguelike multipliers overflow `int`).
- All sim arithmetic goes through the **`Fx` / `Vec2`** math seam; all hashing through the one `Hash`.
  v1 backs `Fx` with `double`; a later fixed-point v2 swaps only `Fx`'s internals + the hash byte layout —
  `Resolve` / movement / targeting / combat stay untouched. Keep that seam intact.

## Determinism is the product — never break these

The guarantee: **same `BattleSetup` ⇒ byte-identical `FinalStateHash`, in-process, same machine/build.**
Each rule below, if violated, silently corrupts the hash:

- **No `System.Random` anywhere.** Use the copied `Pcg32` only (its seeded algorithm is stable; `System.Random`'s is not across .NET versions).
- **Two PRNG streams:** `sim` (stream 1) drives gameplay randomness; `cosmetic` (stream 2) is view-only and
  must **never** write simulated state or the hash.
- **No `Dictionary` / `HashSet`** in simulated state or any gameplay decision. Every per-entity loop
  iterates by **ascending `SlotIndex`**; spatial-grid queries sort candidates by `SlotIndex` before use.
- **Deterministic tiebreaks by ascending `SlotIndex`** — never by RNG, never by hash-set iteration order.
- **Explicit little-endian** for every byte serialization in the hash and in `battleSeed` derivation
  (`BinaryPrimitives.Write*LittleEndian`) — **never `BitConverter`** (machine-endian).
- **Float hygiene:** canonicalize signed zero (`-0.0` → `+0.0`) before hashing bits; **no `NaN` / `Inf`
  may ever enter state** (an invariant the fuzz asserts; the `StepToward` zero-distance divide is guarded).
- **Movement carries no RNG** once real combat lands — the sim stream feeds damage variance / crit instead.
  The spike's movement jitter is a placeholder; remove it when combat arrives (per the docs).
- **Same-tick simultaneity:** damage accumulates into `pendingDamage` against a tick-start HP snapshot;
  deaths resolve in a death phase *after* all attacks/projectiles, so two mutual lethal blows both land.
- **Tick loop order is fixed** (spec §4): retarget → move → attack → projectile-resolve → death → end-check.

## Workflow

- **Never commit or push.** Leave finished work in the working tree; the user reviews it and commits it
  themselves. This holds even when a slice's tests and gates are all green.
- **One slice per Claude Code session** (per the build plan). Don't start the next slice until the current
  one's tests are green *and* reviewed.
- **When a slice lands, append to the build log.** Once a slice's behavioral tests, the 5 gates, and the
  invariant fuzz are green *and* reviewed, add a dated entry to `docs/build-log.md` *before the session ends* —
  the next slice's agent reads it to pick up where you left off. **Append; never rewrite a past entry.** Capture
  at least: what the slice built; files and public types/API added or changed; tests added and their key
  asserted outcomes; any golden-hash (re-)pin with its one-line justification, the new value, and any
  hash-layout change; decisions and deviations from the spec/plan (and why); placeholders/TODOs the next slice
  must remove (e.g. the movement jitter); gotchas that cost time; and what the next slice should do first or
  watch for. The file header carries the entry template — follow it so every slice is documented alike.
- **The 5 determinism gates are permanent regression tests** run on every slice — never rewritten per slice:
  (1) same setup → one hash over ≥2000 in-process runs; (2) fresh-*process* reproducibility;
  (3) fuzz ≥500 setups ×2 — each pair identical and the set highly distinct; (4) cosmetic-stream separation;
  (5) seed sensitivity. Plus the always-terminates / no-`NaN` invariant fuzz.
- **Golden hashes live in the repo.** When a slice legitimately changes battle results, re-pin the golden
  hash **in the PR with a one-line justification — never silently.** Hash *stability* must still hold.
- **Optimizations get equivalence tests** (optimized output byte-matches the reference) + perf assertions —
  e.g. the spatial grid must produce a byte-identical hash to the O(n²) reference.
- Each slice adds **behavioral tests with exact asserted outputs** (winner, exact remaining HP, exact tick
  counts), not just "it runs."

## Scope boundary — do not cross without being asked

BattleSim is deliberately self-contained: **no reference to TabletopEngine**, no rendering, no wall-clock,
no threads, no file / network / clock access, and **no in-battle player input**. It does not read or write
the meta `GameState` and knows nothing of rounds, shops, or gold — it consumes a `BattleSetup` whose unit
stats are already final (synergies pre-applied; BattleSim is synergy-agnostic). The seam/meta spec and
rendering are separate efforts. `ResolveTraced` (per-tick frames) is **rendering-only** and must never feed
the authoritative `Resolve` path.

One genuinely open design call (spec §14): whether v1 includes **mid-battle spawning**. Don't assume —
confirm before building it.

## Build & test commands

```bash
dotnet build
```

```bash
dotnet test
```

`dotnet test` runs the unit tests and all 5 determinism gates — including the fresh-process gate, which
launches the CLI (`src/Autobattler.Battle.Cli`) as a child process. The minimal CLI prints a
`FinalStateHash` for a seed:

```bash
dotnet run --project src/Autobattler.Battle.Cli -- --seed 7
```

The full `resolve setup.json → result.json` CLI arrives with Slice 5.
