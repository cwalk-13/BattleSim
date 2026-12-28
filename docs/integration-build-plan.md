# Integration build plan — the 9 Kings proof (slices, tests, definition of done)

Scope: wire **TabletopEngine (meta, frozen)** + **BattleSim (battle, locked)** into one deterministic, replayable,
**second-process-verifiable** run, and run *our own* 9 Kings on it end to end. This is the project's acceptance test
(`docs/9-kings-reference.md` §C). Built to **`docs/seam-meta-spec.md`** (the companion spec; read it first) and the
authorities it bends to (`docs/battlesim-spec.md` v1.5 for the battle; `../TabletopEngine/docs/engine-reference/00–04`
for the engine).

> **This plan produces code; the specs do not.** The implementation target is a **NEW, separate game repo** — the
> frozen engine as a **git submodule**, `Pcg32` **copied** (not referenced), BattleSim referenced or vendored. It is
> not this repo and not the engine repo. Each slice is one session; a slice is done only when its gates are green
> **and** reviewed; append a dated hand-off entry to that repo's `docs/build-log.md` before the session ends — the
> same discipline BattleSim used.

## How to run it (mirrors the BattleSim build plan)

- **One slice per session.** Don't start the next slice until the current one's gates pass and are reviewed.
- **Prove the spine first.** Slice I0 drives the *entire* loop end to end on trivial content before any real 9 Kings
  content exists. Content is grown onto a working, verified skeleton — never the reverse.
- **Permanent regression gates, never rewritten per slice** (§ Testing philosophy). They are the integration-level
  analogue of BattleSim's determinism gates.
- **Golden records live in the repo and are re-pinned only in the PR with a one-line justification** — never
  silently. A golden `RunRecord` (and the meta `GameRecord`) is pinned once the spine is real (Slice I0) and re-pinned
  deliberately when meta/ruleset content legitimately changes an outcome.
- **Never commit/push from an agent session** (BattleSim house rule): leave finished work in the tree for the user to
  review and commit.
- **Standing disciplines** (seam-meta-spec §9) hold in every slice: engine FROZEN (meta is data; a vocabulary gap is
  a gated/logged decision, never a `src/` hand-edit); BattleSim LOCKED (adapt to it); the JIT-SHAPE GUARD on all new
  C#; no new RNG in the orchestrator; canonical little-endian hashing; no `Dictionary`/`HashSet` near the record.

## Testing philosophy (applies to every slice)

Four **permanent integration gates**, run every slice from I0 on (the counterpart to BattleSim's determinism gates):

1. **Full-run meta replay is byte-identical.** `engine.Replay(runRecord.MetaRecord).DivergedAt == null` over the
   pinned golden run(s) and a fuzz of random run seeds. (Engine 02 §9 guarantees it; the gate catches a seam that
   corrupts the action log.)
2. **Second-process verification is clean.** `Verify(runRecord, …)` (seam-meta-spec §7.2) passes in a **fresh
   process** over the golden run(s) and the seed fuzz: scope matches, meta replays, **every battle re-sims to the
   recorded `FinalStateHash` and `PlayerLifeDamage`**, and each recomputed breach count equals the logged
   `chooseNumber` answer.
3. **Tamper is caught and localized.** A doctored `RunRecord` — a falsified breach count, a swapped battle hash, a
   mutated board action, a wrong `RulesetHash` — **fails** `Verify`, and the failure is **localized** to the exact
   Year/BattleIndex (or rejected at the scope check). This is the leaderboard-integrity gate; it must have teeth
   (prove it red on an injected forgery, then revert — BattleSim's Gate-6 discipline).
4. **Extraction determinism.** `ExtractBattleSetup` is a pure function: the same pre-battle `GameState` (+ year/king/
   index) + ruleset data ⇒ **byte-identical `BattleSetup`** ⇒ byte-identical `BattleResult`, in-process and
   fresh-process, including a **single-threaded past-warmup** variant (the JIT-SHAPE guard over the roster loop).

Plus, per slice: **behavioral tests with exact asserted outputs** (not "it runs") — exact lives lost per battle,
exact final-state hashes, exact survived/lost run outcome, exact extracted stats for a hand-authored board. And the
engine's own gates on the meta definition: it must **`Validate` clean and `Fuzz` clean** (engine 04) with a **pinned
golden meta record** from the day it is authored.

---

## Slice I0 — The spine: trivial end-to-end round-trip + verify

**The most important slice.** Stand up the repo and drive the *whole* loop on throwaway-minimal content, so every
join is exercised before any 9 Kings content exists.

**Deliverable:**
- New game repo: frozen engine **submodule**; `Pcg32` **copied** + a **KAT equality test** against the engine's
  `Rng.cs` (the shared-kernel check — the same oracle BattleSim keeps); BattleSim referenced/vendored.
- A **trivial meta definition** (data): 1–2 board slots, a 1-card hand, a `lives` counter, a `year` counter, a
  flow of **2–3 "years"**, and each year a `emit battleRequested` + `chooseNumber(0..UnitCeiling)` battle fence
  (seam-meta-spec §3.1). No economy, no synergies, no real kings yet.
- The **orchestrator**: drives the engine play loop (engine 02 §1); on `battleRequested`, calls a **trivial**
  `ExtractBattleSetup` (e.g. one defender + one Capital vs a fixed one-attacker wave), `BattleSim.Resolve`, answers
  the `chooseNumber` with `PlayerLifeDamage`, records a `RoundAttestation`.
- `RunRecord` write (`GameJson.WriteRecord` for the meta half + the attestations) and the **`Verify`** routine
  (seam-meta-spec §7.2).

**Tests / gates:**
- All four permanent gates (above), on this trivial run. Gate 3 proven with an injected forgery, then reverted.
- A pinned **golden `RunRecord`** for a fixed run seed: exact per-year lives lost, exact battle `FinalStateHash`es,
  exact run outcome.
- Fresh-process `Verify` (separate process invocation) — the analogue of BattleSim's fresh-process gate.

**Done when:** a trivial run plays start→finish, writes a `RunRecord`, and `Verify` passes in a second process; the
forgery test is red-then-green; the shared `Pcg32` KAT matches the engine. **The spine is real; everything after is
content.**

## Slice I1 — `RulesetHash` + the ruleset data tier

**Deliverable:** the seam-owned **ruleset data** file(s) — archetype base `UnitStats`, level curves, synergy/
adjacency buff tables, attacker escalation curve, `BattleParams` defaults (seam-meta-spec §4/§5) — and the
**`RulesetHash`** computation (canonical, little-endian SHA-256 over the ruleset data + extraction-contract version
+ sim version; seam-meta-spec §5). Define the **leaderboard bucket key** (engine `DefinitionHash`, `RulesetHash`,
sim version) and wire the scope check into `Verify`.

**Tests / gates:** `RulesetHash` is **stable** (same data ⇒ same hash, byte-for-byte, fresh-process) and
**sensitive** (any ruleset-data change ⇒ a different hash); the golden `RulesetHash` is pinned. `Verify` **rejects**
a run whose triple doesn't match (not a cross-check failure — a clean scope rejection). All I0 gates stay green.

**Done when:** ruleset data drives extraction, `RulesetHash` is pinned and stable/sensitive, and the scope check
gates verification.

## Slice I2 — `ExtractBattleSetup`: board → `BattleSetup`

**Deliverable:** the real extraction (seam-meta-spec §4): occupied board slots → defender `UnitSpec`/`StructureSpec`
with **level curves + synergy/adjacency buffs folded into final `UnitStats`**; the **Capital** as an indestructible
armed breach objective; the **attacker wave** scaled by the escalation curve; the **grid→deployment** mapping (rows →
`y` bands, Capital at the back, attackers from the opposite edge); and `BattleParams` from ruleset data. All
ascending-slot, no RNG, `Fx`-exact, JIT-SHAPE-guarded.

**Tests / gates:** **exact-assert** extraction — a hand-authored board (known cards/levels/adjacency) extracts to a
`BattleSetup` with the **exact** final `UnitStats` the buff math predicts (prove a synergy *computes*, as the meta
spike did: e.g. 6 fire units → +25 each → the exact buffed stat), the exact deployment positions, the exact attacker
wave. Gate 4 (extraction determinism, incl. single-threaded past-warmup) goes green here. A synergy-free board and a
structure-only board both extract correctly. All earlier gates stay green.

**Done when:** extraction is exact-tested and deterministic; synergies/adjacency/levels fold correctly; the full run
now fights *real* rosters and still verifies.

## Slice I3 — The 9 Kings meta, authored as data

**Deliverable:** the real meta `GameDefinition` on the engine (seam-meta-spec §2, authored per engine 03): the 3×3
`slots` board; `placeCard` with same-type-levels-up (cap 3) + adjacency; hand draft / play-down-to-2 (all on year
33) / discard-to-well; the **gold economy** (reroll +10, merchant 30/+15, well 9, mercenaries 1/gold via the
**limbo pre-allocation pattern**, seam-meta-spec §9.5); the **lives** pool + **loss-on-breach** (hard loss on a
year-33 breach); the **year** clock 1→33 + Endless hook; the 9 kings as **data** factions (cards + perks + decrees)
with the rotating attacker; and loot-a-card rewards.

**Tests / gates:** the meta definition **`Validate`s clean** and **`Fuzz`es clean** (engine 04 — thousands of seeded
random games, invariants hold, a reproducible `GameRecord` on any failure); a **pinned golden meta record** (engine
02 §9). Behavioral: place → level, adjacency buff present, gold spend/earn exact, a Capital breach costs exactly the
right lives, a run ends on lives-0 and on year-33 breach. All integration gates green on the real meta. (King
rotation / card-pool gating and the exact lives count / escalation curve may be first-pass here and tuned in I5 /
`BalanceLab`.)

**Done when:** a full 33-year 9 Kings run plays on the real meta, writes a `RunRecord`, and `Verify` passes in a
second process; the meta validates + fuzzes clean with a pinned golden.

## Slice I4 — Verification hardening + tamper surface

**Deliverable:** harden `Verify` and the record against the full tamper surface (seam-meta-spec §7.2): forged breach
count, swapped/edited battle hash, mutated meta action, stale/wrong `EngineDefinitionHash` / `RulesetHash` /
`SimVersion`, reordered rounds, truncated record. Add per-battle **checkpoints** (engine `GameRecord.Checkpoints`,
Seq→hash) so a meta divergence is localized to one action.

**Tests / gates:** a **tamper matrix** — each forgery class fails `Verify`, localized to the exact Year/BattleIndex
or rejected at scope; a clean run still verifies. Fuzz: random runs, random single-field mutations, assert every
mutation is caught. Gate 3 is now this matrix. All earlier gates green.

**Done when:** every tamper class is caught and localized; the clean path is unaffected; the integrity gate is
comprehensive.

## Slice I5 — Fidelity pass + the Lane decision (evidence-gated)

**Deliverable:** a fidelity comparison of our run against the real 9 Kings (`9-kings-reference.md` §C checklist), and
the **evidence-gated §B.2/§B.3 decision** (seam-meta-spec §8): does Free2D + nearest-sticky + single-side entry
misrepresent the fight enough that **`Lane`/`Side1D` must be promoted from BattleSim stub to a real
`IMovementStrategy`**? Tune lives count (§B.4) and the escalation curve (§B.5) via the engine's **`BalanceLab`**
(engine 04) over simulated full runs. Produce a **fidelity report** (what matches, what diverges, what is a binding
§A divergence we keep).

**Tests / gates:** the §C reproduction checklist is walked and its state recorded; `BalanceLab` metrics on simulated
runs are within target bands; **if** Lane is promoted, that is a **BattleSim** change (new strategy + its goldens +
all BattleSim determinism gates) consumed here by switching `BattleParams.Movement` — the integration gates must stay
green across the switch. All earlier gates green.

**Done when:** the fidelity report exists; the Lane call is made **with evidence** (promote-or-keep, justified);
tuning constants are set; the proof is a faithful working clone of the systems + loop (not a shippable copy —
`9-kings-reference.md` fidelity note: no 9 Kings name/art/card names in anything shipped).

---

## Definition of done — "the 9 Kings proof is complete"

- Slices I0–I5 done, each with its tests green and reviewed; a dated build-log entry per slice.
- A **full 33-year 9 Kings run** plays end to end on TabletopEngine (meta) + BattleSim (battle) via the orchestrator.
- The meta definition **`Validate`s and `Fuzz`es clean** with a **pinned golden meta record**.
- A **`RunRecord`** is written and **`Verify` passes in a second process**: scope matches, meta replays byte-identical,
  **every battle re-sims to the recorded hash + breach count**, and each breach count equals the logged
  `chooseNumber` answer — **leaderboard verifiability demonstrated end to end** across both halves.
- The **tamper matrix** is comprehensive: every forgery class is caught and localized; the scope triple (engine
  `DefinitionHash`, `RulesetHash`, sim version) gates admissibility.
- The four permanent integration gates are **green in CI** on every commit, including **fresh-process** verification.
- The **§B.2/§B.3 Lane decision** is made with evidence (and, if taken, the Lane strategy is a landed BattleSim change
  with its own goldens).
- Rendering is **explicitly out** (a later, separate phase consuming `ResolveTraced` + meta events; never feeds the sim).

## Out of scope here (later phases / separate efforts)

- **Rendering** — replay `ResolveTraced` frames + meta events for the eyes; never authoritative (binding §A.2).
- **Async "ghost" multiplayer** and a server-authoritative leaderboard (binding §A.4); the record + `Verify` design
  already enable client-side re-sim of a rival's build.
- **Cross-machine reproducibility gate** — deferred until server-side verification is wanted (BattleSim §14); fixed-
  point `Fx` makes it plausible but it is unproven.
- **Endless-mode scaling** past year 33 (the hook exists; indefinite scaling is deferred).

*Built to `docs/seam-meta-spec.md`; bends to `docs/battlesim-spec.md` (battle) and `../TabletopEngine/docs/engine-
reference` (engine). Prove the spine first; permanent gates every slice; golden records re-pinned only via PR with
justification; build-log hand-off per slice. No implementation until Slice I0 opens in the new game repo.*
