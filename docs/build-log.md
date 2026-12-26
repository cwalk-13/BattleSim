# BattleSim — build log

A dated, append-only record of what each slice actually built. The spec (`docs/battlesim-spec.md`) and the
build plan (`docs/battlesim-build-plan.md`) say what *should* happen; this log says what *did* — the running
hand-off so the next slice's agent starts with full context.

## How to use it

- **Append one entry per slice, newest at the bottom, when the slice lands** — its behavioral tests, the 5
  determinism gates, and the invariant fuzz all green *and* reviewed. Write it before the session ends.
- **Never rewrite or delete a past entry.** The log is history; correct a later mistake in a later entry. If
  something in the spec/plan/CLAUDE.md turned out stale, note it in your entry (and fix the other doc) rather
  than quietly rewriting history here.
- **Follow the entry template below** so every slice reads the same way. Keep it concrete: exact type/API
  names, exact test names and asserted outcomes, exact golden-hash values and the justification for any re-pin.
- Record what the *next* slice needs most: placeholders to remove, TODOs, open design calls, and gotchas.

## Entry template

Copy this for each new slice:

```text
## Slice N — <name>    (<YYYY-MM-DD>, green & reviewed)

**Summary.** 1-3 sentences: what this slice built.

**Files added / changed.**
- library (`src/Autobattler.Battle/`): …
- cli (`src/Autobattler.Battle.Cli/`): …
- tests (`tests/Autobattler.Battle.Tests/`): …
- other (ci, solution, docs): …

**Types & public API added / changed.** The new/changed shape the next slice builds on.

**Tests added.** Names + the key asserted outcomes (winner, exact HP, exact tick, boundary, etc.).

**Determinism & hashes.** 5 gates + invariant fuzz: green? Any golden-hash (re-)pin — the new value and a
one-line justification. Any change to the hash byte layout.

**Decisions & deviations.** Choices made; anything that diverges from the spec/plan and why; open design
calls resolved (e.g. spec §14 mid-battle spawning).

**Gotchas.** What bit you / non-obvious notes.

**For the next slice.** What to do first, placeholders/TODOs to remove, what to watch for, open questions.

**Verified by.** Commands run (e.g. `dotnet test -c Release`) and the result.
```

---

## Slice 0 — Bootstrap & determinism harness    (2026-12-25, green & reviewed)

> First entry; written when the build log was introduced, documenting the already-scaffolded Slice 0.

**Summary.** Stood up the solution, the near-empty deterministic sim, the headless CLI, the full test
project, and CI. The sim is a determinism *harness*, not combat: it advances every unit toward its nearest
enemy with a capped separation nudge and hashes the result. All five determinism gates are wired and green on
this near-empty sim.

**Files added / changed.**
- solution: `BattleSim.slnx` (.NET 10 XML solution format); `.gitignore`.
- library (`src/Autobattler.Battle/`):
  - `Pcg32.cs` — PCG XSH-RR 64/32, a **verbatim copy** of the engine's `src/TabletopEngine.Core/Rng.cs`
    (only change: namespace → `Autobattler.Battle`). `RngState(State, Stream)`; `Seed` / `Next` / `NextBelow`,
    all pure. Copied, never referenced — the library takes **no** assembly dependency on the engine.
  - `BattleSeed.cs` — `BattleSeed.Derive(runSeed, round, battleIndex)` = `U64(SHA256(…))`, all little-endian.
    BattleSim's own derivation (not part of the copied kernel); applied by the out-of-scope orchestrator, so
    `Resolve` itself never knows "round".
  - `Fx.cs` — the math seam, backed by `double` in v1. Signed-zero canonicalized in `Bits` (`-0.0` → `+0.0`).
  - `Vec2.cs` — 2-D vector over `Fx`: `LenSq` (no sqrt), `StepToward` (zero-distance guarded), `Clamp`.
  - `Types.cs` — near-empty records: `UnitSpec(SlotIndex, Team, Pos)`; `BattleParams(TickHz, MaxTicks,
    ArenaW, ArenaH, Speed)`; `BattleSetup(Seed, RulesetHash, Units, Params, CosmeticDrawsPerTick = 0)`;
    `BattleResult(Outcome, TicksElapsed, Survivors, FinalStateHash)`. (`CosmeticDrawsPerTick` is a test knob
    for gate 4; it goes away once `ResolveTraced` owns cosmetic draws.)
  - `BattleSim.cs` — `BattleSim.Resolve(setup)`: O(n²) advance-to-nearest-enemy + capped separation, two PCG
    streams (`sim` = stream 1, `cosmetic` = stream 2), the **placeholder movement jitter**, and the canonical
    little-endian SHA-256 `Hash`. No HP/deaths yet (placeholder outcome; `Survivors = n`).
- cli (`src/Autobattler.Battle.Cli/`):
  - `Program.cs` — `--seed/--units/--ticks/--cosmetic` prints `FinalStateHash`; `--kat` prints the Pcg32 KAT.
  - `Scenarios.cs` — deterministic `MakeSetup(seed, …)` shared by the CLI and the gates (placement uses PCG
    **stream id 7**, distinct from sim/cosmetic; defaults 40 units / 120 ticks / arena 50 / speed 0.2).
- tests (`tests/Autobattler.Battle.Tests/`):
  - `Pcg32Tests.cs` — `KnownAnswer_IsStable` (8-value KAT pinned at seed 42 / seq 54),
    `Seed_ProducesDeterministicSequence`, `DifferentStreams_Diverge`, `NextBelow_IsInRange_AndDeterministic`,
    and **`MatchesEngineRng`** (library `Pcg32` vs. the engine oracle across 4 seeds, for both `Next` and
    `NextBelow`).
  - `EngineRngReference.cs` — a **pristine copy** of the engine's `Rng.cs` kept in its original
    `TabletopEngine.Core` namespace, used only as the `MatchesEngineRng` oracle (copied source, no dependency).
  - `FxVec2Tests.cs` — arithmetic, min/max/clamp/sqrt, signed-zero `Bits`, `Vec2` arithmetic / `LenSq`,
    `StepToward` (move + zero-distance guard), `Clamp`.
  - `HashTests.cs` — identical state → same hash; a change to position / team / tick / RNG-state → a different
    hash (reaches the internal `BattleSim.Hash` via `InternalsVisibleTo`).
  - `DeterminismGatesTests.cs` — the 5 gates: (1) 2000 in-process runs → one hash; (2) fresh-process (spawns
    the CLI as a child) reproducible; (3) 500 setups ×2 reproducible and ≥450/500 distinct; (4) cosmetic-stream
    separation; (5) seed sensitivity.
- ci: `.github/workflows/ci.yml` — on push + PR: restore, build `-c Release`, `dotnet test` (trx + upload).
  .NET `10.0.x`.

**Types & public API added / changed.** `Pcg32` / `RngState`, `BattleSeed`, `Fx`, `Vec2`, `UnitSpec`,
`BattleParams`, `BattleSetup`, `BattleResult`, `BattleSim.Resolve`. All deliberately minimal — Slice 1 grows
`Types.cs` (per-unit `UnitStats`, `BattleOutcome`, `UnitFate`) and the `BattleSim.Hash` per-entity layout.

**Determinism & hashes.** All 5 gates + the Fx/Vec2/Hash sanity tests green. **No battle-result golden hash is
pinned yet** — the near-empty sim pins nothing; the only pinned sequence is the Pcg32 KAT (8 values, seed 42 /
seq 54). Current hash byte layout: per unit `{ posX.Bits i64 LE, posY.Bits i64 LE, team i32 LE }`, then
`sim.State i64 LE`, `sim.Stream i64 LE`, `ticks i32 LE`; SHA-256, lower-hex. **Slice 1 will extend the
per-entity layout (hp, cooldown, targetSlot, alive) and therefore change the hash — that is the first
deliberate golden (re-)pin, to be justified in the PR.** (Hash *stability* must still hold: same setup → same
hash.)

**Decisions & deviations.**
- Engine RNG is brought in as a **copied oracle**, not a live reference: `MatchesEngineRng` proves the
  library's `Pcg32` matches a pristine in-repo copy of the engine's `Rng.cs` (`EngineRngReference.cs`, kept in
  the original `TabletopEngine.Core` namespace, test-only). This satisfies the build plan's Slice 0 "KAT
  matches the engine" done-criterion with **no** assembly dependency on the engine. If the engine's `Rng.cs`
  ever changes, re-copy **both** `src/Autobattler.Battle/Pcg32.cs` and the oracle — don't hand-edit them.
  (CLAUDE.md's "Current status — read first" now records this; it previously called the match "pending.")
- Mid-battle spawning (spec §14) is **still undecided** — do not build Slice 6 until it is confirmed.

**Gotchas.**
- The **movement jitter in `BattleSim.Resolve` is a placeholder** that exists only so gate 5 (seed
  sensitivity) is meaningful before combat consumes the sim stream. Per the plan it **must be removed in
  Slice 4**, when combat damage variance becomes the sim-stream consumer. Leaving it in after combat lands
  would be a determinism-semantics bug.
- Everything hashes through `BattleSim.Hash` and flows through `Fx`/`Vec2`; never reach for `BitConverter`
  (for byte serialization), `System.Random`, or `Dictionary`/`HashSet` in sim state (see CLAUDE.md
  "Determinism is the product").
- The fresh-process gate locates the CLI dll by walking up to `BattleSim.slnx` then into
  `src/Autobattler.Battle.Cli/bin/<config>/net10.0/` — if you move or rename the CLI project, update
  `DeterminismGatesTests.LocateCliDll`.

**For the next slice (Slice 1 — core combat: HP, cooldowns, melee, death).**
- Add per-unit `UnitStats`, `pendingDamage` + a tick-start HP snapshot, integer cooldowns, a death phase
  *after* attacks, `BattleOutcome` + §11 win/lose/draw, and a full `BattleResult` with `UnitFate`s.
- Extend the `BattleSim.Hash` layout for the new per-entity fields and **re-pin goldens in the PR with a
  one-line justification.**
- Keep the tick loop order fixed (spec §4): retarget → move → attack → projectile-resolve → death → end-check.
- Add behavioral tests with **exact** asserted outputs (winner, exact remaining HP, exact `TicksElapsed`),
  plus the mutual-kill (both die same tick, order-independent) and cooldown-timing cases.
- Do **not** remove the movement jitter yet (that's Slice 4) — but know it's there and that it feeds the hash.

**Verified by.** `dotnet test -c Release` → **22 passed, 0 failed, 0 skipped** (local, 2026-12-25, .NET SDK
10.0.404). `dotnet build` clean.
