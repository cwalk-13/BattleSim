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

        var sim      = Pcg32.Seed(setup.Seed, 1);     // gameplay stream (id 1)
        var cosmetic = Pcg32.Seed(setup.Seed, 2);     // view-only (id 2); must NOT affect the hash

        var pending = new long[n];
        var killer  = new int[n];
        var next    = new Vec2[n];

        // In-flight projectiles (spec §8): homing / guaranteed-hit, resolved on their arrival tick. An
        // ordered List (never a map) keyed by insertion order (tick, ascending shooter SlotIndex) keeps
        // resolution deterministic. Not hashed (spec §3 hashes units/structures, not in-flight shots).
        var projectiles = new List<Projectile>();
        double dt = 1.0 / p.TickHz;

        int elapsed = p.MaxTicks;
        for (int tick = 0; tick < p.MaxTicks; tick++)
        {
            // 1 — RETARGET (spec §7): sticky; re-pick on cadence, or immediately when the target is gone.
            for (int i = 0; i < n; i++)
            {
                if (!alive[i]) continue;
                int t = targetSlot[i];
                bool stale = t < 0 || !alive[t] || team[t] == team[i];
                if (stale || tick % p.RetargetEveryTicks == 0)
                    targetSlot[i] = NearestEnemy(i, pos, team, alive);
            }

            // 2 — MOVE (Free2D, deterministic): advance toward target to range, placeholder jitter, capped
            // separation, clamp to arena. Read the tick-start snapshot, write `next`, then swap (order-independent).
            for (int i = 0; i < n; i++)
            {
                if (!alive[i]) { next[i] = pos[i]; continue; }
                int t = targetSlot[i];
                Vec2 step = t < 0 ? pos[i] : pos[i].AdvanceToRange(pos[t], stats[i].Speed, stats[i].Range);

                // PLACEHOLDER sim-stream consumer (gate 5 seed-sensitivity before combat variance exists).
                // Slice 1 keeps flat damage, so the jitter is still the sim-stream consumer. REMOVE in Slice 4
                // when combat damage variance / crit takes over and movement becomes jitter-free.
                uint j;
                (sim, j) = Pcg32.NextBelow(sim, 3);
                step += new Vec2(Fx.FromInt((int)j % 3 - 1) * new Fx(0.001), Fx.FromInt(0));

                step += Separation(i, pos, team, alive);
                next[i] = step.Clamp(p.ArenaW, p.ArenaH);
            }
            (pos, next) = (next, pos);

            // 3 — ATTACK: for each living unit whose target is in range and cooldown is ready, melee applies
            // pendingDamage against the tick-start HP snapshot now; ranged spawns a homing projectile.
            // Iterate ascending SlotIndex.
            Array.Clear(pending);
            for (int i = 0; i < n; i++) killer[i] = -1;
            for (int i = 0; i < n; i++)
            {
                if (!alive[i] || cooldown[i] > 0) continue;
                int t = targetSlot[i];
                if (t < 0 || !alive[t]) continue;
                if (!WithinRadius(pos[t], pos[i], stats[i].Range)) continue;

                if (stats[i].Attack == AttackKind.Melee)
                {
                    long dmg = stats[i].Atk;
                    pending[t] += dmg;
                    if (dmg > 0 && killer[t] < 0) killer[t] = i;      // lowest-slot hitter of the lethal tick
                }
                else // AttackKind.Projectile — arrival tick = ceil(distance / projectileSpeed / dt), §8.
                {
                    double dist = Fx.Sqrt((pos[t] - pos[i]).LenSq).V;
                    int fly = (int)Math.Ceiling(dist / stats[i].ProjectileSpeed.V / dt);
                    if (fly < 0) fly = 0;
                    projectiles.Add(new Projectile(i, t, stats[i].Atk, tick + fly));
                }
                cooldown[i] = stats[i].CooldownTicks;                 // reset on fire (spec §8)
            }

            // 4 — PROJECTILE RESOLVE (spec §8): on the arrival tick apply damage (point, or AoE within
            // SplashRadius to enemies of the SHOOTER, ascending SlotIndex). Orphan (target dead) ⇒ fizzle;
            // a dead shooter's shot still lands (shooter team/splash read from immutable stats, never alive[]).
            for (int q = 0; q < projectiles.Count; q++)
            {
                var pr = projectiles[q];
                if (!pr.Active || pr.ArrivalTick != tick) continue;
                projectiles[q] = pr with { Active = false };

                if (!alive[pr.Target]) continue;                     // orphan ⇒ fizzle (damage lost)

                int st = team[pr.Shooter];
                Fx splash = stats[pr.Shooter].SplashRadius;
                if (!(splash.V > 0.0))
                {
                    pending[pr.Target] += pr.Damage;                 // point damage
                    if (pr.Damage > 0 && killer[pr.Target] < 0) killer[pr.Target] = pr.Shooter;
                }
                else
                {
                    Vec2 center = pos[pr.Target];                    // homing lands on the target
                    for (int e = 0; e < n; e++)                      // ascending SlotIndex
                    {
                        if (!alive[e] || team[e] == st) continue;    // enemies of the shooter only
                        if (!WithinRadius(center, pos[e], splash)) continue;
                        pending[e] += pr.Damage;
                        if (pr.Damage > 0 && killer[e] < 0) killer[e] = pr.Shooter;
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

            // cooldowns tick down for the living (even out-of-range units stay "loaded" and fire on arrival).
            for (int i = 0; i < n; i++) if (alive[i]) cooldown[i]--;

            // cosmetic draws prove stream separation: never touch the hash (gate 4).
            for (int c = 0; c < setup.CosmeticDrawsPerTick; c++) (cosmetic, _) = Pcg32.Next(cosmetic);

            // 6 — END CHECK.
            int aAlive = 0, bAlive = 0;
            for (int i = 0; i < n; i++) { if (!alive[i]) continue; if (team[i] == 0) aAlive++; else bAlive++; }
            if (aAlive == 0 || bAlive == 0) { elapsed = tick + 1; break; }
        }

        var outcome = DecideOutcome(team, alive, hp, stats, out int survivingTeamB);
        int life = outcome == BattleOutcome.TeamBWin
            ? Math.Min(LifeCap, CeilDiv(survivingTeamB, LifeDivisor))
            : 0;                                                      // win / draw ⇒ 0 (§11; draw is a placeholder)

        var fates = ImmutableArray.CreateBuilder<UnitFate>(n);
        for (int i = 0; i < n; i++)
            fates.Add(new UnitFate(extSlot[i], alive[i], alive[i] ? hp[i] : Math.Max(0, hp[i]), kills[i]));

        var state  = new SimState(pos, hp, cooldown, targetSlot, alive, sim, elapsed);
        var result = new BattleResult(outcome, elapsed, fates.MoveToImmutable(), life,
                                      Hash(pos, hp, cooldown, targetSlot, alive, sim, elapsed));
        return (result, state);
    }

    /// <summary>Win = all enemy units dead (§11; the no-castle case, until Slice 3 adds structures). Timeout ⇒ higher surviving HP fraction, else Draw.</summary>
    private static BattleOutcome DecideOutcome(int[] team, bool[] alive, long[] hp, UnitStats[] stats, out int survivingTeamB)
    {
        int aAlive = 0, bAlive = 0;
        long aHp = 0, bHp = 0, aMax = 0, bMax = 0;
        for (int i = 0; i < team.Length; i++)
        {
            if (team[i] == 0) { aMax += stats[i].MaxHp; if (alive[i]) { aAlive++; aHp += hp[i]; } }
            else              { bMax += stats[i].MaxHp; if (alive[i]) { bAlive++; bHp += hp[i]; } }
        }
        survivingTeamB = bAlive;

        if (bAlive == 0 && aAlive > 0) return BattleOutcome.TeamAWin;
        if (aAlive == 0 && bAlive > 0) return BattleOutcome.TeamBWin;
        if (aAlive == 0 && bAlive == 0) return BattleOutcome.Draw;

        // Timeout with both sides alive: decide by greater surviving HP fraction (guard 0 denominators).
        double aFrac = aMax > 0 ? (double)aHp / aMax : 0.0;
        double bFrac = bMax > 0 ? (double)bHp / bMax : 0.0;
        if (aFrac > bFrac) return BattleOutcome.TeamAWin;
        if (bFrac > aFrac) return BattleOutcome.TeamBWin;
        return BattleOutcome.Draw;
    }

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;

    private static int NearestEnemy(int i, Vec2[] pos, int[] team, bool[] alive)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int k = 0; k < pos.Length; k++)          // ascending SlotIndex; lower index wins ties
        {
            if (!alive[k] || team[k] == team[i]) continue;
            double d = (pos[k] - pos[i]).LenSq.V;
            if (d < bestD) { bestD = d; best = k; }
        }
        return best;
    }

    /// <summary>Inclusive squared-distance radius test (the one predicate behind firing-range and AoE): a point exactly at <paramref name="r"/> is IN.</summary>
    internal static bool WithinRadius(Vec2 center, Vec2 p, Fx r) => (p - center).LenSq.V <= r.V * r.V;

    private static Vec2 Separation(int i, Vec2[] pos, int[] team, bool[] alive)
    {
        var push   = new Vec2(new Fx(0), new Fx(0));
        var origin = new Vec2(new Fx(0), new Fx(0));
        var cap    = new Fx(0.05);
        for (int k = 0; k < pos.Length; k++)
        {
            if (k == i || !alive[k] || team[k] != team[i]) continue;   // dead units free their space
            var d = pos[i] - pos[k];
            double lenSq = d.LenSq.V;
            if (lenSq < 1.0 && lenSq > 1e-9)
                push += d.StepToward(origin, cap) * new Fx(-1);
        }
        return push;
    }

    /// <summary>
    /// Canonical state hash (spec §3): per unit in ascending SlotIndex — <c>x.Bits, y.Bits, hp, cooldown,
    /// targetSlot, alive</c>; then <c>sim.State, sim.Stream, tick</c>. Explicit LITTLE-ENDIAN (never
    /// <c>BitConverter</c>), no map iteration. Team is NOT hashed (spec omits it; it is an immutable input,
    /// reflected in targeting/positions). Slice 3 appends structures to this layout.
    /// </summary>
    internal static string Hash(Vec2[] pos, long[] hp, int[] cooldown, int[] targetSlot, bool[] alive, RngState sim, int tick)
    {
        int n = pos.Length;
        var buf = new byte[n * (8 + 8 + 8 + 4 + 4 + 1) + 8 + 8 + 4];
        int o = 0;
        void W8(long v) { BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(o), v); o += 8; }
        void W4(int v)  { BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o), v); o += 4; }

        for (int i = 0; i < n; i++)
        {
            W8(pos[i].X.Bits); W8(pos[i].Y.Bits); W8(hp[i]); W4(cooldown[i]); W4(targetSlot[i]);
            buf[o++] = (byte)(alive[i] ? 1 : 0);
        }
        W8(unchecked((long)sim.State));
        W8(unchecked((long)sim.Stream));
        W4(tick);
        return Convert.ToHexStringLower(SHA256.HashData(buf));
    }

    /// <summary>Final SoA snapshot (internal; for the no-NaN fuzz + hash tests). Not part of the public contract.</summary>
    internal readonly record struct SimState(
        Vec2[] Pos, long[] Hp, int[] Cooldown, int[] TargetSlot, bool[] Alive, RngState Sim, int Tick);

    /// <summary>An in-flight homing projectile (spec §8). Team/splash are read from the shooter's immutable
    /// stats at resolve time, so a dead shooter's shot still lands. Not hashed.</summary>
    private readonly record struct Projectile(int Shooter, int Target, long Damage, int ArrivalTick)
    {
        public bool Active { get; init; } = true;
    }
}
