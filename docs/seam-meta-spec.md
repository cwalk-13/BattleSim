# Seam + meta — specification (v0.1, draft)

The glue between the two halves of the game, and what the **meta** half must be. BattleSim (the battle half) is
**built and its contract is LOCKED**; TabletopEngine (the meta half) is **frozen**. This spec defines the third
thing — the **orchestrator / seam** that stitches them into one deterministic, replayable, *verifiable* run — and
the shape of the 9 Kings meta authored as data on the engine.

> **Status.** First cut. The acceptance test it serves is the project's **9 Kings proof**: build and run *our own*
> 9 Kings on TabletopEngine (meta) + BattleSim (battle), end to end, and **re-verify a whole run in a second
> process**. The slice-by-slice path to get there is `docs/integration-build-plan.md`. **This is a spec; no
> implementation is written yet.** The implementation target is a **new, separate game repo** (the frozen engine
> as a git submodule, `Pcg32` copied) — not this repo and not the engine repo.

## Authority & sources

- **`docs/battlesim-spec.md` (v1.5) is authoritative for the battle half** — its §2 boundary, §10 types, and §11
  wave-defense outcome model are the contract this seam adapts to. The seam does **not** get to change them.
- **TabletopEngine's `docs/engine-reference/00–04` are authoritative for the engine** — this spec cites them for
  every engine fact (the play loop, `chooseNumber`, `GameRecord` / `Replay`, zones/counters, `DefinitionHash`,
  `GameJson.Hash`). Where this spec and the engine reference disagree about the engine, **the engine reference
  wins** — raise it, don't guess.
- **`docs/9-kings-reference.md` is the reproduction target**, not a build spec. Its **§A divergences are binding**
  (no in-battle input; speed is playback-only; Free2D v1; async deferred); its **§B items are resolved here or
  flagged**, never silently defaulted to the game.
- **`docs/autobattler-background.md`** is the settled "why" (candidate D: whole engine for meta, bespoke sim for
  battle, shared determinism kernel, thin orchestrator; re-entry = **mechanism A**).

When the BattleSim spec and this spec disagree about the battle, the BattleSim spec wins; when the engine
reference and this spec disagree about the engine, the engine reference wins. This spec owns only the **seam** and
the **meta game design**, and it bends to both authorities above it.

---

## 0. What this spec owns, and what it does not

**Owns:**
- The **orchestrator**: the outer loop that drives one continuous engine game and, at each battle point, extracts a
  `BattleSetup`, calls `BattleSim.Resolve`, and feeds the scalar result back into the meta (§3).
- The **roster → `BattleSetup` extraction**, including synergy/adjacency/level buffs **folded into each unit's final
  `UnitStats`** — BattleSim is synergy-agnostic, so *all* of this lives here (§4).
- **`RulesetHash`** — what it covers and how it is computed (§5).
- The **`RunRecord`** shape and the **end-to-end, second-process verification** flow (§7).
- The **9 Kings meta** as a data definition on the engine, at spec altitude (§2); the actual JSON is authored in the
  integration build plan.

**Does not own** (and must not touch): the battle simulation itself (BattleSim, locked); the engine runtime
(frozen); rendering (a later, separate phase consuming `ResolveTraced`, never feeding the sim); networking /
persistence beyond the record; any in-battle player input (binding §A.1).

---

## 1. The three parts and one orchestrator

```
   TabletopEngine (frozen)             Orchestrator / seam (this spec)              BattleSim (locked)
   one continuous engine game   ──►    drive the play loop; at a battle point:      Resolve(BattleSetup)
   = the whole 33-year run             • extract roster → BattleSetup          ──►  = BattleResult
   (3×3 board, cards, economy,         • derive battleSeed                          (deterministic, headless)
    lives, year counter)               • call BattleSim.Resolve
        ▲                              • answer the meta's chooseNumber               │
        │                                with PlayerLifeDamage (breachCount)          │
        └──────────────── scalar chooseNumber receiver ◄── PlayerLifeDamage ──────────┘
```

- **Mechanism A (locked, `autobattler-background.md` §5):** a run is **one continuous engine game**. The battle is
  not a separate engine game per year; it is a **pause** in the single run game, resolved out-of-engine by the
  orchestrator and fed back as **one scalar** via a `chooseNumber` choice. This gives a roguelike exactly one clean,
  replayable run record.
- The engine **cannot** host the battle (no tick loop, integer-only state, discrete-graph space, no runtime
  entity create/destroy — `autobattler-background.md` "Why the engine cannot run the battle"). The orchestrator is
  the only component that knows about **both** domains; the engine never calls out to C#, so an outer loop sequences
  the two.
- The orchestrator is **thin** (~a few hundred lines + record types) and **pure**: no wall-clock, no ambient RNG, no
  `Dictionary`/`HashSet` in anything that reaches the record, no threads. All battle randomness is BattleSim's
  internal PCG streams seeded from the derived `battleSeed`; all meta randomness is the engine's single in-state
  PCG. The orchestrator introduces **no new RNG of its own**.

---

## 2. The meta game, modeled on the engine (spec altitude)

The 9 Kings meta is authored as a **pure JSON `GameDefinition`** (engine reference 00 §1, 03). No per-game code.
The mapping below is the contract the integration plan authors against; it is deliberately at "what the engine
models" altitude, not the final JSON.

| 9 Kings concept (`9-kings-reference.md`) | Engine modeling (`engine-reference` 00 glossary, 03 §zones/counters) |
| --- | --- |
| The **3×3 kingdom board** (9 plots) | A `slots` zone `board` with `slots: 9`, `active: true` (so placed-card triggers are live). Plot *n* = slot *n*. |
| A **placed card / building / tower** | An `Entity` in a `board` slot; its `def` is the card archetype; a per-entity `level` counter (start 1, max 3; "Ingenious" raises the cap). |
| **Same-type-on-occupied = level up** | A `placeCard` action whose effect either moves a card into an empty slot or bumps the occupant's `level` counter (cap 3) when the type matches. |
| **Hand** (draft down to 2/turn) | A `per: player` `hand` zone (`owner` visibility); `draft` / `discardToWell` actions; a per-year "play down to 2" rule (all on year 33). |
| **Gold economy** (reroll +10, merchant 30/+15, well 9, mercenaries 1 unit/gold) | A `gold` player counter; actions `reroll`, `buyMerchant`, `discardToWell`, `hireMercenary` adjust it. Mercenaries/looted cards → the **limbo pattern** (§9). |
| **Lives pool** (lose 1 per Capital breach; run loss on breach in year 33) | A `lives` player counter (start = a defined pool, §10); decremented by the battle re-entry (§3); run ends when `lives ≤ 0`, or on any breach during year 33. |
| **The year / run clock** (33 years → Endless) | A `year` game counter (start 1) advanced once per year in flow; `year == 33` is the final battle; a run that survives → Endless (hooked, scaling deferred, §10). |
| **9 kings as factions** (9 cards + 9 perks + decrees each) | Each king is **data**: a set of card archetypes + perk/decree entities. A run faces a rotating subset of attacking kings; which kings → which cards can enter (deferred detail, §10). |
| **Per-plot damage telemetry** | Reproducible from `BattleResult.UnitFates[].Kills` aggregated per source plot (optional view output; never feeds the sim). |

**Battle stats do not live in the engine definition.** Every engine numeric field is `int` and there is no vector
(`autobattler-background.md`); HP/atk are `long` and range/speed are `Fx` in BattleSim. So the engine models **card
identity, level, placement, economy and lives** — *not* the battle stat values. The mapping (archetype, level,
board context) → final `UnitStats` is the **seam's ruleset data** (§4, §5). The engine is the meta's rules; the
seam is the battle-stat interpretation of the meta's board.

**The run flow, per year** (engine flow phases; agent or scripted line drives the Turn/Choice decisions):
draft → place/discard down to hand-2 → **battle re-entry** (§3) → apply life loss → rewards (loot a card from the
defeated king + gold) → advance `year`. Year 33 forces playing all cards and is a hard-loss-on-breach.

---

## 3. The battle re-entry seam (mechanism A)

This is the load-bearing join. The meta **requests** a battle and **receives one scalar**; the orchestrator does
everything in between.

### 3.1 How the meta asks for a battle

At the point in a year's flow where the fight happens, the meta definition does two things, in order:

1. **`emit battleRequested`** — a game-declared event (engine 02 §10, 03 `emit` op) carrying the payload the seam
   needs to identify the fight: `{ year, attackingKing, battleIndex }`. `emit` changes no state and never fails; it
   is the orchestrator's **fence** — "the next decision is a battle."
2. **`chooseNumber`** — the re-entry choice (engine 03 §choice ops): `{ op:"chooseNumber", min:0, max:<breachBound>,
   bind:"livesLost", who:"<player seat>", prompt:"BATTLE:<year>" }`. Its options are each integer in `0..breachBound`
   (engine 02/03); the bound must be **≥ any possible breach count** (safe choice: `UnitCeiling`), so the real
   answer is always a legal option. The bound bites nothing else — the seam guarantees `breachCount ≤ breachBound`
   (§4, §6).

The meta then **applies** the bound number: `lives -= livesLost`, check run-end. That is all the engine knows about
the battle — a single number arrived and lives went down.

### 3.2 How the orchestrator answers it

The orchestrator drives the engine's standard play loop (engine 02 §1). It is **omniscient** (it holds the full
`GameState`, which is correct for an orchestrator — engine 02 §7), so it reads the board directly. When it sees the
`battleRequested` event in an `ApplyResult.Events` stream, the **next** `Decision` is the paired `chooseNumber`
(`Decision.Player` = the seat, `Prompt` = `"BATTLE:<year>"`). The orchestrator, acting as the decision-maker for
*that one choice*, does:

```
on battleRequested(year, attackingKing, battleIndex):
    setup   = ExtractBattleSetup(preBattleGameState, year, attackingKing, battleIndex)   // §4, pure
    result  = BattleSim.Resolve(setup)                                                   // locked, deterministic
    livesLost = result.PlayerLifeDamage                                                  // = breachCount (§6)
    record the round attestation { year, battleSeed, result.FinalStateHash, livesLost }  // §7
    answer the chooseNumber with { type:"choose", args:{ pick: livesLost.ToString() } }  // engine 02 §4/§6
```

The breach count **is** the scalar mechanism A receives. The orchestrator never injects per-unit state back into the
meta (HP resets each battle — locked); only the one number.

### 3.3 Battle-seed derivation

The battle seed is **derived deterministically**, never drawn fresh. BattleSim already owns the derivation
(`BattleSeed.Derive(runSeed, round, battleIndex)` → `U64(SHA256(…))`, little-endian — Slice 0 / BattleSim spec §2):

```
battleSeed = BattleSeed.Derive(runSeed = metaSetup.Seed, round = year, battleIndex)
BattleSetup.Seed = battleSeed      // BattleSetup.Seed is ALREADY the derived seed (BattleSim §10)
```

`runSeed` is the meta `GameSetup.Seed`. Because it flows from the one run seed, the whole run's battles are a pure
function of the run seed + the board states the meta produced — which is exactly what makes a run re-simulable (§7).

---

## 4. Roster → `BattleSetup` extraction (`ExtractBattleSetup`)

A **pure, deterministic** function of the pre-battle `GameState` (+ year/king/index). This is where 9 Kings' board
becomes a battle, and where **all synergy/adjacency/level math happens** — BattleSim receives final stats.

**Inputs:** the omniscient pre-battle `GameState` (board slots, each placed card's `def` + `level` counter, player
perks/decrees, `gold`, the attacking king for the year), plus the seam-owned **ruleset data** (§5).

**Outputs:** a `BattleSetup` (BattleSim §10): `Seed` (§3.3), `RulesetHash` (§5), `Units`, `Structures`, `Params`.

**Steps (all deterministic, ascending-slot order, no RNG):**

1. **Defender roster (team A / 0):** for each occupied `board` slot (ascending slot index), read `(archetype, level)`.
   Look up the archetype's **base `UnitStats`** in the ruleset data; apply the **level curve** for `level`; then
   apply **adjacency + synergy buffs** computed from the whole board (trait counts, adjacency from the slot graph).
   The **fully-buffed result is the unit's final `UnitStats`** (BattleSim never sees the base stats or the buff
   rules). Troops → `UnitSpec`; towers/Capital/walls → `StructureSpec`.
2. **The Capital** is the defender's `IsCastle` `StructureSpec` — **indestructible** (BattleSim §11), and authored
   **with a `Weapon`** so it auto-fires at attackers (9 Kings' "Capital hurls boulders"; auto-fire only, binding
   §A.1). It is both the breach objective and a ranged defender; being `IsCastle` makes it untargetable/invulnerable
   while its `Weapon` still fires.
3. **Attacker wave (team B / 1):** the year's attacking king's wave, scaled by the **escalation curve** (per-year
   HP/count growth — a ruleset-data function of `year`; §10 flags the exact curve). Each attacker resolved to final
   `UnitStats` the same way. Attackers advance toward the Capital and breach on arrival (BattleSim §7/§11).
4. **Grid → deployment positions:** map each board slot to a 2-D deploy `Pos` in the arena. v1 convention: the three
   board **rows map to three bands in `y`**; the Capital sits at the defender's back edge; attackers enter from the
   **opposite edge** and advance toward the Capital (§8). Positions are exact `Fx` (authored via `Fx.FromFraction`,
   never `FromDouble`-on-data, so every extraction is byte-identical — BattleSim Fx-v2 rule).
5. **`BattleParams`:** `Movement = Free2D`, `Targeting = NearestSticky` (BattleSim v1 defaults; §8), `TickHz`,
   `MaxTicks`, `SuddenDeathTick`, arena size, `UnitCeiling`, `RetargetEveryTicks`, `DamageVariancePct` — all from the
   ruleset data (so they are covered by `RulesetHash`, §5). Summoners/producers carry a `SpawnSpec` resolved exactly
   like a starting unit (BattleSim summoning spec §3/§10) — the meta authors a summoner as data; BattleSim does the
   spawning.

**Determinism rules the extraction must obey** (or the run stops being re-simulable):
- Iterate the board by **ascending slot index**; iterate traits/synergies in a **fixed declared order**; **no
  `Dictionary`/`HashSet`** anywhere a value reaches the stats. Tiebreaks by slot index, never by hash-set order.
- All arithmetic is **integer / `Fx` fixed-point**; obey the **JIT-SHAPE GUARD** (hoist arithmetic into named locals
  before any record constructor / method arg in a hot loop — BattleSim Fx-v2 entry). The extraction builds many
  `UnitSpec`/`StructureSpec` records; this is exactly the shape that miscompiled.
- The function is **pure**: same `GameState` (+ year/king/index) + same ruleset data ⇒ byte-identical `BattleSetup`
  ⇒ (BattleSim determinism) byte-identical `BattleResult`. This is the property §7 verification rests on.

---

## 5. `RulesetHash` — scoping the battle rules

`RulesetHash` (a field on `BattleSetup`, BattleSim §10) is **as load-bearing as the sim version**: it scopes
leaderboards. Two runs are comparable only if they were resolved under the **same battle rules**, and `RulesetHash`
is the single token that proves it.

**It covers** (everything outside the seed and the board that can change a battle outcome):
- The **ruleset data blob**: archetype base `UnitStats`, level curves, synergy/adjacency buff tables, the attacker
  escalation curve, and the `BattleParams` defaults (movement model, tick rate, caps, variance, arena).
- The **`ExtractBattleSetup` contract version** (the extraction logic is part of "the rules").
- The **BattleSim sim version** (the sim contract identity — the hash moves when combat behavior changes; BattleSim
  re-pins goldens deliberately, so the sim version is the tag for "which combat math").

**How it is computed:** a canonical serialization of the ruleset data (sorted keys, UTF-8, no indentation —
mirroring the engine's `GameJson.Hash` discipline, engine 00 §2) **SHA-256**, little-endian throughout, combined
with the extraction-contract version string and the sim-version string. Same discipline as every other hash in the
project: explicit little-endian, no `BitConverter`, no machine-endian, no float-dependent bytes (the ruleset data is
integers/ratios authored exactly).

**The leaderboard bucket key** is the triple **(engine `DefinitionHash`, `RulesetHash`, sim version)** — the engine
`DefinitionHash` scopes the *meta* rules (engine 02 §9), `RulesetHash` scopes the *battle* rules. A record whose
triple does not match the verifier's is not "wrong", it is **a different game** — reject it from the board, don't
cross-check it.

---

## 6. The win model at the seam (recap; authority is BattleSim §11)

The reconciled **asymmetric wave-defense** model (BattleSim §11, settling `9-kings-reference.md` §B.1):

- **Team A (0) = defender/player**, owns the indestructible Capital; **team B (1) = attacking wave**.
- Outcome is **`Cleared`** (no attacker ever breached — covers both "wave killed" and "timed out, none breached") or
  **`Breached`** (≥ 1 attacker reached the Capital). **No draw, no enemy castle.**
- **`PlayerLifeDamage = breachCount`** — the exact number of attackers that reached the Capital. This is the scalar
  the orchestrator feeds the `chooseNumber` (§3). `Cleared ⇒ 0`.
- The **life pool / cap and the year-33 hard-loss are the META's concern**, applied on re-entry (the `lives` counter
  and the run-end rule, §2) — BattleSim only reports the breach count. `breachCount ≤ UnitCeiling` bounds the
  `chooseNumber` range (§3.1).

The seam adds nothing to this model; it only **routes** the scalar. The Capital-as-armed-indestructible-breach-
objective (§4 step 2) is the one modeling choice the seam makes to stay faithful to 9 Kings' attacking Capital while
honoring the reconciled "indestructible breach objective."

---

## 7. The `RunRecord` and end-to-end verification

The whole point: a run is **re-simulable and tamper-evident in a second process**. The record bundles the engine's
own replayable record with per-battle attestations; verification replays the meta **and independently re-sims every
battle**, cross-checking the two.

### 7.1 Shape

```csharp
public sealed record RunRecord(
    // --- identity / scoping (the leaderboard bucket key, §5) ---
    string EngineDefinitionHash,       // scopes the META rules   (engine 02 §9)
    string RulesetHash,                // scopes the BATTLE rules (§5)
    string SimVersion,                 // BattleSim contract identity

    // --- the meta half: the engine's own replayable record (engine 02 §9) ---
    GameRecord MetaRecord,             // (DefinitionHash, GameSetup{Seed,Options}, Actions, Checkpoints)
                                       //   Actions INCLUDE the per-battle chooseNumber answers (the breach counts)

    // --- the battle half: one attestation per fought battle, in year order ---
    ImmutableArray<RoundAttestation> Rounds);

public sealed record RoundAttestation(
    int Year, int BattleIndex,
    ulong BattleSeed,                  // = BattleSeed.Derive(runSeed, year, battleIndex) — derivable, stored for legibility
    string FinalStateHash,             // BattleResult.FinalStateHash expected for this battle
    int PlayerLifeDamage);             // = breachCount; MUST equal the MetaRecord's chooseNumber answer for this battle
```

`MetaRecord` alone reproduces the meta **byte-identically** (engine guarantee, 02 §9) — but only because it replays
the *logged* breach-count answers. That is **not enough for a leaderboard**: a cheater could log false answers. The
`Rounds` attestations are what make the record **auditable** — each one is re-derivable from scratch.

### 7.2 Verification flow (second process — the proof)

```
Verify(runRecord, metaDefinitionFolder, rulesetData, sim):
  1. Scope:  assert runRecord.EngineDefinitionHash == engine.DefinitionHash(metaDefinition)   // same meta rules
             assert runRecord.RulesetHash         == RulesetHash(rulesetData, sim)             // same battle rules
             assert runRecord.SimVersion          == sim.Version                               // same combat math
             (any mismatch ⇒ "different game": reject, do not cross-check)

  2. Meta replay:  result = engine.Replay(runRecord.MetaRecord)                                // engine 02 §9
                   assert result.DivergedAt == null                                            // meta reproduces exactly

  3. Battle audit (the independent recomputation):  step the same action list again; at each
     battleRequested fence, from the PRE-battle replayed GameState:
         setup     = ExtractBattleSetup(stateᵢ, year, king, battleIndex)     // §4, pure — recomputed, not trusted
         reResult  = sim.Resolve(setup)
         attest    = runRecord.Rounds[k]
         assert reResult.FinalStateHash   == attest.FinalStateHash           // the battle really produced this
         assert reResult.PlayerLifeDamage == attest.PlayerLifeDamage         // breach count is honest
         assert attest.PlayerLifeDamage   == (the chooseNumber answer logged in MetaRecord for this battle)
                                                                              // the meta was fed the honest number
     (mismatch ⇒ the record is forged/divergent; localize to this Year/BattleIndex)

  4. Outcome:  assert the replayed meta Result (survived campaign? final lives/score) matches the claim.
     Clean ⇒ the run is verified: leaderboard-admissible under this bucket.
```

Step 2 is the engine's job (meta reproduces). Step 3 is BattleSim's job (each battle reproduces **and** the number
fed to the meta was the honest breach count). Together they are **leaderboard verifiability end to end** — the
property `autobattler-background.md` and BattleSim's whole determinism design exist to deliver, now closed across
both halves. Because every battle is a pure function of (runSeed, pre-battle board, ruleset), and the pre-battle
board is itself a pure replay of the meta, the entire run reduces to **(meta definition, ruleset data, run seed,
the action list)** — nothing else can move an outcome.

> **A subtlety worth stating.** The logged `chooseNumber` answers are *inputs* to the meta replay, so step 2 alone
> trusts them. Step 3 is what removes the trust: it **recomputes** each answer from the board the meta itself
> produced and asserts equality. This "trust-replay, then audit each battle" split is deliberate — it keeps the
> meta replay a vanilla `engine.Replay` (no engine change, frozen) while still catching a doctored battle result.

---

## 8. Resolved: §B.2 / §B.3 (targeting, lanes, entry) + the Lane-promotion flag

The brief required these resolved here, because they can feed back into BattleSim. **Resolution for v1 (Free2D):**

- **§B.3 — enemy entry.** Attackers enter from **one fixed side** — the arena edge **opposite the Capital** — and
  advance toward the Capital (BattleSim §7 attacker objective). **No strict rows:** Free2D imposes no lane
  constraint, so units may drift across rows via separation and nearest-target pursuit. The 3-floor structure of
  9 Kings is **approximated** by deployment band (§4 step 4) + advance direction, which is the binding Free2D
  decision (`9-kings-reference.md` §A.3, §6). Multi-side entry is **not** v1.
- **§B.2 — targeting.** **Nearest-enemy, sticky** (`TargetingRule.NearestSticky`, BattleSim v1), by Euclidean
  squared distance, tiebreak ascending slot index, re-evaluated on the `RetargetEveryTicks` cadence (BattleSim
  Slice 1 targeting). **Cross-row is allowed** (a consequence of Free2D + nearest). The **Capital targets the
  nearest enemy unit** as an armed tower (§4 step 2, BattleSim Slice 3 "armed towers target the nearest enemy
  unit"); it is never itself targetable (indestructible, §6).

**The one BattleSim follow-up this could force — flagged, not taken.** If a fidelity comparison against the real
game (integration plan, Slice I5) shows **lane discipline materially changes outcomes** — front-line tanks must
hold their row, ranged must snipe down a lane rather than across the field, cross-row drift misrepresents the fight
— then **promote `Lane` (and/or `Side1D`) from stub to a real `IMovementStrategy`** (BattleSim Slice 4 left the
interface + stubs exactly for this; `9-kings-reference.md` §6 calls it "the fidelity path"). That is a **BattleSim**
change (a new movement strategy + its goldens), not a seam change — the seam would only switch `BattleParams.Movement`.
The integration plan makes this an **evidence-gated checkpoint**, so the call is made against a side-by-side
comparison, never speculatively. §B.4 (lives count) and §B.5 (escalation curve) are **meta/ruleset** tuning, parked
in §10.

---

## 9. Standing disciplines (encode in every seam/meta slice)

1. **TabletopEngine stays FROZEN.** The meta is **data**. If the meta needs something the op vocabulary lacks, it is
   a **gated, logged decision** (author-around first; else a general, op-tested, recorded vocabulary change in the
   engine's `docs/vocabulary-changes.md` discipline, engine 00 §6) — **never a hand-edit of engine `src/`**. The
   engine proved game-generality by authoring a second game with zero `src/` changes; the meta must meet the same
   bar.
2. **BattleSim's contract is LOCKED.** The seam **adapts to** `BattleSetup` / `BattleResult` as given (BattleSim
   §10). A desire to change the battle is a BattleSim spec change with its own slice + goldens, not a seam shortcut.
3. **The JIT-SHAPE GUARD applies to all new orchestrator/seam C#.** Hoist arithmetic into a named local before any
   constructor/method argument in a hot/tiered loop (BattleSim Fx-v2 entry; the `ExtractBattleSetup` roster loop is
   the prime risk, §4). Carry a guard test for the seam if its build loop tiers up.
4. **Determinism substrate is shared, not reinvented.** `Pcg32` is the engine's generator **copied** (never
   referenced); battle seeds derive via `BattleSeed.Derive` (§3.3); the orchestrator adds **no RNG** of its own;
   every hash is canonical SHA-256, explicit little-endian, no `BitConverter`; no `Dictionary`/`HashSet` touches the
   record. The engine's one in-state PCG drives all meta randomness; BattleSim's two streams drive all battle
   randomness; the two never mix.
5. **No runtime entity creation on the engine (v1).** The engine cannot create/destroy entities at runtime (engine
   00 glossary). **Meta-side** generation — mercenaries bought with gold, a card looted from a defeated king — uses
   the engine's **pre-allocation / limbo pattern** (a hidden supply zone seeded in setup; a `move`/`refill` out of
   it activates one), consistent with the finite/curated-pool decision (`autobattler-background.md` §6). Confirm the
   exact pattern against the engine's own entity-creation guidance when authoring (Slice I3). **Battle-side**
   summoning is unaffected — it lives entirely in BattleSim (summoning spec §10).
6. **No in-battle input; speed is playback-only** (binding §A.1/§A.2). `Resolve` stays a pure function of
   `BattleSetup` + seed; the record has no input timeline.

---

## 10. Open / deferred (resolve in the integration plan or a later phase)

- **§B.4 — lives pool size** and perk modifiers: a ruleset/meta tuning constant; pick a default, tune via the
  engine's `BalanceLab` over simulated runs (engine 04).
- **§B.5 — wave-escalation curve** (per-year HP/count): a ruleset-data function of `year`; author a first curve,
  tune via `BalanceLab`. Affects §4 step 3.
- **King rotation / which-kings-gate-which-cards**: the rotating-attacker + card-pool rule (`9-kings-reference.md`
  §2); data detail for the meta authoring slice.
- **Endless mode** past year 33: the run hook exists (`year` counter); the indefinite scaling is deferred.
- **Async "ghost" multiplayer** (re-sim a rival's build against yours): the record + verification design already
  enables it (a `RunRecord` is a build+seed anyone can re-sim), but it needs a server and is **out of v1 scope**
  (binding §A.4). v1 is client-side; leaderboards are trust-based-plus-auditable via §7, not server-authoritative.
- **Cross-machine reproducibility**: BattleSim's fixed-point `Fx` removed `double` from the sim, so cross-machine
  agreement is now *plausible*; a cross-machine gate (and the engine's own cross-machine story) is **deferred until
  server-side verification is wanted** (BattleSim spec §14).
- **Rendering**: a view replays `ResolveTraced` frames and the meta's events; **never feeds the sim** (binding
  §A.2). Last phase.

---

## Related documents

- `docs/battlesim-spec.md` (v1.5) — the locked battle contract (**authority** for the battle half).
- `docs/battlesim-summoning-spec.md` — battle-side summoning (engine-free).
- `docs/9-kings-reference.md` — the reproduction target (§A binding divergences; §B open items resolved/flagged here).
- `docs/autobattler-background.md` — the settled architecture (candidate D; mechanism A).
- `../TabletopEngine/docs/engine-reference/00–04` — the engine, **as built** (**authority** for the engine half).
- `docs/integration-build-plan.md` — the slice-by-slice path to the 9 Kings proof (companion to this spec).

*v0.1 — first cut. Defines the orchestrator/seam, the 9 Kings meta modeling, `ExtractBattleSetup`, `RulesetHash`,
the `RunRecord`, and the second-process verification flow; resolves `9-kings-reference.md` §B.2/§B.3 for Free2D v1
and flags the Lane-promotion follow-up. Bends to `battlesim-spec.md` (battle) and the engine reference (engine)
wherever they speak.*
