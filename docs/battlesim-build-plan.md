# BattleSim — build plan (slices, tests, definition of done)

Scope: the **BattleSim library** (v1, pre-rendering), built to `battlesim-spec.md`. The seam/meta and the
end-to-end leaderboard verification are a **separate plan** (they touch the engine + a not-yet-written
seam/meta spec); pointers at the end.

> **Combat model reconciled to asymmetric wave-defense (spec v1.4; see `docs/build-log.md`).** The original
> Slice-1/Slice-3 "win / lose / draw" + "castle-destroyed = loss" wording below describes what those slices
> built *at the time*; the win model is now **wave-defense** — `BattleOutcome { Cleared, Breached }`, an
> **indestructible** defender Capital (breach objective, not a destructible castle), and
> `PlayerLifeDamage = breachCount` with no draw. Read spec §11 for the current rules; the per-slice outcome
> descriptions here are kept as historical record, not current truth.

**How to run it:** one Claude Code session per slice. A slice is complete only when its tests are green *and*
you've reviewed them. Don't start the next slice until the current one's gates pass. Keep the spec + background
docs in the Project (or repo `docs/`) so each session has context. **When a slice is complete, append a dated
entry to `docs/build-log.md`** — what changed, decisions and any spec/plan deviations, any golden-hash re-pin,
placeholders to remove, and what the next slice needs — *before ending the session*. It is the running hand-off
record so each session starts with the previous one's context; append, never rewrite past entries.

## Testing philosophy (applies to every slice)

- **The 5 determinism gates are permanent regression tests**, run on *every* slice, not rewritten each time:
  (1) same setup → one hash over ≥2000 in-process runs; (2) **fresh-process** reproducibility (two separate
  process invocations → same hash); (3) fuzz ≥500 random setups ×2 → each pair identical *and* the set highly
  distinct; (4) cosmetic-stream separation; (5) seed sensitivity.
- **Each slice adds behavioral tests** for its new mechanics — hand-authored scenarios with known inputs and
  asserted outputs (winner, exact remaining HP, exact tick counts), not just "it runs."
- **Golden hashes live in the repo.** When a slice legitimately changes battle results, re-pin the golden hash
  **in the PR with a one-line justification** — never silently. Hash *stability* must hold even when the value
  changes.
- **Invariants are fuzzed:** no `NaN`/`Inf` ever enters state; the battle always terminates within the hard cap;
  no `Dictionary`/`HashSet` in simulated state or any gameplay decision; per-entity loops iterate ascending
  `SlotIndex`.
- **Optimizations get equivalence tests** (optimized output must byte-match the reference) and **perf
  assertions** (a regression past a budget fails CI).
- CI runs the full suite on every commit from slice 0 onward.

---

## Slice 0 — Bootstrap & determinism harness

**Deliverable:** new repo/solution/project; the skeleton (`Pcg32` + `RngState`, `Fx`/`Vec2`, near-empty types,
little-endian `Hash`, near-empty `Resolve`); a test project; CI.

**Tests:**
- **`Pcg32` known-answer test (KAT):** a fixed seed produces a fixed, asserted sequence of outputs — and it
  **matches the engine's `Rng.cs`** output. (This is the one spot the reconstructed generator could silently
  differ; pin it down here.)
- **`Fx`/`Vec2` unit tests:** arithmetic, `LenSq`, `StepToward` (incl. the zero-distance guard), `Clamp`, and
  **signed-zero canonicalization** of `Bits` (`-0.0` and `+0.0` hash identically).
- **Hash sanity:** identical state → identical hash; any single field change → different hash.
- **The 5 determinism gates**, wired and green on the near-empty sim.

**Done when:** `dotnet build` clean; CI runs the gates on every commit; `Pcg32` KAT matches the engine.

## Slice 1 — Core combat: HP, cooldowns, melee, death

**Deliverable:** per-unit `UnitStats`; melee attacks via `pendingDamage`; integer cooldowns; tick-start HP
snapshot + death phase; `BattleOutcome` enum + §11 win/lose/draw rules (placeholder constants); full
`BattleResult` with `UnitFate`s.

**Tests:**
- **1v1 scenario, known stats:** asserts the winner, the **exact** remaining HP, and the **exact**
  `TicksElapsed` (not just "A wins").
- **Mutual kill:** two units each landing a lethal blow the same tick **both** die (order-independent).
- **Cooldown timing:** attacks fire on the expected ticks for given `cooldownTicks`.
- **Outcome rules:** all-enemy-units-dead → win; your-units-wiped → loss; timeout with both alive → decided by
  HP fraction, else draw.
- **Invariant fuzz:** no `NaN`, always terminates, over random small rosters.
- The 5 gates stay green (re-pin golden hashes in the PR).

**Done when:** every scenario asserts exact outcomes and passes; gates green; goldens re-pinned with justification.

## Slice 2 — Ranged + projectiles + AoE

**Deliverable:** projectile SoA; homing/arrival-tick damage; **orphan = fizzle**; **dead shooter's shot still
lands**; AoE/splash radius query.

**Tests:**
- **Ranged kill:** damage applies on the **computed arrival tick** — assert that tick, not just the kill.
- **Orphaned projectile:** target dies before arrival → damage **not** applied; surviving counts correct.
- **Dead shooter:** shooter dies after firing → its projectile **still lands**.
- **AoE:** all enemies within `splashRadius` take damage; assert **edge-of-radius** inclusion/exclusion
  (boundary correctness) and that iteration is `SlotIndex`-ordered.
- The 5 gates green.

**Done when:** arrival-tick and radius-boundary math are verified by assertion; all scenarios pass; gates green.

## Slice 3 — Structures (towers / castle)

**Deliverable:** `StructureSpec` + structures SoA (static, occupy space, targetable; armed towers attack);
castle; castle-destroyed ends the battle; `StructureFate`.

**Tests:**
- **Destroy a tower:** units kill a tower; `StructureFate` correct.
- **Armed tower:** a tower attacks and kills an advancing unit on schedule.
- **Castle loss:** castle destruction → immediate loss + correct `BattleOutcome`.
- **Footprint:** units clamp out of / path around structure footprints — assert no unit occupies a structure
  cell.
- The 5 gates green.

**Done when:** all scenarios pass; gates green.

## Slice 4 — Movement abstraction + Free2D hardening

**Deliverable:** `IMovementStrategy` interface; `Free2D` as the v1 impl (**remove the placeholder jitter** now
that combat consumes the sim stream; separation nudge, clamp, deterministic); a `Lane`/`Side1D` **stub** that
compiles against the same interface.

**Tests:**
- **Refactor is behavior-preserving:** extracting movement behind the interface must leave Free2D's **golden
  hashes unchanged** — prove the abstraction changed nothing.
- **Separation:** overlapping same-team units push apart, capped, in deterministic (`SlotIndex`) order.
- **Clamp:** units stay in-arena and out of structure footprints.
- **No 2-D-only leak:** a `Lane` stub runs against the same interface on a tiny case (compiles + produces a
  constrained result), proving nothing downstream assumes 2-D freedom.
- **Sim-stream consumer moved:** seed sensitivity (gate 5) now holds via **combat damage variance**, not
  movement jitter — confirm it still passes after jitter removal.
- The 5 gates green.

**Done when:** extraction preserves hashes; the stub compiles and runs; gates green.

## Slice 5 — Scale: spatial grid, guards, perf

> **Status — landed 2026-12-26 (Pass 2), green & reviewed.** Grid (separation + AoE; nearest stays O(n²)),
> sudden-death ramp, `UnitCeiling` enforcement, order-preserving projectile-list compaction, and the `resolve`
> CLI are in; the grid≡naive equivalence gate, guard/ceiling behavioral tests, scale fuzz, and the extended
> efficiency gates (zero-alloc at 200 units + ranged) all pass; goldens unchanged. **Deferred:** a full
> **BenchmarkDotNet** project (ms/battle at N = 50/100/200/500) — replaced for now by an in-process loose
> grid-vs-naive throughput tracker; it needs a separate project + dependency and is a tracked measurement, not
> a gate. See `docs/build-log.md` → "Slice 5 — Scale".

**Deliverable:** uniform spatial-hash grid for nearest/separation/AoE **above ~100 units**; battle-length
guards (soft cap → sudden-death ramp → hard cap); `UnitCeiling` enforcement; a thin **headless CLI**
(`resolve setup.json → result.json`) — the verifier's building block.

**Tests:**
- **Grid ≡ naive equivalence (the key test):** the same setup through the spatial grid and the O(n²) reference
  produces **byte-identical `FinalStateHash`**, over many random setups. The grid is a perf change only; it must
  not change results.
- **Guards:** a battle that would never resolve hits sudden-death and then **terminates by the hard cap**; the
  ramp applies escalating damage.
- **Ceiling:** `UnitCeiling` enforced deterministically.
- **Perf assertion:** a 200-unit battle resolves within a target budget (assert a wall-time / ticks-per-second
  ceiling so perf regressions **fail CI**). **Two efficiency gates already exist** (added between Slice 4 and
  Slice 5, see `docs/build-log.md` "Efficiency gates"): a firm **per-tick zero-allocation** gate and a loose
  **wall-clock ceiling** (200 units < 2000 ms). Slice 5 should *extend*, not reinvent them:
  - Keep the per-tick zero-alloc gate green **at 200 units and with the grid**, and once the projectile list
    is fixed (below), extend it to a **projectile-heavy** steady state too (today it covers the melee hot path
    only, because the `List<Projectile>` growth is a known per-tick allocator — see the follow-up below).
  - Re-check the wall-clock ceiling at 200 units with the grid; raise the budget only if the real number
    genuinely moves, keeping it ~10× above the measured time so it never flakes.
- **Throughput & scaling benchmarks (tracked, NOT a hard gate):** add a **BenchmarkDotNet** harness
  measuring ms/battle and ticks/s at **N = 50 / 100 / 200 / 500**, and **O(n²) reference vs grid**. Record a
  baseline and alert on a **>20% regression**; do **not** block the main build on absolute ms (a slow CI
  runner would false-fail). BenchmarkDotNet handles warmup/tiering/statistics correctly — important given the
  tier-up sensitivity this project documents (Gate 6 / the JIT-shape guard).
- **Grid-vs-naive does double duty:** pair the correctness equivalence test above with a **throughput
  comparison across N** (prove the grid wins past the crossover, tune the cell size ≈ max attack/leash range)
  and a **scaling-shape assertion** — cost grows **roughly linearly** with unit count once the grid is in
  (e.g. time(400) / time(100) < a small constant). The shape assertion catches a *reintroduced* O(n²) even
  when absolute timings drift machine-to-machine, which a single-N wall-clock gate cannot.
- **Follow-up to land in this slice — unbounded projectile list.** `BattleSim.Resolve`'s in-flight
  `List<Projectile>` is appended to on every shot and resolved shots are only flagged `Active = false`, never
  removed — so it grows **unbounded** over a long projectile-heavy battle (occasional reallocs + steady memory
  growth: both a per-tick allocation and the one violator of the zero-alloc property for ranged battles). Fix
  it (pool/compact — e.g. a write-cursor that drops resolved entries) **while keeping resolution order
  byte-identical** so the goldens do not move; prove it with the determinism gates + goldens, then extend the
  alloc gate to cover ranged.
- **Scale fuzz:** no-crash / no-`NaN` / always-terminates at 200 units, including **lopsided** and
  **structure-only** compositions.
- The 5 gates green **at 200 units**.

**Done when:** grid ≡ naive; perf assertion passes; the efficiency gates stay green at 200 units (zero-alloc
extended to ranged once the projectile list is fixed); the BenchmarkDotNet baseline + scaling-shape assertion
are recorded; scale fuzz green; gates green at scale; CLI resolves a JSON setup to a JSON result.

## Slice 6 — Mid-battle spawning (decided IN; see spec §14 + `docs/battlesim-summoning-spec.md`)

> **Status — landed 2026-12-26, green & reviewed.** `SpawnSpec? Spawn` on `UnitStats` / `StructureSpec`; the
> `UnitCeiling`-sized reserve pool (allocated when a summoner is present) activated lowest-free-`SlotIndex`
> first; the §4 spawn phase (after death/breach, before end-check; units then structures, ascending; a unit
> spawned this tick doesn't act until next); per-summoner `spawnCooldown` / `spawnedSoFar` hashed; the
> exclude-reserve invariant; and the summoner Gate 6. `SummoningTests` (5 exact-assert scenarios), the
> recursive-summoner fuzz, and the extended `HashTests` pass; **all 3 goldens re-pinned** (pure layout move —
> the two new 0-valued spawn fields). 99 tests, all 7 gates green. See `docs/build-log.md` → "Slice 6".

**Deliverable:** deterministic spawn (append at the next free `SlotIndex` in a fixed order); producer/summoner
behavior on units/structures.

**Tests:**
- **Deterministic spawn:** a summoner scenario spawns the right units at the right ticks; assert the spawned
  `SlotIndex` order and hash stability with spawns present.
- **Ceiling with spawns:** spawning beyond `UnitCeiling` is handled deterministically.
- The 5 gates green **with spawning enabled**.

**Done when:** spawn determinism proven; ceiling handled; gates green.

---

## Definition of done — "BattleSim v1 complete"

- Slices 0–5 done (plus 6 if spawning is in scope), each with its tests green and reviewed.
- All 5 determinism gates **permanently green in CI**, including **fresh-process** reproducibility and **at 200
  units**.
- **Grid ≡ naive** equivalence holds; the **perf assertion** for a 200-unit battle passes.
- **No-`NaN` / always-terminates** fuzz green across lopsided and structure-only compositions.
- **`Pcg32` KAT** matches the engine's generator.
- A headless **`resolve` CLI** (BattleSetup JSON → BattleResult JSON) exists.
- **`docs/build-log.md`** carries a dated entry for every completed slice — changes, decisions, golden-hash
  re-pins, and hand-off notes — so the build history is documented and auditable end to end.
- Rendering is **explicitly out** (a later, separate phase that consumes `ResolveTraced` and never feeds the sim).

## Out of scope here (separate plan + separate spec)

- **Seam + meta + end-to-end verification** (spec §13 step 3): roster→`BattleSetup` extraction, the scalar
  `chooseNumber` re-entry, the `RunRecord`, and verifying a full run **in a second process** (meta replay +
  per-round battle re-sim + outcome cross-check). This is where leaderboard verifiability is demonstrated end to
  end; it needs the engine (as a submodule) and the not-yet-written seam/meta spec.
- The meta game definition itself (authored as JSON on the engine; validated + fuzzed + a pinned golden record).

*Built to `battlesim-spec.md`. Each slice gates on its tests; the determinism gates are permanent regressions
run every slice; golden hashes are re-pinned only via PR with justification.*
