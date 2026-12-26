# 9 Kings — Reference & Reproduction Target (reconciled with our build)

> **Role of this doc.** 9 Kings is our **reproduction target**: the acceptance test for the project is "build
> and successfully run *our own version* of 9 Kings on TabletopEngine (meta) + BattleSim (battle)." This doc
> describes what 9 Kings *is*, and marks where **our build deliberately diverges** and where our current spec
> **disagrees** with the real game (open items to resolve).
>
> **Authority.** `battlesim-spec.md`, `battlesim-summoning-spec.md`, and the build plan are **authoritative for
> what we build.** This doc is the target to measure fidelity against — not license to follow 9 Kings over our
> locked decisions. In particular, the **deliberate divergences in §A are binding**; do not reintroduce a
> 9 Kings mechanic (e.g. in-battle player input) just because the game has it. Where this doc and our specs
> genuinely conflict on something *not* listed in §A (see §B), that's a flag to resolve, not a default to
> 9 Kings.
>
> Mechanics synthesized from the official Hooded Horse wiki, community wikis, and guides (sources at end);
> fuzzy points flagged in §B.

---

## 1. What it is
- **Developer:** Sad Socket. **Publisher:** Hooded Horse. **Engine:** Unity.
- **Released:** Early Access May 23 2025; mobile Oct 12 2026; 1.0 Nov 12 2026.
- **Genre:** a fast-paced **turn-based roguelike kingdom-builder / deckbuilder with autobattler combat.**
- **Core fantasy:** build a tiny kingdom on a 3×3 grid, then watch your army auto-battle waves of rival kings;
  loot defeated kings to mix decks and "break the game" with synergy builds.

## 2. The run (macro loop) — TabletopEngine target
- A run is a **33-year campaign** (each turn = one "year"), then an **Endless mode** that scales indefinitely.
- **Per-turn:** draft → place/discard cards until **two remain in hand** (≈ **one card played per turn**) →
  **auto-battle** that year's attacker → **rewards** (a card looted from the defeated king + gold).
  **Exception:** before the **Final Battle (year 33)** you must play *all* cards in hand.
- Each year, **one rival king or rebel faction attacks.** A run faces a **rotating subset of kings** (classically
  3), and *which kings you face determines which cards can enter your run.*
- **Win/loss (run):** you hold a small pool of **lives.** **A life is lost whenever any enemy unit reaches your
  Capital plot.** The **run ends (loss) if an enemy reaches the Capital during the year-33 final battle.**
  Surviving the campaign → win → Endless.
- Between battles **everything resets and regenerates** — units restored each year; board persists; HP/positions
  reset for the next fight. **(Matches our HP-resets-each-battle decision.)**

## 3. The board — TabletopEngine target
- A **3×3 grid** (nine plots) is your kingdom.
- Place cards on empty plots. **Same-type card on an occupied plot upgrades (levels) that plot** — better stats,
  often more units. **Plots cap at level 3** (exceptions: Lab Rat uncapped; "Ingenious" perk raises cap to 9).
- **Adjacency is central.** Many buildings buff adjacent plots; a **center tile touches up to 4 neighbors.**
- **"Tall beats wide":** leveling a few strong plots beats filling all nine weakly.

## 4. Cards & economy — TabletopEngine target
Structure: **9 kings × 9 unique cards**, plus **12 merchant specials**, plus universal perks/decrees.
- **Base (Capital):** first card placed; the king's main structure, with a king-specific ability; **it is a
  ranged attacker (e.g. hurls boulders).** Must not fall. *(See §A: in our build it **auto-fires** — no manual
  trigger.)*
- **Troops:** mobile units that advance and engage.
- **Towers:** attack or apply effects; **indestructible and immobile** (exception: Flamethrower).
- **Buildings:** passive buffs, **summon units,** or produce effects (often adjacency-based). *(Summoning → our
  `battlesim-summoning-spec.md`.)*
- **Tomes:** modifiers onto occupied plots. **Enchantments:** stack onto troops.
- **Economy:** start with **3 cards** of your king; after each battle gain **a card from the defeated king**;
  **reroll** at **+10 gold each**; **merchant specials 30 gold (+15 each more)**; **discard to the "well" for 9
  gold/card**; **Mercenaries** bought with gold (**one unit per gold held**). The finite per-king card sets
  **match our finite/curated-pool decision** (engine-native pre-allocation).

## 5. Kings (factions) — TabletopEngine target
Kings are both your character and your enemies; each has **9 unique cards, 9 perks, unique royal decrees.**
Thematic archetypes — e.g. **King of Nothing** (starter; medieval knights/paladins/castle boulders), **King of
Stone** (walls/towers/ballistas), **King of Spells** (enchantment stacking + AoE; best beginner), **King of
Nature** (HP/healing/summons), **King of Nomads** (troop-focused; Warlord is Capital *and* a mobile unit),
**King of Progress** (fast-leveling plots). Data-defined factions: author each as cards + perks + decrees.

## 6. The Battle — the BattleSim target (reconciled)

Combat is a **deterministic autobattler**: after drafting, the fight resolves on its own. **In our build the
player's only agency is the build itself — there is no in-battle input** (see §A).

**Geometry (9 Kings):**
- The 3×3 grid doubles as the battlefield. The three **rows act as horizontal lanes / "floors."** Enemies
  **enter from one side and advance across their lane toward your Capital.**
- **Floor/row 1 is the front** (expendable tanks absorb/weaken); **rows 2–3 hold stronger/ranged defenses;** the
  **Capital sits at the back.** Tanks hold the front; ranged units snipe from behind.
- **Our build (v1):** movement is **Free2D** (our locked decision), with units **deployed from their grid plot**
  and advancing toward the Capital. 9 Kings' 3-floor structure is approximated by deployment position + advance
  direction. The **`Lane`/`Side1D` movement strategy is the fidelity path** if strict floors turn out to matter
  — revisit after Free2D combat is working and can be compared to the real game. (Strict-lane vs cross-row is a
  fuzzy point even in 9 Kings — see §B.)

**Units & attacks:**
- **Troops** advance + melee; some **pierce** the frontline (e.g. mounted Raptors). **Towers** are fixed and
  fire/apply effects (ranged, AoE/splash, or pierce like Ballista). **Buildings** summon or buff during the
  fight (e.g. Mycelium spawns spores on a timer → our summoning spec).
- **Ranged/projectile** attacks (towers, archers, Capital boulders) fire at enemies in range/lane; splash spells
  hit groups, single-target spells for priority targets. **All attacks auto-fire** in our build.
- Per-plot **damage telemetry** is shown after a battle (how much each plot dealt) — our `BattleResult`'s
  per-unit `Kills`/fates + optional per-plot aggregation can reproduce this.

**Win/loss of a single battle (9 Kings):**
- You **survive the year** by **clearing the attacking wave**; you **lose a life if any enemy unit reaches your
  Capital plot.** There is **no enemy castle to destroy** — the enemy is an attacking wave, not a symmetric base.
  Reaching the Capital in the **year-33 final battle** ends the run.
- ⚠️ **This differs from `battlesim-spec.md` §11**, which currently encodes a symmetric "win = enemy units dead
  AND enemy castle destroyed." See §B.1 — the spec's outcome model should be reconciled to **wave-defense /
  reach-the-Capital** for fidelity.

**Escalation:** each year raises **enemy count and enemy HP**; defenses must scale (leveling, gold→mercenaries,
synergies) or stop mattering.

## 7. Modes
- **Campaign** (33 years) → **Endless** (infinite scaling).
- **Async multiplayer:** you fight **"ghosts" of real players' builds** — their build **re-simulated against
  yours**, not a recorded outcome; whose kingdom survives longest. This is exactly the **store-build+seed,
  re-simulate** pattern our determinism design enables. **Out of v1 scope** (we're client-side, no server — see
  §A); the architecture keeps it reachable.
- **Joker Mode:** design your own deck mixing kings' cards.

---

## A. Our deliberate divergences from 9 Kings (BINDING — do not "fix" toward the game)

1. **No in-battle player input (pure autobattler).** 9 Kings has a **manual Capital ability** ("launching
   rocks") and manual-vs-auto attack triggering. **We do not.** The Capital and all units **auto-fire only.**
   `Resolve` stays a pure function of `BattleSetup` + seed; no input timeline. Do **not** add manual triggering.
2. **Battle speed is a *view/playback* control, not a sim input.** Adjustable speed changes how fast the
   deterministic battle is *drawn*; it never affects the outcome or the hash. Keeping it does not violate the
   pure-autobattler rule.
3. **Free2D movement for v1** (lanes deferred as a strategy drop-in) — §6.
4. **Async multiplayer / ghosts deferred** — the re-sim pattern aligns, but v1 is client-side with no server.
5. **Strong alignments (keep):** finite per-king card pools (our finite/curated pool); everything resets
   between battles (our HP-reset); deterministic re-simulation from build+seed (our whole determinism design).

## B. Open fidelity questions — resolve before locking the combat model

1. **Win-condition model (the big one).** 9 Kings = **clear the wave to survive / lose a life when an enemy
   reaches the Capital** (asymmetric wave-defense, no enemy castle). Our spec §11 currently = symmetric enemy-
   castle destruction. **Reconcile the spec to the reach-the-Capital model.** This also reframes the Slice-5
   **sudden-death** question: with no enemy castle, a stalemate is "surviving attackers that can't reach the
   Capital, defenders can't finish them," so ramping **units/attackers** (not a nonexistent enemy castle) is the
   natural resolution — revisit the earlier "ramp units + castle" guidance against this model. This is exactly
   the **pluggable win-condition seam** called out in the scope discussion.
2. **Targeting within/across lanes.** Nearest? front-most in lane? Can units/towers hit adjacent rows or only
   their own? How does the Capital pick targets? (Affects the Free2D-vs-Lane choice in §6.)
3. **Enemy entry:** one fixed side or several? Strict rows/lanes or can units cross rows?
4. **Lives count** at run start and how perks modify it.
5. **Wave-escalation curve** (HP/count per year).
6. **Manual-vs-auto timing** in the real game — moot for our build (we're auto-only), but note it when comparing
   feel.
7. Whether async "ghost" battles are re-simulated client-side (strongly implied, not dev-confirmed).

## C. Reproduction checklist (to pass the acceptance test)

**Meta (TabletopEngine):**
- [ ] 3×3 grid; place on empty plot; same-type on occupied = level up (cap 3); adjacency buffs.
- [ ] Hand: draft, play down to 2/turn (all on year 33); discard-to-well for gold.
- [ ] Card types: Capital, Troops, Towers, Buildings, Tomes, Enchantments — placement rules above.
- [ ] 9 kings as data factions (cards + perks + decrees); start with 3; loot a card from the defeated king.
- [ ] Gold economy: rewards, reroll (+10), merchant (30/+15), mercenaries (1 unit/gold).
- [ ] Run: 33 years, rotating attacker, lives pool, loss when Capital breached (hard loss year 33), then Endless.
- [ ] Produce a `BattleSetup` each year: your board → roster/stats/positions; the attacker's roster; a battle seed.

**Battle (BattleSim — deterministic):**
- [ ] Units deploy from grid plots and advance toward the Capital (Free2D v1; Lane strategy if §B.2/3 demand).
- [ ] Troops advance + melee (some pierce); Towers fixed, fire in range (splash & single-target); Capital is a
      ranged **auto-firing** attacker. Buildings summon/buff during the fight.
- [ ] Unit stats (attack, HP, attack speed, range, units-per-plot); leveling + adjacency buffs applied via the
      `BattleSetup` (stats arrive final; BattleSim is synergy-agnostic).
- [ ] Battle ends when the **attacker is cleared (survive)** or **an enemy reaches the Capital (lose a life)** —
      per §B.1, once the win model is reconciled.
- [ ] Deterministic resolution (fixed tick, fixed-point integer math, seeded) → same board+seed → same result;
      report per-plot damage dealt (telemetry).
- [ ] **No in-battle input** (§A.1); speed is playback-only (§A.2); everything resets between years.

---

> **Fidelity note.** The acceptance test is "build and run *our own version*" — a faithful working clone of the
> **systems and loop** to exercise the engine + BattleSim, **not** to ship a copy. If any of it ships it needs
> its own identity (per the project's rules); this is an engineering target, not a design to publish. Do not use
> 9 Kings' name, art, or king/card names in a shipped product.

## Sources
- 9 Kings Official Wiki (Hooded Horse): https://wiki.hoodedhorse.com/9_Kings/Cards , /Kings
- 9 Kings Wiki (wiki.gg): https://9kings.wiki.gg/
- Mejoress Definitive Guide: https://www.mejoress.com/9-kings-definitive-guide/
- earlyguides combat/beginner: https://earlyguides.com/9-kings
- Xbox Wire preview: https://news.xbox.com/en-us/2025/08/13/9-kings-pc-game-pass-preview/
- Steam / Epic store pages (modes, async multiplayer, Joker Mode): https://store.steampowered.com/app/2784470/
- BlueStacks / Pro Game Guides / DBLTap beginner & tier guides.
