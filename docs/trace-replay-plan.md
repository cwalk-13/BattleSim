# BattleSim — trace / replay API plan (`ResolveTraced` / `BattleReplay`)

Status: **PLAN — for review. No implementation yet.** (2026-12-27)

A plan to make the per-tick trace/replay API real so a downstream client can animate a battle tick by tick,
without touching the authoritative result. This is the `ResolveTraced` / `BattleReplay` concept already
written into the spec (`docs/battlesim-spec.md` §1, §10, §13 step 4) and the seam/integration docs
(rendering is the last, separate phase that consumes `ResolveTraced` and **never feeds the sim**).

> **Headline finding (the thing the ASK said matters most):** the loop **can** be traced as a pure,
> read-only addition. **No reordering and no state change to the §4 tick loop is required** — the recorder
> only reads SoA values that already exist at well-defined points and copies them into a side buffer. The
> authoritative `Resolve` path, its RNG draws, and every hashed / `Verify`-read field stay byte-for-byte
> unchanged. The recommended structuring (a generic struct recorder, §3) makes the `Resolve` codegen
> *provably* identical to today's, and the equivalence gate (§5) + the three unchanged goldens are the proof.
> The one residual risk is latent JIT codegen drift on a shared loop, which those same gates catch; see §7.

---

## 0. Context — what exists today (verified against source)

- Authoritative entry point: `BattleSim.Resolve(BattleSetup) → BattleResult`
  ([`BattleSim.cs:44`](../src/Autobattler.Battle/BattleSim.cs)). It delegates to an **internal**
  `ResolveWithState(setup, GridMode.Auto)` which returns `(BattleResult Result, SimState State)`
  ([`BattleSim.cs:70`](../src/Autobattler.Battle/BattleSim.cs)). `SimState` is an **internal** record struct
  ([`BattleSim.cs:741`](../src/Autobattler.Battle/BattleSim.cs)) — a single *terminal* SoA snapshot, used only
  by the fuzz + hash tests, not public.
- The final-state hash is computed **once, after the loop**, over the present region `[0, nextReserve)`:
  per unit `{x.Bits, y.Bits, hp, cooldown, targetSlot, alive, spawnCooldown, spawnedSoFar}`, per structure
  `{hp, alive, spawnCooldown, spawnedSoFar}`, then `{sim.State, sim.Stream, tick}`, little-endian, SHA-256
  ([`BattleSim.cs:708`](../src/Autobattler.Battle/BattleSim.cs); spec §3).
- `BattleResult` ([`Types.cs:148`](../src/Autobattler.Battle/Types.cs)) carries `Outcome`, `TicksElapsed`,
  `UnitFates`, `StructureFates`, `PlayerLifeDamage` (= breach count), `FinalStateHash`.
- Two PRNG streams, seeded from `BattleSetup.Seed`: `sim` (stream 1, gameplay) and `cosmetic` (stream 2,
  view-only, excluded from the hash) ([`BattleSim.cs:179`](../src/Autobattler.Battle/BattleSim.cs)). The
  `cosmetic` stream is advanced only by the `CosmeticDrawsPerTick` test knob
  ([`BattleSim.cs:545`](../src/Autobattler.Battle/BattleSim.cs)).
- **The spec already names this API** (`docs/battlesim-spec.md` §10):
  ```csharp
  public static BattleReplay ResolveTraced(BattleSetup setup);   // + per-tick frames — RENDERING ONLY
  public sealed record BattleReplay(BattleResult Result, ImmutableArray<TickFrame> Frames);
  ```
  and §10 prose: *"`ResolveTraced` emits per-tick cosmetic events (Fired / Hit / Died / Spawned) … They are
  eyes-only, derived output; they never feed back into the sim and are absent from `Resolve` and the hash."*
  So this plan **realizes a specified feature**, it does not invent one.

> **Discrepancy to confirm with the downstream owner (open question O1, §7).** The ASK states the locked
> v1.0.0 package exposes `ResolveWithState(setup) → SimState`. In this source both `ResolveWithState` and
> `SimState` are `internal`. Either the locked package added `InternalsVisibleTo`/made them public, or that
> line describes intent loosely. It does not block this plan — the clean, spec-aligned surface is the new
> **public** `ResolveTraced` — but we should confirm what v1.0.0 actually exposes before re-pinning.

---

## 1. Proposed public API

Additive only. `Resolve` / `BattleResult` / `BattleSetup` are untouched. All new types live in the
`Autobattler.Battle` namespace.

```csharp
public static class BattleSim
{
    public static BattleResult Resolve(BattleSetup setup);          // UNCHANGED, authoritative
    public static BattleReplay ResolveTraced(BattleSetup setup);    // NEW — rendering only
}

/// Eyes-only replay. Result is byte-identical to Resolve(setup). Frames/Events never enter the hash.
public sealed record BattleReplay(
    BattleResult Result,          // identical to Resolve(setup) — same FinalStateHash + PlayerLifeDamage
    ReplayHeader Header,          // tick count, ceiling, arena, format version
    ReplayFrames  Frames,         // per-tick positional SoA (columnar — see §4)
    ImmutableArray<ReplayEvent> Events);   // ordered cosmetic events: Fired / Hit / Died / Spawned / Breached

public sealed record ReplayHeader(
    int ReplayFormatVersion,      // schema version, independent of the sim/hash version (§6)
    int TickCount,                // frames.Length - 1 real ticks + the initial frame; == Result.TicksElapsed
    int UnitCeiling, int StructureCount,
    Fx ArenaW, Fx ArenaH,
    int TickHz,
    string FinalStateHash);       // copy of Result.FinalStateHash, so a replay file is self-describing
```

**`TickFrame` (spec §10) is kept as the per-tick view**, implemented as a lightweight readonly struct that
indexes into `ReplayFrames`' flat columns (so we honor the spec's shape without allocating one array per
tick — see §4). `BattleReplay.Frames[t]` yields a `TickFrame`.

`ReplayEvent` (one compact tagged struct; see §4) carries `{ Tick, Kind, A, B, X, Y, Amount }` where the
meaning of the operands depends on `Kind`:

| Kind       | A (slot)        | B (slot)       | X,Y (pos)         | Amount        | Fired at loop point |
|------------|-----------------|----------------|-------------------|---------------|---------------------|
| `Fired`    | shooter unit/str| target handle  | shooter pos       | arrivalTick   | §4 phase 3          |
| `Hit`      | victim          | shooter        | victim pos        | damage        | §4 phase 3 / 4      |
| `Died`     | victim          | killer (or −1) | death pos         | —             | §4 phase 5          |
| `Breached` | attacker        | capital slot   | breach pos        | —             | §4 phase 6          |
| `Spawned`  | new unit slot   | summoner       | spawn pos         | —             | §4 phase 6b         |

Operand encoding reuses the existing target-handle convention (`[0,n)` unit, `[n,n+m)` structure); a
`ReplayActorKind` flag on the event disambiguates unit vs structure where needed.

### Where the replay is handed back

In-process return value from `ResolveTraced`, same as `Resolve` returns `BattleResult`. The client calls
`ResolveTraced(setup)`, reads `.Result` for the authoritative outcome (which it can cross-check against its
own `Resolve(setup)`), and drives animation from `.Frames` / `.Events`. No file, no stream, no callback
(keeps the library headless and allocation-explicit; a serialization format is a **separate, optional**
deliverable — see §4 "persistence" and §7 O5).

A CLI `trace setup.json replay.json` sibling to the existing `resolve` command
([`CliJson.cs`](../src/Autobattler.Battle.Cli/CliJson.cs)) is **optional** and only needed if we ship an
on-disk replay format; left out of the core deliverable.

---

## 2. How the recorder hooks into the current loop — exact insertion points

Every hook is a **read** of state that already exists at that line, copied into the recorder's buffers. No
hook writes sim state, draws from a PRNG, or changes control flow. Line numbers are against the current
[`BattleSim.cs`](../src/Autobattler.Battle/BattleSim.cs).

| # | Loop point (current source)                                   | Hook (read-only)                                             |
|---|---------------------------------------------------------------|--------------------------------------------------------------|
| A | After SoA load, before the tick loop (`:116`–`:168`, `:249`)  | `rec.Initial(...)` — frame 0: initial positions/hp/alive/team per present unit + structures |
| B | Attack phase, melee apply (`:344`–`:350`) and tower (`:383`)  | `rec.Fired(...)` + `rec.Hit(victim, shooter, dmg)` as `pending[ti] += dmg` happens |
| C | Attack phase, projectile spawn (`:360`, `:391`)               | `rec.Fired(shooter, target, arrivalTick)` at `projectiles.Add(...)` |
| D | Projectile-resolve phase, on-arrival apply (`:421`–`:461`)    | `rec.Hit(victim, shooter, dmg)` per point / AoE write        |
| E | Death phase, unit death (`:506`) and structure death (`:519`) | `rec.Died(victim, killer)` where `alive[i] = false` / `sAlive[s] = false` |
| F | Breach phase (`:534`–`:536`)                                  | `rec.Breached(i, capital)` where `alive[i] = false; breaches++` |
| G | **End of tick body, before the end-check** (`:569`→`:575`)    | `rec.Frame(tick, pos, hp, alive, team, targetSlot, highWater, sHp, sAlive)` — the per-tick positional frame |
| H | Inside `Activate(...)` (`:235`–`:246`)                        | `rec.Spawned(slot, ownerPos→placed)` after the slot is written |

**Frame-boundary semantics (hook G).** Placing the per-tick frame capture *after* the spawn phase (6b) and
*before* the end-check (phase 7) means:
- Every tick that runs — including the terminal tick where the end-check breaks (`:577`) — produces exactly
  one frame, because phase 7 only *reads* `attackersAlive` and `break`s; it mutates no hashed state.
- `Frame t` is the fully-settled state of tick `t` (post-move, post-damage, post-death, post-breach,
  post-spawn). `Frame 0` (hook A) is the pre-simulation initial formation. So a replay has
  `1 + TicksElapsed` frames, and `Events` with `Tick == t` happened *during* the transition from frame
  `t-1`'s render to frame `t`'s — the renderer interpolates positions between consecutive frames and fires
  the events on the way.

**Why no loop change is needed.** The hooks read `pos` *after* the `(pos, next)` swap (`:311`), so they see
the authoritative post-move array. Damage/death/breach/spawn hooks sit exactly where the corresponding
mutation happens, reading the same locals the mutation uses. The reused scratch buffers (`pending`,
`killer`, `next`) are read in-place at their point of use, before they are cleared for the next tick
(`:316`). Nothing the recorder needs is overwritten before it is read.

---

## 3. Recommended structuring — a generic struct recorder (zero-cost on the authoritative path)

The ASK requires "Resolve with a recorder bolted onto the existing loop — same code path, same order of
operations — NOT a reimplementation." Two ways to do that; the first is recommended because it makes the
`Resolve` codegen provably identical to today's.

### 3A. Recommended — one generic loop, instantiated twice

Rename the current body to a generic core over a **struct** recorder:

```csharp
private static (BattleResult, SimState) ResolveCore<TRec>(BattleSetup setup, GridMode mode, ref TRec rec)
    where TRec : struct, IBattleRecorder { /* the existing loop, with rec.XXX(...) hooks at §2 points */ }

public static BattleResult Resolve(BattleSetup setup)             // authoritative
{
    var nul = default(NullRecorder);
    return ResolveCore(setup, GridMode.Auto, ref nul).Item1;
}

public static BattleReplay ResolveTraced(BattleSetup setup)       // rendering
{
    var frames = new FrameRecorder(/* sized from setup, §4 */);
    var (result, _) = ResolveCore(setup, GridMode.Auto, ref frames);
    return frames.ToReplay(result, setup);
}
```

- `NullRecorder` is an empty `struct` whose `IBattleRecorder` methods have empty bodies. Because `TRec` is a
  value type, the JIT **monomorphizes** `ResolveCore<NullRecorder>` and **inlines every `rec.XXX(...)` call
  to nothing** — the specialized `Resolve` machine code is identical to today's. This keeps the per-tick
  **zero-alloc efficiency gate** and the three goldens trivially green on the authoritative path, with no
  `if (rec is not null)` branches surviving in the hot loop.
- `FrameRecorder` is a `struct` (or a small sealed class) wrapping the growing columnar buffers; its methods
  do the copies.
- There is exactly **one** loop source — "the recorder bolted on" — compiled to two specializations. This is
  not a second sim.

### 3B. Simpler alternative — one method, optional nullable recorder

Add `IBattleRecorder? rec = null` to `ResolveWithState` and guard each hook with `if (rec is not null)
rec.XXX(...)`. `Resolve` passes `null`. Simpler diff, but the null-check branches remain in the authoritative
method body, so we rely on the goldens + gates (rather than monomorphization) to prove the hot arithmetic's
codegen didn't drift. Acceptable fallback; 3A is preferred.

**Both obey the JIT-SHAPE GUARD** (spec §3; [`BattleSim.cs:34`](../src/Autobattler.Battle/BattleSim.cs)):
any arithmetic in a recorder call argument inside the hot loop is hoisted into a named local first — never an
inline expression passed directly to a ctor/method arg.

**`IBattleRecorder` shape** (internal; the hooks from §2):
```csharp
internal interface IBattleRecorder {
    void Initial(/* SoA spans + structure spans */);
    void Frame(int tick, /* SoA spans */ int highWater);
    void Fired(int shooter, bool shooterIsStruct, int targetHandle, long arrivalTick, Vec2 from);
    void Hit(int victim, bool victimIsStruct, int shooter, long damage, Vec2 at);
    void Died(int victim, bool victimIsStruct, int killer, Vec2 at);
    void Breached(int attacker, int capital, Vec2 at);
    void Spawned(int slot, int summoner, Vec2 at);
}
```

---

## 4. Frame / replay schema (compact, struct-of-arrays) + size & perf

### Schema — columnar SoA (not one array per frame)

`ReplayFrames` holds flat columns spanning **all** frames, plus a per-frame index. This matches the project's
SoA discipline and avoids `1 + TicksElapsed` small array allocations.

```
ReplayFrames {
    int    FrameCount;                 // 1 + TicksElapsed
    int[]  FrameOffset;                // [FrameCount+1], prefix sum; frame t = columns[FrameOffset[t] .. FrameOffset[t+1])
    int[]  Slot;                       // per (frame,unit) present that tick — external SlotIndex
    float  PosX[], PosY[];             // render positions (f32; eyes-only — see "fidelity")
    int[]  Hp;                         // per (frame,unit) — or a coarser channel; see "fidelity"
    byte[] Flags;                      // bit0 alive, bits1-2 team/kind, etc.
    // structures (small, static): one column set, or a per-frame {sHp, sAlive} mini-block
}
TickFrame (readonly struct view) { int Tick; ReadOnlySpan<...> over the columns via FrameOffset }
```

Present-region only: a frame stores the `[0, highWater)` units present *that* tick, so early ticks (before
summons) are cheaper and reserve slots are never emitted (consistent with the exclude-reserve invariant).

Events: a single `ImmutableArray<ReplayEvent>` in loop order (already ascending-`SlotIndex` within a phase,
ascending phase, ascending tick), each tagged with `Tick` so the renderer can binary-search the span for a
tick's events. `ReplayEvent` is ~24–32 B (`int Tick; byte Kind; byte Flags; int A; int B; float X; float Y;
long Amount`).

### Worst-case size estimate (unit ceiling × MaxTicks)

Design envelope (spec §9): **UnitCeiling = 200**, **MaxTicks = 1200** (60 s @ 20 Hz, the default hard cap).
Structures: a handful (≤ ~16), negligible. Frames = 1201.

Per-unit-per-frame payload, three fidelity choices:

| Fidelity                              | Bytes/unit/frame | 200 × 1200 total (positions+state) |
|---------------------------------------|------------------|------------------------------------|
| Full (f64 Fx raw x,y,hp + slot+flags) | ~29              | ~6.6 MiB                           |
| **Compact (f32 x,y; i32 hp; i8 flags; i16 slot)** | **~13** | **~3.0 MiB**                |
| Positions-only f32 + low-rate hp/flags channel     | ~8     | ~1.8 MiB                    |

Events in a dense 200-unit melee: ~200 units firing every ~10-tick cooldown over 1200 ticks ≈ 24k `Fired` +
~24k `Hit` + ≤ ~400 `Died`/`Breached`/`Spawned` ≈ **~50k events × ~28 B ≈ 1.4 MiB**.

**Worst-case total ≈ 3–8 MiB per battle** (compact→full), dominated by positions. This is fine to build and
hand back **in-process** for one battle. It is only a concern if the client (a) retains *many* battles'
replays at once or (b) serializes them (JSON roughly 3–5× the binary size).

### Perf

- Per-tick cost of recording: O(present units) memory copies — same order as the tick's own per-unit loops.
  Expect `ResolveTraced` to run roughly ~1.3–2× a `Resolve` of the same battle (extra memory traffic +
  growing the columns), never worse than linear in units × ticks.
- `Resolve` (NullRecorder, §3A) pays **zero** — hooks inline away.
- Allocation: size the columns up front from `min(Units.Length-or-ceiling, UnitCeiling) × MaxTicks` (one
  allocation), or grow geometrically; never per-tick realloc. The per-tick zero-alloc gate applies to the
  authoritative path only (`ResolveTraced` must allocate to store frames — see §5 / §7 O6).

### Fallbacks if full per-tick recording is ever too heavy

Offered in order of preference; **not needed at the 200×1200 envelope**, but designed-for:

1. **Keyframe interval** — record a full positional frame every `K` ticks (e.g. 3–6) and let the renderer
   interpolate between keyframes. The spec already says the view *"runs an accumulator and interpolates
   between ticks"* (§4); movement is smooth advance-to-target, so K = 3–6 is visually lossless. Events still
   recorded at their exact tick. Cuts position data ≈ K×.
2. **Delta encoding** — unit step/tick is bounded by `Speed` (≲ 1.5 units/tick), so store `int8`/`int16`
   position deltas from the previous frame (full keyframe periodically to reseed). ~2–4 B/unit/frame.
3. **Fidelity downsample** — f32 or scaled `int16` positions (eyes-only; never the `Fx` raw).

All three are schema choices behind `ReplayFormatVersion`; none touches the sim.

---

## 5. Equivalence-gate design (part of this deliverable, not a follow-up)

A new permanent gate in `tests/Autobattler.Battle.Tests/` — proposed `TracedEquivalenceTests.cs` — proving
`ResolveTraced(setup).Result` is **byte-identical** to `Resolve(setup)` across the project's existing
determinism corpus. It joins the standing gate family (spec §12) and runs on every change.

**What it compares (full `BattleResult` identity, not just the hash):**
- `FinalStateHash` equal,
- `PlayerLifeDamage` equal (the ASK's explicit "same hash + breach count"),
- `Outcome`, `TicksElapsed`, and the `UnitFates` / `StructureFates` sequences equal.

**Corpus (reuse what already exists, so the gate rides the real inputs):**
1. The **three golden scenarios** — `OneVsOne`, `MutualKill`, `CapitalBreach`
   ([`GoldenHashTests.cs`](../tests/Autobattler.Battle.Tests/GoldenHashTests.cs)). Additionally assert the
   traced `FinalStateHash` equals the **pinned golden constant** (so the goldens gate the traced path too).
2. **`Scenarios.MakeSetup((ulong)(1000+i))` for i in 0..499** — the Gate-3 fuzz seeds (melee crowd + castles
   + 25 % variance).
3. **`Scenarios.MakeSummonerSetup(seed)`** — the spawn path (producer + recursive summoner).
4. The **invariant-fuzz corpus** shapes ([`InvariantFuzzTests.cs`](../tests/Autobattler.Battle.Tests/InvariantFuzzTests.cs)):
   random melee/ranged/AoE rosters, the **200-unit scale** cases (grid engaged), lopsided / structure-only,
   and recursive summoners — a few hundred setups, each `Resolve` vs `ResolveTraced`.

This spans every mechanic that has a recorder hook: melee, projectiles, AoE (point + grid), towers,
breaches, sudden-death ramp, summoning, the grid threshold, and variance-on (sim-stream) battles.

**Also add** (cheap, high-value):
- `ResolveTraced` **in-process reproducibility** (same setup → identical `.Result` twice) and **traced vs
  the untraced golden constant** — a traced-path analogue of Gates 1 + the goldens.
- Optionally a **traced-path Gate 6 variant** (independent builds → one traced hash, single-threaded past
  warm-up) to guard the recorder's own ctor-arg codegen, mirroring
  `Gate6Summoner_...` ([`DeterminismGatesTests.cs:115`](../tests/Autobattler.Battle.Tests/DeterminismGatesTests.cs)).
  The equivalence gate largely subsumes it, so this is optional.

**Where it runs:** the normal `dotnet test` suite (and CI) — same as every other gate. No new infra.

**Frame/event sanity (not determinism, but worth gating lightly):** a couple of asserts that frame count ==
`1 + Result.TicksElapsed`, that every event's `Tick` is in range, and that `Died`/`Breached` counts reconcile
with the fates (e.g. `#Breached events == PlayerLifeDamage`). These guard the *trace's* correctness without
constraining the sim.

---

## 6. Versioning & re-pin

Trace is purely additive and **changes no hashed field**, so:

- **Package version:** bump `src/Autobattler.Battle/Autobattler.Battle.csproj` `<Version>` `1.0.0 → 1.1.0`
  (SemVer **minor** — new public `ResolveTraced` / `BattleReplay` / `TickFrame` / `ReplayEvent`; no changed
  or removed signatures; source- and binary-compatible). This is the "deliberate, locked version bump" the
  ASK asks for.
- **Golden hashes: UNCHANGED.** The hash layout ([`BattleSim.cs:708`](../src/Autobattler.Battle/BattleSim.cs))
  gains nothing; combat math is untouched. The three goldens in
  [`GoldenHashTests.cs`](../tests/Autobattler.Battle.Tests/GoldenHashTests.cs)
  (`e914…d325`, `36a2…ba8a`, `747253…f11eb`) **must stay byte-identical**. *If any golden moves, the change is
  not pure-additive and must be reworked* — that is the primary acceptance signal (§7). So, unusually, this
  version bump re-pins **nothing**; the "re-pin discipline" here is the opposite — asserting the goldens did
  *not* move, plus adding the equivalence gate.
- **Sim / hash identity ("which combat math"):** unchanged. The seam/meta leaderboard bucket key
  `(DefinitionHash, RulesetHash, sim version)` (`docs/seam-meta-spec.md` §5) is **unaffected** — v1.1.0
  produces the same `FinalStateHash` as v1.0.0 for the same setup. **Recommendation:** keep the
  "sim-version / hash-identity" tag tied to the hash layout + combat, *not* to the package version, and
  document that 1.0.0 and 1.1.0 are hash-identical, so downstream `Verify` / re-sim cross-checks keep passing
  across the bump with no record migration.
- **Replay schema version:** `ReplayHeader.ReplayFormatVersion` starts at `1`. It is **separate** from the
  sim/hash version because the trace is eyes-only — changing the frame/event schema never affects
  verification, only stored-replay compatibility (relevant if/when a persisted format ships, §7 O5).
- **Build log:** per the workflow (`CLAUDE.md`), append a dated entry to
  [`docs/build-log.md`](build-log.md) **when the slice lands** (green + reviewed), capturing the new API,
  the equivalence gate, the version bump, and "goldens unchanged, no hash-layout change." (This planning doc
  is not itself a build-log entry.)
- **Spec touch-ups:** §10 already lists `ResolveTraced` / `BattleReplay`; on landing, extend §10 with the
  realized `ReplayHeader` / `ReplayFrames` / `ReplayEvent` shapes and reconcile the stale §10 note that
  `CosmeticDrawsPerTick` *"is dropped once `ResolveTraced` owns cosmetic draws"* — see O3: we are **not**
  dropping it in v1.1.0 (Gate 4 depends on it).

### Downstream re-pin / migration steps (for the client)

1. Bump the pinned BattleSim dependency `1.0.0 → 1.1.0`.
2. Re-run the client's own independent `Resolve(setup)` cross-check — hashes are **identical**, so nothing
   downstream must change to keep passing.
3. Start calling `ResolveTraced(setup)` where animation is wanted; keep using `Resolve` (or
   `ResolveTraced(...).Result`) as the authoritative outcome. No record/format migration required.

---

## 7. Risks & open questions

**Can the loop be traced without altering it? — YES (the single most important answer).** Every recorder
hook (§2) is a read of already-present state at its point of use; none writes sim state, draws from a PRNG,
or changes the order of operations or the end-check. The per-tick frame is captured after spawn and before
the end-check, which only reads and breaks. So tracing is a **pure additive side output**, exactly as the
spec's "eyes-only" contract requires. We are **not** forced to change the core resolve loop.

Residual risks, each with its mitigation:

- **R1 — latent JIT codegen drift on a shared loop.** Adding recorder hooks (even inlined-away ones) changes
  the method the JIT compiles; in principle that could perturb the authoritative path's hot arithmetic
  (the Fx-v2 class of defect, spec §3). *Mitigation:* structuring 3A monomorphizes `Resolve` to a
  recorder-free specialization; and the **three goldens staying byte-identical** + all **7 determinism gates**
  (which run the authoritative path) + the **new equivalence gate** catch any drift immediately. **Hard
  acceptance rule: if a golden moves or a gate reddens, the seam is rejected and reworked.** Empirically,
  integer fixed-point + hoisted ctor args make this very unlikely, but we assert it rather than assume it.
- **R2 — JIT-SHAPE GUARD in the recorder.** The recorder's own ctor/method-arg arithmetic in the hot loop
  must be hoisted (spec §3). *Mitigation:* follow the guard; the optional traced-path Gate-6 variant (§5)
  guards it.
- **R3 — memory at scale.** ~3–8 MiB/battle worst case in-process (§4). *Mitigation:* fine for one battle;
  if the client retains many or persists them, use keyframe/delta (§4 fallbacks) or a binary SoA format.
- **R4 — `ResolveTraced` and the zero-alloc gate.** The traced path must allocate (it stores frames), so it
  cannot satisfy the per-tick zero-alloc efficiency gate. *Mitigation:* that gate stays scoped to the
  authoritative path only; the equivalence gate (not an alloc gate) covers the traced path.

**Open questions for the reviewer:**
- **O1 — what does locked v1.0.0 actually expose?** The ASK cites `ResolveWithState → SimState`, which is
  `internal` here (§0). Confirm whether the locked package exposed it (fork / `InternalsVisibleTo`) and
  whether the client needs a public terminal-`SimState` accessor, or whether `ResolveTraced → BattleReplay`
  fully replaces that need. (Recommendation: the latter.)
- **O2 — events vs positions scope for v1.1.0.** Ship both per-tick positional frames **and** the
  Fired/Hit/Died/Spawned/Breached event stream (recommended — the spec names the events, and they are what
  make the animation legible), or frames first and events in a point release? Affects hook set B–F/H.
- **O3 — `CosmeticDrawsPerTick`.** Keep it (Gate 4 depends on it; §0) — do **not** act on the stale §10 note
  about dropping it. Confirm.
- **O4 — cosmetic PRNG flourish.** Spec §10 ties the event stream to the *cosmetic* PRNG stream (stream 2).
  For v1.1.0 the recommendation is to record **sim-derived event facts only** (who fired/hit/died/spawned,
  with positions/damage) and draw **nothing** from any PRNG, keeping the recorder 100 % read-only and the
  equivalence airtight. Any per-event cosmetic variation (which spark, crit flourish) that genuinely wants
  stream-2 draws is a deferred extension (drawn only in the traced path, never in `Resolve`, and still
  excluded from the hash). Confirm this scoping.
- **O5 — persisted replay format?** Is an on-disk/transport format (and the `trace` CLI command) in scope
  now, or is in-process hand-back enough for the client? Drives whether we ship a serializer +
  `ReplayFormatVersion`ed schema now.
- **O6 — frame fidelity.** f32 positions + i32 hp (compact, ~3 MiB worst case) is the recommended default;
  confirm the client is happy animating from f32 render positions (it must **not** treat frame positions as
  authoritative `Fx` state — only `.Result` is authoritative).

---

## 8. Suggested build order (when approved — one slice, ~a day)

1. Add `IBattleRecorder` + `NullRecorder` + the generic `ResolveCore<TRec>` refactor (3A); prove `Resolve`
   unchanged — **all 7 determinism gates + 3 goldens green, zero-alloc gate green** before adding any real
   recorder. This step alone is the "pure-additive" proof.
2. Add `FrameRecorder` + the columnar `ReplayFrames` / `ReplayEvent` / `BattleReplay` / `ReplayHeader` types
   and the §2 hooks; implement `ResolveTraced`.
3. Add `TracedEquivalenceTests.cs` (§5) and the light frame/event sanity asserts.
4. Bump `<Version>` to 1.1.0; append the build-log entry; extend spec §10 with the realized shapes + the O3
   `CosmeticDrawsPerTick` note. Leave uncommitted for review (per `CLAUDE.md`).

No step changes combat, the hash, or the goldens. If step 1 cannot keep the goldens byte-identical, stop and
escalate — that would be the "loop cannot be traced without altering it" finding, and §2–§3 argue it will
not arise.
