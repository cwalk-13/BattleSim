# Autobattler — architecture background & rationale

**What this is:** the "why" behind the BattleSim spec, condensed so a fresh project doesn't relitigate settled
decisions. It synthesizes the fuller architecture analysis and the two de-risking spike reports from the
originating project. If you want the full detail (complete mapping tables, the raw perf spike), carry those two
original docs too; this captures the conclusions.

## The goal

Ship a **real-time autobattler** — a roguelike with basebuilding flavor and a shop, **modeled on 9 Kings**:
between rounds the player assembles/upgrades a roster on a small grid (turn-based, decision-driven); each round
that roster fights a real-time battle of up to 200+ units with **no player input during the fight**; the
outcome feeds the next round. Leaderboards must be verifiable — store inputs + seed, re-simulate, compare a
state hash.

We already own **TabletopEngine**, a deterministic, data-driven engine for turn-based tabletop/card games
(games are pure JSON definitions over a fixed op vocabulary; no per-game code). The question was how much of it
to use for this game.

## The verdict: candidate D (hybrid)

**Use the whole engine for the META layer. Build the BATTLE as a bespoke C# tick-sim. Share only the
determinism *kernel* (copy `Pcg32`, adopt the canonical-hash discipline). Stitch them with a thin orchestrator.**

| Part | Verdict | Why |
| --- | --- | --- |
| **Meta** (shop / draft / upgrades / economy / synergies) | **Whole engine** | It *is* a card/tableau/economy game — the engine's home turf. Determinism, replay, per-seat views, **and** the validate/fuzz/balance toolchain come free. 9 Kings' meta is a small grid of card/building placement, which maps directly onto engine zones + slots. |
| **Battle** (the real-time fight) | **Bespoke tick-sim** | The engine cannot host it — see below. Not a tuning problem; a representation mismatch. |
| **Seam** (roster→battle, result→meta) | **Thin glue** | ~200 lines of orchestrator + record types. The engine can't call out to C#, so an outer orchestrator sequences the two domains. |

**Alternatives considered and rejected:**

- **A (engine for meta; separate battle lib, independent):** fine, but the battle would reinvent PCG/hashing →
  two drifting determinism substrates. D is A + deliberately sharing the kernel, which is strictly better.
- **B (kernel-only for both; bespoke meta too):** throws away the free meta toolchain (validate/fuzz/balance/
  replay/views). Only worth it if the meta is *thin* — ours isn't (roguelike + basebuilding + shop + synergies).
- **C (whole engine for meta AND battle):** not viable — the four structural blockers below, and a perf floor
  already 9–58× worse than a bespoke sim.

## Why the engine cannot run the battle

Four structural facts of the engine (verified against source), any one disqualifying for a real-time battle:

1. **No tick/time loop.** The engine advances *only* when an actor answers a decision (`Apply(state, action)`
   runs forward until the next decision; every stable state names exactly one pending decision). A battle has
   **zero** decisions — it's a fixed-dt loop stepping hundreds of units with no input. There is no "advance
   time by dt" primitive, and faking a per-tick dummy action fights the engine's single most load-bearing
   property.
2. **Integer-only state, no continuous quantities.** Every numeric field is `int`; there is no float, no vector.
   Position/velocity/range/projectile-travel have no home.
3. **Discrete-graph spatial, not Euclidean.** The engine's only "where" is zone + slot; its spatial extension is
   board adjacency (hex/grid), explicitly *not* distance-to-a-point and it moves nothing. "Nearest enemy within
   range" is a continuous query the model can't express.
4. **No runtime entity create/destroy (v1).** The op vocabulary only moves entities between zones and adjusts
   counters. Units spawning and dying mid-fight don't fit.

**Perf corroborated it (secondary to the representation argument):** mirroring the engine's immutable-record
shapes and rebuilding the world every tick (200 units × 3,000 ticks) ran **9–58× slower** with **~55 MiB
allocated per battle** vs. a mutable struct-of-arrays sim doing identical arithmetic — and that's a *lower
bound* (no effect interpretation, legality, triggers, or zone rebuilds). Hashing the final 200-unit state was
0.31 ms, negligible, because it's done once per battle, not per tick.

So: a **bespoke, standalone, mutable-SoA, fixed-tick C# sim** that re-establishes determinism itself (copying
the engine's `Pcg32` and canonical-hash discipline) is the right tool. That sim is specified in the BattleSim
spec.

## What the two de-risking spikes proved (both PASS)

Before committing to D, two make-or-break unknowns were spiked:

- **Meta expressibility — PASS.** A rich-meta vertical slice (shop buy/reroll, gold economy, unit
  upgrade/leveling, persistent state across rounds, and a **synergy/trait rule**) was authored as a JSON engine
  definition and run through the engine's CLI. The synergy rule — count board units of a trait, apply a
  tiered team-wide buff — is expressible in the existing vocabulary *without contortion*; a 10,000-game fuzz is
  clean and the meta **replays byte-identically**. The synergy chain was proven to *compute* (not just run):
  6 fire units → team buff 25 each → summed 150, exactly as designed.
  - *Noted:* the slice proved one uniform trait buff; confirm **differentiated per-trait effects and multiple
    simultaneous synergies** when building the real synergy system. Synergy is recomputed at battle entry (a
    snapshot), not continuously — fine for combat, but if the shop UI needs live trait counts during placement,
    that's extra recomputation.
- **Battle determinism — PASS.** A standalone near-empty `Resolve(BattleSetup) → BattleResult` with a canonical
  state hash is bit-stable in-process (2000 runs → 1 hash), input-sensitive (500 random setups → 500 distinct
  hashes), with the cosmetic PRNG stream proven independent of the sim stream, and floats isolated behind a
  swap seam for a later fixed-point move.

## Locked decisions (the ones the BattleSim spec is written to)

1. **Pure autobattler, no in-battle player input** → `Resolve` stays a pure function of `BattleSetup` + seed; no
   input timeline; simple run record. (We deliberately dropped 9 Kings' active castle boulder-throwing for v1.)
2. **Client-side, no authoritative server (v1)** → the battle sim may use **floats**; cross-machine fixed-point
   is deferred. Determinism is in-process / same-machine; the `Fx` seam makes a later fixed-point swap a
   contained change to the math layer. Leaderboards are effectively trust-based until a server is added.
3. **Target = 9 Kings** → large-crowd 2-D battler; meta is a small grid of card/building placement.
4. **Movement is a pluggable strategy** → build/prove 2-D free for v1; a 1-D/sidescroll and a lane model are
   designed-for drop-ins (1-D = constrained 2-D, same core), not built now. This keeps the sim reusable for
   other game types later.
5. **Re-entry = mechanism A** (one continuous engine game per run), scalar `chooseNumber` receiver — a roguelike
   wants one clean replayable run record.
6. **HP resets each battle** (scalar outcome); **shop pool finite/curated** (engine-native pre-allocation; 9
   Kings uses fixed card sets).
7. **Separate game repo** consuming the frozen engine as a git submodule; `Pcg32` copied, not referenced.
   **TabletopEngine stays frozen** — if the meta needs something the vocabulary lacks, it's a decision
   (author-around / gated post-freeze change / kernel-only), never an engine edit.

## Still open / to come

- **Mid-battle spawning (summoners, unit-producing buildings)** — likely needed for 9 Kings fidelity; a v1 scope
  decision (see the BattleSim spec §14). The one open call that touches the sim's own model.
- **The seam / meta spec is not yet written.** It owns: where the battle ruleset/stats live and how
  `RulesetHash` is computed; roster→`BattleSetup` extraction; synergy→final-stats resolution; the `chooseNumber`
  re-entry. BattleSim consumes its outputs but doesn't depend on building it first.
- **Tuning** — battle outcome rules and the loss→life-damage formula are approved placeholder defaults; tune
  them later via the engine's `BalanceLab` over simulated full runs.

## Build sequence (whole game)

1. BattleSim near-empty harness — **done** (the spike).
2. BattleSim real combat — grow `Resolve` to the full loop, keeping determinism gates green; spatial grid above
   ~100 units with a grid-vs-naive equivalence test.
3. Seam + orchestrator + `RunRecord` → play a full run headless, **verify it in a second process** (meta replay
   + per-round battle re-sim + outcome cross-check) = leaderboard verifiability end to end.
4. Meta definition on the engine (authored as JSON; validate + fuzz + a pinned golden record).
5. Rendering last — a view replays the battle trace for the eyes; never feeds the sim.

*Condensed from the originating project's architecture analysis and spike reports. The engine facts and perf
numbers were verified against TabletopEngine source in that work.*
