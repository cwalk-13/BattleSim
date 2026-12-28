# Meta authoring spec — the 9 Kings meta as a TabletopEngine `GameDefinition`

The concrete, buildable authoring design for the **meta half**: how 9 Kings' kingdom-building loop is expressed as
a pure JSON `GameDefinition` on the frozen engine. This is the doc **Slice I3 of `integration-build-plan.md` builds
against** — it sits one altitude below `seam-meta-spec.md` §2 (which is "what the engine models") and one above the
final JSON (the actual section files, authored in the slice).

> **Status.** First cut, written against the engine **as built** (`../TabletopEngine/docs/engine-reference/03-authoring.md`,
> verified there against `OpCatalog` and the parser). No JSON is authored yet. This resolves the concrete modeling
> questions §2 of the seam spec left at altitude, and flags the genuine forks as **open decisions (§6)** rather than
> defaulting them.

## Authority & sources

- **`seam-meta-spec.md` is the authority for the seam and the meta-at-altitude.** Where this doc refines its §2
  sketch (notably the board model, §4.A), it says so and states the knock-on to the seam; the seam spec is a v0.1
  draft and its §2 explicitly invites this fleshing. Where this doc and the seam spec disagree about the *seam*
  (extraction, `RulesetHash`, `RunRecord`, `Verify`), the seam spec wins.
- **`../TabletopEngine/docs/engine-reference/00` + `/03` are the authority for the engine.** Every op, section,
  zone/counter/ability shape, and gotcha below is from there. Where this doc and the engine reference disagree, the
  **engine reference wins** — raise it, don't guess.
- **`battlesim-spec.md` (v1.5, LOCKED) is the authority for the battle.** The engine models no battle stats; see §1.
- **`9-kings-reference.md` is the reproduction target.** Its §A divergences are binding (no in-battle input; the
  Capital auto-fires; Free2D v1).

---

## 1. The division of labor (read this first)

The single most important thing to get right: **the engine definition models the *kingdom*, not the *fight*.** Three
components, one hard line between them.

| Lives in | Owns | Built with |
| --- | --- | --- |
| **Engine meta definition** (this doc) | Card identity, placement on the 3×3 board, plot **level** (cap 3), the **gold** economy, the **hand**/draft, the **lives** pool, the **year** clock, run-end, loot + mercenaries (limbo), and the **battle fence** (request a battle, receive one scalar, apply it to lives). | Pure JSON, authored via the MCP server (§2). |
| **Seam / orchestrator** (`seam-meta-spec.md`, C# in the game repo) | `ExtractBattleSetup` (board → `BattleSetup`, **folding level + adjacency + synergy into final `UnitStats`**), `RulesetHash`, battle-seed derivation, `RunRecord`, `Verify`. | Hand-written C#; **the MCP server cannot build this.** |
| **BattleSim** (`battlesim-spec.md`, LOCKED) | The fight itself, and the enemy wave. | Bespoke tick-sim. |

Consequences that drive every decision below:

- **No battle stats in the engine.** Every engine numeric field is `int`; there is no vector, no `Fx`. HP / attack /
  range / speed / attack-speed never appear in the definition. The definition carries **card identity, level,
  placement, economy, lives** — the seam turns `(archetype, level, board context)` into final `UnitStats`
  (`seam-meta-spec.md` §4). **Synergy and adjacency *buff math* are the seam's job, not the engine's.** The meta
  spike proved the engine *can* compute a trait buff; the locked design puts it in the seam anyway, because that is
  where the `long`/`Fx` stats live. The engine only needs to know *what is on the board and at what level*.
- **The enemy is not a seat.** The attacking king is data the orchestrator reads and the escalation curve scales; it
  never takes a turn in the engine game. So the engine game is **single-seat** (§3, §6 — one unknown to verify).
- **The battle is a pause, not a sub-game.** One continuous engine game per run (mechanism A). The fight is a
  `chooseNumber` the orchestrator answers with the breach count (§4.B).

## 2. Should we use the MCP server? — yes, for this half

The `TabletopEngine.Mcp` **Job B** server (M0–M3, V1 complete) is purpose-built for exactly this half: it *builds
and tunes a game definition*. The meta **is** a `GameDefinition`, so it is the right tool for authoring, validating
and tuning the JSON — and **nothing else in the build is.** Precisely:

- **Use it for the meta definition (Slice I3) and tuning (Slice I5).** Its discovery tools (`describe_vocabulary`
  from `OpCatalog`, `describe_events`, `describe_diagnostics`, `get_schema`) are how to author against the *real*
  vocabulary instead of from memory; its edit-at-path + re-validate loop is the "vibe-code a card, see the
  path-precise diagnostic" grain; `fuzz`/`scenario`/`balance` are the correctness and tuning nets the integration
  plan already mandates (validate-clean + fuzz-clean + pinned golden meta record; `BalanceLab` for the lives count
  and escalation curve in Slice I5).
- **Do not expect it to build the seam.** `ExtractBattleSetup`, `RulesetHash`, `RunRecord`, `Verify`, the
  orchestrator, and the ruleset data are hand-written C# in the game repo (Slices I0–I2, I4). Job B is *author-of-
  data*, not player and not orchestrator; Job A (the play tools) is a deferred, unbuilt seam and we don't need it.
- **The MCP `fuzz` answers the battle fence *randomly* — and that is the point.** `Simulator.Fuzz` drives the meta
  with `RandomAgent`, so the `chooseNumber(0..UnitCeiling)` battle fence gets a *random* breach count, not a real
  battle result. That is exactly what proves the meta is robust to **any** outcome the orchestrator could feed it
  (lives drain correctly, run-end fires, components conserve) without the sim in the loop. The real battle join is
  tested by the integration gates' second-process `Verify`, not by the meta fuzz.

**Two caveats to settle before relying on it (both are open decisions, §6):**

1. **Golden-hash stability vs. the archetype-abilities bug.** The server's known carried-forward issue: engine
   `WriteDefinition → ReadDefinition` is **not idempotent for archetype games that carry `abilities`** (it
   re-appends inherited abilities, so any save→reopen moves the `DefinitionHash`). The 9 Kings meta is archetype-
   heavy *and* ability-heavy, and the integration plan **pins the meta's `DefinitionHash`** as part of the
   leaderboard bucket key (`EngineDefinitionHash`). An unstable hash breaks that. Decide the strategy before
   authoring (§6.1).
2. **`validate: true` ≠ correct.** Engine validation is a representative slice (scope errors, most in-effect
   references, `invoke` names, and `checks.expect` are **not** caught). So `validate` passing means "structurally
   sound"; **`fuzz` is the real correctness net.** Author every mechanic with an `invariant` and a `scenario`, not
   just a clean validate.

Running it: the server is stdio, in-process over the frozen engine. Point it at the **game repo's** definition
folder (the meta is *data*, so it may live in the game repo without touching the engine) and author there;
`save_workspace` writes the clean file map back.

---

## 3. The definition, section by section

Sections below use the engine's section model (`03-authoring.md` §1). Ids are illustrative. "⚠" marks a spot that
depends on an open decision (§6).

### `game` — identity and seats

```json
{ "game": { "id": "ninekings", "name": "Nine Kings (meta)", "version": "0.1.0", "schema": 1,
  "seats": ["crown"],
  "kinds": ["plot", "card", "mercenary"] } }
```

- **One seat, `crown`** — the player. The enemy is never a seat (§1). ⚠ A 1-seat game is untried on this engine
  (all eight shipped games are 2–3 seats); **verifying a single-seat game loads, plays and fuzzes is Slice I0's
  first job** (§6.3). `$opponent` is unavailable at one seat — we never need it.
- **kinds:** `plot` (the 9 board spaces), `card` (everything placeable/draftable), `mercenary` (generic hire units).

### `counters` + `counterGroups`

| Counter | Scope | start / max | Role |
| --- | --- | --- | --- |
| `gold` | player | 0 / — | The economy. |
| `lives` | player | ⚠ pool (§6.4, e.g. 5) / — | Lost per Capital breach; run ends at 0 or on a year-33 breach. |
| `year` | game | 1 / 34 | The run clock; `year == 33` is the final battle. |
| `rerollCount` | player | 0 / — | Drives the escalating reroll price (+10 each). Reset each year. |
| `merchantCount` | player | 0 / — | Drives the escalating merchant price (30 / +15). |
| `level` | **entity** | 1 / 9 | Per-**plot** level. Cap-3 is enforced as a *rule* (§4.A), not as the counter `max`, so a perk ("Ingenious") can lift it to 9 without redeclaring the counter. |
| `breaches` | game | 0 / — | Scratch: the breach count the orchestrator just returned (optional, for telemetry/invariants). |

No battle-stat counters (§1). `counterGroups` is only needed if a cost or `chooseCounter` spans several currencies;
9 Kings has one currency (`gold`), so a group is likely unused in v1.

### `zones`

| Zone | `per` | layout | active | visibility | Role |
| --- | --- | --- | --- | --- | --- |
| `board` | shared | `list` | **true** | public | Holds the 9 **plot** entities. `active` so placed cards' abilities (if any meta-side) are live; the plots themselves carry the `level` counter. See §4.A for why plots are entities, not raw slots. |
| `hand` | player | `list` | false | owner | The drafted cards you place/discard down to 2 (0 on year 33). |
| `offer` | player | `slots` (N) | false | owner | The draft/shop row; refilled from `deck`, reset by `reroll`. |
| `deck` | player | `stack` | false | hidden | Your king's draw pile (finite, curated). |
| `well` | shared | `list` | false | public | Discard-to-well sink (→ +9 gold). |
| `discard` | shared | `list` | false | public | Consumed cards (e.g. the card spent to level a plot). |
| `supply:<king>` | shared | `stack` | false | hidden | **Limbo** (§4.C): each king's 9 lootable cards, pre-seeded, drawn on a win. |
| `mercs` | shared | `stack` | false | hidden | **Limbo**: generic mercenary units, pre-seeded, moved to `board` by `hireMercenary`. |

### `archetypes` + `entities`

Archetypes carry the **card-type templates** and the **king groupings**; entities are the concrete cards and the 9
plots. ⚠ Whether abilities live on archetypes or directly on entities is gated by the idempotence decision (§6.1).

```json
{ "archetypes": {
  "troop":       { "kind": "card", "props": { "cardType": "troop" } },
  "tower":       { "kind": "card", "props": { "cardType": "tower" } },
  "building":    { "kind": "card", "props": { "cardType": "building" } },
  "tome":        { "kind": "card", "props": { "cardType": "tome" } },
  "enchantment": { "kind": "card", "props": { "cardType": "enchantment" } },
  "capital":     { "kind": "card", "props": { "cardType": "capital" } },
  "kingNothing": { "props": { "king": "nothing" } }
} }
```

- A card is `{"extends": ["troop", "kingNothing"], "props": { … }}`. `cardType` is what §4.A's "same type on
  occupied = level up" compares; `king` is what gates which cards a defeated king yields and which the player starts
  with. Props the **seam** reads to build stats (a stat-table key, the trait tags for synergy) are also fixed
  `props` here — the engine ignores them, the seam looks them up (`seam-meta-spec.md` §4).
- **Plots** are nine entities (`plot1`…`plot9`), `kind: "plot"`, each carrying the `level` entity-counter and a
  fixed `pos` prop (its 0–8 index), created into `board` at setup. The seam reads a plot's hosted card + `level` +
  `pos` to build the defender roster in ascending `pos` order (this refines `seam-meta-spec.md` §4's "ascending slot
  index" to "ascending plot `pos`" — same determinism, see §4.A).

### `events` (game-declared)

```json
{ "events": {
  "battleRequested": { "fields": { "year": "number", "attackingKing": "text", "battleIndex": "number" } },
  "cardPlaced":      { "fields": { "player": "player", "card": "entity", "plot": "entity" } },
  "plotLeveled":     { "fields": { "player": "player", "plot": "entity" } },
  "cardLooted":      { "fields": { "player": "player", "card": "entity" } }
} }
```

`battleRequested` is the orchestrator's **fence** (`seam-meta-spec.md` §3.1): `emit` changes no state and never
fails, and the *next* decision is the paired `chooseNumber`. The others are for meta-side triggers (perks) and
`BalanceLab` metrics.

### `procedures`

Reusable effects run by `call`: `draftYear` (refill `offer`/`hand` for the year), `levelPlot` (bump + consume, §4.A),
`battleFence` (emit + chooseNumber + apply lives + run-end check, §4.B), `rewardWin` (gold + loot, §4.C). Procedures
may not recurse (a validated check).

### `actions`

| Action | slot | params (candidate-bound) | require | Effect |
| --- | --- | --- | --- | --- |
| `placeCard` | main | `card` ∈ `hand:crown`, `plot` ∈ `board` | plot empty **or** plot's card is same `cardType` and under the level cap (§4.A) | §4.A |
| `discardToWell` | main | `card` ∈ `hand:crown` | — | `move card → well`; `gain gold 9` |
| `reroll` | free | — | `gold ≥ 10 + 10·rerollCount` | pay; return `offer` to `deck`; `shuffle`; re-deal; `gain rerollCount` |
| `buyMerchant` | free | — | `gold ≥ 30 + 15·merchantCount` | pay; deal a merchant special into `offer`; `gain merchantCount` |
| `hireMercenary` | free | `plot` ∈ `board` (empty) | `gold ≥ 1` and `mercs` non-empty | `lose gold 1`; `move` one from `mercs`, `attach` to `plot` |

Candidate-binding (`03-authoring.md` §8) means "place this card on that plot" enumerates as one legal action per
(card, empty-or-same-type plot) pair — exactly the move set 9 Kings offers.

### `flow` — the 33-year loop with the fence

The load-bearing structure. Each year is three phases chained with `next`, looping back until `year > 33`:

```
draft  --(onEnter: call draftYear)-->  place  --(turns; endWhen hand==2, or ==0 on year 33)-->
battle --(onEnter: call battleFence; then call rewardWin; then year++)-->  back to draft
```

- **`place`** is the only phase with a `turns` loop (the seat's placement/discard actions). Its `endWhen` is
  `hand == 2` (`{"lte": [{"count": {"zone": "hand:crown"}}, 2]}`), **or `hand == 0` when `year == 33`** (an `any`
  over a year check) — 9 Kings' "play all cards before the final battle."
- **`battle`** carries the fence in **`onEnter`** (not `onExit`). `onEnter` is documented to run inside the loop and
  **may pause on a choice** — and the fence's `chooseNumber` is a pause. ⚠ Whether `onExit` may also pause is not
  documented; putting the fence in a dedicated `battle` phase's `onEnter` sidesteps the question (§6.5).
- **Run-end** via `flow.endWhen` (any true ends the game): `lives == 0`, **or** `year > 33` (survived → win; Endless
  is the hook past here, deferred). The year-33 **hard loss on breach** is handled inside `battleFence` (set `lives`
  to 0 if a breach happened on year 33, so the same `lives == 0` end-rule fires) — see §4.B.

### `setup`

`components` create the fixed pool (no runtime entity creation): the 9 `plot` entities into `board`; each king's
curated `deck` and lootable `supply:<king>`; the `mercs` pool, sized for the worst-case run (§6.4). `steps` run once
and **must not pause on a choice** — so deal the opening hand/offer in the `draft` phase's `onEnter`, not here.

### `scoring`

Single seat, so `scoring` reports the run result rather than ranking seats: a `survived` line (`year > 33` and
`lives > 0`) plus `lives` and `year` for a leaderboard score. `winner: "highest"`. (The real leaderboard key is the
seam's triple — engine `DefinitionHash`, `RulesetHash`, sim version; this score is the within-bucket number.)

### `checks`

- **`invariants`** (the real net — fuzz evaluates these after every action): `lives ≥ 0`; `gold ≥ 0`; every plot's
  `level` within its live cap; component conservation (cards accounted across `deck`/`offer`/`hand`/`board`/`well`/
  `discard`/`supply`); `year` within `1..34`. **Do not** rely on `checks.expect` — it is parsed but never evaluated.
- **`metrics`** (for `BalanceLab`, Slice I5): breach counts per year, gold spent, cards placed per type, final year
  reached, win rate over simulated runs.

---

## 4. The three hard mechanisms, worked

### 4.A Place-and-level — plots are entities, cards attach to them

**The problem with the seam spec's §2 sketch.** §2 models the board as a `slots` zone with "plot *n* = slot *n*".
But a `slots` zone's `move` **auto-takes the lowest empty slot** — the vocabulary has no "move to slot 5", so a
plain slots zone **cannot let the player choose which plot.** 9 Kings' placement is a free choice of plot, so we need
a different model.

**The model.** Nine **plot entities** sit in the active `board` zone (the Everdell worker-placement pattern). A card
is **attached** to the chosen plot; the plot carries the `level` counter. Placement is a candidate-bound action over
(card, plot):

```json
{ "id": "placeCard", "slot": "main",
  "params": { "card": { "zone": "hand:crown" }, "plot": { "zone": "board" } },
  "require": { "any": [
    { "not": { "exists": { "kind": "card", "hostedBy": "$plot" } } },                 // empty plot
    { "all": [                                                                         // same-type & under cap
      { "eq": [ { "prop": "cardType", "of": "$card" },
                { "prop": "cardType", "of": { "the": { "kind": "card", "hostedBy": "$plot" } } } ] },
      { "lt": [ { "counter": "level", "of": "$plot" }, 3 ] } ] } ] },
  "effect": { "op": "if",
    "cond": { "exists": { "kind": "card", "hostedBy": "$plot" } },
    "then": { "op": "call", "procedure": "levelPlot", "args": { "plot": "$plot", "card": "$card" } },  // bump + consume
    "else": { "op": "attach", "what": "$card", "to": "$plot", "zone": "board" } } }     // first card on the plot
```

`levelPlot` = `gain level to:$plot` (cap-3 is enforced above in `require`, so a perk can later relax the literal `3`
to a `level`-derived cap) + `move $card → discard` + `emit plotLeveled`. The played card is **consumed** on a
level-up, matching 9 Kings.

**Knock-on to the seam (small, benign).** `ExtractBattleSetup` iterates **plots in ascending `pos`** and reads each
plot's hosted card + `level` instead of "board slots ascending index" — same determinism, same ordering guarantee
(`seam-meta-spec.md` §4 step 1). Adjacency for stats stays in the seam (it can read `pos` or a `tables` adjacency).
This is the one place this doc refines the seam spec's §2; it needs a one-line note back into that spec.

### 4.B The battle fence — request a battle, receive one scalar

`battleFence` is `onEnter` of the `battle` phase. It is the whole engine-side battle (`seam-meta-spec.md` §3):

```json
{ "op": "seq", "steps": [
  { "op": "emit", "event": "battleRequested",
    "with": { "year": { "counter": "year", "of": "game" }, "attackingKing": "...", "battleIndex": 0 } },
  { "op": "chooseNumber", "min": 0, "max": { "var": "unitCeiling" }, "bind": "livesLost",
    "who": "crown", "prompt": "BATTLE" },
  { "op": "set", "of": "crown", "counter": "lives",
    "value": { "max": [ 0, { "sub": [ { "counter": "lives", "of": "crown" }, { "var": "livesLost" } ] } ] } },
  { "op": "if",                                              // year-33 hard loss: any breach ends the run
    "cond": { "all": [ { "eq": [ { "counter": "year", "of": "game" }, 33 ] },
                       { "gt": [ { "var": "livesLost" }, 0 ] } ] },
    "then": { "op": "set", "of": "crown", "counter": "lives", "value": 0 } } ] }
```

- `emit` is the fence; the orchestrator sees it in `ApplyResult.Events` and knows the next `Decision` is the
  `chooseNumber` whose `prompt` starts `BATTLE`. It answers with `PlayerLifeDamage` = the breach count
  (`seam-meta-spec.md` §3.2). `max = UnitCeiling` guarantees the real answer is always a legal option.
- `set lives = max(0, lives − livesLost)` clamps without a `lose`-fails-below-min trap. Run-end (`lives == 0`) is the
  `flow.endWhen`; the year-33 branch forces `lives → 0` so the same rule ends the run on any final-battle breach.
- **Under MCP `fuzz`, `RandomAgent` answers this `chooseNumber` with a random `0..UnitCeiling`** — proving lives
  drain, run-end, and conservation hold for every possible outcome (§2). `unitCeiling` is a fixed authored number in
  the definition (it only bounds the option list); the seam guarantees the real breach count never exceeds it.

### 4.C Loot & mercenaries — the limbo pre-allocation pattern

The engine **creates no entities at runtime** (`00` glossary). Everything that "appears" mid-run is pre-seeded in a
hidden supply zone at setup and **moved out** when earned (`seam-meta-spec.md` §9.5):

- **Loot a card from the defeated king:** `rewardWin` does `move { "zone": "supply:<attackingKing>", "top": 1 } → hand:crown`
  and `emit cardLooted`. Each king's 9 cards are pre-seeded in `supply:<king>` at setup; drawing the top is the loot.
- **Mercenaries:** `hireMercenary` does `lose gold 1` then `move { "zone": "mercs", "top": 1 }` + `attach` to the
  chosen empty plot. The `mercs` pool is pre-seeded large enough for a full run (§6.4).

Both are plain `move`/`attach` over finite pools — the finite/curated decision, engine-native. **Confirm the exact
pattern against the engine's own entity-handling guidance when authoring** (the seam spec flags this for Slice I3).

### 4.D Synergy & adjacency — not here

For completeness: the trait/synergy buff ("N units of trait X → +Y team-wide") and adjacency buffs are **the seam's
`ExtractBattleSetup`**, not the engine (§1). The engine only records what is on each plot and its level. If a
*meta/economy* rule (not a battle stat) ever needs adjacency — e.g. a decree "each building adjacent to the Capital
gives +1 gold" — that is authorable with a `tables` adjacency over the 9 plots + `spread`/`slotIn` (proven in
`harmonies`); flag any such perk in §6.2. No v1 mechanic is known to need it.

---

## 5. How this maps to the integration slices

| Slice (`integration-build-plan.md`) | What of this doc it consumes |
| --- | --- |
| **I0** spine | Proves a **single-seat** engine game loads/plays/fuzzes (§3, §6.3); a *trivial* version of the flow + fence (one plot, one-card hand, 2–3 years). No economy/synergy yet. |
| **I1** `RulesetHash` + ruleset data | Nothing from here (seam-side), but the stat-table keys the cards carry as props (§3 `entities`) are what the ruleset data is keyed on. |
| **I2** `ExtractBattleSetup` | The board model (§4.A) — iterate plots ascending `pos`, read hosted card + level; the knock-on noted in §4.A lands here. |
| **I3** the real meta | **This whole doc** — authored via the MCP server (§2), `Validate`-clean + `Fuzz`-clean + a pinned golden meta record. |
| **I5** fidelity + tuning | `BalanceLab` over the `checks.metrics` (§3) tunes the lives pool (§6.4) and the escalation curve (seam). |

---

## 6. Open decisions to rule on

These are genuine forks the authoring forces; none is defaulted silently.

1. **Golden-hash strategy vs. the archetype-abilities idempotence bug (§2).** Options: **(a)** author abilities
   **directly on entities**, using archetypes only for `props`/`kind`/`cost`, so no inherited abilities are
   re-appended (dodges the bug, costs some duplication); **(b)** treat the bug as a **gated post-freeze engine fix**
   (it's a general serialization bug, arguably qualifies, per the engine's `vocabulary-changes.md` discipline);
   **(c)** pin the golden hash from a single canonical one-pass form and **never** round-trip it (author → save →
   pin, never save→reopen→save). Recommendation: **(a) for v1** (keeps the engine frozen and the hash stable with no
   engine work), revisit **(b)** if ability duplication gets painful. **Your call.**
2. **Does any meta/economy rule need board adjacency?** (§4.D) If yes (a perk/decree whose *gold/lives/economy*
   effect depends on neighbours), we author a `tables` adjacency; if adjacency is only ever a *battle-stat* thing, it
   stays entirely in the seam. Needs the perk/decree list to answer.
3. **Single-seat engine game — verify early.** Untried on this engine; Slice I0 must confirm `NewGame`/`LegalActions`/
   `Apply`/`Fuzz` behave with one seat before any content. (If a single seat trips something, the fallback is a
   second, inert "nature" seat that never acts — ugly but available.)
4. **Tuning constants (deferred, `seam-meta-spec.md` §10 / §B.4–5):** the starting `lives` pool, the `mercs`/supply
   pool sizes, and the per-year escalation curve. Pick first-pass values to author I3, tune via `BalanceLab` in I5.
5. **Where the battle fence pauses.** Put it in a dedicated `battle` phase's `onEnter` (documented to allow a pause)
   rather than relying on `onExit` pausing, which isn't documented. Verify with a `scenario` test in I3.

---

## Related documents

- `seam-meta-spec.md` — the seam + meta at altitude (**authority** for the seam; §2 is what this doc fleshes).
- `integration-build-plan.md` — the slices this doc feeds (esp. I3).
- `battlesim-spec.md` (v1.5, LOCKED) — the battle contract (no battle stats in the engine).
- `9-kings-reference.md` — the reproduction target (§A binding divergences).
- `../TabletopEngine/docs/engine-reference/00`, `/03` — the engine as built (**authority** for the engine).
- `../TabletopEngine/docs/mcp-design/01-authoring-server.md` + `/02-using-the-server.md` — the MCP Job B server (§2).

*v0.1 — first cut. Flesh of `seam-meta-spec.md` §2 into a buildable `GameDefinition` design: the division of labor,
the MCP tooling call, every section, the three hard mechanisms (place-and-level, the battle fence, limbo loot/
mercenaries), the slice mapping, and the open decisions. Bends to `seam-meta-spec.md` (seam) and the engine reference
(engine).*
