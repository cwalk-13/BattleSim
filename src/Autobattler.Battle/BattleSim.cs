using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Autobattler.Battle;

/// <summary>
/// The deterministic battle resolver. Slice 1 grows the near-empty harness into the §4 tick loop for
/// melee combat: retarget → move → attack → (projectile-resolve: Slice 2) → death → end-check.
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
    // §11 life-damage placeholder constants (tunable later via simulated runs; do NOT gate combat on these).
    private const int LifeCap = 20;
    private const int LifeDivisor = 2;

    // Authored fixed-point constants, converted ONCE here (never via FromDouble inside the tick loop).
    // JitterMag is the placeholder movement jitter magnitude (±JitterMag on X; removed in Slice 4).
    private static readonly Fx JitterMag     = Fx.FromDouble(0.001);
    private static readonly Fx SeparationCap = Fx.FromDouble(0.05);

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
    public static BattleResult Resolve(BattleSetup setup) => ResolveWithState(setup).Result;

    /// <summary>Resolve and also hand back the final SoA state — used by the no-NaN invariant fuzz and hash tests.</summary>
    internal static (BattleResult Result, SimState State) ResolveWithState(BattleSetup setup)
    {
        var p = setup.Params;
        int n = setup.Units.Length;

        // Load the unit SoA in ascending SlotIndex order (defensive sort; input is normally already sorted).
        // SlotIndex is the canonical identity; the SoA index after sorting == ascending-SlotIndex position.
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        Array.Sort(order, (a, b) => setup.Units[a].SlotIndex.CompareTo(setup.Units[b].SlotIndex));

        var pos        = new Vec2[n];
        var hp         = new long[n];
        var cooldown   = new int[n];
        var targetSlot = new int[n];
        var team       = new int[n];
        var alive      = new bool[n];
        var kills      = new int[n];
        var extSlot    = new int[n];              // external SlotIndex, for the fates
        var stats      = new UnitStats[n];
        for (int i = 0; i < n; i++)
        {
            var u = setup.Units[order[i]];
            pos[i] = u.Pos; team[i] = u.Team; stats[i] = u.Stats;
            hp[i] = u.Stats.MaxHp; cooldown[i] = 0;    // cooldown 0 ⇒ ready on tick 0
            targetSlot[i] = -1; alive[i] = u.Stats.MaxHp > 0; kills[i] = 0; extSlot[i] = u.SlotIndex;
        }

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
        var sWeapon   = new UnitStats?[m];
        var sAlive    = new bool[m];
        var sCooldown = new int[m];
        var sTarget   = new int[m];
        var sExtSlot  = new int[m];
        for (int i = 0; i < m; i++)
        {
            var s = structs[sOrder[i]];
            sPos[i] = s.Pos; sHp[i] = s.MaxHp; sRadius[i] = s.Radius; sTeam[i] = s.Team;
            sIsCastle[i] = s.IsCastle; sWeapon[i] = s.Weapon; sAlive[i] = s.MaxHp > 0;
            sCooldown[i] = 0; sTarget[i] = -1; sExtSlot[i] = s.SlotIndex;
        }
        var sPending = new long[m];

        var sim      = Pcg32.Seed(setup.Seed, 1);     // gameplay stream (id 1)
        var cosmetic = Pcg32.Seed(setup.Seed, 2);     // view-only (id 2); must NOT affect the hash

        var pending = new long[n];
        var killer  = new int[n];
        var next    = new Vec2[n];

        // In-flight projectiles (spec §8): homing / guaranteed-hit, resolved on their arrival tick. An
        // ordered List (never a map) keyed by insertion order (tick, ascending shooter SlotIndex) keeps
        // resolution deterministic. Not hashed (spec §3 hashes units/structures, not in-flight shots).
        var projectiles = new List<Projectile>();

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
                    targetSlot[i] = NearestTarget(pos[i], team[i], pos, team, alive, sPos, sTeam, sAlive, n);
            }
            for (int s = 0; s < m; s++)
            {
                if (!sAlive[s] || sWeapon[s] is null) continue;
                int t = sTarget[s];
                bool stale = t < 0 || !alive[t] || team[t] == sTeam[s];
                if (stale || tick % p.RetargetEveryTicks == 0)
                    sTarget[s] = NearestEnemyUnit(sPos[s], sTeam[s], pos, team, alive);
            }

            // 2 — MOVE (Free2D, deterministic): advance toward target to range, placeholder jitter, capped
            // separation, clamp to arena. Read the tick-start snapshot, write `next`, then swap (order-independent).
            for (int i = 0; i < n; i++)
            {
                if (!alive[i]) { next[i] = pos[i]; continue; }
                int t = targetSlot[i];
                Vec2 step;
                if (t < 0)
                {
                    step = pos[i];
                }
                else if (t < n)                                  // target is a unit: stop at Range
                {
                    step = pos[i].AdvanceToRange(pos[t], stats[i].Speed, stats[i].Range);
                }
                else                                             // target is a structure: stop at Range + Radius
                {
                    int ts = t - n;
                    Fx effRange = stats[i].Range + sRadius[ts];  // hoisted — JIT-SHAPE GUARD
                    step = pos[i].AdvanceToRange(sPos[ts], stats[i].Speed, effRange);
                }

                // PLACEHOLDER sim-stream consumer (gate 5 seed-sensitivity before combat variance exists).
                // Slice 1 keeps flat damage, so the jitter is still the sim-stream consumer. REMOVE in Slice 4
                // when combat damage variance / crit takes over and movement becomes jitter-free.
                uint j;
                (sim, j) = Pcg32.NextBelow(sim, 3);
                int jitterDir  = (int)j % 3 - 1;                 // -1 | 0 | +1 (hoisted — JIT-SHAPE GUARD)
                Fx  jitterX    = Fx.FromInt(jitterDir) * JitterMag;
                step += new Vec2(jitterX, Fx.Zero);

                step += Separation(i, pos, team, alive);
                step  = step.Clamp(p.ArenaW, p.ArenaH);
                // Footprint exclusion (spec §6) is the LAST thing applied, so the post-move snapshot (what is
                // hashed and asserted) never has a living unit strictly inside a living structure's disc.
                step  = ClampOutOfStructures(step, sPos, sRadius, sAlive);
                next[i] = step;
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

                if (stats[i].Attack == AttackKind.Melee)
                {
                    long dmg = stats[i].Atk;
                    if (tgtStruct)
                    {
                        sPending[ti] += dmg;                             // structures carry no kill credit
                    }
                    else
                    {
                        pending[ti] += dmg;
                        if (dmg > 0 && killer[ti] < 0) killer[ti] = i;   // lowest-slot hitter of the lethal tick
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
                    projectiles.Add(new Projectile(i, ti, stats[i].Atk, arrivalTick, false, tgtStruct));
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

                if (w.Attack == AttackKind.Melee)
                {
                    pending[t] += w.Atk;                                 // contact damage; no kill credit
                }
                else
                {
                    var ps = w.ProjectileSpeed;
                    int fly = ps.Raw <= 0
                        ? 0
                        : CeilToInt(Fx.Sqrt((pos[t] - sPos[s]).LenSq) / ps * Fx.FromInt(p.TickHz));
                    int arrivalTick = tick + fly;                        // hoisted — JIT-SHAPE GUARD (ctor arg)
                    projectiles.Add(new Projectile(s, t, w.Atk, arrivalTick, true, false));
                }
                sCooldown[s] = w.CooldownTicks;
            }

            // 4 — PROJECTILE RESOLVE (spec §8): on the arrival tick apply damage (point, or AoE within
            // SplashRadius to enemies of the SHOOTER, ascending SlotIndex). Orphan (target dead) ⇒ fizzle;
            // a dead shooter's shot still lands (shooter team/splash read from immutable stats, never alive[]).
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
                    }
                    else
                    {
                        pending[pr.Target] += pr.Damage;             // point damage to a unit
                        if (credits && pr.Damage > 0 && killer[pr.Target] < 0) killer[pr.Target] = pr.Shooter;
                    }
                }
                else
                {
                    // AoE (spec §8): homing lands on the target; damage all enemies of the SHOOTER within
                    // SplashRadius — enemy UNITS then enemy STRUCTURES, each ascending SlotIndex.
                    Vec2 center = pr.TargetStructure ? sPos[pr.Target] : pos[pr.Target];
                    for (int e = 0; e < n; e++)
                    {
                        if (!alive[e] || team[e] == st) continue;
                        if (!WithinRadius(center, pos[e], splash)) continue;
                        pending[e] += pr.Damage;
                        if (credits && pr.Damage > 0 && killer[e] < 0) killer[e] = pr.Shooter;
                    }
                    for (int es = 0; es < m; es++)
                    {
                        if (!sAlive[es] || sTeam[es] == st) continue;
                        if (!WithinRadius(center, sPos[es], splash)) continue;
                        sPending[es] += pr.Damage;
                    }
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
                    if (killer[i] >= 0) kills[killer[i]]++;
                }
            }
            // structures take their pending damage against the same tick-start snapshot (sHp written ONLY here,
            // so it is the snapshot — mirrors units). A destroyed structure frees its footprint next tick.
            for (int s = 0; s < m; s++)
            {
                if (!sAlive[s] || sPending[s] == 0) continue;
                sHp[s] -= sPending[s];
                if (sHp[s] <= 0) sAlive[s] = false;
            }

            // cooldowns tick down for the living (even out-of-range units stay "loaded" and fire on arrival).
            for (int i = 0; i < n; i++) if (alive[i]) cooldown[i]--;
            for (int s = 0; s < m; s++) if (sAlive[s]) sCooldown[s]--;

            // cosmetic draws prove stream separation: never touch the hash (gate 4).
            for (int c = 0; c < setup.CosmeticDrawsPerTick; c++) (cosmetic, _) = Pcg32.Next(cosmetic);

            // 6 — END CHECK (spec §11): a team is defeated when its castle is destroyed (even with units still
            // alive), or — having no castle — when all its units are dead. A destroyed castle ends it NOW.
            bool aDefeated = Defeated(0, team, alive, sTeam, sAlive, sIsCastle);
            bool bDefeated = Defeated(1, team, alive, sTeam, sAlive, sIsCastle);
            if (aDefeated || bDefeated) { elapsed = tick + 1; break; }
        }

        var outcome = DecideOutcome(team, alive, hp, stats, sTeam, sAlive, sIsCastle, out int survivingTeamB);
        int life = outcome == BattleOutcome.TeamBWin
            ? Math.Min(LifeCap, CeilDiv(survivingTeamB, LifeDivisor))
            : 0;                                                      // win / draw ⇒ 0 (§11; draw is a placeholder)

        var fates = ImmutableArray.CreateBuilder<UnitFate>(n);
        for (int i = 0; i < n; i++)
        {
            long remainingHp = alive[i] ? hp[i] : Math.Max(0, hp[i]);    // hoisted — JIT-SHAPE GUARD (ctor arg)
            fates.Add(new UnitFate(extSlot[i], alive[i], remainingHp, kills[i]));
        }

        var sFates = ImmutableArray.CreateBuilder<StructureFate>(m);
        for (int s = 0; s < m; s++)
        {
            long remainingHp = sAlive[s] ? sHp[s] : Math.Max(0, sHp[s]);  // hoisted — JIT-SHAPE GUARD (ctor arg)
            sFates.Add(new StructureFate(sExtSlot[s], sAlive[s], remainingHp));
        }

        var state  = new SimState(pos, hp, cooldown, targetSlot, alive, sPos, sHp, sRadius, sAlive, sim, elapsed);
        var result = new BattleResult(outcome, elapsed, fates.MoveToImmutable(), sFates.MoveToImmutable(), life,
                                      Hash(pos, hp, cooldown, targetSlot, alive, sHp, sAlive, sim, elapsed));
        return (result, state);
    }

    /// <summary>
    /// Outcome (spec §11). A team is <see cref="Defeated"/> when its castle is destroyed, or — with no castle
    /// — all its units are dead. Both defeated ⇒ Draw; exactly one ⇒ the other wins. Timeout with neither
    /// defeated ⇒ the greater surviving UNIT-HP fraction (structures do not count toward the fraction in v1),
    /// else Draw. <paramref name="survivingTeamB"/> = surviving enemy UNIT count for <c>PlayerLifeDamage</c>.
    /// </summary>
    private static BattleOutcome DecideOutcome(
        int[] team, bool[] alive, long[] hp, UnitStats[] stats,
        int[] sTeam, bool[] sAlive, bool[] sIsCastle, out int survivingTeamB)
    {
        long aHp = 0, bHp = 0, aMax = 0, bMax = 0;
        int bAliveUnits = 0;
        for (int i = 0; i < team.Length; i++)
        {
            if (team[i] == 0) { aMax += stats[i].MaxHp; if (alive[i]) aHp += hp[i]; }
            else              { bMax += stats[i].MaxHp; if (alive[i]) { bHp += hp[i]; bAliveUnits++; } }
        }
        survivingTeamB = bAliveUnits;

        bool aDef = Defeated(0, team, alive, sTeam, sAlive, sIsCastle);
        bool bDef = Defeated(1, team, alive, sTeam, sAlive, sIsCastle);
        if (aDef && bDef) return BattleOutcome.Draw;
        if (bDef)         return BattleOutcome.TeamAWin;
        if (aDef)         return BattleOutcome.TeamBWin;

        // Timeout, neither defeated: greater surviving UNIT-HP fraction. Compare aHp/aMax vs bHp/bMax by
        // cross-multiplication in Int128 — no float, fully deterministic, overflow-safe for roguelike HP.
        // A side with no units has that denominator 0; if both are 0 (castles only) the cross is 0 == 0 ⇒ Draw.
        Int128 aCross = (Int128)aHp * bMax;
        Int128 bCross = (Int128)bHp * aMax;
        if (aCross > bCross) return BattleOutcome.TeamAWin;
        if (bCross > aCross) return BattleOutcome.TeamBWin;
        return BattleOutcome.Draw;
    }

    /// <summary>A team is defeated (spec §11): if it HAS at least one castle, when every one of its castles is
    /// destroyed (even with units still alive); otherwise when all of its units are dead.</summary>
    private static bool Defeated(int teamId, int[] team, bool[] alive, int[] sTeam, bool[] sAlive, bool[] sIsCastle)
    {
        bool hasCastle = false, castleAlive = false;
        for (int s = 0; s < sTeam.Length; s++)
            if (sTeam[s] == teamId && sIsCastle[s]) { hasCastle = true; if (sAlive[s]) castleAlive = true; }
        if (hasCastle) return !castleAlive;

        for (int i = 0; i < team.Length; i++)
            if (team[i] == teamId && alive[i]) return false;     // a living unit ⇒ not defeated
        return true;                                             // no castle and no living units ⇒ defeated
    }

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;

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
                                     Vec2[] sPos, int[] sTeam, bool[] sAlive, int n)
    {
        int best = -1;
        long bestD = long.MaxValue;
        for (int k = 0; k < n; k++)                   // units first (ascending SlotIndex)
        {
            if (!alive[k] || team[k] == fromTeam) continue;
            long d = (pos[k] - from).LenSq.Raw;
            if (d < bestD) { bestD = d; best = k; }
        }
        for (int s = 0; s < sPos.Length; s++)         // then structures (ascending SlotIndex)
        {
            if (!sAlive[s] || sTeam[s] == fromTeam) continue;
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

    /// <summary>Push a point out of every LIVING structure footprint (a disc of Radius), iterating ascending
    /// SlotIndex (spec §6 "clamp out of structure footprints"; no pathfinding). A point strictly inside a
    /// disc is projected onto the circle boundary; a coincident point is pushed +X by Radius (deterministic).
    /// Fixed-point truncation can leave the result a hair inside, so footprint assertions allow a small
    /// tolerance. Dead structures free their footprint (skipped here).</summary>
    private static Vec2 ClampOutOfStructures(Vec2 pt, Vec2[] sPos, Fx[] sRadius, bool[] sAlive)
    {
        for (int s = 0; s < sPos.Length; s++)
        {
            if (!sAlive[s]) continue;
            Fx r = sRadius[s];
            if (!(r > Fx.Zero)) continue;
            Vec2 d      = pt - sPos[s];
            long distSq = d.LenSq.Raw;
            long rSq    = (r * r).Raw;
            if (distSq >= rSq) continue;                 // outside or exactly on the boundary ⇒ leave
            if (distSq <= 0)
            {
                Fx pushedX = sPos[s].X + r;              // coincident centre: deterministic +X push (hoisted)
                pt = new Vec2(pushedX, sPos[s].Y);
            }
            else
            {
                pt = sPos[s].StepToward(pt, r);          // project onto the circle boundary
            }
        }
        return pt;
    }

    /// <summary>Inclusive squared-distance radius test (the one predicate behind firing-range and AoE): a point exactly at <paramref name="r"/> is IN.</summary>
    internal static bool WithinRadius(Vec2 center, Vec2 p, Fx r) => (p - center).LenSq <= r * r;

    private static Vec2 Separation(int i, Vec2[] pos, int[] team, bool[] alive)
    {
        var push   = new Vec2(Fx.Zero, Fx.Zero);
        var origin = new Vec2(Fx.Zero, Fx.Zero);
        for (int k = 0; k < pos.Length; k++)
        {
            if (k == i || !alive[k] || team[k] != team[i]) continue;   // dead units free their space
            var d = pos[i] - pos[k];
            long lenSq = d.LenSq.Raw;                                   // 0 < lenSq < 1.0  (raw: 0 < lenSq < Scale)
            if (lenSq < Fx.Scale && lenSq > 0)
                push += d.StepToward(origin, SeparationCap) * Fx.FromInt(-1);
        }
        return push;
    }

    /// <summary>
    /// Canonical state hash (spec §3): per unit in ascending SlotIndex — <c>x.Bits, y.Bits, hp, cooldown,
    /// targetSlot, alive</c>; then per structure in ascending SlotIndex — <c>hp, alive</c>; then
    /// <c>sim.State, sim.Stream, tick</c>. Explicit LITTLE-ENDIAN (never <c>BitConverter</c>), no map
    /// iteration. Team / radius / isCastle / cooldown are NOT hashed (immutable inputs, or internal
    /// deterministic state). <b>With zero structures the structure block is empty, so a unit-only hash is
    /// byte-identical to the pre-Slice-3 layout</b> — the Slice-1/2 goldens do not move.
    /// </summary>
    internal static string Hash(Vec2[] pos, long[] hp, int[] cooldown, int[] targetSlot, bool[] alive,
                                long[] sHp, bool[] sAlive, RngState sim, int tick)
    {
        int n = pos.Length;
        int m = sHp.Length;
        var buf = new byte[n * (8 + 8 + 8 + 4 + 4 + 1) + m * (8 + 1) + 8 + 8 + 4];
        int o = 0;
        void W8(long v) { BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(o), v); o += 8; }
        void W4(int v)  { BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o), v); o += 4; }

        for (int i = 0; i < n; i++)
        {
            W8(pos[i].X.Bits); W8(pos[i].Y.Bits); W8(hp[i]); W4(cooldown[i]); W4(targetSlot[i]);
            buf[o++] = (byte)(alive[i] ? 1 : 0);
        }
        for (int s = 0; s < m; s++)                   // structures: hp, alive (spec §3)
        {
            W8(sHp[s]);
            buf[o++] = (byte)(sAlive[s] ? 1 : 0);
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
