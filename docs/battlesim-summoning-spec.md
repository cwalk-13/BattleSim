# BattleSim — summoning spec (addendum to `battlesim-spec.md`)

Status: **SHIPPED in Slice 6.** Resolved the main spec's §14 "mid-battle spawning" scope decision — decided
IN for v1. This is an addendum to the main BattleSim spec; it inherits all of its locked decisions,
determinism rules, and types, and specified the one subsystem §14 left open. Implemented on top of Slices 3
(structures) and 5 (unit ceiling + battle-length guards); see the Slice 6 build-log entry for what landed and
the one documented refinement (the hash covers the present region `[0, highWater)`, not all `UnitCeiling`
slots — see §8 below).

## Why this is easy here (and the engine boundary)

The project's `runtime-entity-creation-approaches.md` doc is about the **TabletopEngine**, which forbids
runtime entity create/destroy and therefore needs a "limbo pre-allocation" workaround. **BattleSim is a
different system with the opposite constraint:** it is a mutable struct-of-arrays sim that can create and
destroy freely; its only constraint is determinism. So BattleSim does **not** need the engine's workaround to
summon.

What it *does* adopt — not because it's forced to, but because it's the right determinism-and-performance
discipline — is the same *shape*: pre-allocate a bounded pool and activate slots, rather than allocate in the
hot loop. The engine's Approach-B requirement ("new entity IDs must flow deterministically, never a global
counter, or replays stop being byte-identical") **is** BattleSim's summoning requirement, and the
pre-allocated-pool mechanism below satisfies it for free.

**Boundary (hold firmly):** battle summoning lives entirely inside BattleSim. Nothing about it routes through
the engine. The engine's runtime-creation problem is a *separate*, meta-side concern (see §10 below) and does
not touch battle summons.

## 1. Scope

- **Battle-time summoning only.** Units or structures that produce new combatant units *during* a fight
  (necromancer → skeletons, barracks → soldiers, a boss that spawns adds). Everything exists and dies within
  one battle; because HP resets each battle (main spec decision), nothing a summon does carries across battles.
- Out of scope: meta-side unit generation (shop/fusions) — that's the engine's concern (§10), not this.

## 2. Sources of summons

- **Summoner units** — a unit whose stats include a `SpawnSpec`.
- **Producer structures** — a `StructureSpec` with an optional `SpawnSpec` (alongside its existing optional
  `Weapon`). A structure can be inert, armed, a producer, or armed+producer.

## 3. Data model

A `SpawnSpec` describes what a summoner produces. For v1 it **embeds the fully-resolved `UnitStats` of the
spawned unit** (self-contained; the meta resolves archetype+level+synergies into those stats before building
`BattleSetup`, exactly as for starting units). (If many summoners spawn the same thing and duplication becomes
a problem, a later optimization is a `BattleSetup`-level table of spawnable archetypes referenced by id — not
needed for v1.)

```csharp
public sealed record SpawnSpec(
    UnitStats Spawned,       // fully-resolved stats of the produced unit (synergies already applied by the meta)
    int   FirstSpawnTick,    // tick of the first spawn (lets producers warm up)
    int   IntervalTicks,     // ticks between spawns (cadence)
    int   CountPerSpawn,     // units produced each spawn event
    int   MaxTotal,          // per-summoner lifetime cap (hard bound; 0 = none, but prefer an explicit cap)
    Vec2  SpawnOffset);      // spawned unit's position = summoner.pos + offset (deterministic; no RNG)

// attach to summoner units and producer structures:
//   UnitStats     += SpawnSpec? Spawn   (null = not a summoner)
//   StructureSpec += SpawnSpec? Spawn   (null = not a producer)
```

**Per-summoner runtime state — MUST be in the hashed SoA.** Each summoner carries mutable state that drives
future spawns, so it is part of the simulation state and **must be hashed** (or replay/determinism breaks):

- `spawnCooldown : int` — ticks until the next spawn (init from `FirstSpawnTick`; reset to `IntervalTicks`
  after a spawn).
- `spawnedSoFar : int` — count produced, for the `MaxTotal` cap.

Keep these in the unit/structure SoA next to `hp`/`cooldown`, and include them in the canonical hash in fixed
field order (a hash-layout change → a deliberate golden re-pin, justified in the PR).

## 4. The reserve-pool mechanism

- The unit SoA is already pre-allocated to `UnitCeiling` (main spec §5). Initial units occupy slots
  `0 .. n-1` and are `alive`. Slots `n .. UnitCeiling-1` are the **reserve**: `alive = false`, fields in a
  canonical zeroed state.
- A spawn **activates the lowest-index free reserve slot**: write the spawned unit's `pos` (summoner.pos +
  `SpawnOffset`, clamped to arena/out of structures), `team` (= summoner's team), stats (= `SpawnSpec.Spawned`,
  including its own `Spawn` if it is itself a summoner), set `alive = true`, init its `cooldown`/`spawnCooldown`.
- Slots are claimed in **ascending index order**, with no RNG, so two identical runs activate the same slots
  for the same spawns on the same ticks. This is the deterministic ID allocation the determinism contract
  requires — satisfied structurally by the pool.

## 5. Tick-loop integration

Add a **spawn phase** to the ordered tick loop (main spec §4). Place it **after death resolution and before
the end-check**, so a summoner that dies this tick does not spawn, and freshly-spawned units are counted by the
end-check:

```
retarget → move → attack → projectile-resolve → death → SPAWN → end-check
```

Spawn phase, deterministic by construction:

1. Iterate summoners (units then structures) by **ascending `SlotIndex`**.
2. For each **living** summoner, decrement `spawnCooldown`; when `≤ 0` and `spawnedSoFar < MaxTotal`, produce
   `min(CountPerSpawn, MaxTotal - spawnedSoFar)` units by activating reserve slots (ascending), bump
   `spawnedSoFar`, reset `spawnCooldown = IntervalTicks`.
3. A newly-activated unit does **not** act on the tick it was created (it starts acting next tick) — this keeps
   phase ordering clean and avoids a spawn acting before it exists in the phase sequence.

## 6. Exclude-reserve rules (the one real correctness rule)

Mirrors the engine doc's "scoring must exclude limbo." A **not-yet-alive reserve slot is not part of the
battle**:

- **Targeting** must never pick a reserve slot (only `alive` units/structures are targetable).
- **Combat** (melee/projectile/AoE) never damages a reserve slot.
- **Outcome** (the wave-defense `Cleared` / `Breached` end-check, surviving-count, `PlayerLifeDamage`) counts
  only `alive` units — a reserve slot is neither a living attacker that keeps the battle going, nor a breacher,
  nor a casualty. (The main spec's outcome model was reconciled to asymmetric wave-defense in v1.4; this
  addendum predates that and said "win/lose/draw" — the invariant is unchanged either way.)

This is exactly the bug class the fuzz catches; make it an explicit invariant.

## 7. Ceiling, caps & termination

- **Hard ceiling.** If the reserve is exhausted (would exceed `UnitCeiling`), the spawn is **dropped silently
  and deterministically** — no reallocation, no crash. `MaxTotal` is the per-summoner bound; `UnitCeiling` is
  the global backstop.
- **Termination.** Summoning must not let a battle run forever. The per-summoner `MaxTotal` + the global
  `UnitCeiling` + the main spec's battle-length guards (soft cap → sudden-death ramp → hard cap) together bound
  it. Recursive summoners (a spawned unit that itself summons) are permitted but bounded by the same ceiling/
  caps; the termination fuzz (§11) must exercise this.

## 8. Determinism & the hash

- **Hash covers the present region `[0, highWater)`** — the slots ever activated this battle (initial units
  plus everything spawned), by ascending `SlotIndex`. **Refined from the original "fixed-size over all
  `UnitCeiling` slots":** hashing the whole reserve would make every battle's digest depend on the
  `UnitCeiling` constant (padding bytes for slots that never come alive), so a non-summoner battle's hash would
  shift whenever the ceiling changed. Hashing the present region keeps the hash a function of *what actually
  happened*: `highWater` is itself a deterministic function of the setup (ascending lowest-free activation +
  integer cadence), so same setup ⇒ same `highWater` ⇒ same hash. Reserve slots not yet activated contribute
  nothing (consistent with the exclude-reserve invariant, §6). A spawn still just "flips a slot alive" within
  that region.
- Per-summoner `spawnCooldown` / `spawnedSoFar` are hashed (see §3), appended after every unit's and
  structure's existing block — this moved all prior goldens by a pure layout change (they read 0 for
  non-summoners); re-pinned in Slice 6.
- Slot activation order is deterministic (ascending free index); spawn timing is integer-cadence (no RNG). If a
  ruleset ever wants randomized spawn timing/variance, it must draw from the **sim** stream (never cosmetic),
  per the main spec.
- With fixed-point `Fx` (already in), the `SpawnOffset` arithmetic and clamp are integer and reproducible.

## 9. Edge cases

- **Summoner death:** a dead summoner stops producing (it is not `alive`, so the spawn phase skips it). Units it
  already spawned persist and fight on.
- **Recursive summoners:** allowed; bounded by `MaxTotal` + `UnitCeiling` (§7).
- **Reset each battle:** summoned units and all per-summoner spawn counters exist only within a battle; nothing
  persists to the next round (main spec HP-reset decision).
- **Producer structures** are static (they don't move); their spawns appear at `structure.pos + SpawnOffset`.

## 10. Meta-side note (separate concern)

The *meta* authors a summoner purely as **data** — a unit/structure archetype carrying a `SpawnSpec`, resolved
to final stats before `BattleSetup` is built. The engine never creates the spawned units; BattleSim does, so
**the engine's no-runtime-creation rule never bites battle summons.** The engine's limbo pattern
(`runtime-entity-creation-approaches.md`, Approach A) is only relevant if the *meta game itself* needs to
generate entities (shop-generated units, fusions) — a distinct problem, handled there, and consistent with the
finite/curated-pool decision. It is out of scope for BattleSim.

## 11. Tests

- **Summoner scenario (exact):** a summoner with a known `SpawnSpec` produces units at the **exact** expected
  ticks, at the **exact** expected (ascending) `SlotIndex`es, with the right stats and team. Assert the spawned
  units then act (deal damage) from the following tick.
- **Producer structure scenario:** a producer building spawns on cadence; a destroyed producer stops spawning;
  already-spawned units persist.
- **Exclude-reserve:** assert reserve slots are never targeted, never damaged (including by AoE whose radius
  covers their zeroed position), and never counted in the outcome.
- **Ceiling with spawns:** a summoner that would exceed `UnitCeiling` has spawns dropped deterministically;
  hash stable, no crash.
- **Determinism (Gate 6 with spawning):** N independent builds of a summoner setup, resolved single-threaded
  with enough iterations to tier up, all produce **one** hash. (Keep Gate 6 single-threaded per the codegen
  finding.)
- **Termination fuzz:** random setups including summoners and recursive summoners never fail to terminate
  within the hard cap, never NaN, never crash.
- **Golden re-pin:** the hash layout gains per-summoner fields → re-pin goldens, justified in the PR.

## 12. One codegen caution (from the Slice-2/JIT finding)

The spawn phase constructs records (spawned `UnitSpec`-equivalents, any projectile from a spawned ranged unit)
in a hot tiered loop — the exact shape that miscompiled. **Hoist constructor args to locals** in the spawn
path, and keep off the inline-arithmetic-as-ctor-arg shape. The single-threaded Gate 6 is the regression guard.

---

*Addendum to `battlesim-spec.md`; resolves its §14 mid-battle-spawning decision (IN). Battle summoning is
engine-free; the engine's `runtime-entity-creation-approaches.md` applies only to meta-side generation.*
