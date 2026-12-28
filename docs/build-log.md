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

---

## Slice 1 — Core combat: HP, cooldowns, melee, death    (2026-12-25, green & reviewed)

**Summary.** Grew the near-empty harness into the §4 tick loop for melee combat: sticky targeting,
advance-to-range movement, flat-damage melee via `pendingDamage` against an implicit tick-start HP
snapshot, integer cooldowns, a death phase resolving simultaneous (mutual) kills, §11 win/lose/draw +
surviving-enemy-count `PlayerLifeDamage`, and a full `BattleResult` with per-unit `UnitFate`s. The
per-unit hash layout is extended to `{x, y, hp, cooldown, targetSlot, alive}` and the first battle-result
golden hashes are pinned. All 5 determinism gates + the invariant fuzz are green on the real combat sim.

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - `Types.cs` — rewritten to the §10 contract shapes combat touches: `AttackKind`/`MovementModel`/
    `TargetingRule` enums; per-unit `UnitStats(MaxHp, Atk, CooldownTicks, Range, Speed, Attack,
    ProjectileSpeed, SplashRadius)`; `UnitSpec(SlotIndex, Team, Pos, Archetype, Level, Stats)`;
    `BattleParams(TickHz, MaxTicks, SuddenDeathTick, ArenaW, ArenaH, UnitCeiling, Movement, Targeting,
    RetargetEveryTicks)`; `BattleOutcome` enum; `UnitFate(SlotIndex, Survived, RemainingHp, Kills)`;
    `BattleResult(Outcome, TicksElapsed, UnitFates, PlayerLifeDamage, FinalStateHash)`. `BattleSetup`
    keeps the `CosmeticDrawsPerTick` test knob.
  - `Vec2.cs` — added `AdvanceToRange(target, speed, range)` (Free2D advance that stops at range, zero-
    distance guarded) alongside the existing `StepToward`.
  - `BattleSim.cs` — rewrote `Resolve` as the §4 loop (retarget → move → attack → [projectile: Slice 2] →
    death → end-check). Added internal `ResolveWithState` returning the final SoA `SimState` (for the
    no-NaN fuzz + hash tests); double-buffered positions (no per-tick alloc); extended the canonical
    `Hash` signature/layout; `DecideOutcome` + `CeilDiv` + placeholder `LifeCap`/`LifeDivisor` constants.
- cli (`src/Autobattler.Battle.Cli/`): `Scenarios.cs` — `MakeSetup` now builds a melee archetype
  (`UnitStats` hp 100 / atk 12 / cd 10 / range 1.5 / speed 0.5) and the full `BattleParams`, so the gates
  exercise real combat. `Program.cs` unchanged (still prints `FinalStateHash`).
- tests (`tests/Autobattler.Battle.Tests/`):
  - `HashTests.cs` — rewritten to the new layout (hp/cooldown/targetSlot/alive changes each flip the hash;
    team is no longer hashed per spec §3).
  - `CombatTests.cs` (new) — the behavioral scenarios (below).
  - `InvariantFuzzTests.cs` (new) — the no-NaN / always-terminates / no-crash fuzz.
  - `GoldenHashTests.cs` (new) — the pinned goldens.

**Types & public API added / changed.** As above. The input-contract types (`UnitStats`, `UnitSpec`,
`BattleParams`) are at their full §10 shape now so later slices add behaviour, not type migrations. Fields
not yet consumed are carried with comments: `SuddenDeathTick`/`UnitCeiling` → Slice 5; `Movement` → Slice 4;
`ProjectileSpeed`/`SplashRadius` + `AttackKind.Projectile` → Slice 2. `BattleResult.StructureFates` and
`BattleSetup.Structures` are intentionally NOT added yet (structures are a cohesive Slice 3 subsystem).

**Tests added.** (37 total pass, up from 22.)
- `CombatTests.OneVsOne_ExactWinner_Hp_And_Tick` — A(atk30) vs B(atk20), both 100hp/cd5 in range →
  **TeamAWin, TicksElapsed 16, A survives at exactly 20 hp with 1 kill, B dead (0 hp, 0 kills)**.
- `CombatTests.MutualKill_BothDie_OrderIndependent` — both 30hp/30atk fire tick 0 → **Draw, TicksElapsed 1,
  both dead, each credited 1 kill** (simultaneity, order-independent).
- `CombatTests.CooldownTiming_FiresEveryFiveTicks` (theory) — cd5 attacker (atk10) vs harmless defender:
  maxTicks {1,6,11} → defender hp **{990, 980, 970}**, proving fires on ticks 0, 5, 10.
- `CombatTests.Outcome_PlayerUnitsWiped_IsLoss_WithLifeDamage` — fragile A dies tick 0, B survives at 95 →
  **TeamBWin, PlayerLifeDamage 1**.
- `CombatTests.Outcome_Timeout_BothAlive_EqualFraction_IsDraw` — no damage, timeout → **Draw** (both 100hp).
- `CombatTests.Outcome_Timeout_DecidedByHpFraction_PlayerLoses` — only B deals damage, nobody dies →
  **TeamBWin by HP fraction, A at 970, PlayerLifeDamage 1**.
- `CombatTests.LifeDamage_ScalesWithSurvivingEnemyCount` — 1 player unit vs 6 enemies → **PlayerLifeDamage
  3** = min(20, ceil(6/2)).
- `InvariantFuzzTests.RandomRosters_NoNaN_AlwaysTerminate_NoCrash` — 400 random melee rosters (2–12 units,
  incl. single-team/lopsided): no crash, finite positions (no NaN/Inf), `TicksElapsed ∈ [0, MaxTicks]`,
  well-formed 64-hex hash, and in-process reproducible.
- `GoldenHashTests.{OneVsOne,MutualKill}_GoldenHash_Stable` — the pinned goldens below.
- `HashTests` — 8 cases for the new per-unit layout.

**Determinism & hashes.** All 5 gates + the invariant fuzz green on the combat sim. **Hash byte layout
changed** (Slice 0 → Slice 1): per unit now `{ x.Bits i64 LE, y.Bits i64 LE, hp i64 LE, cooldown i32 LE,
targetSlot i32 LE, alive u8 }`, then `sim.State i64 LE, sim.Stream i64 LE, tick i32 LE` — SHA-256, lower-hex.
**Team is no longer part of the hash** (spec §3 omits it; it is immutable input, reflected via targeting /
positions). **First battle-result goldens pinned** (justification: Slice 1 introduces real melee combat and
the extended layout, so these are new baselines, not a change to a prior value — Slice 0 pinned none):
- 1v1 scenario → `bb3a4ae1ca8269436e25c6c18333079793f4948f83f49c13e8b229f4d25991fc`
- mutual-kill scenario → `de642bca372cf0c283d4110964545c05fda9c9e0e298b15836898da05d3ca17a`

The Pcg32 KAT (seed 42 / seq 54) is unchanged. These goldens still include the placeholder movement
jitter's contribution and **will be re-pinned in Slice 4** when the jitter is removed.

**Decisions & deviations.**
- **Sticky targeting reading (spec §7, no leash param in §10).** Retarget when the current target is gone
  (dead / wrong team / unset) **immediately**, else only on the `RetargetEveryTicks` cadence; on retarget
  pick the nearest living enemy by squared distance, tiebreak ascending `SlotIndex`. The "leash radius" in
  §7 is not parameterized in the §10 `BattleParams`, so it is subsumed by periodic nearest re-evaluation;
  flagged for a possible `LeashRadius` param if truer stickiness is wanted.
- **Movement advance-to-range** (`Vec2.AdvanceToRange`) replaces Slice 0's overshooting `StepToward` for
  unit movement — units stop at `range` and hold when already within it (spec §6 "stop at range"). The
  `IMovementStrategy` *interface extraction* remains Slice 4; this is just the Free2D behaviour combat needs.
- **Flat damage in Slice 1** — no sim-stream variance/crit yet (ruleset placeholder), so the **placeholder
  movement jitter stays** as the sim-stream consumer (gate 5), exactly as Slice 0 flagged. Jitter now only
  applies to living units.
- **Kill attribution (spec-silent).** On death, credit the kill to the lowest-`SlotIndex` attacker that
  dealt >0 damage to the victim that lethal tick. Deterministic; any rule is defensible under same-tick
  simultaneity.
- **`PlayerLifeDamage` / "the player" = team A** (team 0). Loss (TeamBWin) → `min(LifeCap=20,
  ceil(survivingEnemyCount / Divisor=2))`; win → 0; **Draw → 0** (spec §11 defines only win/loss; draw-0 is a
  placeholder). `LifeCap`/`LifeDivisor` are tunable placeholder constants per §11 and gate nothing.
- **`TicksElapsed` convention.** Battle decided during tick index `t` (end-check after the death phase) ⇒
  `TicksElapsed = t + 1`; a full run ⇒ `MaxTicks`.
- **`UnitFate.RemainingHp`** is clamped at 0 for the dead (raw, possibly-negative hp is still what the hash
  sees — deterministic either way).
- **Units loaded in ascending `SlotIndex`** via a defensive `Array.Sort` (inputs are already sorted, so it
  is a no-op in practice); SoA index == ascending-SlotIndex position. Assumes unique `SlotIndex` (spec §5).

**Gotchas.**
- The hash drops `team` — the Slice 0 `HashTests.TeamChange_DifferentHash` had to go; don't "restore" it.
- Behavioral tests place units already within range **with margin** so the jitter/separation can't perturb
  the combat math — only cooldowns + flat damage drive the exact HP/tick assertions. Keep new scenarios in
  range if you want exact asserts while the jitter is still present (until Slice 4).
- `hp` is the implicit tick-start snapshot because it is only ever written in the death phase — don't add a
  mid-tick `hp` write or you break same-tick simultaneity.
- Cooldown: init 0 (fires on tick 0 in range); set to `CooldownTicks` on fire; decremented at tick end for
  the living (stays ≤0 while out of range, so a unit fires immediately on arrival) ⇒ fires on ticks 0, C, 2C…

**For the next slice (Slice 2 — ranged + projectiles + AoE).**
- Implement the `AttackKind.Projectile` branch in the attack phase: spawn a projectile (new SoA: origin,
  target slot, damage, arrivalTick) with `arrivalTick = ceil(distance / projectileSpeed / dt)`; add the
  **projectile-resolve phase (step 4)** applying `pendingDamage` on arrival (point or AoE via `SplashRadius`).
- Orphan rules (spec §8): target dead before arrival ⇒ **fizzle**; **dead shooter's shot still lands**.
- AoE iterates affected enemies by ascending `SlotIndex`; assert **edge-of-radius** inclusion/exclusion.
- Extending the hash for projectile state (if hashed) is a deliberate re-pin — justify in the PR.
- The movement jitter is STILL here (removed in Slice 4); keep exact-assert scenarios in range.

**Verified by.** `dotnet build -c Release` clean (0 warnings). `dotnet test -c Release` → **37 passed, 0
failed, 0 skipped** (local, 2026-12-25). CLI fresh-process reproducibility spot-checked: seed 7 → identical
hash twice, seed 8 differs, `--kat` unchanged.

---

## Slice 2 — Ranged + projectiles + AoE    (2026-12-25, green & reviewed)

**Summary.** Added the `AttackKind.Projectile` branch and a §8 projectile subsystem: ranged units spawn
homing, guaranteed-hit projectiles that resolve on a computed arrival tick (point damage or `SplashRadius`
AoE), with orphan-fizzle and dead-shooter-still-lands semantics. Combat is otherwise unchanged, so the melee
goldens are untouched. **Also uncovered and documented a GC-correlated `double`-FP nondeterminism on this
runtime** (ARM64 / .NET 10) and fixed the one determinism gate whose design conflated it with the property
under test — see **Determinism & hashes** below; it is the headline hand-off for the fixed-point Fx v2.

**Files added / changed.**
- library (`src/Autobattler.Battle/`): `BattleSim.cs` — projectile spawn in the attack phase, the new
  **projectile-resolve phase (step 4)**, the `Projectile` record, and `InRange` → `WithinRadius` rename
  (inclusive `<=`, now shared by firing-range and AoE).
- cli (`src/Autobattler.Battle.Cli/`): none (the reference scenario stays melee-only).
- tests (`tests/Autobattler.Battle.Tests/`): `ProjectileTests.cs` (new, 5 tests); `InvariantFuzzTests.cs`
  (fuzz now mixes melee + ranged/AoE units); `DeterminismGatesTests.cs` (Gate 4 redesign); `xunit.runner.json`
  (new — sequential execution) + its `<None Include>` in the `.csproj`.
- other: none (spec/plan/CI unchanged).

**Types & public API added / changed.** No public-API change. `BattleSim.WithinRadius(Vec2 center, Vec2 p,
Fx r)` is `internal` (was `InRange`; directly unit-tested). New `private readonly record struct Projectile(
int Shooter, int Target, long Damage, int ArrivalTick) { bool Active }` — internal in-flight state, **not
hashed** and not part of `SimState`. `ProjectileSpeed` / `SplashRadius` / `AttackKind.Projectile` (shipped at
§10 shape in Slice 1) are now consumed.

**Tests added.** (42 total pass, up from 37.)
- `ProjectileTests.RangedKill_AppliesOnComputedArrivalTick` — dist 12, projSpeed 100, dt 0.05 ⇒ fly =
  ceil(12/100/0.05) = **3**. MaxTicks 3 → nothing landed, defender alive, `TicksElapsed 3`. MaxTicks 6 →
  **TeamAWin, defender dies exactly tick 3 ⇒ TicksElapsed 4, RemainingHp 0, shooter credited 1 kill**.
- `ProjectileTests.OrphanedProjectile_Fizzles_NoDamageApplied` — target meleed dead on tick 0 before the slow
  shot (arrival 5) lands ⇒ shot applies **no damage** (bystander at 100 hp untouched), **shooter 0 kills**,
  melee attacker credited the kill.
- `ProjectileTests.DeadShooter_ShotStillLands` — shooter (10 hp) meleed dead tick 0; its in-flight shot still
  **lands on tick 5 and kills the target (RemainingHp 0), credited to the dead shooter (1 kill)**.
- `ProjectileTests.Aoe_HitsEnemiesInRadius_SparesFriendlyAndFar` — splash 5 homing onto the target: enemies at
  dist 0/2/3 die, enemy at dist 40 **survives**, the friendly at dist 1 **survives** (team, not distance) ⇒
  **shooter credited 3 kills**.
- `ProjectileTests.WithinRadius_EdgeIsInclusive` — 3-4-5 point: r 5.0 ⇒ IN, r 5.001 ⇒ IN, r 4.999 ⇒ OUT,
  dist 10 ⇒ OUT. Direct, jitter-free boundary assertion.
- `InvariantFuzzTests` — now flips each unit melee/ranged (ProjectileSpeed ≥ 1 to avoid /0, SplashRadius
  0..4); still asserts no-NaN/Inf, always-terminates, well-formed hash, same-object reproducible.

**Determinism & hashes.** All 5 gates + the invariant fuzz green; determinism gates run **0/10** flakes after
the fix. **No hash byte-layout change** (projectiles are not hashed, per spec §3). **No golden re-pin** — the
melee path spawns no projectiles, so the Slice 1 goldens (`bb3a…991fc`, `de64…a17a`) are byte-for-byte
unchanged; verified by `GoldenHashTests`.

> **Finding — GC-correlated in-process FP divergence (the v1 `double` seam).** While hardening the gates I
> found that resolving two *independently-built but value-identical* `BattleSetup`s can hash differently in
> one long-running process — ~9–28% of fresh builds under allocation churn. Root cause (bisected): a **gen-0
> GC landing inside the floating-point tick loop perturbs a position by ~1 ULP** on this runtime (ARM64
> macOS, .NET 10), which then amplifies over ticks. Evidence: identical inputs (`MakeSetup` is bit-identical
> over 50 000 builds); single-threaded; unaffected by tiering/OSR (`DOTNET_TieredCompilation=0`) or SIMD
> (`DOTNET_EnableHWIntrinsic=0`); **but suppressing gen-0 GC (`DOTNET_GCgen0size` large) → 0 divergence**, and
> disabling concurrent GC alone roughly halves it. **It does NOT affect**: resolving the *same* object
> (Gate 1, Gate 3, fuzz — all compare same-object resolves) or a **fresh process doing one resolve** (Gate 2
> / the CLI / a real verifier — stable), which is why CI and Slice 0/1 were green. This is the exact class of
> `double` hazard spec §3 flags (it names auto-vectorized reductions / ARM-vs-x64; GC-safepoint FP is another
> instance), and the **fixed-point `Fx` v2 eliminates it entirely — integer math cannot be perturbed by a
> GC safepoint.** This strengthens the case for prioritizing v2 beyond cross-machine replay.

**Decisions & deviations.**
- **Gate 4 redesign (cosmetic-stream separation).** Was: compare two independently-built setups (cosmetic 0
  vs 37) for equality — which conflated the cosmetic variable with the GC/FP hazard above and flaked. Now:
  `baseSetup` vs `baseSetup with { CosmeticDrawsPerTick = 37 }`, sharing one immutable roster so **cosmetic
  count is the only difference** — the textbook isolation of the variable under test, and stable by
  construction. The gate's *purpose* (cosmetic draws never touch the hash) is unchanged and still enforced.
- **Sequential test execution** (`xunit.runner.json`: no assembly/collection parallelism, 1 thread). The
  determinism gates assert in-process reproducibility; parallel runs multiply allocation/GC churn, which on
  affected runtimes surfaces the `double`/GC hazard. Sequential keeps the suite reliable everywhere. (Removed
  in a fixed-point v2 world if desired.)
- **Arrival tick** `tick + ceil(distance / projectileSpeed / dt)`, `dt = 1/TickHz`, via `Fx.Sqrt` + integer
  `Math.Ceiling`; a defensive `if (fly < 0) fly = 0` guards a degenerate 0-speed projectile (external
  malformed input; the fuzz keeps ProjectileSpeed ≥ 1). `fly = 0` ⇒ resolves same tick it was fired.
- **Projectile resolution ordering.** In-flight shots live in an insertion-ordered `List<Projectile>` (tick,
  then ascending shooter `SlotIndex`); the resolve phase scans it in order and marks each `Active = false` on
  arrival. No map, no RNG — deterministic by construction.
- **Dead-shooter semantics.** The shooter's team and `SplashRadius` are read from the **immutable `team` /
  `stats` SoA** (never cleared on death, never gated on `alive[shooter]`), so a dead shooter's shot lands and
  is still credited the kill. AoE centers on the **target's** position (homing), not the shooter's.
- **Same-tick simultaneity preserved.** Projectile damage accumulates into the same `pending` buffer as
  melee and resolves in the death phase against the tick-start HP snapshot — a melee blow and an arriving
  shot on the same tick both land.

**Gotchas.**
- The GC/FP finding is **invisible on a single test run and on CI** (x64 Linux, cold process, one resolve per
  gate-ish pattern). Don't "simplify" Gate 4 back to comparing two fresh builds, and don't delete
  `xunit.runner.json` — both re-expose the flake. The real fix is fixed-point, not test plumbing.
- `WithinRadius` is **inclusive** (`<=`): a unit exactly at `Range` fires; a unit exactly at `SplashRadius`
  is hit. `WithinRadius_EdgeIsInclusive` pins this — keep it if you touch the predicate.
- ProjectileTests use **static units (speed 0) with wide margins** so the placeholder jitter (±0.001/tick, X
  only) can't flip an arrival tick or a radius decision. Keep that discipline for exact-assert scenarios
  while the jitter is still present (until Slice 4).
- `(int)` cast of a non-finite `fly` (0-speed ⇒ Inf/NaN) is degenerate but **safe** — it clamps to 0 via the
  guard and never enters hashed state (projectiles aren't hashed).

**For the next slice (Slice 3 — structures / towers / castle).**
- Append structure state to the hash layout **after** the per-unit block and **before** `sim.State` — a
  deliberate golden re-pin; justify in the PR. `BattleResult.StructureFates` / `BattleSetup.Structures` are
  not added yet (do it here).
- The projectile subsystem is unit-agnostic about the *target kind* only insofar as it indexes `pos/alive/
  team/stats` by SoA slot; if structures share that SoA (or get a parallel one), decide how a projectile
  targets / splashes a structure and keep ascending-slot iteration.
- Movement jitter is **still here** (remove in Slice 4). The GC/FP hazard persists until fixed-point Fx v2
  (Slice 4 touches movement but is the `IMovementStrategy` extraction + jitter removal, not the Fx internals
  swap — confirm when v2's hash-layout change is scheduled).

**Verified by.** `dotnet build -c Release` clean (0 warnings, 0 errors). `dotnet test -c Release` → **42
passed, 0 failed, 0 skipped**, stable over 3 full-suite runs; the determinism gates specifically **0/10**
flakes (local, 2026-12-25, ARM64 macOS / .NET 10). Melee goldens confirmed unchanged.

---

## Fx v2 — fixed-point math seam + a .NET 10 JIT builder-codegen bug    (2026-12-26, green & reviewed)

> Pulled forward **before Slice 3** (it closes a determinism-correctness gap, so it blocks nothing after it).
> This entry also **corrects the Slice-2 entry's root-cause story** — per this log's rule, the fix to an
> earlier mistake is recorded here, in a later entry, not by rewriting Slice 2.

**Summary.** Reimplemented `Fx` on a `long` fixed-point raw at scale `2^16` (integer ops + integer `sqrt`),
removing `double` from the entire sim path — so the `FinalStateHash` no longer depends on `double` codegen at
all. While proving it out, finally bisected the intermittent "two value-identical setups hash differently"
flake to its **true, single cause**: a **.NET 10 ARM64 optimizing-JIT defect** that miscompiles an inline
`i % 2` passed directly as a record-constructor argument in a hot loop, storing `Team = -1` after the builder
tiers up. The Slice-2 "GC-correlated `double`/FP drift" explanation is **retracted as a misdiagnosis**. Fixed
in the product by hoisting constructor arguments into locals (`Scenarios.MakeSetup` + 3 defensive hoists in
`BattleSim.Resolve`), guarded permanently by a new **single-threaded Gate 6**, and documented with a saved
minimal repro. All Slice-2 determinism band-aids (sequential execution, Gate-4 workaround) are removed;
parallel test execution is restored.

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - `Fx.cs` — rewritten to fixed-point: `const long Scale = 1<<16`; `readonly long Raw`; `FromRaw` (internal),
    `FromInt`, `FromFraction(num,den)` (exact integer ratio, product in `Int128`), `FromDouble` (authoring
    boundary only); `+ - * /`, `< > <= >=`, `Min/Max/Clamp`, `Sqrt`; `Bits => Raw` (the v1
    `DoubleToInt64Bits`/signed-zero hack is gone). `*` = `(a·b)/Scale`, `/` = `(a·Scale)/b`, both truncating
    toward zero with the intermediate in `Int128`; `Sqrt` = `isqrt(Raw·Scale)` via a bit-by-bit `Int128`
    `Isqrt`. Overflow analysis written into the file header (safe for coordinates ≲ 32000 ≫ arenas ≤ 1000).
    `V` (double view) retained for authoring/tests only, never used in `Resolve`.
  - `BattleSim.cs` — removed the last `double`/`.V` from the sim loop (the zero-distance guards are raw-epsilon
    `l.Raw <= 0`; `CeilToInt` is integer-only). **3 defensive constructor-argument hoists** (jitter `Vec2`,
    `Projectile`, `UnitFate`) + a prominent **JIT-SHAPE GUARD** comment block — see the bug write-up below.
  - `Vec2.cs` — shape unchanged; now rides the fixed-point `Fx` (`LenSq`, `StepToward`, `AdvanceToRange`,
    `Clamp` all integer under the hood; guards are raw-epsilon).
- cli (`src/Autobattler.Battle.Cli/`): `Scenarios.cs` — placement is now exact integer math (`NextCoord` →
  `Fx.FromFraction((long)v·scale, 2^32)`; melee `Range`/`Speed` via `FromFraction`), so every independent
  build is byte-identical. The `UnitSpec` constructor arguments are **hoisted into locals** (the `Team = i % 2`
  hoist is the fix for the JIT bug) with a documenting comment.
- tests (`tests/Autobattler.Battle.Tests/`): `FxVec2Tests.cs` rewritten for fixed-point (incl. `Isqrt`
  cases, reference-checked against `(long)Math.Sqrt`); `HashTests.cs` for raw-long `Bits`; `GoldenHashTests.cs`
  re-pinned (below); `DeterminismGatesTests.cs` adds **Gate 6** and reverts the Gate-4 workaround to the direct
  two-build form. `CombatTests`/`ProjectileTests`/`InvariantFuzzTests` adjusted for fixed-point authoring.
  **`xunit.runner.json` deleted** and its `<None Include>` removed from the `.csproj` (band-aid removal).
- other: `docs/battlesim-spec.md` → **v1.2** (§3 fixed-point + hashing hygiene + a toolchain authoring rule;
  §5 fixed-point note; §14 cross-machine retargeted to "add a gate"; changelog records the retraction).
- new: **`repro/dotnet10-jit-ctor-arg-corruption/`** — the standalone minimal repro (`Program.cs`,
  `Repro.csproj`, `README.md`, `ISSUE.md`). Deliberately **not** in `BattleSim.slnx`, so the solution
  build/test never touch it; run with `dotnet run -c Release` from that folder.

**Types & public API added / changed.** `Fx` internals + `FromFraction`/`FromRaw` are new; `Fx.Bits` now
returns the raw `long`. `Vec2`/`UnitSpec`/`UnitStats`/`BattleResult` shapes are **unchanged** — this is an
internals-and-representation slice, not a type migration. Hash byte-layout *shape* is unchanged (still 8 LE
bytes per coordinate); only the *values* differ.

**Tests added.** (56 total pass, up from 42.) New: `FxVec2Tests` fixed-point arithmetic + `Isqrt` known-values
and `(long)Math.Sqrt` cross-check; `DeterminismGatesTests.Gate6_IndependentBuilds_OneHash_SingleThreadedPast-
Warmup` — builds **1000** value-identical setups INDEPENDENTLY in a **single-threaded** loop under gen-0
churn + forced GC, asserts **one** hash. **Gate 6 was verified to actually catch the bug**: temporarily
re-inlining `Team = i % 2` in `MakeSetup` turns it red (6 distinct hashes / 1000 builds); reverted.

**Determinism & hashes.** All 6 gates + the invariant fuzz green; **20/20 full-suite runs, 0 flakes** under
parallel execution with no GC tuning. **No hash-layout shape change.** **Goldens re-pinned** (1-line
justification: `Fx` moved from `double` to a `long` fixed-point raw, so each position's hashed `Bits` changed
representation — a REPRESENTATION change, not behavior: both scenarios' outcomes are byte-identical to Slice 1,
asserted in `CombatTests`):
- 1v1 (TeamAWin, A at 20 hp, 16 ticks): `bb3a…991fc` → `ba412ac4c54e853a2493f4286f8ee436bdbb83ad24e50e5257da7d6c189959e0`
- mutual-kill (Draw, both die tick 0): `de64…a17a` → `3a7bf2bb1ad355557c6f08971cfc37a50ae86dba38467fb6888ff0eee2e51d55`

The Pcg32 KAT (seed 42 / seq 54) is unchanged. These still include the placeholder jitter and **re-pin again
in Slice 4** when it is removed.

### The bug — full arc, and the retraction

> **RETRACTION of the Slice-2 finding.** Slice 2 reported a "GC-correlated in-process `double`/FP divergence
> (~9–28% under churn)" and blamed a gen-0 GC perturbing a position ~1 ULP. **That was a misdiagnosis.** The
> real cause was a **single** defect: `Scenarios.MakeSetup` passed `i % 2` inline as the `Team` argument of a
> `UnitSpec` record constructor, and the JIT miscompiled that store, emitting `Team = -1` on some units after
> the builder method tiered up — so two "value-identical" setups were not actually identical. The 1:1
> correlation measured during the hunt (resolve-diff ↔ input-diff, 4090/4090) points to one cause, the
> builder; the earlier work only looked GC-related because the diffs it compared were **position-only and
> never checked `Team`** — that omission is what sent Slice 2 down the GC/FP path. No independent `double`/GC
> drift was ever demonstrable (and the `double` path is now gone, so it cannot be re-tested); the GC/FP story
> is dropped. Fixed-point `Fx` is still the right call — it removes the whole FP-nondeterminism *class* as a
> possible failure mode — it just was **not** what was failing here.

**Proof the verdict is a JIT bug, not a race or UB in our code** (cheapest discriminator first):
1. **Standalone single-threaded repro, outside the project, no test framework, default GC, 100% safe managed
   code** (`repro/dotnet10-jit-ctor-arg-corruption/`): `199880 / 200000` builds corrupted, first failure at
   iteration **120** (= the tier-1 recompilation onset). Reproduces → not harness-, not framework-dependent.
2. **Sequential vs parallel:** the single-threaded loop reproduces ~100%; the **same work under
   `Parallel.For` is 0 / 200000**. Parallel *masks* it — the opposite of a data-race signature — so it is
   **not a race**. No shared mutable state exists in the repro (fresh per-iteration allocations, no
   static/Span/stackalloc/unsafe), so it is **not UB in our code** either.
3. **Latest patch:** reproduces **identically on .NET 10.0.15 and 10.0.16** (199880/200000, onset 120); SDK
   10.0.404, osx-arm64, macOS 15.7.4. Disappears under Debug / `<Optimize>false</Optimize>` /
   `DOTNET_TieredCompilation=0` / `[MethodImpl(NoOptimization)]` — i.e. only the optimizing JIT is affected.
4. **Verdict = (B) a genuine .NET 10 ARM64 optimized-codegen defect.** Minimal repro saved in-repo; draft
   upstream report in `repro/.../ISSUE.md` (to be filed at dotnet/runtime — link added on filing).

**Production risk (why the `Resolve` hoists matter).** The same shape — an inline arithmetic/ternary passed
directly as a constructor argument in a hot tiered loop — exists in `BattleSim.Resolve` in 3 places (the
jitter `Vec2`, the `Projectile`, the `UnitFate`). They are **currently benign** (all 16 exact-HP/tick
behavioral + golden tests pass, and same-object resolve is bit-stable), but it is the identical latent
silent-corruption trigger, so all three are **defensively hoisted into locals** with a loud JIT-SHAPE GUARD
comment. **Authoring rule, now in spec §3:** in hot loops, hoist arithmetic into a named local before passing
it to a constructor or method. **Future meta / seam code must follow it.**

**Decisions & deviations.**
- **Keep Fx v2 and the hoist** (both are the fix). The hoist is a permanent correctness measure, not a
  temporary mitigation — the bug is real and in the toolchain, not in our logic.
- **Gate 6 is deliberately single-threaded** with `N = 1000` (well past the ~120 tier-up onset). Parallel
  execution MASKS the defect, so a `Parallel.For` here would be a false-safety test; the comment says so in
  bold. Suite-level parallelism is fine (and restored) — only *this gate's own loop* must stay single-threaded.
- **Band-aids removed:** `xunit.runner.json` (sequential execution) deleted; Gate 4 back to the direct
  two-build comparison; no GC tuning anywhere. The Slice-2 gotcha "don't delete xunit.runner.json / don't
  simplify Gate 4" is **superseded** — it was guarding against the misdiagnosed GC/FP flake; with the real
  cause fixed, sequential execution was actually what *exposed* the bug, and parallel is clean.

**Gotchas.**
- **Always diff the FULL canonical input/hash, never positions only.** Position-only diffing hid the `Team`
  corruption and cost an entire detour. If determinism ever regresses, compare the whole `BattleSetup` /
  `FinalStateHash`, every field.
- **Parallelism can hide a codegen bug, not just expose a race.** Here `Parallel.For` dropped a ~100%
  reproduction to 0%. Don't treat "passes in parallel" as "is correct."
- `Fx.FromDouble` is authoring-only (round-to-nearest, ties away); for values derived from data use
  `FromFraction` (exact integer ratio) so independent builds stay byte-identical.

**For the next slice (Slice 3 — structures / towers / castle).**
- Append structure state (`hp, alive`) to the hash **after** the per-unit block and **before** `sim.State` —
  a deliberate golden re-pin; justify in the PR. `BattleResult.StructureFates` / `BattleSetup.Structures` are
  still not added (do it here).
- **Movement jitter is still present** (remove in Slice 4). The cross-machine reproducibility gate is still
  deferred (spec §14) — fixed-point makes it plausible but it is unproven.
- **Obey the JIT-SHAPE GUARD** for any new record/ctor construction inside a loop: hoist arithmetic to a local.

**Verified by.** `dotnet build -c Release` clean (0 warnings). `dotnet test -c Release` → **56 passed, 0
failed, 0 skipped**; **20/20** full-suite runs green with **0 flakes** (parallel, no GC tuning). Gate 6
proven to fail when the `Team` arg is re-inlined. Standalone repro reproduces on .NET **10.0.15** and
**10.0.16** (199880/200000, onset iter 120). Local, 2026-12-26, ARM64 macOS / .NET SDK 10.0.404 (host 10.0.15).

---

## Slice 3 — Structures (towers / castle)    (2026-12-26, green & reviewed)

**Summary.** Added structures as a second SoA (spec §5): static, space-occupying (a Radius disc), targetable
and damageable; armed towers (`Weapon != null`) attack enemy units; a destroyed `IsCastle` castle ends the
battle (§11); units clamp out of footprints (§6); AoE splash now also sweeps enemy structures; and the result
carries `StructureFate`s. The canonical hash gains a per-structure `{hp, alive}` block appended after the
per-unit block — **empty when there are no structures, so the Slice-1/2 melee/projectile goldens are
byte-for-byte unchanged**. One new structure-bearing golden is pinned. 68 tests (up from 56); all 6
determinism gates + the invariant fuzz green.

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - `Types.cs` — new `StructureSpec(int SlotIndex, int Team, Vec2 Pos, Fx Radius, long MaxHp, bool IsCastle,
    UnitStats? Weapon)` and `StructureFate(int SlotIndex, bool Survived, long RemainingHp)`; `BattleSetup`
    gains `ImmutableArray<StructureSpec> Structures` (positioned per §10, between `Units` and `Params`;
    the `CosmeticDrawsPerTick` test knob stays the trailing optional); `BattleResult` gains
    `ImmutableArray<StructureFate> StructureFates` (after `UnitFates`).
  - `BattleSim.cs` — structure SoA load (sorted ascending `SlotIndex`); unit targeting now spans units AND
    structures via an encoded handle (`[0,n)`=unit, `[n,n+m)`=structure, `-1`=none); armed-tower retarget +
    attack phases; structure-aware move (advance to `Range+Radius`) + a final **footprint clamp**; projectile
    subsystem extended for structure targets/shooters and AoE-vs-structures; structure death phase + tower
    cooldowns; castle-aware end-check + `DecideOutcome`; the canonical `Hash` and internal `SimState`/
    `Projectile` extended. New helpers: `NearestTarget`, `NearestEnemyUnit`, `TargetStale`,
    `ClampOutOfStructures`, `Defeated`. (`NearestEnemy` was replaced by the two new nearest helpers.)
- cli (`src/Autobattler.Battle.Cli/`): `Scenarios.cs` — `MakeSetup` now builds **one inert castle per team**
  (exact integer `Fx`, hoisted ctor args), so structures flow through EVERY determinism gate incl. the
  fresh-process gate and the single-threaded independent-build Gate 6.
- tests (`tests/Autobattler.Battle.Tests/`): `StructureTests.cs` (new, 8 behavioral tests); `GoldenHashTests`
  (+`CastleFall` golden + `S` helper; the two melee factories now pass an empty structure array);
  `HashTests` (new `{sHp, sAlive}` cases + the structure-block-is-appended case; `Hash`/`H` signature
  extended); `InvariantFuzzTests` (0–3 random structures per setup — castles / towers / inert, armed or not);
  `CombatTests`/`ProjectileTests` `Setup` helpers pass `ImmutableArray<StructureSpec>.Empty`.
- other: none (spec/plan/CI unchanged; `docs/battlesim-summoning-spec.md` already present, untouched — it is
  Slice 6).

**Types & public API added / changed.** As above. `BattleSetup`/`BattleResult` grew one field each (spec §10
shape); `StructureSpec`/`StructureFate` are new. Internal: `BattleSim.Hash(..., long[] sHp, bool[] sAlive,
...)`, `SimState` gains `SPos/SHp/SRadius/SAlive`, `Projectile` gains `ShooterStructure/TargetStructure`
(both default false ⇒ the unit→unit path is unchanged). `StructureSpec.Weapon`'s `SpawnSpec` sibling is
deliberately NOT added — mid-battle spawning is Slice 6 (now decided IN; `docs/battlesim-summoning-spec.md`).

**Tests added.** (68 total pass, up from 56.)
- `StructureTests.DestroyTower_ReportsStructureFate` — melee atk 50/cd 5 at effRange 3 destroys a hp-100 tower
  on tick 5 (50+50); a far untouched tower reports **RemainingHp 777** (exact MaxHp). A far harmless B unit
  keeps team B undefeated so the tower's death doesn't end it.
- `StructureTests.ArmedTower_KillsUnit_OnComputedArrivalTick` — tower ranged weapon (projSpeed 100) fires
  tick 0 at dist 12 ⇒ fly = ceil(12/100/0.05)=**3**: `Scenario(3)` → unit alive, 3 ticks; `Scenario(6)` →
  **TeamBWin, unit dies tick 3 ⇒ 4 ticks, RemainingHp 0**. (A castle keeps B undefeated for lack of units.)
- `StructureTests.CastleDestroyed_IsImmediateLoss_EvenWithUnitsAlive` — B levels A's hp-100 castle tick 0 ⇒
  **TeamBWin, 1 tick, PlayerLifeDamage 1**, castle `Survived false`/hp 0, **A's far unit still alive** (proves
  castle-loss, not unit-wipe, ended it).
- `StructureTests.CastleStands_UnitsWiped_BattleContinuesPastWipe` — A's only unit dies tick 0 but its far
  huge-HP castle stands ⇒ battle runs to the cap (**TicksElapsed == MaxTicks 5**), castle survived, unit dead
  (proves unit-wipe alone doesn't end a battle while a castle stands).
- `StructureTests.Footprint_UnitIsClampedOutOfStructureDisc` — a unit starting at dist 2 inside a radius-5 disc
  ends at `dist >= radius − 1e-2` (axis-aligned, so exact up to fixed-point truncation; read via
  `ResolveWithState`).
- `StructureTests.NearestTarget_UnitAttacksNearerStructure` — a unit targets the nearer enemy wall over a far
  enemy unit: atk 20 on ticks 0,5,10 ⇒ wall **RemainingHp 940**; the far unit is untouched (100).
- `StructureTests.Aoe_HitsEnemyStructure_SparesFriendlyStructure` — splash (r 5, homing on the nearest enemy
  unit) lands tick 2 and kills the target unit AND an enemy wall at dist 2; a friendly structure at dist 2 is
  spared by team. **TeamAWin, 3 ticks.**
- `StructureTests.StructureFates_AreReported_AscendingSlotIndex` — structures-only battle, input slots {2,0,1}
  ⇒ fates in ascending `SlotIndex` {0,1,2} with exact MaxHp {100,200,300}, all survived.
- `HashTests` — new `StructureHpChange`/`StructureAliveChange` flip the hash; `StructureBlock_IsAppended_
  EmptyDiffersFromNonEmpty` proves the m=0 block is empty.
- `InvariantFuzzTests` — the corpus now mixes 0–3 structures (castles/towers/inert, armed or not) per setup;
  still asserts terminates / no-NaN / well-formed hash / same-setup reproducible.

**Determinism & hashes.** All 6 gates + the invariant fuzz green; the determinism-gate filter ran **5/5**
green locally. CLI fresh-process spot-check: seed 7 → identical twice, seed 8 differs. **Hash byte-layout
changed**: after the per-unit block, per structure in ascending `SlotIndex` — `hp` i64 LE, `alive` u8 — then
`sim.State, sim.Stream, tick`. **The two melee goldens are UNCHANGED** (verified):
`OneVsOne ba41…59e0`, `MutualKill 3a7b…1d55` — those scenarios have no structures, so the appended block
contributes zero bytes. **New golden pinned** (justification: Slice 3 introduces the per-structure block, so
this is a NEW baseline, not a re-pin of a prior value):
- castle-fall (TeamBWin, A's castle destroyed tick 0): `cc43ff17f9ff650ba3831c2cee654c6e379b66add772ce013cb982e994e710e9`

The Pcg32 KAT is unchanged. All three goldens still include the placeholder movement jitter and **re-pin in
Slice 4** when it is removed (that will move CastleFall too).

**Decisions & deviations.**
- **Two SoAs, not a merged one** (spec §5 is explicit): structures keep their own `SlotIndex` space and a
  reduced hash block (`hp, alive` only). `radius`/`team`/`isCastle` and the internal `sCooldown`/`sTarget`
  are NOT hashed (immutable inputs, or deterministic internal state recomputed each run).
- **Target-handle encoding:** a unit's `targetSlot` is `[0,n)`=unit, `[n,n+m)`=structure, `-1`=none. It is a
  deterministic hashed int; it never reaches the structure range in a no-structure battle, so those hashes
  are unaffected.
- **Nearest target across units + structures** by **centre squared distance** (raw `LenSq`, the existing
  metric — so unit-vs-unit ordering is byte-identical to before). Cross-kind tiebreak (spec-silent): **units
  before structures**, then ascending `SlotIndex` (units are scanned first with a strict `<`).
- **Structure range geometry (edge):** a unit interacts with a structure at `effRange = unit.Range + Radius`
  against the centre — both the move stop and the in-range/attack test — so a melee unit can reach a castle
  whose radius exceeds its range. Projectile distance/arrival and splash centre use the structure **centre**.
- **Armed towers target the nearest enemy UNIT** (not enemy structures) in v1. **Structure kills are not
  credited** (the §10 `StructureFate` has no kill count), so a tower-dealt lethal blow leaves `killer = -1`.
- **AoE sweeps enemy UNITS then enemy STRUCTURES** (each ascending `SlotIndex`); structures are tested at
  their centre against the splash radius (simple; edge-distance splash deferred).
- **Outcome (spec §11):** a `Defeated(team)` predicate — castle destroyed (even with units alive), else (no
  castle) all units dead — drives both the per-tick end-check and `DecideOutcome`. For a **no-structure**
  battle this is byte-for-byte the old `aAlive==0 || bAlive==0` logic, so Slice-1/2 outcomes are unchanged.
  **Timeout HP-fraction and `PlayerLifeDamage` count UNITS only** (structures excluded) in v1 — flagged.
- **Footprint clamp (§6)** is a single-pass projection onto the nearest circle boundary, applied LAST in the
  move phase; **no pathfinding** (spec §6). A coincident centre is pushed +X by `Radius`.
- **`MakeSetup` gains one castle per team** so structures ride through all gates; this changes the
  (unpinned) gate hashes and makes the CLI/gate battles run full-length — expected, not a regression.
- **Followed the JIT-SHAPE GUARD** (Fx-v2 entry): every arithmetic ctor/method arg in the hot loops is a
  hoisted local (`effRange`, `reach`, `arrivalTick`, `pushedX`, structure `remainingHp`).

**Gotchas.**
- The no-structure hashes are identical ONLY because the appended structure block is empty at `m=0`
  (`HashTests.StructureBlock_IsAppended_EmptyDiffersFromNonEmpty` pins this). Don't reorder the block before
  the per-unit block or the goldens move.
- **Footprint projection truncates sub-ULP** in fixed point, so a clamped unit can be a hair inside the
  radius — footprint assertions use a small tolerance (`1e-2`). **Overlapping footprints are not resolved in
  one pass** (pushing out of a later structure can re-enter an earlier one), which is why the fuzz does NOT
  assert the footprint invariant; the dedicated test uses a single, non-overlapping disc.
- Structures are NOT yet in a spatial grid (that's Slice 5) — all structure queries are O(n·m) / O(m) naive.

**For the next slice (Slice 4 — movement abstraction + Free2D hardening).**
- Extract `IMovementStrategy` and **remove the placeholder jitter** (combat damage variance becomes the sim-
  stream consumer). That re-pins **all three** goldens (incl. `CastleFall`) — justify in the PR. The footprint
  clamp currently lives inline in the move phase; decide whether it sits inside the strategy or stays a
  post-strategy step applied to the strategy's output.
- Watch: the **timeout HP-fraction / `PlayerLifeDamage` structure exclusion** is a v1 call worth revisiting if
  tanky surviving structures should matter. **Slice 5** brings the spatial grid (structures included) + the
  sudden-death ramp + `UnitCeiling`; **Slice 6** is summoning (`docs/battlesim-summoning-spec.md`), which adds
  `SpawnSpec` to `UnitStats`/`StructureSpec` and per-summoner hashed state.

**Verified by.** `dotnet build -c Release` clean (0 warnings). `dotnet test -c Release` → **68 passed, 0
failed, 0 skipped**. Determinism-gate filter **5/5** green. CLI: seed 7 reproducible, seed 8 distinct. Melee
goldens confirmed unchanged; CastleFall golden pinned. Local, 2026-12-26, ARM64 macOS / .NET SDK 10.0.404.

---

## Slice 4 — Movement abstraction + Free2D hardening    (2026-12-26, green & reviewed)

**Summary.** Extracted movement behind an `IMovementStrategy` seam (spec §6): `Free2D` is v1, with `Lane` /
`Side1D` as compiled-in constrained drop-ins. **Removed the placeholder movement jitter** and wired the
**real sim-stream combat consumer** in its place — a default-off ruleset damage-variance knob
(`BattleParams.DamageVariancePct`). Also **fixed a latent separation bug** discovered while hardening Free2D:
the nudge was inverted and pulled same-team units *together*; it now pushes them *apart* (spec §6). The three
goldens re-pin for the jitter removal; all 6 determinism gates + the invariant fuzz stay green (74 tests, up
from 68).

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - `Movement.cs` (NEW) — `ArenaBounds`; `internal readonly ref struct MoveContext` (read-only Pos/Team/Alive +
    structure Pos/Radius/Alive spans + arena); `internal interface IMovementStrategy` with
    `Vec2 NextPosition(i, current, target, hasTarget, speed, stopAt, in MoveContext)` and a static `For(MovementModel)`
    switch factory (no Dictionary; stateless singletons); `Free2D` (advance-to-stop + separation + arena clamp +
    footprint clamp; the `Separation` + `ClampOutOfStructures` helpers + `SeparationCap` moved here from
    `BattleSim`); `Lane` (x pinned, advance y); `Side1D` (y pinned, advance x).
  - `BattleSim.cs` — move phase now resolves the target point + stop distance (unit ⇒ `Range`, structure ⇒
    `Range + Radius`) and delegates to the strategy (hoisted `move` / `arena` / `variance` above the tick loop;
    a per-tick `MoveContext` over the tick-start snapshot). Jitter draw + apply deleted. Attack phase rolls
    damage once per fired attack (unit AND armed-tower) via the new `RollDamage`. `Separation` /
    `ClampOutOfStructures` / `JitterMag` / `SeparationCap` removed (moved / deleted); `WithinRadius` kept.
  - `Types.cs` — `BattleParams` gains a **trailing optional** `int DamageVariancePct = 0` (so every existing
    call site compiles unchanged).
- cli (`src/Autobattler.Battle.Cli/`): `Scenarios.cs` — `MakeSetup` sets `DamageVariancePct: 25`, so the
  shared gate/CLI setup makes the sim stream the genuine gameplay driver (Gate 3/5 now exercise sim→outcome).
- tests (`tests/Autobattler.Battle.Tests/`): `VarianceTests.cs` (NEW, 2 tests); `MovementStrategyTests.cs`
  (NEW, 4 tests); `GoldenHashTests.cs` (3 goldens re-pinned + comment); `InvariantFuzzTests.cs` (random
  `DamageVariancePct` 0–50 per setup).
- docs: `battlesim-spec.md` → **v1.3** (§6 realized signature + Free2D/Lane/Side1D + corrected separation; §8
  names `DamageVariancePct`; changelog). `CLAUDE.md` status updated (Slice 4 done; jitter gone).

**Types & public API added / changed.** `BattleParams.DamageVariancePct` (public, trailing default 0). `ArenaBounds`
(public value type). `IMovementStrategy` / `MoveContext` / `Free2D` / `Lane` / `Side1D` are **internal**
(selection is via the public `MovementModel` enum; tests reach them through `BattleParams.Movement` +
`InternalsVisibleTo`). The §6 interface deviates from the v1.1 sketch `DesiredStep(i, pos, team, targetSlot,
stepDist, arena)` — see Decisions. No hash-layout change.

**Tests added.** (74 total, up from 68.)
- `VarianceTests.VarianceOff_IsFlat_AndDrawsNothingFromSimStream` — variance 0 ⇒ castle `RemainingHp` **900**
  (flat 100) AND final `sim` state **== `Pcg32.Seed(seed,1)`** (zero draws ⇒ deterministic-from-stats).
- `VarianceTests.VarianceOn_VariesDamage_WithinBand_ConsumesSimStream_AndIsReproducible` — variance 50, atk 100:
  across seeds 1–12 castle `RemainingHp ∈ [850,950]`, each reproducible, `sim` state **advanced**, and **≥2
  distinct** surviving-HP values (the sim draw drives the OUTCOME — the live half of the two-stream split,
  paired with Gate 4).
- `MovementStrategyTests.Free2D_MovesOnBothAxes` (control) / `Lane_PinsX_AdvancesTowardTargetY` /
  `Side1D_PinsY_AdvancesTowardTargetX` — the no-2-D-leak proof: swapping only `BattleParams.Movement` pins one
  axis (exact `.Raw` equality) while the other advances; Free2D moves both.
- `MovementStrategyTests.Separation_PushesSameTeamUnitsApart_Capped_AndDeterministic` — two same-team units
  0.4 apart end **apart** (lower slot → −x, higher → +x; `dx ∈ (0.4, 1.5)` — capped, settles ~1.0), y
  unchanged, reproducible.
- `InvariantFuzzTests` — now randomizes `DamageVariancePct` 0–50, so no-NaN / always-terminates / reproducible
  all hold with the variance consumer engaged.

**Determinism & hashes.** All 6 gates + the invariant fuzz green; determinism-gate filter **3/3** clean (no
flakes), full suite 74/74. **No hash byte-layout change** (movement writes the same `pos`; variance writes the
same `hp`/`sHp`/`sim.State` fields). **Three goldens re-pinned** (justification: Slice 4 removed the placeholder
jitter, so units no longer carry the accumulated ±0.001/tick X perturbation and the sim stream is no longer
advanced by the per-tick jitter draw — a deliberate behavior change, isolated from the hash-neutral
extraction; observable outcomes are byte-identical to Slice 3 and still asserted in CombatTests/StructureTests;
the separation fix does NOT move these, as none has a same-team adjacency):
- OneVsOne:   `ba41…59e0` → `13f3260cd779654dd79b6407219115622ee2263a6d83407db8e86f273bee1484`
- MutualKill: `3a7b…1d55` → `1d4eff942f8237aa9508c0813dd6e09cd970d5b3a5b8e0179d40278e4068459c`
- CastleFall: `cc43…10e9` → `80dbc741fdc01377c46b0e39b4cc23cb08e2f04bdab40f18b0f099dbbbfdb3e8`

The Pcg32 KAT is unchanged. Variance stays OFF in all golden/exact-assert scenarios (so they remain
bit-exact and draw nothing); it is ON only in `MakeSetup` (gates) and the fuzz.

**Decisions & deviations.**
- **`IMovementStrategy` signature realized, not copied (spec §6).** The v1.1 sketch
  `DesiredStep(i, ReadOnlySpan<Vec2> pos, ReadOnlySpan<int> team, int targetSlot, Fx stepDist, ArenaBounds)`
  omitted the `range`, `alive` and structure-footprint inputs the real `Free2D` needs, and implied the strategy
  resolves the target from `pos[targetSlot]`. Shipped instead: the CALLER owns target *resolution* (the
  unit/structure handle decode + `Range`/`Range+Radius` stop geometry — that is targeting/combat, not a
  movement-model concern) and hands the strategy a resolved `target` point, `hasTarget`, `speed` and `stopAt`;
  the strategy reads the SoA via a `MoveContext` of read-only spans and returns the clamped next **position**.
  Spec bumped to v1.3 to match (spec wins — I updated it rather than silently diverging).
- **Separation bug fixed (hardening).** Slices 0–3 computed `d.StepToward(origin, cap) * -1` = `−d + unit(d)·cap`
  — dominated by `−d`, so it pulled same-team units TOGETHER (probe: two units 0.4 apart collapsed to
  coincident, finalDist ≈ 3e-5). Corrected to `origin.StepToward(d, cap)` = `unit(d)·cap` (a capped step
  directly away from the neighbour). Spec §6 requires "so sprites don't fully stack", so this is spec
  compliance, squarely in Slice 4's "Free2D hardening". It does **not** move the pinned goldens (no same-team
  adjacency in any) but **does** change the unpinned, property-asserted determinism-gate trajectories.
- **Damage variance as the sim-stream consumer (user decision, 2026-12-26).** Removing the jitter needed a real
  gameplay sim consumer so the two-stream split is *tested* (Gate 4 proves cosmetic draws DON'T change the
  hash; nothing proved sim draws DO via gameplay). `DamageVariancePct` is a battle-wide ruleset knob,
  **default 0 = off** ⇒ flat damage with **zero** sim draws (exact-assert tests + goldens stay bit-exact and
  deterministic-from-stats); when on, ONE draw per fired attack scales damage by `[100−pct,100+pct]/100`
  (Int128-safe, floored at 0), in ascending-`SlotIndex` order. It is a **trailing optional** param so no
  existing `BattleParams` call site changed. Note: with the jitter gone, Gate 5 would in fact still pass
  trivially (the hash serializes the seed-dependent initial `sim.State`), so the variance consumer is about
  making the gate test the *real* thing, not about keeping it green.
- **Footprint clamp moved into the strategy** (Slice 3 left this open): it is the strategy's last step
  (`Free2D` clamps arena then footprints), so a constrained model (Lane/Side1D) could override the whole
  movement pipeline. Behaviour is identical to Slice 3's inline clamp.
- **Variance applies to armed-tower fire too** (consistency); `MakeSetup`'s castles are inert, so only unit
  attacks roll there.

**Gotchas.**
- **Extraction is behavior-preserving; jitter removal + separation fix are the only behavior changes.** Proof:
  on first run only the 3 golden tests failed (new hashes) while every exact-outcome test (CombatTests /
  StructureTests / ProjectileTests, all variance-off) passed unchanged — so the move-phase extraction changed
  no combat trajectory. Keep variance OFF in any new exact-assert/golden scenario.
- **Don't re-inline the separation sign.** `origin.StepToward(d, cap)` is "away from the neighbour"; the old
  `d.StepToward(origin, cap) * -1` is the inverted (pull-together) form — see `MovementStrategyTests`.
- `RollDamage` draws **only** when `pct > 0`. If you add another sim consumer, keep it gated and ascending-
  SlotIndex ordered, or Gate 1/2/6 (determinism) and the goldens move.
- `MoveContext` is a `ref struct` built over the tick-start `pos` (before the `(pos,next)` swap); never build
  it over the half-written `next` buffer or movement stops being order-independent.

**For the next slice (Slice 5 — spatial grid, guards, perf).**
- The nearest-enemy / separation / AoE queries are still O(n²)/O(n·m) naive — Slice 5 adds the uniform
  spatial-hash grid (>~100 units) with the **grid ≡ naive byte-identical-hash** equivalence test. Separation
  now reads same-team neighbours within 1.0 unit via the `MoveContext` spans; a grid must feed the strategy the
  same candidate set (sorted by `SlotIndex`) to stay byte-identical.
- Implement the battle-length guards (soft cap → sudden-death ramp using `SuddenDeathTick` → hard cap
  `MaxTicks`) and `UnitCeiling` enforcement; add the perf assertion for a 200-unit battle and run the gates at
  200 units. The sudden-death ramp is a new state write — decide if/how it interacts with the hash (it will).
- Movement is now fully behind `IMovementStrategy`; a grid-backed neighbour query belongs in/behind the
  strategy + `MoveContext`, not scattered in `Resolve`.

**Verified by.** `dotnet build -c Release` clean (0 warnings, 0 errors). `dotnet test -c Release` → **74
passed, 0 failed, 0 skipped**; determinism-gate filter **3/3** runs green, 0 flakes. CLI: seed 7 reproducible
(`e7ae0f12…`), seed 8 distinct (`e8437aa3…`). Local, 2026-12-26, ARM64 macOS / .NET SDK 10.0.404.

---

## Efficiency gates — per-tick zero-alloc + wall-clock ceiling    (2026-12-26, green)

> A **between-slice hardening pass** (like the "Fx v2" entry, not a numbered slice): it adds two permanent
> *efficiency* regression tests and **changes no sim source**, so it blocks nothing and moves no golden. The
> throughput/scaling/grid benchmarks it is the counterpart to are deliberately left for Slice 5 (which now
> carries their spec). Added on top of Slice 4.

**Summary.** Added `EfficiencyGatesTests.cs` with two permanent gates, in the spirit of the determinism
gates but guarding *performance*: (A) a **firm, CPU-independent per-tick zero-allocation** gate on the melee
steady-state tick loop, and (B) a **loose wall-clock safety ceiling** (a 200-unit battle resolves < 2000 ms).
No library/CLI source changed — the melee hot path was *already* zero-alloc; this locks that property so a
future slice can't silently break it. The precise BenchmarkDotNet throughput/scaling numbers + the
grid-vs-naive comparison are intentionally Slice 5's, where the grid gives a baseline to compare against.

**Files added / changed.**
- library / cli: **none** (no source change — so no behaviour change, no golden re-pin, no hash-layout touch).
- tests (`tests/Autobattler.Battle.Tests/`): `EfficiencyGatesTests.cs` (NEW, 2 gates + a steady-state helper).
- docs: this entry; `docs/battlesim-build-plan.md` Slice 5 "perf" section expanded with the deferred
  BenchmarkDotNet/scaling/grid-vs-naive spec + the projectile-list follow-up (so the Slice 5 agent inherits it).

**Types & public API added / changed.** None. The gates use only the public `BattleSim.Resolve` / `BattleSetup`
surface and the existing `Scenarios.MakeSetup` (its `units` arg, already present, drives the 200-unit case).

**Tests added.** (76 total, up from 74.)
- `EfficiencyGatesTests.AllocationGate_MeleeTickLoop_IsZeroAllocPerTick` — builds a **non-terminating** melee
  steady state (every unit `Atk 0` ⇒ no deaths ⇒ runs the full `MaxTicks`; teams 1.0 apart in x so everyone
  holds in range and attacks for 0 dmg; same-team units 3.0 apart in y so no separation drift), warms ~200
  resolves past tier-up, then measures **per-tick marginal** allocation by **differencing** a 500-tick vs a
  2500-tick resolve of the same steady state (the count-dependent one-time setup/teardown cost cancels),
  taking the per-count **minimum** across 8 samples (a stray tier recomp can only add bytes). Asserts the
  marginal is **exactly 0 bytes/tick** via `GC.GetAllocatedBytesForCurrentThread()` (thread-local, exact,
  CPU-independent → safe as a hard gate). **Verified to have teeth:** temporarily injecting a `new byte[1]`
  per tick in `Resolve` turned it red with `64000 bytes over 2000 extra ticks (~32.000 bytes/tick)`; reverted.
- `EfficiencyGatesTests.WallClockCeiling_200UnitBattle_ResolvesWellUnderBudget` — `Scenarios.MakeSetup(7,
  units:200, ticks:1200)`, warm once (JIT), time the second resolve, assert `< 2000 ms` **and** a well-formed
  64-hex hash (sanity that it really resolved). The real resolve is ~200–250 ms cold / less warm (measured via
  CLI differencing against a 1-unit baseline), so the budget is a ~10× catastrophic-regression net, not a
  precision measure — loose on purpose so a slow CI runner / Debug build never false-fails.

**Determinism & hashes.** All 6 determinism gates + the invariant fuzz **unchanged and green** (no source
change). **No golden re-pin, no hash-layout change.** The two efficiency gates are additive.

**Decisions & deviations.**
- **Kept the gates separate** from the 6 determinism gates (own file), since those are "never rewritten per
  slice" — efficiency gates are a distinct, permanent family (spec §9 / build-plan testing philosophy).
- **Split robust-vs-noisy, per the efficiency analysis:** the alloc gate (allocation counts don't vary with
  CPU) is a **hard CI gate**; the wall-clock ceiling is **loose** (far above the real number). The precise
  throughput/scaling numbers (BenchmarkDotNet at N=50/100/200/500, O(n²) vs grid, >20%-regression alert) and
  the near-linear **scaling-shape** assertion are **Slice 5**, tracked against a baseline, **not** hard gates —
  a tight timing gate would re-introduce exactly the flakiness this project already paid for once.
- **Alloc gate scoped to the melee hot path on purpose.** It is already zero-alloc today; the one per-tick
  allocator is projectile spawning (below), which is a Slice-5 fix — so covering ranged is deferred until that
  lands, rather than pinning a known-nonzero number now.

**Gotchas.**
- The **differencing + per-count-minimum** method is the robust part. Don't "simplify" it to a single warmed
  `Resolve` measured against an absolute byte ceiling: that ceiling would depend on unit/structure count and
  on one-time JIT, and would be brittle. Differencing two tick-counts of the *same* setup cancels every
  count-dependent one-time cost and isolates the loop; the minimum defends against a stray tier-1 recompile
  landing inside a measured run.
- The steady-state helper **must stay non-terminating** (`Atk 0`, in range, no deaths) or the two tick-counts
  resolve different numbers of ticks and the differencing breaks. The test asserts `TicksElapsed == MaxTicks`
  for both as a guard.
- `GC.GetAllocatedBytesForCurrentThread()` is **thread-local** — correct here because xunit runs a test on one
  thread. It counts managed allocations only (fine: the sim is pure managed, no stackalloc in the hot path).

**For the next slice (Slice 5 — spatial grid, guards, perf).**
- **Extend, don't reinvent** these gates (the build-plan Slice 5 section now spells this out):
  1. Keep the **per-tick zero-alloc** gate green at **200 units** and **with the grid** — a grid-backed
     neighbour query must not allocate per tick (watch for a per-query temp list/array; use a reused scratch
     buffer or a struct enumerator). Feed the strategy the same `SlotIndex`-sorted candidate set so grid ≡
     naive stays byte-identical.
  2. **Fix the unbounded `List<Projectile>`** in `BattleSim.Resolve` (appended per shot, resolved shots only
     flagged `Active=false`, never removed → grows unbounded / reallocs over a long ranged battle). Compact it
     (e.g. a write-cursor dropping resolved entries) **keeping resolution order byte-identical** so goldens
     don't move; then **extend the alloc gate to a projectile-heavy steady state**.
  3. Re-check the **wall-clock ceiling** at 200 units with the grid; raise the 2000 ms budget only if the real
     number genuinely moves, keeping ~10× headroom.
  4. Add the **BenchmarkDotNet** harness + **scaling-shape** assertion (near-linear with the grid) as *tracked*
     measurements, not hard gates.
- Nothing here touches `Resolve` / `Movement` / the hash, so the Slice 5 baseline is exactly the Slice 4 tree
  plus this one test file.

**Verified by.** `dotnet build -c Release` clean (0 warnings). `dotnet test -c Release` → **76 passed, 0
failed, 0 skipped**; also green in Debug (the two gates). Alloc gate proven to fail when a per-tick `new byte[1]`
is injected (`64000 bytes / 2000 ticks`), then reverted; `git status` clean but for the new test file. 200-unit
resolve measured ~0.25 s cold via CLI differencing. Local, 2026-12-26, ARM64 macOS / .NET SDK 10.0.404.

---

## Combat-model reconciliation — asymmetric wave-defense    (2026-12-26, green & reviewed)

> **Not a numbered slice:** a cross-cutting correction landed **before Slice 5** (it is *Pass 1* of the
> Slice-5 session; *Pass 2* is the grid/perf slice itself). It settles the **§B.1 win-condition fidelity
> flag** the spec told us to reconcile before locking the combat model.

**Summary.** Replaced the symmetric enemy-castle win/lose/draw model (Slices 1/3) with 9 Kings' **asymmetric
wave-defense**: team A (0) is the defender and owns an **indestructible Capital** (its `IsCastle` structure);
team B (1) is the attacking wave; an attacker that reaches the Capital's `Radius` **breaches** (removed, +1
life). Outcome is `Cleared` / `Breached` (no draw); `PlayerLifeDamage = breachCount`.

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - `Types.cs` — `BattleOutcome {TeamAWin,TeamBWin,Draw}` → `{Cleared,Breached}`; new `enum UnitDisposition
    {Survived,Killed,Breached}`; `UnitFate` now carries `Disposition` (keeps a computed
    `Survived => Disposition==Survived`); `StructureSpec` gains `bool Indestructible = false` (appended
    defaulted param — existing call sites unchanged).
  - `BattleSim.cs` — roles (`DefenderTeam=0`/`AttackerTeam=1`); structure invulnerability
    (`sInvuln = IsCastle || Indestructible`, folded into alive / target / AoE / death); Capital detection;
    attacker→Capital movement objective (`stopAt=0`, fallback to nearest-enemy when no Capital); new **breach
    phase** (loop step 6); end-check rewritten to "no living attacker *units* remain" (+ `MaxTicks`); outcome
    = `breaches>0 ? Breached : Cleared`, `life = breaches`. Deleted `DecideOutcome` / `Defeated` / `CeilDiv`
    and the `LifeCap` / `LifeDivisor` consts.
- tests (`tests/Autobattler.Battle.Tests/`): new `WaveDefenseTests.cs` (5 tests); `CombatTests` /
  `StructureTests` / `ProjectileTests` / `VarianceTests` reframed; `GoldenHashTests` CastleFall → CapitalBreach
  (re-pinned).
- docs: `battlesim-spec.md` → **v1.4** (§4 breach phase; §5 invuln structures; §7 attacker objective +
  invuln-never-targeted; §8 Capital indestructible; §10 output types + the Slice-4 `DamageVariancePct` that
  was missing; **§11 fully rewritten**); `9-kings-reference.md` §B.1 marked ✅ resolved;
  `battlesim-build-plan.md` reconciliation banner.

**Types & public API added / changed.** Output contract moved from `{TeamAWin,TeamBWin,Draw}` +
`UnitFate(bool Survived,…)` to `{Cleared,Breached}` + `UnitDisposition {Survived,Killed,Breached}` +
`UnitFate(UnitDisposition Disposition,…)` (with the `Survived` convenience); `StructureSpec` + `bool
Indestructible`.

**Tests added / changed + key asserts.**
- `WaveDefenseTests.AttackerInsideCapital_BreachesTick0_CostsOneLife` — `Breached`, life 1, tick 1, unit
  `Breached`, Capital `Survives` @ MaxHp.
- `…MultipleAttackersBreach_LifeDamageEqualsCount` — 3 inside Capital ⇒ life == 3, all `Breached`.
- `…DefenseKillsAttacker_BeforeBreach_IsCleared` — one-shot defender ⇒ `Cleared`, life 0, attacker `Killed`
  (death resolves before breach).
- `…IndestructibleTower_NeverTargetedOrDamaged` — attacker whose only enemy is an invuln tower finds no
  target, never attacks; tower @ MaxHp; `Cleared`; runs to cap.
- `…AttackerAdvancesToCapital_ThenBreaches` — advances 6→3 at speed 1, breaches **tick 3 ⇒ 4 elapsed**
  (fixed-point step truncation makes each step a hair under 1.0, so +1 tick vs the exact 3).
- `CombatTests` — OneVsOne / MutualKill now assert `Cleared` + dispositions; the 4 symmetric-outcome tests
  replaced by `NoCapital_DefenderKilled_AttackerSurvives_IsCleared_NoLifeLost` (surviving attacker, no Capital
  ⇒ `Cleared`, life 0) and `NoCapital_HarmlessStalemate_IsCleared_BothSurvive` (timeout ⇒ `Cleared`, both
  Survive). CooldownTiming unchanged.
- `StructureTests` — `ArmedTower_KillsUnit…` **flipped** (unit = attacker team 1, tower = defender team 0) so
  an attacker exists for the end-check; asserts `Cleared`. `Aoe_HitsEnemyStructure…` asserts `Cleared`.
  `CastleDestroyed` / `CastleStands` **deleted** (mechanic retired). DestroyTower / Footprint / NearestTarget /
  StructureFates unchanged.
- `ProjectileTests.RangedKill…` asserts `Cleared`; everything else unchanged.
- `VarianceTests.Hit` target changed from an `IsCastle` structure (now invulnerable) to a **destructible
  tower** — same 900 / ±50 % band numbers; the variance capability is unchanged.

**Determinism & hashes.** 6 determinism gates + efficiency gates + invariant fuzz all green. **Hash byte
layout UNCHANGED** (structures still hash `{hp, alive}`; an indestructible structure just hashes a constant
`hp=MaxHp, alive=true`). Golden re-pins:
- `OneVsOneGolden` / `MutualKillGolden` — **UNCHANGED** (`13f3…1484` / `1d4e…459c`): both are Capital-free, so
  attackers fall back to nearest-enemy pursuit — byte-identical trajectory + combat to Slice 4; only their
  asserted *outcome label* changed, which the hash never encoded.
- `CastleFall` → **`CapitalBreach`** (one attacker advances into an indestructible Capital and breaches):
  **`1544f53b5efb04929de6126bfd33f727b152eed2c1a67db7acf541ac372eae8e`**. Justification: the old scenario
  destroyed a castle (mechanic retired); the new one pins the structure block for an **indestructible**
  structure + a breached attacker. (prior CastleFall `80db…b3e8`.)

**Decisions & deviations.**
- `IsCastle ⟹ invulnerable` is **team-agnostic** (any `IsCastle`, any team, takes no damage); the breach
  *objective* is team-0-specific (`sTeam==DefenderTeam && IsCastle`). The `Indestructible` flag forces
  invulnerability for non-castle structures too. This is exactly why `VarianceTests` (which used a team-1
  castle as a damage bag) had to switch to a destructible tower.
- **No Capital ⇒ nearest-enemy fallback for attackers.** Keeps every Capital-free setup (all determinism gates
  + fuzz + `Scenarios`) byte-identical to the symmetric era, so the gates needed no change and the two melee
  goldens held.
- **End condition = wave state only.** Ends the tick no team-1 *unit* is alive (or `MaxTicks`); defender losses
  never end it. Breach runs *after* death, so an attacker killed this tick does not also breach.
- `PlayerLifeDamage = breachCount` exactly (`LifeCap` / `Divisor` retired); a life *pool / cap* is the meta's
  concern at re-entry.

**Gotchas.**
- The `UnitFate.Survived` computed property (`== Survived`) was deliberately kept so the existing `.Survived`
  assertions still compile and mean "alive at end" — only the enum-*outcome* references broke compilation,
  which localized the test churn.
- `VarianceTests` was the one non-obvious casualty of `IsCastle ⟹ invulnerable`; nothing else in the suite
  used a castle as a damage target.
- Advancing-breach tick is +1 vs the exact hand-count (fixed-point step truncation). Use start-inside geometry
  when you want an exact tick-0 breach assertion.

**For the next slice (Slice 5 — grid / perf = Pass 2).**
- Baseline is exactly this tree. The grid must stay **byte-identical** to the naive reference — the two melee
  goldens + `CapitalBreach` are the stability anchors.
- Build the **sudden-death ramp** to the *reframed* rule (spec §11): ramp **all living mobile units, both
  sides**, never the Capital / towers.
- The unbounded `List<Projectile>` compaction + per-tick alloc-gate extension (from the Efficiency-gates entry
  above) are still open.
- `SpawnSpec` / mid-battle spawning is **Slice 6** (`docs/battlesim-summoning-spec.md`), untouched here.

**Verified by.** `dotnet build -c Release` clean (0 warnings). `dotnet test -c Release` → **77 passed, 0
failed, 0 skipped** (incl. all 6 determinism gates, efficiency gates, invariant fuzz). CapitalBreach golden
captured via a throwaway console probe against the library, then deleted. Local, 2026-12-26, ARM64 macOS /
.NET 10.

---

## Slice 5 — Scale: spatial grid, guards, `UnitCeiling`, CLI    (2026-12-26, green & reviewed)

> Slice 5 "Pass 2" — the perf/scale slice proper. (Pass 1, the asymmetric wave-defense combat-model
> reconciliation, landed earlier the same day as commit `1baafb6`; this entry is the Pass-2 follow-up in the
> working tree.)

**Summary.** Added a uniform spatial grid (separation + AoE queries) that is **byte-identical** to the naive
O(n²) reference, the §9 battle-length **sudden-death ramp**, deterministic **`UnitCeiling` enforcement**,
**order-preserving projectile-list compaction** (so the in-flight `List<Projectile>` no longer grows
unbounded), and the thin **`resolve setup.json → result.json` CLI**. Nearest-enemy targeting stays O(n²) in
both modes (it runs only every `RetargetEveryTicks`). No hash-layout change; all goldens unchanged.

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - **`SpatialGrid.cs` (new)** — reusable dense-CSR uniform grid; one allocation per resolve, rebuilt each tick
    from reused buffers (`Array.Clear`/`Array.Copy`, a shared scratch) ⇒ zero per-tick allocation.
  - **`BattleSim.cs`** — `GridMode { Auto, ForceNaive, ForceGrid }` (internal) + `ResolveWithState(setup, mode)`;
    `Resolve` now delegates to `Auto`. `UnitCeiling` cap (keep lowest-`SlotIndex` units). Grid built pre-move
    (separation) and lazily rebuilt post-move on first AoE splash. Projectile compaction after the
    projectile-resolve phase. New **phase 5a** sudden-death ramp (before the death phase).
  - **`Movement.cs`** — `MoveContext` gained optional `SpatialGrid? Grid` + `int[]? GridScratch`; `Free2D`
    separation uses the grid when present, else the naive scan (identical predicate ⇒ identical result).
- cli (`src/Autobattler.Battle.Cli/`):
  - **`CliJson.cs` (new)** — `ReadSetup(string)→BattleSetup` / `WriteResult(BattleResult)→string`. Doubles at
    the authoring boundary → `Fx.FromDouble`; enums by name (case-insensitive); output is **camelCase**,
    `WriteIndented`, enum values by name.
  - **`Program.cs`** — `resolve <setup.json> <result.json>` dispatch (reads, resolves, writes, echoes the hash
    to stdout). `--kat` / `--seed` modes retained (Gate 2 depends on `--seed`).
- tests (`tests/Autobattler.Battle.Tests/`): `GridEquivalenceTests.cs` (new), `SuddenDeathAndCeilingTests.cs`
  (new), `CliResolveTests.cs` (new); `InvariantFuzzTests.cs` (+ scale fuzz), `EfficiencyGatesTests.cs`
  (+ two alloc gates + a throughput tracker).
- other (docs): spec §9 rewritten to the realized grid / ramp / ceiling; build-plan Slice 5 "landed" banner;
  this entry.

**Types & public API added / changed.** No change to the public surface (`Resolve` / `BattleResult` /
`BattleSetup` identical). New **internal** `BattleSim.GridMode` + `ResolveWithState(setup, GridMode)` overload
(for the equivalence test, via `InternalsVisibleTo`). New internal `SpatialGrid`. `MoveContext` gained two
optional grid fields. The CLI's JSON DTOs are CLI-private.

**Tests added.** Names + key asserted outcomes:
- `GridEquivalenceTests.Grid_Equals_Naive_ByteIdentical_OverRandomSetups` — 150 varied random setups (n up to
  181, with/without Capital, melee+ranged+AoE, armed/indestructible towers, ramp half the time) each resolved
  `ForceNaive` vs `ForceGrid`: **identical `FinalStateHash`** (+ Outcome/TicksElapsed/PlayerLifeDamage).
- `…DenseSeparationCrowd` (180 units on a 0.5 lattice, heavy separation) and `…LargeAoeBarrage` (big splash
  radii spanning many cells) — byte-identical.
- `SuddenDeathAndCeilingTests.SuddenDeath_TerminatesANeverResolvingBattle_BeforeHardCap` — a harmless (Atk 0)
  stalemate runs the full 1000-tick cap with ramp off; with `SuddenDeathTick=10` it terminates at **exactly
  20 ticks** (2+4+…+20 = 110 ≥ 100 HP kills the attacker at tick 19), Outcome `Cleared`, both `Killed`.
- `…SuddenDeath_DamageEscalates_EachTick` — a 1 000 000-HP tank at `SuddenDeathTick=5`: remaining HP at
  MaxTicks 6/7/8 = **980 000 / 940 000 / 880 000** (per-tick drop 20k→40k→60k; escalation asserted).
- `…UnitCeiling_CapsRoster_ToLowestSlotIndices_Deterministically` — 6 units, ceiling 4 ⇒ exactly fates for
  slots **{0,1,2,3}**, none for 4/5; identical hash across runs.
- `CliResolveTests.Cli_Resolve_JsonSetup_MatchesInProcess_AndReproduces` — spawns the CLI on a written
  `setup.json`; the `result.json` + echoed hash **equal the in-process `BattleSim.Resolve`** of the same
  setup, and a second process run reproduces it.
- `InvariantFuzzTests.Scale_200Units_Lopsided_StructureOnly_NoNaN_Terminate_Reproducible` — 30 setups at
  ~150–219 units (two-sided / lopsided / structure-only), via `Auto` (⇒ grid): always terminates within the
  cap, no NaN/Inf in positions, well-formed hash, reproducible.
- `EfficiencyGatesTests` — `AllocationGate_GridSeparation_200Units_IsZeroAllocPerTick` and
  `AllocationGate_RangedTickLoop_IsZeroAllocPerTick` (both **0 marginal bytes/tick** by differencing short vs
  long tick counts); `GridThroughput_200SparseUnits_NotDramaticallySlowerThanNaive` (loose min-of-samples net:
  grid ≤ 3× naive at 200 sparse units — catches a grid degenerating to O(n²); not a precision benchmark).

**Determinism & hashes.** All 6 determinism gates + invariant fuzz green. **No golden re-pin** — the grid is
byte-identical to naive (the equivalence gate proves it) and the sudden-death ramp never fires for any pinned
test (they all end before `SuddenDeathTick`), so OneVsOne / MutualKill / CapitalBreach are **unchanged**. **No
hash byte-layout change.**

**Decisions & deviations.**
- **Grid scope = separation + AoE only; nearest-enemy stays O(n²).** Retargeting already runs only every
  `RetargetEveryTicks`, so it is not the hot cost; gridding it is deferred. The grid is **engaged by unit
  count** (`Auto`, threshold 100) and is byte-identical regardless, so the threshold is a pure perf knob.
- **Byte-identity rests on order-independence.** Separation (integer-additive push) and AoE (one additive
  write per distinct target; killer = first writer) are order-independent; `Query` still returns an
  ascending-`SlotIndex` candidate superset and the caller re-applies the exact naive predicate, so grid output
  matches naive bit-for-bit. One grid object is rebuilt twice per tick (pre-move for separation, post-move —
  lazily, on the first splash — for AoE).
- **`UnitCeiling` = keep the lowest `SlotIndex` units; size the SoA to the effective count.** Pre-allocating to
  the ceiling for spawn headroom (spec §5) is left to Slice 6.
- **Ramp = escalating 2 %/tick of MaxHp, capped 100 %, floored 1 HP, mobile units only**, applied via
  `pendingDamage` before the death phase (so same-tick simultaneity holds and no killer is credited). Aligns
  §9 with the §11 reconciliation (never the Capital / towers). Disabled by `SuddenDeathTick > MaxTicks`.
- **Projectile compaction preserves relative order** of in-flight shots (write-cursor drop of resolved
  entries), so resolution order — hence pending/killer/HP/hash — is unchanged.
- **BenchmarkDotNet deferred.** A full statistical ms/battle harness at N = 50/100/200/500 needs a separate
  project + NuGet dependency; replaced for now by the in-process loose throughput tracker above. Flagged in the
  build-plan banner. **(Open for the user to confirm.)**

**Gotchas.**
- The 200-unit zero-alloc gate with the shared 200-iteration warmup made the suite take **2m+**; the shared
  helper now takes a `warmup` param and the 200-unit gate uses 20 (Resolve is already tier-1 hot from earlier
  tests) with shorter tick counts — suite back to **~8 s**.
- `ImmutableArray.CreateBuilder<T>()` with no capacity throws on `MoveToImmutable()` (Count ≠ Capacity) — use
  `ToImmutable()` for variable-length builders (bit the equivalence test's structures builder).
- CLI output JSON defaulted to **PascalCase**; the round-trip test reads camelCase keys — set
  `PropertyNamingPolicy = CamelCase` on the writer (matches the input convention).
- Top-level-statement `Program.cs` shares one scope: the `resolve` block's local can't be named `setup` (the
  `--seed` path already uses it) — named it `resolveSetup`.

**For the next slice (Slice 6 — mid-battle spawning, `docs/battlesim-summoning-spec.md`).**
- Pre-allocate the unit SoA to `UnitCeiling` (spec §5) so a spawn is an append, not a realloc; the grid's
  internal arrays are already sized from a max-N ctor and can take the same ceiling.
- `SpawnSpec` is not added yet. Spawned units must get the next free `SlotIndex` deterministically.
- If the user wants the real BenchmarkDotNet harness, that is a small standalone addition (new project under a
  `bench/` folder); it does not touch the sim.

**Verified by.** `dotnet build -c Release` clean (0 warnings). `dotnet test -c Release` → **88 passed, 0
failed, 0 skipped** (the 3 new test files + the extended fuzz/efficiency gates, all 6 determinism gates,
goldens unchanged), ~8 s. Local, 2026-12-26, ARM64 macOS / .NET 10. **Not committed** — left in the working
tree for review.

---

## Slice 6 — Mid-battle summoning (summoners + producer structures)    (2026-12-26, green & reviewed)

**Summary.** Shipped mid-battle spawning: a `SpawnSpec` on `UnitStats` / `StructureSpec` makes a unit or
structure a summoner that appends new units during the battle into a pre-allocated reserve pool (the unit SoA
is now allocated to `UnitCeiling` when any summoner is present), activating the lowest free `SlotIndex` first.
A new §4 spawn phase (after death/breach, before the end-check) runs each living summoner on an integer
cadence; per-summoner `spawnCooldown` / `spawnedSoFar` join the hash. Resolves the main spec's §14 open scope
decision. No `double` in the sim path, no new RNG draw (cadence is integer), per-tick zero-alloc preserved.

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - **`Types.cs`** — new `public sealed record SpawnSpec(UnitStats Spawned, int FirstSpawnTick, int
    IntervalTicks, int CountPerSpawn, int MaxTotal, Vec2 SpawnOffset)`; `UnitStats` and `StructureSpec` each
    gained a trailing `SpawnSpec? Spawn = null`.
  - **`BattleSim.cs`** — the reserve pool + spawn phase (the core change). When any loaded unit/structure has
    `Spawn != null` (`anySummoner`), the unit SoA is sized to `UnitCeiling` (= the target-handle base `n`);
    slots `[0, initialN)` load from the setup, `[initialN, n)` are canonical-zeroed reserve (`alive=false`,
    pos `default`, `ReserveStats`, `targetSlot=-1`). New per-unit arrays `spawnCd` / `spawnedSoFar`; new
    per-structure `sSpawn` / `sSpawnCd` / `sSpawnedSoFar`. A `nextReserve` cursor (= present-region high-water).
    Local funcs `RunSummoner` (threshold-then-decrement cadence; `MaxTotal<=0` ⇒ uncapped) and `Activate`
    (lowest-free slot, `SpawnOffset` from a hoisted local, arena-clamp + `Free2D.ClampOutOfStructures`). The
    spawn phase (gated `if (anySummoner)`) runs units-then-structures by ascending slot, after the cosmetic
    draw and before the end-check, with a `preSpawn` freeze so a unit spawned this tick can't itself spawn or
    act this tick. Fates + hash now range over `[0, nextReserve)`.
  - **`Movement.cs`** — `ClampOutOfStructures` widened `private static` → `internal static` so `Activate`
    reuses the exact footprint clamp.
- cli (`src/Autobattler.Battle.Cli/`):
  - **`CliJson.cs`** — new `SpawnDto` (recursive `Spawned : StatsDto`, cadence ints, `OffsetX/Y`); `StatsDto`
    and `StructureDto` each gained `SpawnDto? Spawn`, wired through `ToDomain()`.
  - **`Scenarios.cs`** — new `MakeSummonerSetup(seed, ticks=200)` (defender Capital + producer barracks vs an
    8-unit wave whose slot-0 is a recursive summoner; ceiling 40) for the summoner Gate 6.
- tests (`tests/Autobattler.Battle.Tests/`): **`SummoningTests.cs` (new)**; `HashTests.cs` (rewritten for the
  new signature + spawn-field sensitivity + present-region), `InvariantFuzzTests.cs` (+ recursive-summoner
  fuzz), `DeterminismGatesTests.cs` (+ summoner Gate 6), `GoldenHashTests.cs` (3 re-pins).
- other (docs): main spec → **v1.5** (header/status, §4 step 7 spawn phase, §5 spawn-headroom rewrite, §14
  resolved, v1.4 + v1.5 changelog lines); summoning spec marked **SHIPPED** + §8 hash-region refinement note +
  §6 outcome wording reconciled to wave-defense; this entry.

**Types & public API added / changed.** Public surface grew by `SpawnSpec` and the two optional `Spawn`
fields (both default `null` ⇒ source-compatible for non-summoner setups). `Resolve` / `BattleResult` /
`BattleSetup` signatures unchanged. The canonical hash layout changed (see below).

**Tests added.** Names + key asserted outcomes:
- `SummoningTests.UnitSummoner_SpawnsAtExactTicks_AscendingSlots_ActsFromNextTick` — summoner (First 2 /
  Interval 5 / Max 3) ⇒ grunts on **ticks 2, 7, 12** (fate counts {2,3,3,4,5,5} at MaxTicks {2,3,7,8,13,20}),
  into reserve slots **2,3,4**; the grunt deals its atk-10 the tick *after* spawn (dummy HP 100000 at
  MaxTicks 3, **99990** at MaxTicks 4) — proving spawned stats (not the summoner's atk 0) and "acts next tick".
- `…ProducerStructure_Spawns_StopsWhenDestroyed_PersistsAlready_IndestructibleKeepsGoing` — destructible
  barracks killed at tick 2 after one grunt ⇒ **1** surviving grunt (RemainingHp 500, untouched) + destroyed
  structure fate; the *indestructible* variant spawns on ticks 1,4,7 ⇒ **3** grunts at the same horizon.
- `…ExcludeReserve_NeverTargeted_NeverDamagedByAoe_NeverCounted` — an AoE shooter + inert summoner with reserve
  slots at (0,0) *closer* than the real target T: A still hits the farther T (**990** HP) and the splash
  (radius 50 over (0,0)) deals the reserve nothing; every reserve slot stays `alive=false`, HP 0, pos (0,0),
  and the fates are exactly {0,1}.
- `…CeilingWithSpawns_ExcessDroppedDeterministically_HashStable` — uncapped flood (3/tick) into ceiling 6 ⇒
  exactly **5** reserve slots filled (fates {0..5}), excess dropped, identical hash across runs.
- `…RecursiveSummoner_SpawnedUnitSummonsInTurn` — S→C (tick 1)→grandchild G (tick 3); fate count 2/2/3 at
  MaxTicks 2/3/4, slots {0,1,2}.
- `DeterminismGatesTests.Gate6Summoner_IndependentBuilds_OneHash_SingleThreadedPastWarmup` — the JIT-shape
  guard over the *spawn* path: N=1000 single-threaded past the tier-up warmup on `MakeSummonerSetup(7)` ⇒ one
  hash. **5/5 repeat runs, 0 flakes.**
- `InvariantFuzzTests.Summoners_Recursive…` — 40 setups with depth-2 recursive unit summoners + producer
  structures (ceilings 16..63): always terminates, no NaN/Inf, well-formed + reproducible hash, and fates are
  **strictly ascending / unique / in `[0, n)`** (the exclude-reserve invariant, fuzzed).
- `HashTests` — added `SpawnCooldownChange…` / `SpawnedSoFarChange…` / `StructureSpawnStateChange…`
  (each field flips the digest) and `PresentRegion_ReserveSlotsExcluded_ChangeHashOnlyWhenCounted`.

**Determinism & hashes.** All **7** determinism gates (the 6 standing + the summoner Gate 6) + both invariant
fuzzes green; 99 tests total. **Hash byte-layout CHANGED:** every per-unit block now appends `spawnCooldown`
(i32 LE) + `spawnedSoFar` (i32 LE), and every per-structure block appends `sSpawnCd` + `sSpawnedSoFar` the
same way. The hash ranges over the **present region `[0, highWater=nextReserve)`**, not all `UnitCeiling` slots
(a documented refinement of summoning-spec §8 — see Decisions). **3 goldens re-pinned** (pure layout move, 0 in
all these non-summoner fields; outcomes byte-identical, still asserted in CombatTests/WaveDefenseTests):
- `OneVsOne` `13f3…1484` → **`e91411625c4cfeae3043df257bb4950e8a1434173df2a1270a1aa69adab4d325`**
- `MutualKill` `1d4e…459c` → **`36a2cf1b6b1b5c1a91b59d5b6517f503127d582ba5e9799d87e223d56368ba8a`**
- `CapitalBreach` `1544…ae8e` → **`747253afc6bd3e6d3e0978dcc36ca89d4dfaa7e70809a3f4ade372aca34f11eb`**

**Decisions & deviations.**
- **Hash present-region, not the whole ceiling (refines summoning-spec §8).** The spec said "fixed-size hash
  over all `UnitCeiling` slots". Hashing the full reserve would make *every* battle's digest depend on the
  ceiling constant (padding for never-alive slots) — a non-summoner battle's hash would shift if someone
  retuned `UnitCeiling`. Hashing `[0, nextReserve)` keeps the digest a function of what actually happened;
  `nextReserve` is itself deterministic (ascending lowest-free activation + integer cadence), so determinism
  holds. Spec §8 updated with this justification.
- **Reserve pool only when summoning is present** (`n = anySummoner ? UnitCeiling : min(requested, ceiling)`).
  A battle with no summoner keeps the exact prior SoA size / grid threshold / loop shape, so it is behaviorally
  byte-identical to Slice 5 — only the two new 0-valued hash fields move it (hence the pure-layout re-pin).
- **Spawn phase after death/breach/cooldown/cosmetic, before end-check**, with a `preSpawn` high-water freeze
  so a unit spawned this tick neither acts nor summons until next tick (summoning-spec §5). A summoner killed
  this tick is `!alive` and skipped.
- **Cadence = threshold-then-decrement with `spawnCd` init = `FirstSpawnTick`.** An *initial* summoner with
  `FirstSpawnTick F` first spawns on tick `F`; a *mid-battle* summoner created on tick `T` first spawns on
  `T + 1 + F` (its first full participating tick is `T+1`) — a consistent "wait F full ticks" rule.
- **`MaxTotal <= 0` ⇒ no per-summoner cap** (still bounded by `UnitCeiling`). Over-ceiling spawns dropped
  silently, lowest-index-first (summoning-spec §7).
- **Spawned unit external `SlotIndex` = its SoA slot** (deterministic id); assumes input unit `SlotIndex`es are
  the contiguous `[0, initialN)` the loader already expects.
- **Spec §14 mid-battle-spawning scope decision: RESOLVED / shipped.**

**Gotchas.**
- The JIT-shape guard applies to the spawn path too: `SpawnOffset` arithmetic in `Activate` is hoisted into
  named locals before the `Vec2` ctor / clamp calls (never inline ctor args) — same discipline as
  `MakeSetup`, now covered by the summoner Gate 6.
- Local *functions* (not delegates) for `RunSummoner` / `Activate` ⇒ no closure heap alloc, so the per-tick
  zero-alloc efficiency gate stays green; the whole phase is skipped (`if (anySummoner)`) when nothing summons.
- `ResolveWithState` exposes the full SoA (length `n`), so the exclude-reserve test can assert the untouched
  reserve slots directly (alive=false, HP 0, pos (0,0)).

**For the next slice.**
- No placeholders introduced. If a ruleset ever wants **randomized spawn timing/variance**, it must draw from
  the **sim** stream (summoning-spec §8) — the cadence is currently pure-integer (zero draws), matching the
  variance-knob discipline from Slice 4.
- The reserve pool is allocated to `UnitCeiling` **only when a summoner is present**; if a future slice wants
  spawn headroom unconditionally, flip that at the allocation site (the handle base `n` must stay = the SoA
  length so target handles keep their `[0,n)` / `[n,n+m)` meaning).
- Still open from Slice 5: the real BenchmarkDotNet harness (a standalone `bench/` project) if the user wants
  statistical ms/battle numbers — untouched here.

**Verified by.** `dotnet build -c Release` clean (0 warnings). `dotnet test -c Release` → **99 passed, 0
failed, 0 skipped**, ~8 s; determinism-gate filter run **5×, 0 flakes**; the summoner setup.json also resolved
end-to-end through the `resolve` CLI (2 units → 5 fates, `Cleared`). Local, 2026-12-26, ARM64 macOS / .NET 10.
**Not committed** — left in the working tree for review.

---

## Trace / replay (v1.1.0) — eyes-only `ResolveTraced`    (2026-12-27, green & reviewed)

> Not a numbered slice (0–6 are all built). An **additive, locked minor release** that adds the rendering-only
> trace/replay API the spec §10 and `docs/trace-replay-plan.md` anticipated. Built strictly as *the one
> authoritative `Resolve` loop with a read-only recorder bolted on* — not a second simulation. Plan reviewed
> and approved before build; built to the approved §8 build order.

**Summary.** Added `BattleSim.ResolveTraced(setup) → BattleReplay`: it runs the ONE `Resolve` loop and hands
back, alongside the normal `BattleResult`, per-tick positional frames (columnar SoA) plus a
Fired/Hit/Died/Breached/Spawned cosmetic event stream — a pure additive side output that never feeds the sim,
never draws a PRNG, and never enters any hash. `ResolveTraced(setup).Result` is **byte-identical** to
`Resolve(setup)`; the new TracedEquivalence gate proves it across the goldens + the fuzz corpus.

**Files added / changed.**
- library (`src/Autobattler.Battle/`):
  - `Replay.cs` — **new.** All trace types + the recorder seam (public API + internal recorders).
  - `BattleSim.cs` — the ~540-line loop body was renamed to the generic `ResolveCore<TRec>(…, ref TRec rec)
    where TRec : struct, IBattleRecorder`; `Resolve` / `ResolveWithState` are now thin `NullRecorder`
    wrappers and `ResolveTraced` is a `FrameRecorder` wrapper. Read-only `rec.*` hooks were inserted at the
    §2 insertion points (initial + per-tick frame; melee/projectile/tower Fired+Hit; AoE grid/naive/struct
    Hit; unit/struct Died; Breached; Spawned). **No reordering, no state writes, no RNG, no control-flow
    change**; the local functions `RunSummoner` / `Activate` are byte-unchanged (Spawned is recorded at the
    call site from the `before`→`nextReserve` range).
  - `Autobattler.Battle.csproj` — `<Version>` 1.0.0 → **1.1.0** (SemVer minor, additive), with a comment
    pinning the v1.0.0 ≡ v1.1.0 hash-identity coupling.
- tests (`tests/Autobattler.Battle.Tests/`): `TracedEquivalenceTests.cs` — **new**, the §5 equivalence gate.
- docs: `docs/trace-replay-plan.md` (the approved plan, added earlier this session); `docs/battlesim-spec.md`
  §10 extended with the realized shapes + the `CosmeticDrawsPerTick` reconciliation (see Decisions).

**Types & public API added / changed.** All **additive** — no existing public type changed.
- `BattleSim.ResolveTraced(BattleSetup) → BattleReplay` (new public entry; `Resolve` unchanged).
- `public const int BattleSim.CombatContractVersion = 1` — the downstream COMBAT-identity tag (trace-replay
  §6 addendum), SEPARATE from the package SemVer `<Version>`. A bare monotonic integer (never a SemVer
  string) so it can't be re-conflated with packaging. Started at `1` = the v1.0.0 combat contract; v1.1.0 is
  hash-identical, so it stays `1` (adding the const moved no golden). A consumer reads it for its
  second-process Verify scope check and as a leaderboard bucket-key component
  (`(DefinitionHash, RulesetHash, CombatContractVersion)`), instead of the assembly version — so a
  hash-identical minor bump no longer splits buckets / breaks its pinned golden.
- `BattleReplay(BattleResult Result, ReplayHeader Header, ReplayColumns Columns,
  ImmutableArray<TickFrame> Frames, ImmutableArray<ReplayEvent> Events)` — `Result` is the ONLY authoritative
  / verifiable part; everything else is eyes-only render data.
- `ReplayHeader` (self-describing: `ReplayFormatVersion` = 1, independent of the sim/hash version; `FrameCount
  == 1 + TicksElapsed`; arena/ceiling/structure-count/final-hash).
- `ReplayColumns` (one flat SoA allocation set for all frames: unit columns indexed by a `FrameOffset` prefix
  sum over each tick's present region `[0, highWater)`; static structure layout + per-frame struct hp/alive).
- `TickFrame` (lightweight view into `ReplayColumns`: frame 0 = opening formation, frame `t+1` = settled state
  after sim tick `t`; dead/breached units stay present with `Alive` false).
- `ReplayEvent(int Tick, ReplayEventKind Kind, ReplayActorFlags Flags, int A, int B, float X, float Y,
  long Amount)`; `enum ReplayEventKind { Fired, Hit, Died, Breached, Spawned }`;
  `[Flags] enum ReplayActorFlags { None, AIsStructure, BIsStructure }`.
- internal seam: `interface IBattleRecorder`, `struct NullRecorder` (empty ⇒ inlines away on the `Resolve`
  path), `struct FrameRecorder` (the real recorder; a struct holding List buffers, passed by `ref`).

**Tests added** (+5 `TracedEquivalenceTests` facts + 1 `GoldenHashTests` guard ⇒ **105 total**):
- `Goldens_TracedResult_ByteIdentical_And_StillPinned` — all 3 goldens: traced `Result` byte-equal to
  `Resolve`, AND the traced hash still equals the pinned golden constant (duplicated from GoldenHashTests as a
  tripwire).
- `MeleeCrowdCorpus_TracedResult_ByteIdentical` — the Gate-3 corpus `MakeSetup(1000+i)`, i 0..499.
- `SummonerCorpus_TracedResult_ByteIdentical` — `MakeSummonerSetup(seed)`, seed 0..39 (spawn/recursion path).
- `RangedAoEFuzzCorpus_TracedResult_ByteIdentical` — 250 seeds of a mixed melee/ranged/AoE + armed-tower +
  castle fuzz (so the Fired / projectile-resolve Hit / AoE Hit / tower hooks are actually exercised;
  MakeSetup & MakeSummonerSetup are melee-only).
- `TracedPath_IsReproducible` — two traces of one setup yield identical results.
- `GoldenHashTests.CombatContractVersion_MatchesLedgerHead_AndLedgerReproduces` — the §12-family guard for the
  combat-contract const. An APPEND-ONLY `ContractLedger` (one row per combat-rev, each pinning the golden set
  that rev produced) binds `CombatContractVersion` to the goldens: the guard asserts the const == the head
  row's rev AND the head row's goldens reproduce live. A real combat change moves a live golden ⇒ the only fix
  is appending a new `(rev+1, newGoldens)` row ⇒ the const must bump in lockstep; bumping the const without a
  new row reddens. That is the "bump iff a golden re-pins" rule, mechanically enforced.
- The equivalence assert compares the **full** `BattleResult` field-by-field (hash, outcome, ticks, breach
  count, and every `UnitFate` / `StructureFate` — record `==` is reference-based for the `ImmutableArray`
  fields, so they are walked). Plus eyes-only sanity: `FrameCount == 1 + TicksElapsed`, `Frames.Length ==
  FrameCount`, header hash == result hash, every `Event.Tick ∈ [0, TicksElapsed)`, and **#Breached events ==
  PlayerLifeDamage** (the renderer's free cross-check).

**Determinism & hashes.** All 7 determinism gates + both invariant fuzzes **green, unchanged**. **No golden
re-pin and NO hash-layout change** — the 3 goldens (`e914…d325`, `36a2…ba8a`, `7472…f11e`) are byte-identical
to the Slice-6 values, which is the hard proof that `ResolveCore<NullRecorder>` is codegen/behaviour-identical
to the pre-change loop. The trace is absent from `Resolve` and from every hashed field, so the v1.0.0 ≡ v1.1.0
hash-identity (the leaderboard bucket key `(DefinitionHash, RulesetHash, simVersion)` must not split on a minor
bump) holds. The sim-version / hash-identity tag stays tied to the hash layout + combat, not the package
version.

**Decisions & deviations** (from the approved plan's answered open questions):
- **O1** — kept the only public resolve surface as `Resolve → BattleResult` plus the new `ResolveTraced →
  BattleReplay`; `ResolveWithState` / `SimState` stay internal (not exposed).
- **O2** — shipped BOTH per-tick positional frames AND the event stream in 1.1.0.
- **O3** — `CosmeticDrawsPerTick` is **kept**, NOT dropped. The stale spec §10/Types.cs note ("dropped once
  ResolveTraced owns cosmetic draws") was reconciled: the trace draws from NO PRNG and Gate 4 depends on the
  knob, so it stays. (Types.cs comment left as-is for now; spec §10 note corrected — see below.)
- **O4/O6** — the recorder records sim-derived facts only; positions are f32 **render** values (converted from
  `Fx` only at the recorder boundary). Only `.Result` is authoritative / verified.
- **O5** — no persisted replay format, serializer, or `trace` CLI in 1.1.0; in-process hand-back only.
  `ReplayFormatVersion` = 1 is forward-room, deliberately independent of the sim/hash version.
- §3A generic-struct recorder used (the approved structuring); §3B nullable fallback not needed.
- **§6 addendum — combat-contract version.** Exposed `BattleSim.CombatContractVersion` (public `const int`,
  value `1`) so a downstream consumer tags combat identity by the COMBAT/hash contract, not the package
  assembly version. Host chosen: the `BattleSim` static class (the obvious discovery point next to `Resolve`);
  no dedicated type — the existing surface didn't warrant one. Type is a bare monotonic `int` (not SemVer, not
  a string) per the "can't be re-conflated with packaging" requirement. Hash-neutral: it is a compile-time
  constant, read by nobody in the sim path, so no golden moved. Bump discipline wired into the §12 gate family
  via the append-only `ContractLedger` guard (above).

**Gotchas.**
- The **JIT-SHAPE GUARD** applies inside every hook: no inline arithmetic as a ctor/method arg in the hot loop
  (e.g. flag bytes and `frame*StructureCount + s` indices are hoisted). `NullRecorder` must stay an **empty**
  struct so its hooks inline to nothing — adding a field would regress the per-tick zero-alloc gate on the
  `Resolve` path.
- Frame cadence: `rec.Frame` is called once before the loop (opening) and once at the END of each tick body
  (line ~633, before the end-check), so a terminal tick is still captured ⇒ `FrameCount == 1 + TicksElapsed`
  exactly, in both the early-break and full-length cases.
- `FrameRecorder` is a `struct` holding reference buffers, passed by `ref` through `ResolveCore` so its frame
  counter persists across hook calls — do not copy it by value mid-loop.

**For the next slice / follow-ups (deferred, not built here).**
- A **persisted** replay format + (de)serializer + a `trace setup.json replay.bin` CLI, with its own
  on-disk-format version — only if a renderer/tool needs replays across processes (O5).
- Client-side cosmetic flourish (extra non-sim draws for a renderer) is deferred and must live in the
  client, never in `ResolveCore` (O4).
- The delta/keyframe or f32-quantized frame fallbacks in plan §4 are unneeded at current scale (worst case
  ~3–8 MiB); revisit only if a very long × ceiling-full battle makes the columnar frames heavy.
- Tidy-up: the `CosmeticDrawsPerTick` comment in `Types.cs` still says it "is dropped once ResolveTraced owns
  cosmetic draws" — now known false (O3). Left untouched to avoid a type-file churn this release; correct it
  when that file is next edited.

**Verified by.** `dotnet build -c Release` → clean, **0 warnings / 0 errors**. `dotnet test -c Release
--no-build` → **105 passed, 0 failed, 0 skipped**, ~9 s (the 99 prior tests incl. all 7 determinism gates +
the 3 unchanged goldens, plus the 5 new TracedEquivalence facts + the combat-contract-version guard). Local,
2026-12-27, ARM64 macOS / .NET 10.
**Not committed** — left in the working tree for review.
