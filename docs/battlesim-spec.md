# BattleSim — specification (v1.5)

Status: **build-ready spec**, written to the locked decisions. Slices 0–6 built; the combat model is
**asymmetric wave-defense** (v1.4 reconciled §11 and the §B.1 fidelity flag — see §11), and **mid-battle
summoning shipped in Slice 6** (v1.5; §4 step 7, §5, `docs/battlesim-summoning-spec.md`).

**Target: replicate 9 Kings** — a large-crowd 2-D autobattler where rosters deployed from a card/building
meta fight automatically (200+ units in late play), with static structures (towers / castle) on the field.

This is the contract BattleSim is built against. It is intentionally **self-contained**: BattleSim's only
external dependency is a verbatim copy of the engine's `Pcg32` RNG (~60 lines). Everything else — the meta
engine, the roster→battle seam, rendering — lives behind the `BattleSetup` input contract and is out of
scope here. A fresh repo can build BattleSim v1 from this doc plus that one copied file.

> **Background (not required to build BattleSim):** the architecture rationale (why a bespoke sim beside the
> frozen TabletopEngine, "candidate D") and the two de-risking spikes (both passed) were captured in separate
> analysis docs in the originating project. Carry them over if you want the "why"; this spec carries the
> conclusions.

## Locked decisions this spec is written to

1. **Pure autobattler, no in-battle input.** `Resolve` is a pure function of `BattleSetup` (which carries the
   seed). No input timeline; the run record stays simple.
2. **2-D large-crowd combat** à la 9 Kings; 200+ units late game; static structures present.
3. **Movement is a pluggable strategy** chosen in `BattleParams`. v1 builds/proves **Free2D** (advance-to-range
   + capped separation). A 1-D / sidescroll and a lane model are **designed-for drop-ins** (1-D = constrained
   2-D, same core) but **not built** now — and no 2-D-only assumption may block them.
4. **Structures** (towers / Capital) are first-class in `BattleSetup`, not only mobile units. The defender's
   **Capital** (its `IsCastle` structure) is an **indestructible** breach objective, not a destructible
   castle — see §11.
5. **Determinism:** sim math is **fixed-point `Fx`** (v2 landed — `long` raw at scale 2^16); **in-process,
   same-machine** reproducible; a cross-machine reproducibility gate is deferred. Two PRNG streams;
   `battleSeed` derived from the run seed.
6. **Re-entry:** mechanism A (one continuous engine game), scalar `chooseNumber` receiver.
7. **HP resets each battle; shop pool finite / curated; game in a separate repo** consuming the frozen engine
   as a submodule; `Pcg32` copied. **Engine stays frozen.**

---

## 1. Purpose & scope

BattleSim turns a fully-specified roster + seed into a battle outcome and a reproducible final-state hash.

**It IS:** a pure, headless, deterministic C# library. One entry point, `Resolve(BattleSetup) → BattleResult`.
Flat-array simulation, fixed timestep, its own two PRNG streams, its own canonical state hash. Its only
external dependency is the copied `Pcg32`.

**It is NOT:** it has **no reference to TabletopEngine**, no rendering, no wall-clock, no threads, and **no
in-battle player input** of any kind. It does not read or write the meta `GameState`. It does not know what a
"round", a "shop", or "gold" is. It does not decide how a roster is built, and it does not own balance data —
it only consumes a `BattleSetup` whose unit stats are already resolved.

The sim **is** the playback: the same `Resolve` run headless at full speed is the authoritative result; a view
may later re-run it paced to real time to animate it (`ResolveTraced`, §10). What the player watches is what
was computed — the only honest basis for verifiable leaderboards.

## 2. Boundary & data flow

```
meta GameEngine (frozen)         orchestrator / seam (separate spec)              BattleSim (this spec)
  owns roster, economy,   ──►    reads roster from meta GameState,         ──►    Resolve(BattleSetup)
  structures, upgrades,          resolves synergies into final stats,             = BattleResult
  synergies                      builds BattleSetup, derives battleSeed
       ▲                                                                                  │
       └───────────── scalar chooseNumber receiver ◄── PlayerLifeDamage ──────────────────┘
```

- **Input contract:** `BattleSetup` (§10). How the meta *produces* it — roster extraction, archetype→stats
  resolution, **synergy buffs folded into each unit's final `UnitStats`**, `battleSeed` derivation, the
  re-entry receiver — is the **seam / meta spec**, deliberately out of scope here. BattleSim treats
  `BattleSetup` as given, its unit stats as final (synergies already applied), and `BattleSetup.Seed` as
  already the derived battle seed. **BattleSim is synergy-agnostic** — no trait/synergy logic lives in the sim.
- **Output contract:** `BattleResult` (§10) — outcome, per-unit / structure fates, a scalar `PlayerLifeDamage`
  for the meta's `chooseNumber` receiver, and the `FinalStateHash`.
- **What it explicitly does not do:** no persistence, no networking, no file / clock / thread access, no RNG
  shared with the meta, no mutation of its inputs.

> **Seam/meta spec owes two things this contract depends on** (flagged so they aren't forgotten): where the
> battle stats / ruleset data live and **how `RulesetHash` is computed** (it scopes leaderboards and is as
> load-bearing as the sim version), and the exact roster→`BattleSetup` extraction + re-entry receiver.

## 3. Determinism contract

The guarantee: **same `BattleSetup` ⇒ byte-identical `FinalStateHash`, in-process, on the same machine and
build, across any number of runs.** This is the proven property (spike: 2000 runs → 1 hash) and it is all v1
needs — each client re-simulates its own battles.

**What is NOT guaranteed (yet):** bit-identical results across *different* machines. The fixed-point `Fx` v2
(now landed — see below) removes the `double`-specific cross-machine hazards (auto-vectorized reductions,
ARM-vs-x64 FMA contraction), so integer math makes cross-machine identity *plausible* — but it is **not yet
verified or gated** (no cross-machine reproducibility test exists). So **shared replays** ("watch another
player's run" fetched from someone else) are still not a v1 promise; treat cross-machine identity as unproven
until a gate covers it (§14).

- **PRNG — pinned type.** `Pcg32` = PCG XSH-RR 64/32, **copied verbatim** from the engine's
  `src/TabletopEngine.Core/Rng.cs` (pure `(RngState) → (RngState, uint)`; `RngState` is 16 bytes). No
  `System.Random` anywhere (its seeded algorithm isn't stable across .NET versions).
- **Two streams.** `sim` (stream id 1) drives all gameplay randomness (damage variance / crit / any random
  tiebreak — movement has **none**). `cosmetic` (stream id 2) drives view-only jitter / particles and **never
  writes simulated state or the hash**. Both seeded from `BattleSetup.Seed`. Proven separate in the spike.
- **battleSeed derivation (applied by the orchestrator, pinned here):**
  `BattleSetup.Seed = U64(SHA256(runSeed ‖ round ‖ battleIndex))`, serialized **little-endian** (see below).
  This keeps the battle's RNG independent of the meta engine's PCG stream, so battles never perturb the meta's
  byte-identical replays. `Resolve` then seeds its two streams from `BattleSetup.Seed`; it does **not** itself
  know "round".
- **Canonical state hash.** SHA-256 over a fixed field order: for each unit in **ascending `SlotIndex`** —
  `x.Bits, y.Bits, hp, cooldown, targetSlot, alive`; then each structure in ascending `SlotIndex` —
  `hp, alive`; then `sim.State, sim.Stream, tick`. Fixed layout, no map iteration.
- **Endianness is explicit.** All byte serialization in the hash **and** in `battleSeed` derivation uses
  explicit little-endian (`BinaryPrimitives.Write*LittleEndian`), never `BitConverter` (which is machine-endian).
  This removes endianness as a hidden variable now, while the hash layout is first being pinned — changing it
  later would re-pin every golden hash.
- **Fixed-point `Fx` (v2 — landed).** All sim arithmetic goes through `Fx` / `Vec2`; all hashing through the
  one `Hash`. `Fx` is now backed by a `long` raw at scale `2^16` with integer ops and an integer `sqrt`
  (bit-by-bit `isqrt` over `Int128`); `double` appears only at the authoring boundary (`Fx.FromDouble`),
  never inside `Resolve`. The swap reimplemented **only** `Fx`'s internals and the hashed byte *values*
  (`Fx.Bits` is now the raw `long`); `Resolve` / movement / targeting / combat are the same logic, so the
  position-dependent goldens were re-pinned once (representation change, not behavior change — see
  `docs/build-log.md` "Fx v2"). This closes the whole class of FP nondeterminism (GC-safepoint drift, FMA
  contraction, ARM-vs-x64 codegen) as a *possible* in-process failure mode.
- **Hashing hygiene (fixed-point).** Fixed point has no signed zero and no `NaN` / `Inf`, so `Fx.Bits` hashes
  the raw `long` directly — the v1 signed-zero canonicalization (`DoubleToInt64Bits`) is gone. The
  divide-by-zero guards in `StepToward` / `AdvanceToRange` remain (now a raw-epsilon check, `l.Raw <= 0`), and
  the fuzz still asserts positions stay finite — a cheap invariant to keep even though integer state cannot go
  `NaN`.
- **Iteration order.** Every per-entity loop iterates by ascending `SlotIndex`. Spatial-grid queries sort
  candidates by `SlotIndex` before use. No `Dictionary` / `HashSet` in simulated state or any gameplay decision.
- **Same-tick simultaneity (mutual kills).** Damage within a tick accumulates into a per-target `pendingDamage`
  against an **HP snapshot taken at tick start**; deaths resolve in the death phase *after* all attacks /
  projectiles for the tick. So two units that each land a lethal blow in the same tick **both die** —
  order-independent and deterministic.
- **Toolchain hazard (authoring rule).** A .NET 10 ARM64 optimizing-JIT defect miscompiles an inline
  arithmetic expression passed *directly* as a constructor/method argument in a hot (tiered) loop — it
  silently stored `Team = -1` for an inline `i % 2`, breaking determinism until bisected. **Rule:** in hot
  loops, hoist arithmetic into a named local before passing it to a constructor or method. Enforced by the
  single-threaded `Gate6` regression; minimal repro + full bisection in
  `repro/dotnet10-jit-ctor-arg-corruption/` and `docs/build-log.md` ("Fx v2"). Future meta / seam code must
  follow the same rule.

## 4. Simulation loop

Fixed-dt `Step()`; the sim is unaware of frame rate. `dt = 1 / TickHz` (**default 20 Hz**). The view (later)
runs an accumulator and interpolates between ticks; headless `Resolve` just calls `Step()` `MaxTicks` times or
until an end condition. **Ordered operations within one tick:**

1. **Retarget** (only every `RetargetEveryTicks`, default 5, or immediately when the current target died / left
   leash) — §7.
2. **Move** toward the current target to within range; apply the movement strategy's separation nudge; clamp to
   arena and out of structure footprints — §6. Movement is deterministic (no RNG).
3. **Attack** — for each living unit whose target is in range and whose cooldown is ready: melee applies
   `pendingDamage` now; ranged spawns a projectile; reset cooldown.
4. **Projectile resolve** — advance in-flight projectiles; on arrival tick, apply `pendingDamage` (point or AoE)
   per the projectile rules in §8.
5. **Death resolution** — apply all `pendingDamage` to the tick-start HP snapshot; mark `hp ≤ 0` dead; dead
   units leave targeting and free their space next tick. (An indestructible structure — the Capital, or any
   `Indestructible` structure — takes no damage and is never marked dead.)
6. **Breach** — each living **attacker** (the wave, team B) within the defender's Capital `Radius` is removed
   (disposition `Breached`) and costs one life (`PlayerLifeDamage += 1`) — §11. Runs *after* death, so an
   attacker killed this tick does not also breach.
7. **Spawn** — each living summoner (units first, then structures, by ascending `SlotIndex`) whose spawn timer
   is due appends new units into pre-allocated reserve slots, lowest free `SlotIndex` first — §5, and
   `docs/battlesim-summoning-spec.md`. Runs *after* death (a summoner killed this tick does not spawn) and a
   unit spawned this tick does not act until next tick. Capped by per-summoner `MaxTotal` and `UnitCeiling`;
   excess spawns are dropped silently. No-op when nothing summons.
8. **End check** — the wave is cleared / the battle times out (§11); at `SuddenDeathTick`, begin the ramp.

## 5. Data model

Units as **flat parallel arrays (SoA)**, not objects — the performance pattern from day one. Per unit:
`pos: Vec2`, `hp: long`, `cooldown: int`, `targetSlot: int`, `team: int`, `alive: bool`, plus immutable
per-unit stats resolved from the archetype (`maxHp, atk, range, speed, attackKind, cooldownTicks,
projectileSpeed, splashRadius`). **HP and damage are `long`** (roguelike multipliers explode past `int`).

Static **structures** are a second SoA (`pos, hp, radius, team, isCastle, indestructible, alive`, optional
weapon stats) — they occupy space, can be targeted (unless invulnerable), and (if armed) attack. An
**invulnerable** structure (`isCastle` — the defender's Capital — or the explicit `Indestructible` flag) takes
no damage and is never a valid target. `Fx` / `Vec2` are the only numeric types the sim touches
(§3 seam) — now **fixed-point** (`Fx` = a `long` raw at scale `2^16`, integer ops + integer `sqrt`; doubles
only at the authoring boundary).

**Spawn headroom.** The unit SoA is **pre-allocated to `UnitCeiling`** so that mid-battle spawning (§4 step 7;
**shipped in Slice 6**) is a non-breaking append, not a reallocation — spawned units take the next free
`SlotIndex` in deterministic ascending order. A summoner is declared by a `SpawnSpec? Spawn` on `UnitStats`
or `StructureSpec`; reserve slots are canonical-zeroed and `alive = false`, so they are never targeted,
damaged or counted until activated. The authority for the mechanism is `docs/battlesim-summoning-spec.md`.

## 6. Movement model — pluggable

`BattleParams.Movement` selects an `IMovementStrategy` with a stable, model-agnostic shape. The signature
below is what **Slice 4 realized**; it deviates from the v1.1 sketch (`DesiredStep(i, pos, team, targetSlot,
stepDist, arena)`) because that sketch omitted inputs the real `Free2D` needs — the unit's `range` and the
`alive` / structure-footprint views — and because the caller (not the strategy) owns target *resolution*
(the unit/structure handle decode and `range` + `radius` stop geometry), handing the strategy a resolved
target point and stop distance. The strategy returns the unit's next *position* (already clamped):

```csharp
interface IMovementStrategy {
    // Caller resolves the target point + stop distance; the strategy decides HOW to move (deterministic).
    Vec2 NextPosition(int i, Vec2 current, Vec2 target, bool hasTarget, Fx speed, Fx stopAt, in MoveContext ctx);
    // MoveContext = read-only spans (Pos / Team / Alive + structure Pos/Radius/Alive) + ArenaBounds.
}
```

- **v1 = `Free2D` (built, Slice 4):** steer straight toward the target; stop at `stopAt` (`range` for a unit
  target, `range + radius` for a structure); add a **capped separation nudge** pushing *apart* from nearby
  same-team units (so sprites don't fully stack); clamp to arena, then out of structure footprints (applied
  last). No boids, no pathfinding, no physics engine, **no RNG** — once combat lands the sim stream feeds
  damage variance (§8), never movement.
- **Designed-for drop-ins (compiled-in stubs, Slice 4):** `Lane` (x pinned to a column; advance in y) and
  `Side1D` (movement on one axis) implement the same interface with constrained output — **1-D = constrained
  2-D, same core.** Nothing in the loop, targeting, or combat assumes 2-D freedom beyond what the strategy
  returns; a test swaps in Lane/Side1D and sees one axis pinned while targeting/combat run unchanged.

## 7. Targeting

- **Nearest enemy, sticky.** Keep the current target until it dies or leaves a leash radius; only then pick the
  nearest living enemy (units and **attackable** structures). **Invulnerable** structures (the defender's
  Capital, or any `Indestructible` structure) are **never valid targets** — they are skipped in the
  nearest-enemy scan, so no unit ever wastes attacks on one.
- **Attack target vs movement objective (asymmetric, §11).** The *attack* target is nearest-enemy-sticky for
  everyone. The *movement* objective differs by role: a **defender** (team A) advances to range of its attack
  target (nearest-enemy pursuit); an **attacker** (team B, the wave) steers toward the defender's **Capital**
  as its movement objective (`stopAt = 0`, so it presses into the Capital footprint and breaches at the
  `Radius`), while still attacking any enemy that comes into range along the way. With **no Capital present**,
  attackers fall back to the defender's nearest-enemy pursuit (so Capital-free setups — fuzz, gates — stay
  byte-identical to the symmetric-era movement).
- **Re-evaluation cadence:** every `RetargetEveryTicks` (default 5), not every tick — avoids flip-flop churn
  and saves CPU. A target that dies / leaves leash is re-picked immediately, not on cadence.
- **Deterministic tiebreak by ascending `SlotIndex`** (never by RNG, never by iteration order of a hash set).
- Nearest is by squared distance (`Vec2.LenSq`, no `sqrt`).

## 8. Combat

- **HP / damage:** `long`. Damage = attacker `atk` (± sim-stream variance / crit if the ruleset defines it —
  realized in Slice 4 as `BattleParams.DamageVariancePct`, **default 0 = off ⇒ flat damage and no sim draw**;
  when `> 0`, each fired attack scales by a factor in `[100 − pct, 100 + pct] / 100` from one sim draw, in
  ascending-`SlotIndex` attack order), applied as `pendingDamage` per §3 / §4.
- **Attack cooldowns:** integer tick counters per unit (`cooldownTicks` from stats); an attack fires when
  `≤ 0`, then resets.
- **Projectiles:** **homing / guaranteed-hit.** At fire time compute arrival tick =
  `ceil(distance / projectileSpeed / dt)`; apply damage on that tick. **No per-tick collision detection.**
  In-flight projectiles are a small SoA (origin, target slot, damage, arrivalTick).
- **Projectile orphaning (defined rules — determinism and feel):**
  - If the **target dies before arrival**, the projectile **fizzles** (damage lost). Simplest and the common
    autobattler choice; avoids retarget ambiguity. (If you later want seeking, that's a ruleset option, not a
    default.)
  - A **dead attacker's in-flight projectile still lands** — once fired, a projectile is independent of its
    source. This is intentional; don't cancel it on shooter death.
- **AoE / splash:** on arrival, a radius query via the spatial grid (§9) applies damage to all enemies within
  `splashRadius`, iterated by `SlotIndex`.
- **Death:** resolved in the tick's death phase (§3 simultaneity). Dead units leave targeting and free their
  space next tick. The defender's **Capital** is indestructible — it is never destroyed; the battle ends on
  wave-clear / breach / timeout, not on structure destruction (§11).

## 9. Scale & performance

- **Unit ceiling 200** (`BattleParams.UnitCeiling`), hard cap; beyond it the orchestrator merges / omits (the
  meta's concern, but the sim enforces the ceiling defensively, spawns included). **Realized (Slice 5):** when
  `Units.Length > UnitCeiling` the sim keeps exactly the `UnitCeiling` **lowest `SlotIndex`** units and omits
  the rest (deterministic; the omitted units get no `UnitFate`). The SoA is sized to the effective count;
  pre-allocating to the ceiling for spawn headroom (§5) is a Slice-6 concern.
- **Spatial hash grid** (uniform, cell ≈ max attack / leash range) for separation and AoE queries **above
  ~100 units**; naive O(n²) is fine below and is the correctness reference the grid is tested against (§12).
  **Realized (Slice 5):** a reusable dense-CSR grid (`SpatialGrid.cs`), allocated once per resolve and rebuilt
  each tick from reused buffers (zero per-tick allocation). Cell size is arena-derived and capped so the grid
  is at most 128×128 cells (cell ≥ 1.0). `Query` returns an ascending-`SlotIndex`-sorted candidate **superset**
  which the caller filters with the exact same predicate as the naive path; because both the separation nudge
  (integer-additive) and the AoE splash (one additive write per distinct target, killer chosen first-writer)
  are **order-independent**, the grid is **byte-identical** to O(n² ) (the §12 equivalence gate pins this).
  **Nearest-enemy targeting stays O(n²)** in both modes (it already runs only every `RetargetEveryTicks`);
  gridding it is a later optimization. Mode is auto-selected by unit count (`GridMode.Auto`); `ForceNaive` /
  `ForceGrid` exist for the equivalence test.
- **Battle-length guards:** soft cap **~30 s (600 ticks @ 20 Hz)** → **sudden-death ramp** → **hard cap**
  `MaxTicks` (default 1200 = 60 s) forcing a decision. Bounds worst-case headless re-sim time for leaderboard
  verification. **Realized (Slice 5):** at `tick ≥ SuddenDeathTick` every living **mobile unit, both sides**
  (never the Capital / towers — consistent with §11) takes an escalating fraction of its own `MaxHp` as
  environmental damage — **2 %/tick accumulating** (`over·200` basis points, i.e. 2 % at the first ramp tick,
  4 % at the second, …), capped at 100 %/tick and floored at 1 HP — applied via `pendingDamage` *before* the
  death phase, so it obeys same-tick simultaneity and credits no killer. This guarantees termination well
  before the hard cap. Set `SuddenDeathTick` past `MaxTicks` to disable it.

## 10. Public API & types

```csharp
// ---- determinism substrate (copied from engine Rng.cs; NOT referenced) ----
public readonly record struct RngState(ulong State, ulong Stream);
public static class Pcg32 { /* Seed / Next / NextBelow — verbatim copy */ }

// ---- math seam (v1 = double; v2 = long fixed-point; sim code untouched by the swap) ----
public readonly struct Fx   { /* +,-,*,/, <,>, Min/Max/Clamp/Sqrt, Bits (signed-zero-canonicalized) */ }
public readonly struct Vec2 { /* +,-,*Fx, LenSq, StepToward, Clamp */ }

// ---- input contract ----
public enum MovementModel { Free2D, Lane, Side1D }   // v1 implements Free2D
public enum TargetingRule { NearestSticky }          // v1
public enum AttackKind    { Melee, Projectile }

public sealed record UnitStats(                       // resolved from archetype+level+synergies by the seam
    long MaxHp, long Atk, int CooldownTicks, Fx Range, Fx Speed,
    AttackKind Attack, Fx ProjectileSpeed, Fx SplashRadius);

public sealed record UnitSpec(
    int SlotIndex, int Team, Vec2 Pos, string Archetype, int Level, UnitStats Stats);

public sealed record StructureSpec(                   // towers/Capital: static, occupy space, have HP
    int SlotIndex, int Team, Vec2 Pos, Fx Radius, long MaxHp, bool IsCastle,
    UnitStats? Weapon,                                // null = inert wall; producer/summoner behavior deferred (§14)
    bool Indestructible = false);                     // IsCastle (the Capital) is always invulnerable; this flag forces it for any structure (§5/§11)

public sealed record BattleParams(
    int TickHz, int MaxTicks, int SuddenDeathTick,
    Fx ArenaW, Fx ArenaH, int UnitCeiling,
    MovementModel Movement, TargetingRule Targeting, int RetargetEveryTicks,
    int DamageVariancePct = 0);                       // 0 = off ⇒ flat damage, zero sim draws (§8, Slice 4)

public sealed record BattleSetup(                     // Seed is ALREADY the derived battleSeed
    ulong Seed, string RulesetHash,                   // RulesetHash scopes leaderboards (stats + sim version)
    ImmutableArray<UnitSpec> Units,
    ImmutableArray<StructureSpec> Structures,
    BattleParams Params);

// ---- output contract ----
public enum BattleOutcome { Cleared, Breached }       // §11 wave-defense: no symmetric win, no draw
public enum UnitDisposition { Survived, Killed, Breached }
public sealed record UnitFate(int SlotIndex, UnitDisposition Disposition, long RemainingHp, int Kills) {
    public bool Survived => Disposition == UnitDisposition.Survived;   // convenience: alive at end
}
public sealed record StructureFate(int SlotIndex, bool Survived, long RemainingHp);
public sealed record BattleResult(
    BattleOutcome Outcome, int TicksElapsed,
    ImmutableArray<UnitFate> UnitFates,
    ImmutableArray<StructureFate> StructureFates,
    int PlayerLifeDamage,                             // = breachCount: attackers that reached the Capital (§11); re-enters the meta (chooseNumber)
    string FinalStateHash);

// ---- the sim ----
public static class BattleSim {
    public const int CombatContractVersion = 1;                    // COMBAT/hash-contract tag — NOT the package SemVer;
                                                                   // bumps iff a golden re-pins (§12). A consumer reads it
                                                                   // for its Verify scope check + leaderboard bucket key.
    public static BattleResult Resolve(BattleSetup setup);         // authoritative; headless; alloc-light
    public static BattleReplay ResolveTraced(BattleSetup setup);   // + per-tick frames + events — RENDERING ONLY
}

// Rendering-only; derived from the ONE Resolve loop (a read-only recorder bolted on — NOT a second sim);
// never feeds the authoritative path. Realized in v1.1.0 (src/Autobattler.Battle/Replay.cs); the sketch below
// is the shipped shape (frames are a columnar SoA + a prefix-sum view, not an array of per-frame structs).
public sealed record BattleReplay(
    BattleResult Result,                   // the ONLY authoritative / verifiable part — byte-identical to Resolve(setup)
    ReplayHeader Header,                   // self-describing: ReplayFormatVersion, FrameCount == 1 + TicksElapsed, arena, …
    ReplayColumns Columns,                 // one flat SoA allocation set backing every frame
    ImmutableArray<TickFrame> Frames,      // lightweight views into Columns (frame 0 = opening; frame t+1 = after sim tick t)
    ImmutableArray<ReplayEvent> Events);

public sealed record ReplayHeader(                        // self-describing; ReplayFormatVersion is INDEPENDENT of
    int ReplayFormatVersion, int FrameCount,             // the sim/hash version (eyes-only ⇒ never affects verification)
    int TicksElapsed, int TickHz, float ArenaW, float ArenaH,
    int UnitCeiling, int StructureCount, string FinalStateHash);

public sealed class ReplayColumns {                      // one flat SoA allocation set for ALL frames (not array-per-frame)
    // Per-frame unit columns, indexed via FrameOffset (a prefix sum): frame t owns [FrameOffset[t], FrameOffset[t+1]).
    // Each frame records only that tick's PRESENT region [0, highWater) (exclude-reserve); dead/breached units remain
    // with alive=false. UnitSlot / UnitX / UnitY / UnitHp / UnitFlags(bit0 alive, bit1 team). Structure layout is
    // static (one entry each); only StructHp / StructAlive vary per frame (indexed frame*StructureCount + s).
}
public readonly struct TickFrame {                       // a lightweight VIEW into ReplayColumns for one tick
    public int Tick { get; }                             // frame 0 = opening formation; frame t+1 = settled state after tick t
    public int UnitCount { get; }                        // Slot(k)/X(k)/Y(k)/Hp(k)/Alive(k)/Team(k); StructHp(s)/StructAlive(s)
}

// A cosmetic event, tagged with the 0-based tick it occurred in (between Frames[Tick] and Frames[Tick+1]).
[Flags] public enum ReplayActorFlags : byte { None = 0, AIsStructure = 1, BIsStructure = 2 }
public enum ReplayEventKind : byte { Fired, Hit, Died, Breached, Spawned }
public readonly record struct ReplayEvent(
    int Tick, ReplayEventKind Kind, ReplayActorFlags Flags,   // Flags: which of A/B is a structure
    int A, int B, float X, float Y, long Amount);             // positions are f32 RENDER values
```

**Event stream:** `ResolveTraced` emits per-tick events (Fired / Hit / Died / **Breached** / Spawned). They
are **eyes-only**, derived output — recorded from **sim-derived facts only** (the recorder draws from **no**
PRNG, neither the sim nor the cosmetic stream), so they never feed back into the sim and are absent from
`Resolve` and the hash. The count of `Breached` events equals `BattleResult.PlayerLifeDamage` — a free
cross-check for the renderer. (Positions are f32 render values, converted from `Fx` only at the recorder
boundary; only `BattleReplay.Result` is ever authoritative or verifiable.)

> **`CosmeticDrawsPerTick` is retained** (reconciles an earlier draft that said it "is dropped once
> `ResolveTraced` owns cosmetic draws"). The trace draws from no PRNG, so it does not subsume that knob, and
> determinism Gate 4 (cosmetic-stream separation) depends on it. Any *randomized* client-side flourish a
> renderer wants must draw from the **cosmetic** stream in the client — never inside `Resolve` / `ResolveCore`.

## 11. Outcome rules — asymmetric wave-defense (reconciled v1.4; `docs/9-kings-reference.md` §B.1)

**Resolved.** The symmetric enemy-castle win/loss/draw model of v1.1–v1.3 is retired. The §B.1 fidelity flag
is settled in favour of the reproduction target: 9 Kings is **asymmetric wave-defense** — the player defends
a Capital against an attacking wave and loses a life each time an attacker reaches it. There is **no enemy
castle to destroy and no draw.**

**Roles (by team).**

- **Team A (0) = the defender / player.** Owns the **Capital** (its `IsCastle` structure) and may field
  defender units and armed towers. Its goal is to clear the wave.
- **Team B (1) = the attacking wave.** Its goal is to reach the Capital. Attackers advance toward the Capital
  (§7) and breach on arrival.

**The Capital.** The defender's `IsCastle` structure. It is **indestructible** (takes no damage, never a
target — §5/§7) and a pure **breach objective**: an attacker that enters its `Radius` is removed on that tick
(the **breach** phase, §4 step 6) and costs one life.

**Outcome (`BattleOutcome`, two values).**

- **`Breached`** — at least one attacker reached the Capital during the battle.
- **`Cleared`** — no attacker ever breached. This covers *both* "every attacker was killed" and "time ran out
  with attackers still on the field but none breached" (there is no draw; a timeout with no breach is a clear).

**End conditions (§4 step 7).** The battle ends the tick **no living attacker (team B) units remain** (the
wave is cleared), or at the `MaxTicks` hard cap (§9). *Defender* losses never end the battle — only the wave's
state does. (With **no Capital**, attackers can never breach, so such a setup can only ever be `Cleared` — see
§7 fallback; this keeps Capital-free fuzz/gate setups meaningful and byte-stable.)

**Outcome → meta life-damage** (the scalar re-entry): `PlayerLifeDamage = breachCount` — the exact number of
attackers that reached the Capital. `Cleared` ⇒ `0`. This is legible ("3 enemies broke through → you lose 3
lives") and needs no `LifeCap` / `Divisor` tuning constants (both retired). A life *pool / cap* is the meta's
concern, applied on re-entry, not BattleSim's.

**Unit disposition (`UnitFate.Disposition`).** `Survived` (alive at end), `Killed` (died in a death phase), or
`Breached` (an attacker removed at the Capital). `UnitFate.Survived` remains as a convenience (`== Survived`).

**Sudden-death ramp (§9) — reframed, built in Slice 5.** When it lands, the ramp escalates damage on **all
living mobile units, both sides** (never the Capital or towers), to force the wave to a decision — it does
**not** ramp a (nonexistent) enemy castle.

## 12. Testing — permanent regression gates

The determinism-spike proofs become **permanent gates**, not one-time checks, run on **every combat change**:

1. **Same setup ⇒ one hash** over N runs (N ≥ 2000), **in-process**.
2. **Fresh-process reproducibility** — the same setup resolved in two *separate process invocations* yields the
   same hash. (In-process-only can mask JIT / static-init ordering effects; reloaded replays are fresh
   processes.)
3. **Fuzz** M random setups (M ≥ 500), each resolved twice ⇒ every pair identical (reproducible) **and** the set
   of hashes is highly distinct (input-sensitive).
4. **Cosmetic-stream separation** — varying cosmetic draws never changes the sim hash.
5. **Seed sensitivity** — different seeds ⇒ different hash.

Plus a fuzz asserting **no crash / no `NaN` / always terminates within the hard cap** across random setups
(including structure-only and lopsided compositions), and a **grid-vs-naive equivalence** test (the spatial hash
must produce the identical hash to the O(n²) reference). **Hash-stability is a gate on every change** — if a
combat tweak changes a hash, that's expected, but it must still be *stable*, and golden hashes are re-pinned
deliberately, never silently.

Also permanent (v1.1.0): a **trace/replay equivalence gate** (`ResolveTraced(setup).Result` byte-identical to
`Resolve(setup)` across the goldens + the fuzz corpus — the proof the trace is a read-only side output, §10),
and a **combat-contract-version guard** binding `BattleSim.CombatContractVersion` to the golden set via an
append-only ledger, so the const bumps **iff** a golden re-pins (the "combat identity, not package version"
rule — trace-replay-plan §6 addendum).

## 13. Build order

1. **Near-empty harness — DONE** (spike: movement + separation + two streams + canonical hash; gates green).
2. **Real combat** — grow `Resolve` to the §4 loop (HP / cooldowns / attacks / projectiles / AoE / death,
   structures, `Free2D` strategy, sticky targeting, sudden-death), keeping all §12 gates green at every step;
   add the spatial grid at the ~100-unit threshold with the equivalence test. Apply the §3 hygiene (little-endian
   serialization, signed-zero / NaN canonicalization) and the §10 type changes from the spike (per-unit
   `UnitStats`, `BattleOutcome` enum, `StructureSpec`, extended hash, drop the cosmetic-draws test knob, remove
   movement jitter, move `battleSeed` derivation to the orchestrator).
3. **Seam + second-process verification** — roster → `BattleSetup`, the scalar `chooseNumber` receiver, the
   `RunRecord`; play a full run headless, then **verify in a second process** (meta replay + per-round battle
   re-sim + outcome cross-check). Leaderboard verifiability demonstrated end to end.
4. **Rendering last** — a view replays `ResolveTraced` frames; it never feeds the sim.

The **separate game repo** (frozen engine as a submodule, `Pcg32` copied) is scaffolded at step 2/3. The spikes
proved we never touch engine source, so the split is clean.

## 14. Open / deferred

- **Mid-battle spawning (summoners, unit-producing structures) — DECIDED IN, SHIPPED (Slice 6).** 9 Kings has
  summoner units and unit-producing buildings, so for full fidelity this was needed. Shipped: a `SpawnSpec?
  Spawn` on `UnitStats` / `StructureSpec`; the pre-allocated reserve pool (§5) activated lowest-`SlotIndex`
  first; the §4-step-7 spawn phase with per-summoner `spawnCooldown` / `spawnedSoFar` hashed state; and the
  exclude-reserve invariant. See `docs/battlesim-summoning-spec.md` (the authority) and the Slice 6 build-log
  entry. No longer open.
- **Cross-machine verification** — the fixed-point `Fx` / hash swap **has landed** (integer `long`-raw math,
  so results no longer depend on `double` codegen); what remains deferred is a *cross-machine reproducibility
  gate* proving two different machines agree, needed only if/when server-side or cross-client verification is
  wanted. v1 is still validated as client-side, in-process / same-machine only.
- **1-D / lane movement models** — the `IMovementStrategy` interface is designed for them now; implementations
  are deferred. No 2-D-only assumption may block them.
- **In-battle player input** — out of scope for v1 by decision (pure autobattler). If "abilities you trigger
  mid-fight" ever return, they'd require an input timeline in the record and are a separate design.
- **Carry-over unit HP between battles** — out for v1 (HP resets); if added later it changes the re-entry from a
  scalar to a per-unit receiver sequence (see the architecture doc).

---

## Dependencies & related context (for a fresh repo)

- **Required to build BattleSim v1:** this spec, plus the engine's `Pcg32` + `RngState` source
  (`src/TabletopEngine.Core/Rng.cs`), **copied** into the new repo (not referenced).
- **Starting code:** the determinism spike (the near-empty harness: `Fx` / `Vec2` / `Hash` / the `Resolve`
  loop / the gate tests) is the proven skeleton — carry it over as the starting point rather than rebuilding;
  this spec formalizes it.
- **Needed later, not for BattleSim itself:** the engine reference docs (for building the META and the
  roster→battle seam), and the engine repo attached as a git submodule. BattleSim is engine-agnostic, so the
  BattleSim-only phase needs none of this.
- **Still to be written:** the **seam / meta spec** — roster extraction, `RulesetHash` definition, synergy→stats
  resolution, and the `chooseNumber` re-entry. BattleSim depends on its outputs (§2) but not on building it first.

*Written to the locked decisions above. v1.1 adds: tightened determinism claim (in-process / same-machine),
explicit little-endian serialization, signed-zero / NaN hash hygiene, defined projectile-orphan-on-death rules,
spawn-ready data model + a spawning scope decision, synergy-agnostic boundary stated, surviving-enemy-count
life-damage default, and a fresh-process reproducibility gate.*

*v1.2 adds: fixed-point `Fx` landed (long raw at scale 2^16, integer `sqrt`, doubles only at the authoring
boundary), hashing hygiene restated for fixed-point (no signed-zero/NaN), a toolchain/JIT authoring rule +
the single-threaded Gate 6, and retargets the cross-machine item from "swap the math" to "add a cross-machine
gate". **NOTE:** the Slice-2 build-log's GC/FP in-process-divergence finding is **RETRACTED** — the true,
single cause was a JIT-miscompiled builder argument, not `double`/GC drift (see build-log "Fx v2").*

*v1.3 adds (Slice 4): the realized `IMovementStrategy` signature (§6) and its `Free2D` / `Lane` / `Side1D`
implementations (jitter removed — `Free2D` is RNG-free, with the separation nudge corrected to push same-team
units *apart*), and the ruleset damage-variance consumer `BattleParams.DamageVariancePct` (§8, default-off),
which replaces the placeholder movement jitter as the sim-stream consumer so a sim draw now genuinely drives
the outcome.*

*v1.4 adds (Slice 5 combat-model reconciliation): the outcome model is now **asymmetric wave-defense** —
`BattleOutcome {Cleared, Breached}` with a defender (team A) Capital as an indestructible breach objective and
an attacking wave (team B) — replacing the symmetric win/lose/draw of earlier drafts (§11, reference §B.1).*

*v1.5 adds (Slice 6): **mid-battle summoning shipped** — `SpawnSpec? Spawn` on `UnitStats` / `StructureSpec`,
the §4-step-7 spawn phase over a `UnitCeiling`-sized pre-allocated reserve pool (activated lowest-`SlotIndex`
first), per-summoner hashed `spawnCooldown` / `spawnedSoFar` state appended to every unit's and structure's
hash block, and the exclude-reserve invariant (reserve slots are never targeted, damaged or counted). The §14
spawning scope decision is resolved. `docs/battlesim-summoning-spec.md` is the mechanism authority.*
