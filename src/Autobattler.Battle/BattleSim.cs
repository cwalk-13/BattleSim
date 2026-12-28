using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Autobattler.Battle;

/// <summary>
/// The deterministic battle resolver. The §4 tick loop, as reconciled to the asymmetric wave-defense model
/// (spec §11, reference §B.1): retarget → move → attack → projectile-resolve → death → breach → end-check.
/// Team A (0) defends a Capital; team B (1) is the attacking wave that advances on it and breaches on arrival
/// (one life lost per breach). With no Capital present the attackers fall back to nearest-enemy pursuit.
/// </summary>
/// <remarks>
/// Guarantee: the same <see cref="BattleSetup"/> ⇒ a byte-identical <c>FinalStateHash</c>, in-process, on
/// the same machine and build. All sim arithmetic goes through <see cref="Fx"/> / <see cref="Vec2"/>; all
/// hashing through <see cref="Hash"/>; every per-entity loop iterates by ascending <c>SlotIndex</c>; there
/// is no <c>Dictionary</c>/<c>HashSet</c> in simulated state or any gameplay decision.
/// <para>
/// Same-tick simultaneity (spec §3): damage within a tick accumulates into <c>pendingDamage</c> while HP is
/// left untouched, so the live <c>hp</c> array IS the tick-start snapshot; deaths resolve in a death phase
/// after all attacks, so two mutually-lethal blows both land.
/// </para>
/// </remarks>
public static class BattleSim
{
    /// <summary>
    /// The COMBAT / HASH contract revision — a downstream consumer's combat-identity tag. It is the scope check
    /// a second-process <c>Verify</c> compares, and a component of a leaderboard bucket key
    /// (<c>(DefinitionHash, RulesetHash, CombatContractVersion)</c>) — so it must track the COMBAT contract,
    /// NOT this package's SemVer <c>&lt;Version&gt;</c>. A hash-identical packaging/API-additive release (e.g.
    /// 1.0.0 → 1.1.0, which added the eyes-only <see cref="ResolveTraced"/> and moved no golden) leaves this
    /// UNCHANGED, so it never splits a consumer's buckets or breaks a pinned golden for a change that doesn't
    /// touch combat.
    /// <para>
    /// Deliberately a bare monotonic integer ("combat-rev"), never a SemVer string, so it cannot be
    /// re-conflated with the package version. <b>Bump rule</b> (tied to the golden-hash discipline, enforced by
    /// <c>GoldenHashTests.CombatContractVersion_MatchesLedgerHead_AndLedgerReproduces</c>): a change that
    /// re-pins ANY golden hash bumps this by one; a change that re-pins no golden MUST leave it unchanged. It
    /// started at <c>1</c> = the v1.0.0 combat contract, and v1.1.0 is hash-identical to v1.0.0.
    /// </para>
    /// </summary>
    public const int CombatContractVersion = 1;

    // Wave-defense roles (spec §11, reference §B.1): the battle is asymmetric. Team A (0) is the DEFENDER /
    // "the player" — it owns the Capital and loses a life per breach. Team B (1) is the attacking WAVE — its
    // units advance toward the Capital and breach it on arrival. Hardcoded for v1 (a future general-sim config
    // seam, noted — not built). With no Capital present (the determinism gates / fuzz / symmetric unit
    // battles) attackers simply fall back to nearest-enemy pursuit, so those paths are byte-unchanged.
    private const int DefenderTeam = 0;
    private const int AttackerTeam = 1;

    // ⚠ JIT-SHAPE GUARD — do NOT inline arithmetic into constructor/method arguments in hot loops.
    // A .NET 10 ARM64 optimized-codegen defect clobbers an inline arithmetic argument (observed: `i % 2`
    // stored as -1, all-bits-set) once the enclosing method tiers up to tier-1. It first surfaced in
    // Scenarios.MakeSetup — corrupting a UnitSpec record's Team field — and silently broke determinism
    // (two "value-identical" setups hashed differently). The SAME construction shape lives in Resolve's hot
    // loops below, so every inline arithmetic / ternary constructor argument here is HOISTED into a named
    // local as defensive insurance: the current build does not miscompile these, but the shape is a latent
    // silent-corruption risk and the cost of hoisting is nil. Minimal repro + full bisection:
    // repro/dotnet10-jit-ctor-arg-corruption/ and docs/build-log.md ("Fx v2" entry).
    // FUTURE META / SEAM CODE: keep arithmetic out of ctor/method args in tiered hot loops — hoist first.
    public static BattleResult Resolve(BattleSetup setup) => ResolveWithState(setup, GridMode.Auto).Result;

    /// <summary>
    /// Resolve and ALSO record an eyes-only, per-tick <see cref="BattleReplay"/> for rendering (spec §10). It
    /// runs the ONE authoritative loop (<see cref="ResolveCore{TRec}"/>) with a <see cref="FrameRecorder"/>
    /// bolted on — same code path, same order of operations, same <see cref="GridMode.Auto"/> as
    /// <see cref="Resolve"/> — so <c>ResolveTraced(setup).Result</c> is byte-identical to <see cref="Resolve"/>
    /// (same <c>FinalStateHash</c> + <c>PlayerLifeDamage</c>; pinned by <c>TracedEquivalenceTests</c>). The
    /// frames/events are a pure additive side output: they never enter the hash and never feed the sim.
    /// </summary>
    public static BattleReplay ResolveTraced(BattleSetup setup)
    {
        var rec = new FrameRecorder(setup);
        var (result, _) = ResolveCore(setup, GridMode.Auto, ref rec);
        return rec.ToReplay(result, setup);
    }

    /// <summary>Resolve and also hand back the final SoA state — used by the no-NaN invariant fuzz and hash tests.</summary>
    internal static (BattleResult Result, SimState State) ResolveWithState(BattleSetup setup)
        => ResolveWithState(setup, GridMode.Auto);

    // Slice-5 spatial-grid selection. Auto turns the grid on above the spec's ~100-unit crossover; the
    // equivalence test forces each path to prove byte-identity on one setup. Nearest-enemy targeting stays
    // O(n²) in every mode (agreed scope); the grid accelerates only the separation + AoE radius queries.
    internal enum GridMode { Auto, ForceNaive, ForceGrid }
    private const int GridThreshold = 100;

    // Sudden-death ramp rate (spec §9/§11): basis points of MaxHp per tick INTO sudden death (2%/tick),
    // escalating linearly and capped at 100%/tick — so even tanky crowds are forced to a decision within a
    // few dozen ticks of SuddenDeathTick, well before the MaxTicks hard cap.
    private const long RampBpPerTick = 200;

    // Canonical stats for an inactive reserve slot (Slice-6 summoning): all-zero, melee, no spawn. Never read
    // while the slot is reserve (alive=false skips it everywhere); overwritten on activation. Exists only so
    // the (non-nullable) stats SoA has a well-defined, deterministic value in the reserve range.
    private static readonly UnitStats ReserveStats =
        new(0, 0, 0, Fx.Zero, Fx.Zero, AttackKind.Melee, Fx.Zero, Fx.Zero, null);

    /// <summary>Resolve with an explicit grid mode (Slice-5; internal). <c>GridEquivalenceTests</c> forces
    /// <see cref="GridMode.ForceNaive"/> and <see cref="GridMode.ForceGrid"/> on one setup and asserts a
    /// byte-identical <c>FinalStateHash</c> — the grid is a performance change only.</summary>
    internal static (BattleResult Result, SimState State) ResolveWithState(BattleSetup setup, GridMode mode)
    {
        var rec = default(NullRecorder);
        return ResolveCore(setup, mode, ref rec);
    }

    /// <summary>
    /// The one authoritative resolve loop (spec §4), generic over a struct <typeparamref name="TRec"/> recorder
    /// so the trace is a pure additive side output: with <see cref="NullRecorder"/> every <c>rec.*</c> hook
    /// inlines away (so <see cref="Resolve"/>'s codegen is unchanged — the goldens + the per-tick zero-alloc
    /// gate are the proof); with <see cref="FrameRecorder"/> the SAME loop also records per-tick frames +
    /// cosmetic events. Every hook is read-only — it never mutates sim state, draws RNG, or changes control
    /// flow (insertion points: <c>docs/trace-replay-plan.md</c> §2).
    /// </summary>
    private static (BattleResult Result, SimState State) ResolveCore<TRec>(BattleSetup setup, GridMode mode, ref TRec rec)
        where TRec : struct, IBattleRecorder
    {
        var p = setup.Params;
        int requested = setup.Units.Length;

        // UnitCeiling enforcement (spec §9) + the Slice-6 reserve pool (summoning-spec §4/§5). The sim
        // defensively caps the roster at UnitCeiling, keeping the LOWEST-SlotIndex units (deterministic) and
        // omitting the rest; `initialN` is that live starting roster. For mid-battle summoning the unit SoA is
        // PRE-ALLOCATED to the full ceiling so a spawn is an append into a reserve slot, never a realloc:
        // slots [initialN, cap) are the reserve (alive=false, canonical-zeroed), activated lowest-index-first.
        // We only pay that headroom when a summoner is actually present, so every non-summoning battle keeps
        // `cap == initialN` and is byte-for-byte unchanged (same SoA length, loops, grid threshold, hash
        // region) — the +2 hashed per-summoner fields below are the only change those battles see.
        int ceiling  = p.UnitCeiling > 0 ? p.UnitCeiling : requested;
        int initialN = Math.Min(requested, ceiling);

        // Sort ALL requested units by ascending SlotIndex (defensive; input is normally already sorted), then
        // load the first initialN — the lowest SlotIndices. SlotIndex is the canonical identity; the SoA index
        // after sorting == ascending-SlotIndex position. (Spawned units take their SoA-slot index as their
        // SlotIndex — unique & ascending iff the initial units use the contiguous [0, initialN) convention the
        // orchestrator/scenarios follow; see summoning-spec §4.)
        var order = new int[requested];
        for (int i = 0; i < requested; i++) order[i] = i;
        Array.Sort(order, (a, b) => setup.Units[a].SlotIndex.CompareTo(setup.Units[b].SlotIndex));

        // Does any LOADED unit or any structure carry a SpawnSpec? Only then reserve ceiling headroom.
        bool anySummoner = false;
        for (int i = 0; i < initialN && !anySummoner; i++)
            if (setup.Units[order[i]].Stats.Spawn is not null) anySummoner = true;
        if (!anySummoner && !setup.Structures.IsDefaultOrEmpty)
            foreach (var s in setup.Structures) { if (s.Spawn is not null) { anySummoner = true; break; } }

        int n = anySummoner ? ceiling : initialN;      // physical unit-SoA length AND the target-handle base

        var pos          = new Vec2[n];
        var hp           = new long[n];
        var cooldown     = new int[n];
        var targetSlot   = new int[n];
        var team         = new int[n];
        var alive        = new bool[n];
        var kills        = new int[n];
        var extSlot      = new int[n];            // external SlotIndex, for the fates
        var stats        = new UnitStats[n];
        var spawnCd      = new int[n];            // Slice-6 per-summoner: ticks until next spawn (HASHED, §3)
        var spawnedSoFar = new int[n];            // Slice-6 per-summoner: units produced so far   (HASHED, §3)
        var present      = new bool[n];           // ever-activated? (initial units + activated reserve slots)
        for (int i = 0; i < initialN; i++)
        {
            var u = setup.Units[order[i]];
            pos[i] = u.Pos; team[i] = u.Team; stats[i] = u.Stats;
            hp[i] = u.Stats.MaxHp; cooldown[i] = 0;    // cooldown 0 ⇒ ready on tick 0
            targetSlot[i] = -1; alive[i] = u.Stats.MaxHp > 0; kills[i] = 0; extSlot[i] = u.SlotIndex;
            spawnCd[i] = u.Stats.Spawn?.FirstSpawnTick ?? 0; spawnedSoFar[i] = 0; present[i] = true;
        }
        for (int i = initialN; i < n; i++)             // reserve pool: canonical inactive state (summoning-spec §4)
        {
            pos[i] = default; team[i] = 0; stats[i] = ReserveStats;
            hp[i] = 0; cooldown[i] = 0; targetSlot[i] = -1; alive[i] = false; kills[i] = 0; extSlot[i] = i;
            spawnCd[i] = 0; spawnedSoFar[i] = 0; present[i] = false;
        }
        int nextReserve = initialN;                    // lowest free reserve slot (ascending allocation cursor)

        // Structures as a SECOND SoA (spec §5): static, occupy space (a Radius disc), targetable/damageable,
        // and — if armed (Weapon != null) — attacking. Loaded in ascending SlotIndex (own identity space,
        // separate from units'). Only sHp / sAlive are hashed (spec §3); sCooldown / sTarget are internal,
        // deterministic, NOT hashed (like a unit's live cooldown, they are recomputed every run from the seed).
        var structs = setup.Structures.IsDefaultOrEmpty
            ? ImmutableArray<StructureSpec>.Empty
            : setup.Structures;
        int m = structs.Length;

        var sOrder = new int[m];
        for (int i = 0; i < m; i++) sOrder[i] = i;
        Array.Sort(sOrder, (a, b) => structs[a].SlotIndex.CompareTo(structs[b].SlotIndex));

        var sPos      = new Vec2[m];
        var sHp       = new long[m];
        var sRadius   = new Fx[m];
        var sTeam     = new int[m];
        var sIsCastle = new bool[m];
        var sInvuln   = new bool[m];              // indestructible (incl. the Capital): never targeted/damaged
        var sWeapon   = new UnitStats?[m];
        var sAlive    = new bool[m];
        var sCooldown = new int[m];
        var sTarget   = new int[m];
        var sExtSlot  = new int[m];
        var sSpawn       = new SpawnSpec?[m];     // Slice-6: producer SpawnSpec (null = inert/non-producer)
        var sSpawnCd      = new int[m];           // Slice-6 per-producer: ticks until next spawn (HASHED, §3)
        var sSpawnedSoFar = new int[m];           // Slice-6 per-producer: units produced so far   (HASHED, §3)
        for (int i = 0; i < m; i++)
        {
            var s = structs[sOrder[i]];
            bool invuln = s.Indestructible || s.IsCastle;    // hoisted — JIT-SHAPE GUARD; Capital ⇒ indestructible
            sPos[i] = s.Pos; sHp[i] = s.MaxHp; sRadius[i] = s.Radius; sTeam[i] = s.Team;
            sIsCastle[i] = s.IsCastle; sInvuln[i] = invuln; sWeapon[i] = s.Weapon;
            sAlive[i] = invuln || s.MaxHp > 0;               // an invulnerable structure stands regardless of HP
            sCooldown[i] = 0; sTarget[i] = -1; sExtSlot[i] = s.SlotIndex;
            sSpawn[i] = s.Spawn; sSpawnCd[i] = s.Spawn?.FirstSpawnTick ?? 0; sSpawnedSoFar[i] = 0;
        }
        var sPending = new long[m];

        // The Capital (wave-defense objective, spec §11): the defender's first (lowest-SlotIndex) castle, if
        // any. Attackers advance toward it and breach on reaching its Radius; it is indestructible (sInvuln).
        // No Capital ⇒ attackers fall back to nearest-enemy pursuit and nothing can be breached.
        int capital = -1;
        for (int s = 0; s < m; s++)
            if (sTeam[s] == DefenderTeam && sIsCastle[s]) { capital = s; break; }
        int breaches = 0;

        var sim      = Pcg32.Seed(setup.Seed, 1);     // gameplay stream (id 1)
        var cosmetic = Pcg32.Seed(setup.Seed, 2);     // view-only (id 2); must NOT affect the hash

        var pending = new long[n];
        var killer  = new int[n];
        var next    = new Vec2[n];
        var disp    = new UnitDisposition[n];     // default Survived (enum 0); set Killed on death, Breached on breach

        // In-flight projectiles (spec §8): homing / guaranteed-hit, resolved on their arrival tick. An
        // ordered List (never a map) keyed by insertion order (tick, ascending shooter SlotIndex) keeps
        // resolution deterministic. Not hashed (spec §3 hashes units/structures, not in-flight shots).
        var projectiles = new List<Projectile>();

        // Movement is a pluggable strategy (spec §6), selected ONCE from BattleParams.Movement — v1 = Free2D,
        // with Lane / Side1D as constrained drop-ins. The strategy is RNG-free; the sim stream now feeds
        // combat damage variance (DamageVariancePct), not movement. Arena bounds are a tick-invariant value.
        var move    = IMovementStrategy.For(p.Movement);
        var arena   = new ArenaBounds(p.ArenaW, p.ArenaH);
        int variance = p.DamageVariancePct;

        // Slice-5 spatial grid (spec §9): accelerates the per-tick separation + AoE radius queries at scale,
        // byte-identical to the naive O(n²) reference (see SpatialGrid / GridEquivalenceTests). Allocated once
        // per resolve (never per tick) and reused; a single scratch buffer serves both queries (sequential
        // phases). Off below the crossover (or ForceNaive) ⇒ the strategy/AoE fall back to the O(n²) scan.
        bool useGrid = n > 0 && (mode == GridMode.ForceGrid || (mode == GridMode.Auto && n > GridThreshold));
        SpatialGrid? grid = useGrid ? new SpatialGrid(n) : null;
        int[]? gridScratch = useGrid ? new int[n] : null;

        // --- Slice-6 summoning helpers (local functions — captured by ref, allocate nothing per tick) -------
        // Run one living summoner's cadence this tick (summoning-spec §5). Threshold-then-decrement so the
        // first spawn lands exactly on FirstSpawnTick and subsequent spawns every IntervalTicks; `cd` /
        // `produced` are the hashed per-summoner SoA fields (passed by ref). MaxTotal ≤ 0 ⇒ no per-summoner
        // cap (bounded only by UnitCeiling). An exhausted reserve drops the spawn silently (summoning-spec §7).
        void RunSummoner(SpawnSpec sp, int ownerTeam, Vec2 ownerPos, ref int cd, ref int produced)
        {
            if (cd <= 0)
            {
                int remaining = sp.MaxTotal > 0 ? sp.MaxTotal - produced : int.MaxValue;
                int want = sp.CountPerSpawn < remaining ? sp.CountPerSpawn : remaining;   // hoisted — JIT-SHAPE GUARD
                for (int c = 0; c < want; c++)
                {
                    if (nextReserve >= n) break;                 // reserve exhausted (hit UnitCeiling) ⇒ drop silently
                    int slot = nextReserve;
                    nextReserve = slot + 1;
                    Activate(slot, sp.Spawned, ownerTeam, ownerPos, sp.SpawnOffset);
                    produced++;
                }
                cd = sp.IntervalTicks;                           // re-arm to the cadence
            }
            cd--;                                                // count down toward the next spawn
        }

        // Activate the lowest free reserve slot as a freshly-summoned unit (summoning-spec §4). Position =
        // owner.pos + offset, clamped to the arena and out of structure footprints (the identical Free2D rule).
        // The slot's SoA-index is its SlotIndex (deterministic ID). It carries its own Spawn, so a spawned
        // summoner summons recursively (bounded by the ceiling/caps). All fixed-point; no RNG.
        void Activate(int slot, UnitStats spawned, int ownerTeam, Vec2 ownerPos, Vec2 offset)
        {
            Fx   sx     = ownerPos.X + offset.X;                 // hoisted — JIT-SHAPE GUARD (no inline ctor arithmetic)
            Fx   sy     = ownerPos.Y + offset.Y;
            Vec2 placed = new Vec2(sx, sy).Clamp(p.ArenaW, p.ArenaH);
            placed      = Free2D.ClampOutOfStructures(placed, sPos, sRadius, sAlive);
            long mh     = spawned.MaxHp;
            pos[slot] = placed; team[slot] = ownerTeam; stats[slot] = spawned;
            hp[slot] = mh; alive[slot] = mh > 0; cooldown[slot] = 0; targetSlot[slot] = -1;
            kills[slot] = 0; disp[slot] = UnitDisposition.Survived; extSlot[slot] = slot; present[slot] = true;
            spawnCd[slot] = spawned.Spawn?.FirstSpawnTick ?? 0; spawnedSoFar[slot] = 0;
        }

        // --- TRACE (eyes-only, spec §10): static structure layout + the opening formation (frame 0). The
        // recorder is read-only; with NullRecorder these calls inline away ⇒ the authoritative path is
        // byte-unchanged (proven by the goldens + the per-tick zero-alloc gate + TracedEquivalenceTests).
        rec.Begin(p.TickHz, p.ArenaW, p.ArenaH, ceiling,
                  sPos, sRadius, sTeam, sIsCastle, sInvuln, sWeapon, sExtSlot, m);
        rec.Frame(pos, hp, alive, team, extSlot, nextReserve, sHp, sAlive, m);

        int elapsed = p.MaxTicks;
        for (int tick = 0; tick < p.MaxTicks; tick++)
        {
            // 1 — RETARGET (spec §7): sticky; re-pick on cadence, or immediately when the target is gone.
            // A unit targets the nearest living enemy among UNITS AND STRUCTURES; the target handle encodes
            // which ([0,n)=unit, [n,n+m)=structure — see NearestTarget / TargetStale). Armed towers target
            // the nearest enemy UNIT.
            for (int i = 0; i < n; i++)
            {
                if (!alive[i]) continue;
                int t = targetSlot[i];
                bool stale = TargetStale(t, team[i], n, alive, team, sAlive, sTeam);
                if (stale || tick % p.RetargetEveryTicks == 0)
                    targetSlot[i] = NearestTarget(pos[i], team[i], pos, team, alive, sPos, sTeam, sAlive, sInvuln, n);
            }
            for (int s = 0; s < m; s++)
            {
                if (!sAlive[s] || sWeapon[s] is null) continue;
                int t = sTarget[s];
                bool stale = t < 0 || !alive[t] || team[t] == sTeam[s];
                if (stale || tick % p.RetargetEveryTicks == 0)
                    sTarget[s] = NearestEnemyUnit(sPos[s], sTeam[s], pos, team, alive);
            }

            // 2 — MOVE (spec §6, deterministic — NO RNG): hand each living unit's resolved target point and
            // stop distance to the movement strategy, which steers toward it, applies the separation nudge,
            // and clamps to arena + out of structure footprints. The caller owns target RESOLUTION (the
            // handle decode + structure geometry); the strategy owns HOW to move. Read the tick-start
            // snapshot, write `next`, then swap (order-independent). The strategy jitter that was the
            // placeholder sim-stream consumer in Slices 0–3 is gone — combat damage variance drives the sim
            // stream now (phase 3), so Free2D's output is a pure function of state.
            // Build the separation grid over the tick-start snapshot (the positions `pos` the ctx wraps) when
            // enabled; the strategy's separation query reads it. Rebuilt each tick (holds no cross-tick state).
            if (grid is not null) grid.Build(pos, alive, n, p.ArenaW, p.ArenaH);
            var ctx = new MoveContext(pos, team, alive, sPos, sRadius, sAlive, arena, grid, gridScratch);
            for (int i = 0; i < n; i++)
            {
                if (!alive[i]) { next[i] = pos[i]; continue; }
                int t = targetSlot[i];
                Vec2 target;
                Fx   stopAt;
                bool hasTarget;
                if (team[i] == AttackerTeam && capital >= 0)     // wave-defense: attackers advance to the Capital,
                {                                                // stopAt 0 ⇒ press into it; the footprint clamp
                    hasTarget = true; target = sPos[capital];    // halts them at its Radius, where phase 6 breaches.
                    stopAt = Fx.Zero;                            // (Attack target — targetSlot — is unchanged: they
                }                                                //  still fire at any enemy that enters range en route.)
                else if (t < 0)                                  // no enemy / no Capital: hold position
                {
                    hasTarget = false; target = pos[i]; stopAt = Fx.Zero;
                }
                else if (t < n)                                  // target is a unit: stop at Range
                {
                    hasTarget = true; target = pos[t]; stopAt = stats[i].Range;
                }
                else                                             // target is a structure: stop at Range + Radius
                {
                    int ts = t - n;
                    Fx effRange = stats[i].Range + sRadius[ts];  // hoisted — JIT-SHAPE GUARD
                    hasTarget = true; target = sPos[ts]; stopAt = effRange;
                }
                next[i] = move.NextPosition(i, pos[i], target, hasTarget, stats[i].Speed, stopAt, ctx);
            }
            (pos, next) = (next, pos);

            // 3 — ATTACK: for each living unit whose target is in range and cooldown is ready, melee applies
            // pendingDamage against the tick-start HP snapshot now; ranged spawns a homing projectile.
            // Iterate ascending SlotIndex.
            Array.Clear(pending);
            Array.Clear(sPending);
            for (int i = 0; i < n; i++) killer[i] = -1;

            // Unit attacks: the target may be a unit or a structure (the handle encodes which). Range to a
            // structure is measured to its Radius edge (effRange = Range + Radius), matching the move stop.
            for (int i = 0; i < n; i++)
            {
                if (!alive[i] || cooldown[i] > 0) continue;
                int t = targetSlot[i];
                if (t < 0) continue;
                bool tgtStruct = t >= n;
                int  ti        = tgtStruct ? t - n : t;
                if (tgtStruct ? !sAlive[ti] : !alive[ti]) continue;
                Vec2 tgtPos = tgtStruct ? sPos[ti] : pos[ti];
                Fx   reach  = tgtStruct ? stats[i].Range + sRadius[ti] : stats[i].Range;   // hoisted
                if (!WithinRadius(tgtPos, pos[i], reach)) continue;

                // Ruleset damage variance (spec §8): one sim draw per fired attack when enabled (in this
                // ascending-SlotIndex order), else flat damage and NO draw. Rolled once here so melee and
                // projectile share it, and a ranged shot carries its rolled damage from fire time (§8 / Slice 2).
                long dmg;
                (sim, dmg) = RollDamage(sim, stats[i].Atk, variance);

                if (stats[i].Attack == AttackKind.Melee)
                {
                    if (tgtStruct)
                    {
                        sPending[ti] += dmg;                             // structures carry no kill credit
                        rec.Hit(tick, ti, true, i, false, dmg, sPos[ti]);   // TRACE (eyes-only)
                    }
                    else
                    {
                        pending[ti] += dmg;
                        if (dmg > 0 && killer[ti] < 0) killer[ti] = i;   // lowest-slot hitter of the lethal tick
                        rec.Hit(tick, ti, false, i, false, dmg, pos[ti]);   // TRACE (eyes-only)
                    }
                }
                else // AttackKind.Projectile — arrival tick = ceil(distance / projectileSpeed / dt), §8.
                {
                    // dt = 1/TickHz ⇒ ticks-to-arrive = ceil((distance / projectileSpeed) · TickHz), all fixed point.
                    var ps = stats[i].ProjectileSpeed;
                    int fly = ps.Raw <= 0
                        ? 0                                              // degenerate 0-speed ⇒ land now (avoids /0)
                        : CeilToInt(Fx.Sqrt((tgtPos - pos[i]).LenSq) / ps * Fx.FromInt(p.TickHz));
                    int arrivalTick = tick + fly;                        // hoisted — JIT-SHAPE GUARD (ctor arg)
                    projectiles.Add(new Projectile(i, ti, dmg, arrivalTick, false, tgtStruct));
                    rec.Fired(tick, i, false, ti, tgtStruct, arrivalTick, pos[i]);   // TRACE (eyes-only)
                }
                cooldown[i] = stats[i].CooldownTicks;                    // reset on fire (spec §8)
            }

            // Armed-tower attacks (spec §5/§8): a structure with a Weapon fires at its nearest enemy UNIT on
            // its own cooldown (range from the tower centre). A structure-dealt lethal blow is NOT credited —
            // the §10 StructureFate has no kill count.
            for (int s = 0; s < m; s++)
            {
                UnitStats? wq = sWeapon[s];
                if (!sAlive[s] || wq is null || sCooldown[s] > 0) continue;
                UnitStats w = wq;
                int t = sTarget[s];
                if (t < 0 || !alive[t]) continue;
                if (!WithinRadius(pos[t], sPos[s], w.Range)) continue;

                long twDmg;
                (sim, twDmg) = RollDamage(sim, w.Atk, variance);         // variance applies to tower fire too

                if (w.Attack == AttackKind.Melee)
                {
                    pending[t] += twDmg;                                 // contact damage; no kill credit
                    rec.Hit(tick, t, false, s, true, twDmg, pos[t]);     // TRACE (eyes-only)
                }
                else
                {
                    var ps = w.ProjectileSpeed;
                    int fly = ps.Raw <= 0
                        ? 0
                        : CeilToInt(Fx.Sqrt((pos[t] - sPos[s]).LenSq) / ps * Fx.FromInt(p.TickHz));
                    int arrivalTick = tick + fly;                        // hoisted — JIT-SHAPE GUARD (ctor arg)
                    projectiles.Add(new Projectile(s, t, twDmg, arrivalTick, true, false));
                    rec.Fired(tick, s, true, t, false, arrivalTick, sPos[s]);   // TRACE (eyes-only)
                }
                sCooldown[s] = w.CooldownTicks;
            }

            // 4 — PROJECTILE RESOLVE (spec §8): on the arrival tick apply damage (point, or AoE within
            // SplashRadius to enemies of the SHOOTER, ascending SlotIndex). Orphan (target dead) ⇒ fizzle;
            // a dead shooter's shot still lands (shooter team/splash read from immutable stats, never alive[]).
            // The AoE unit query uses the grid (rebuilt lazily over the POST-move positions, once per tick on
            // the first splash) when enabled; without a splash projectile this tick there is no rebuild.
            bool aoeGridBuilt = false;
            for (int q = 0; q < projectiles.Count; q++)
            {
                var pr = projectiles[q];
                if (!pr.Active || pr.ArrivalTick != tick) continue;
                projectiles[q] = pr with { Active = false };

                // Orphan ⇒ fizzle: the target (unit or structure) died before arrival.
                if (pr.TargetStructure ? !sAlive[pr.Target] : !alive[pr.Target]) continue;

                // Shooter team / splash are read from the shooter's IMMUTABLE stats (unit or structure),
                // never gated on alive[] — so a dead shooter's (or destroyed tower's) shot still lands.
                int  st      = pr.ShooterStructure ? sTeam[pr.Shooter]                 : team[pr.Shooter];
                Fx   splash  = pr.ShooterStructure ? sWeapon[pr.Shooter]!.SplashRadius : stats[pr.Shooter].SplashRadius;
                bool credits = !pr.ShooterStructure;                 // structures earn no kill credit

                if (!(splash > Fx.Zero))
                {
                    if (pr.TargetStructure)
                    {
                        sPending[pr.Target] += pr.Damage;            // point damage to a structure
                        rec.Hit(tick, pr.Target, true, pr.Shooter, pr.ShooterStructure, pr.Damage, sPos[pr.Target]);
                    }
                    else
                    {
                        pending[pr.Target] += pr.Damage;             // point damage to a unit
                        if (credits && pr.Damage > 0 && killer[pr.Target] < 0) killer[pr.Target] = pr.Shooter;
                        rec.Hit(tick, pr.Target, false, pr.Shooter, pr.ShooterStructure, pr.Damage, pos[pr.Target]);
                    }
                }
                else
                {
                    // AoE (spec §8): homing lands on the target; damage all enemies of the SHOOTER within
                    // SplashRadius — enemy UNITS then enemy STRUCTURES, each ascending SlotIndex.
                    Vec2 center = pr.TargetStructure ? sPos[pr.Target] : pos[pr.Target];
                    if (grid is not null && gridScratch is not null)
                    {
                        if (!aoeGridBuilt) { grid.Build(pos, alive, n, p.ArenaW, p.ArenaH); aoeGridBuilt = true; }
                        int cnt = grid.Query(center, splash, gridScratch);   // candidate superset, ascending SlotIndex
                        for (int qi = 0; qi < cnt; qi++)
                        {
                            int e = gridScratch[qi];
                            if (!alive[e] || team[e] == st) continue;
                            if (!WithinRadius(center, pos[e], splash)) continue;
                            pending[e] += pr.Damage;
                            if (credits && pr.Damage > 0 && killer[e] < 0) killer[e] = pr.Shooter;
                            rec.Hit(tick, e, false, pr.Shooter, pr.ShooterStructure, pr.Damage, pos[e]);
                        }
                    }
                    else
                    {
                        for (int e = 0; e < n; e++)
                        {
                            if (!alive[e] || team[e] == st) continue;
                            if (!WithinRadius(center, pos[e], splash)) continue;
                            pending[e] += pr.Damage;
                            if (credits && pr.Damage > 0 && killer[e] < 0) killer[e] = pr.Shooter;
                            rec.Hit(tick, e, false, pr.Shooter, pr.ShooterStructure, pr.Damage, pos[e]);
                        }
                    }
                    for (int es = 0; es < m; es++)                            // structures stay naive (m is small)
                    {
                        if (!sAlive[es] || sInvuln[es] || sTeam[es] == st) continue;   // invulnerable structures take no splash
                        if (!WithinRadius(center, sPos[es], splash)) continue;
                        sPending[es] += pr.Damage;
                        rec.Hit(tick, es, true, pr.Shooter, pr.ShooterStructure, pr.Damage, sPos[es]);
                    }
                }
            }

            // Compact the in-flight projectile list (Slice-5 fix): drop resolved (Active == false) shots,
            // keeping the still-in-flight ones in their RELATIVE order — so future-tick resolution order, and
            // thus the hash, is byte-unchanged (projectiles themselves are not hashed, but their resolution
            // order drives pending/kill credit which are). Bounds the list over a long ranged battle (it used
            // to grow unbounded: resolved shots were only flagged, never removed → per-tick reallocs). The
            // write-back + RemoveRange shift in place (no per-tick allocation once capacity settles).
            if (projectiles.Count > 0)
            {
                int w = 0;
                for (int q = 0; q < projectiles.Count; q++)
                    if (projectiles[q].Active) projectiles[w++] = projectiles[q];
                if (w < projectiles.Count) projectiles.RemoveRange(w, projectiles.Count - w);
            }

            // 5a — SUDDEN-DEATH RAMP (spec §9/§11): from SuddenDeathTick on, every living MOBILE unit — both
            // sides; never the Capital/towers — takes an escalating fraction of its MaxHp as pending damage,
            // forcing the wave to a decision before the MaxTicks hard cap. Tick k into sudden death deals
            // min(100%, k · RampBpPerTick) of MaxHp, floored at 1 so even a 1-HP unit dies ⇒ guaranteed
            // termination. Environmental ⇒ no kill credit; applied via `pending`, resolved by the death phase.
            if (tick >= p.SuddenDeathTick)
            {
                int over = tick - p.SuddenDeathTick + 1;                 // 1,2,3,… ticks into sudden death (hoisted)
                long bp  = (long)over * RampBpPerTick;
                if (bp > 10000) bp = 10000;                              // cap at 100% MaxHp/tick
                for (int i = 0; i < n; i++)
                {
                    if (!alive[i]) continue;
                    long r = (long)((Int128)stats[i].MaxHp * bp / 10000);
                    if (r < 1) r = 1;                                    // always make progress ⇒ termination
                    pending[i] += r;
                }
            }

            // 5 — DEATH (spec §3 simultaneity): apply all pendingDamage to the snapshot, then mark the dead.
            for (int i = 0; i < n; i++)
            {
                if (!alive[i] || pending[i] == 0) continue;
                hp[i] -= pending[i];
                if (hp[i] <= 0)
                {
                    alive[i] = false;
                    disp[i]  = UnitDisposition.Killed;               // combat death — the defense working
                    if (killer[i] >= 0) kills[killer[i]]++;
                    rec.Died(tick, i, false, killer[i], pos[i]);     // TRACE (eyes-only)
                }
            }
            // structures take their pending damage against the same tick-start snapshot (sHp written ONLY here,
            // so it is the snapshot — mirrors units). A destroyed structure frees its footprint next tick.
            // Invulnerable structures (the Capital / indestructible towers) never take damage, so they are
            // never a pending target — the guard is belt-and-suspenders.
            for (int s = 0; s < m; s++)
            {
                if (!sAlive[s] || sInvuln[s] || sPending[s] == 0) continue;
                sHp[s] -= sPending[s];
                if (sHp[s] <= 0) { sAlive[s] = false; rec.Died(tick, s, true, -1, sPos[s]); }   // TRACE (eyes-only)
            }

            // 6 — BREACH (wave-defense §11): a LIVING attacker that reached the Capital's Radius this tick is
            // removed and costs one life. After death, so an attacker the defense killed this same tick counts
            // as Killed, not a breach. Ascending SlotIndex ⇒ the count is order-independent. (No Capital ⇒ no
            // breach possible.)
            if (capital >= 0)
            {
                Vec2 capPos = sPos[capital];
                Fx   capR   = sRadius[capital];
                for (int i = 0; i < n; i++)
                {
                    if (!alive[i] || team[i] != AttackerTeam) continue;
                    if (!WithinRadius(capPos, pos[i], capR)) continue;
                    alive[i] = false;
                    disp[i]  = UnitDisposition.Breached;
                    breaches++;
                    rec.Breached(tick, i, capital, pos[i]);          // TRACE (eyes-only)
                }
            }

            // cooldowns tick down for the living (even out-of-range units stay "loaded" and fire on arrival).
            for (int i = 0; i < n; i++) if (alive[i]) cooldown[i]--;
            for (int s = 0; s < m; s++) if (sAlive[s]) sCooldown[s]--;

            // cosmetic draws prove stream separation: never touch the hash (gate 4).
            for (int c = 0; c < setup.CosmeticDrawsPerTick; c++) (cosmetic, _) = Pcg32.Next(cosmetic);

            // 6b — SPAWN (summoning-spec §4/§5): mid-battle summoning, AFTER death + breach (a summoner the
            // defense killed, or an attacker that breached, this tick is !alive and does not spawn) and BEFORE
            // the end-check (a freshly-spawned attacker counts as a living attacker ⇒ the wave continues). A
            // new unit does NOT act on its creation tick: breach/attack/ramp/cooldown-tick already ran, and
            // `preSpawn` freezes the reserve cursor so this loop never reaches a slot activated this very tick.
            // Summoners run by ascending SlotIndex — units then structures (summoning-spec §5); each spawn
            // activates the lowest free reserve slot (ascending, no RNG): the deterministic ID allocation.
            if (anySummoner)
            {
                int preSpawn = nextReserve;
                for (int i = 0; i < preSpawn; i++)
                {
                    if (!alive[i]) continue;
                    var sp = stats[i].Spawn;
                    if (sp is not null)
                    {
                        int before = nextReserve;
                        RunSummoner(sp, team[i], pos[i], ref spawnCd[i], ref spawnedSoFar[i]);
                        rec.Spawned(tick, before, nextReserve, i, false, pos);   // TRACE (eyes-only)
                    }
                }
                for (int s = 0; s < m; s++)
                {
                    if (!sAlive[s]) continue;
                    var sp = sSpawn[s];
                    if (sp is not null)
                    {
                        int before = nextReserve;
                        RunSummoner(sp, sTeam[s], sPos[s], ref sSpawnCd[s], ref sSpawnedSoFar[s]);
                        rec.Spawned(tick, before, nextReserve, s, true, pos);    // TRACE (eyes-only)
                    }
                }
            }

            // --- TRACE (eyes-only): the settled per-tick frame (frame index tick+1), captured AFTER the spawn
            // phase and BEFORE the end-check (which only reads + breaks), so EVERY tick — including the terminal
            // one — yields one frame over the present region [0, nextReserve).
            rec.Frame(pos, hp, alive, team, extSlot, nextReserve, sHp, sAlive, m);

            // 7 — END CHECK (wave-defense §11): the battle resolves when the attacking wave is gone — no
            // living AttackerTeam units remain (each was Killed by the defense or Breached on reaching the
            // Capital). No symmetric castle/annihilation rule: defender losses never end the fight, so every
            // attacker that can breach is given the chance to, and the breach count is complete.
            int attackersAlive = 0;
            for (int i = 0; i < n; i++) if (alive[i] && team[i] == AttackerTeam) attackersAlive++;
            if (attackersAlive == 0) { elapsed = tick + 1; break; }
        }

        // Outcome (wave-defense §11): the breach count IS the life damage; Cleared ⟺ zero breaches.
        var outcome = breaches > 0 ? BattleOutcome.Breached : BattleOutcome.Cleared;
        int life = breaches;

        // Fates cover the PRESENT region [0, nextReserve): the initial roster plus every reserve slot ever
        // activated (ascending SlotIndex). Un-activated reserve slots are NOT units — neither survivor nor
        // casualty (summoning-spec §6) — so they get no fate. For a non-summoning battle nextReserve == n, so
        // this is the whole roster exactly as before.
        var fates = ImmutableArray.CreateBuilder<UnitFate>(nextReserve);
        for (int i = 0; i < nextReserve; i++)
        {
            long remainingHp = alive[i] ? hp[i] : Math.Max(0, hp[i]);    // hoisted — JIT-SHAPE GUARD (ctor arg)
            fates.Add(new UnitFate(extSlot[i], disp[i], remainingHp, kills[i]));
        }

        var sFates = ImmutableArray.CreateBuilder<StructureFate>(m);
        for (int s = 0; s < m; s++)
        {
            long remainingHp = sAlive[s] ? sHp[s] : Math.Max(0, sHp[s]);  // hoisted — JIT-SHAPE GUARD (ctor arg)
            sFates.Add(new StructureFate(sExtSlot[s], sAlive[s], remainingHp));
        }

        var state  = new SimState(pos, hp, cooldown, targetSlot, alive, sPos, sHp, sRadius, sAlive, sim, elapsed);
        var result = new BattleResult(outcome, elapsed, fates.MoveToImmutable(), sFates.MoveToImmutable(), life,
                                      Hash(nextReserve, pos, hp, cooldown, targetSlot, alive, spawnCd, spawnedSoFar,
                                           sHp, sAlive, sSpawnCd, sSpawnedSoFar, sim, elapsed));
        return (result, state);
    }

    /// <summary>Ceil of a non-negative fixed-point value to an int (integer-only; no float).</summary>
    private static int CeilToInt(Fx v)
    {
        long floor = v.Raw / Fx.Scale;                        // raw ≥ 0 ⇒ truncation == floor
        return (int)(v.Raw % Fx.Scale == 0 ? floor : floor + 1);
    }

    /// <summary>Nearest living enemy UNIT to an origin point/team, by raw squared distance; ascending
    /// SlotIndex breaks ties (lower index wins). Used for armed-tower targeting (towers attack units).</summary>
    private static int NearestEnemyUnit(Vec2 from, int fromTeam, Vec2[] pos, int[] team, bool[] alive)
    {
        int best = -1;
        long bestD = long.MaxValue;
        for (int k = 0; k < pos.Length; k++)          // ascending SlotIndex; lower index wins ties
        {
            if (!alive[k] || team[k] == fromTeam) continue;
            long d = (pos[k] - from).LenSq.Raw;
            if (d < bestD) { bestD = d; best = k; }
        }
        return best;
    }

    /// <summary>Nearest living enemy to a unit among UNITS and STRUCTURES, by centre squared distance
    /// (spec §7). Units are scanned first with a strict <c>&lt;</c>, so at an exact tie a unit beats a
    /// structure and a lower SlotIndex beats a higher one. Returns an encoded handle: <c>[0,n)</c> = unit
    /// slot, <c>[n, n+m)</c> = structure <c>(handle − n)</c>, <c>−1</c> = no enemy. (With no structures this
    /// is byte-for-byte the old unit-only nearest, so pre-Slice-3 behaviour/hashes are unchanged.)</summary>
    private static int NearestTarget(Vec2 from, int fromTeam, Vec2[] pos, int[] team, bool[] alive,
                                     Vec2[] sPos, int[] sTeam, bool[] sAlive, bool[] sInvuln, int n)
    {
        int best = -1;
        long bestD = long.MaxValue;
        for (int k = 0; k < n; k++)                   // units first (ascending SlotIndex)
        {
            if (!alive[k] || team[k] == fromTeam) continue;
            long d = (pos[k] - from).LenSq.Raw;
            if (d < bestD) { bestD = d; best = k; }
        }
        for (int s = 0; s < sPos.Length; s++)         // then DESTRUCTIBLE structures (ascending SlotIndex)
        {
            if (!sAlive[s] || sInvuln[s] || sTeam[s] == fromTeam) continue;  // invulnerable (Capital/tower) never targeted
            long d = (sPos[s] - from).LenSq.Raw;
            if (d < bestD) { bestD = d; best = n + s; }
        }
        return best;
    }

    /// <summary>A unit's current target handle is stale (needs a re-pick) when it is unset, or the referenced
    /// unit/structure is dead or now on the same team.</summary>
    private static bool TargetStale(int t, int myTeam, int n, bool[] alive, int[] team, bool[] sAlive, int[] sTeam)
    {
        if (t < 0) return true;
        if (t < n) return !alive[t] || team[t] == myTeam;
        int s = t - n;
        return !sAlive[s] || sTeam[s] == myTeam;
    }

    /// <summary>Inclusive squared-distance radius test (the one predicate behind firing-range and AoE): a point exactly at <paramref name="r"/> is IN.</summary>
    internal static bool WithinRadius(Vec2 center, Vec2 p, Fx r) => (p - center).LenSq <= r * r;

    /// <summary>
    /// Ruleset damage variance (spec §8: "± sim-stream variance … if the ruleset defines it"). The genuine
    /// <c>sim</c>-stream combat consumer (Slice 4), replacing Slices 0–3's placeholder movement jitter.
    /// <b>Off (<paramref name="pct"/> ≤ 0) returns <paramref name="atk"/> unchanged and draws NOTHING</b> —
    /// so a no-variance ruleset is byte-identical to flat damage and consumes zero sim entropy (proven by
    /// <c>VarianceTests.VarianceOff_DrawsNothingFromSimStream</c>). When on, ONE draw scales damage by a
    /// factor in <c>[100 − pct, 100 + pct] / 100</c> (floored at 0; integer, truncating, formed in
    /// <see cref="Int128"/> so roguelike-scale <c>atk</c> never overflows). Called in the attack phase's
    /// ascending-SlotIndex order, so the draw sequence — and thus the hash — is deterministic.
    /// </summary>
    private static (RngState Sim, long Damage) RollDamage(RngState sim, long atk, int pct)
    {
        if (pct <= 0) return (sim, atk);                     // OFF ⇒ flat, no draw
        uint span = (uint)(2 * pct + 1);                     // r ∈ [0, 2·pct]           (hoisted)
        (sim, uint r) = Pcg32.NextBelow(sim, span);
        int factor = 100 - pct + (int)r;                     // ∈ [100 − pct, 100 + pct] (hoisted)
        if (factor < 0) factor = 0;                          // never negative (no "healing" from variance)
        long scaled = (long)((Int128)atk * factor / 100);
        return (sim, scaled);
    }

    /// <summary>
    /// Canonical state hash (spec §3; Slice-6 extension). Per unit in ascending SlotIndex — <c>x.Bits,
    /// y.Bits, hp, cooldown, targetSlot, alive, spawnCooldown, spawnedSoFar</c>; then per structure in
    /// ascending SlotIndex — <c>hp, alive, spawnCooldown, spawnedSoFar</c>; then <c>sim.State, sim.Stream,
    /// tick</c>. Explicit LITTLE-ENDIAN (never <c>BitConverter</c>), no map iteration. Team / radius /
    /// isCastle / live cooldown are NOT hashed (immutable inputs, or internal deterministic state); the two
    /// per-summoner fields ARE (summoning-spec §3: they drive future spawns, so they are simulation state —
    /// they read 0 for every non-summoner, keeping the layout fixed-size).
    /// <para>
    /// <paramref name="unitCount"/> is the PRESENT region [0, highWater): the initial roster plus every
    /// reserve slot ever activated — NOT the full <c>UnitCeiling</c>. A never-activated reserve slot is not a
    /// unit, so it is excluded; this keeps the hash independent of the ceiling constant while staying
    /// deterministic (same setup ⇒ same activations ⇒ same region). For a non-summoning battle it equals the
    /// SoA length, exactly as before. (A documented refinement of summoning-spec §8's "all ceiling slots".)
    /// <b>With zero structures the structure block is empty</b>, so a unit-only hash still has no structure
    /// bytes. The Slice-1/2/3 goldens move only by the two new per-unit/-structure fields — a layout re-pin.
    /// </para>
    /// </summary>
    internal static string Hash(int unitCount,
                                Vec2[] pos, long[] hp, int[] cooldown, int[] targetSlot, bool[] alive,
                                int[] spawnCd, int[] spawnedSoFar,
                                long[] sHp, bool[] sAlive, int[] sSpawnCd, int[] sSpawnedSoFar,
                                RngState sim, int tick)
    {
        int n = unitCount;
        int m = sHp.Length;
        var buf = new byte[n * (8 + 8 + 8 + 4 + 4 + 1 + 4 + 4) + m * (8 + 1 + 4 + 4) + 8 + 8 + 4];
        int o = 0;
        void W8(long v) { BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(o), v); o += 8; }
        void W4(int v)  { BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o), v); o += 4; }

        for (int i = 0; i < n; i++)
        {
            W8(pos[i].X.Bits); W8(pos[i].Y.Bits); W8(hp[i]); W4(cooldown[i]); W4(targetSlot[i]);
            buf[o++] = (byte)(alive[i] ? 1 : 0);
            W4(spawnCd[i]); W4(spawnedSoFar[i]);          // Slice-6 per-summoner state (0 for non-summoners)
        }
        for (int s = 0; s < m; s++)                   // structures: hp, alive, + producer state (spec §3)
        {
            W8(sHp[s]);
            buf[o++] = (byte)(sAlive[s] ? 1 : 0);
            W4(sSpawnCd[s]); W4(sSpawnedSoFar[s]);        // Slice-6 per-producer state (0 for non-producers)
        }
        W8(unchecked((long)sim.State));
        W8(unchecked((long)sim.Stream));
        W4(tick);
        return Convert.ToHexStringLower(SHA256.HashData(buf));
    }

    /// <summary>Final SoA snapshot (internal; for the no-NaN/footprint fuzz + hash tests). Not part of the
    /// public contract. Carries the structure SoA (pos/hp/radius/alive) alongside the unit SoA.</summary>
    internal readonly record struct SimState(
        Vec2[] Pos, long[] Hp, int[] Cooldown, int[] TargetSlot, bool[] Alive,
        Vec2[] SPos, long[] SHp, Fx[] SRadius, bool[] SAlive, RngState Sim, int Tick);

    /// <summary>An in-flight homing projectile (spec §8). Shooter/Target are SoA indices; the kind flags say
    /// whether each is a structure. Team/splash are read from the shooter's IMMUTABLE stats at resolve time,
    /// so a dead shooter's (or destroyed tower's) shot still lands. Not hashed.</summary>
    private readonly record struct Projectile(
        int Shooter, int Target, long Damage, int ArrivalTick, bool ShooterStructure, bool TargetStructure)
    {
        public bool Active { get; init; } = true;
    }
}
