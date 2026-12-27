using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Invariant fuzz (spec §3 / §12): over many random small rosters — mixing melee and ranged/AoE units,
/// including lopsided / single-team compositions — resolving must never crash, never let a <c>NaN</c>/
/// <c>Inf</c> enter state, and always terminate within the hard cap. Inputs are generated with
/// <see cref="Pcg32"/> (never <see cref="System.Random"/>) so the fuzz corpus itself is reproducible.
/// </summary>
public class InvariantFuzzTests
{
    [Fact]
    public void RandomRosters_NoNaN_AlwaysTerminate_NoCrash()
    {
        const int arena = 50;
        for (int s = 0; s < 400; s++)
        {
            var rng = Pcg32.Seed((ulong)(50_000 + s), 11);
            int n = 2 + Below(ref rng, 11);                // 2..12 units
            int maxTicks = 40 + Below(ref rng, 200);       // 40..239

            var units = ImmutableArray.CreateBuilder<UnitSpec>(n);
            for (int i = 0; i < n; i++)
            {
                int team = Below(ref rng, 2);
                long hp  = 1 + Below(ref rng, 200);
                long atk = Below(ref rng, 51);             // 0..50 (0 = harmless)
                int cd   = 1 + Below(ref rng, 20);
                bool ranged = Below(ref rng, 2) == 1;      // mix melee + ranged/AoE units
                var stats = new UnitStats(
                    hp, atk, cd,
                    Range: Fx.FromDouble(ranged ? 5.0 + Unit(ref rng) * 20.0 : 0.5 + Unit(ref rng) * 4.5),
                    Speed: Fx.FromDouble(0.1 + Unit(ref rng) * 1.4),
                    Attack: ranged ? AttackKind.Projectile : AttackKind.Melee,
                    ProjectileSpeed: Fx.FromDouble(ranged ? 1.0 + Unit(ref rng) * 49.0 : 0.0),  // >0 avoids /0
                    SplashRadius: Fx.FromDouble(ranged ? Unit(ref rng) * 4.0 : 0.0));           // 0 = point hit
                var pos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                units.Add(new UnitSpec(i, team, pos, "fuzz", 1, stats));
            }

            // 0..3 structures (spec §5): a mix of castles / towers / inert walls, armed or not, per team —
            // so the corpus exercises structure targeting, damage, death, the castle outcome rule, and
            // armed-tower attacks under the determinism/termination invariants. Their own SlotIndex space.
            int ns = Below(ref rng, 4);
            var structs = ImmutableArray.CreateBuilder<StructureSpec>(ns);
            for (int si = 0; si < ns; si++)
            {
                int  sTeam    = Below(ref rng, 2);
                long sHp      = 1 + Below(ref rng, 500);
                bool isCastle = Below(ref rng, 3) == 0;              // ~1/3 castles
                bool armed    = Below(ref rng, 2) == 1;
                var  sRadius  = Fx.FromDouble(0.5 + Unit(ref rng) * 3.0);
                var  sPos     = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                UnitStats? weapon = null;
                if (armed)
                {
                    long watk = 1 + Below(ref rng, 30);
                    int  wcd  = 1 + Below(ref rng, 20);
                    bool wProj = Below(ref rng, 2) == 1;
                    weapon = new UnitStats(
                        MaxHp: 1, Atk: watk, CooldownTicks: wcd,
                        Range: Fx.FromDouble(3.0 + Unit(ref rng) * 20.0), Speed: Fx.Zero,
                        Attack: wProj ? AttackKind.Projectile : AttackKind.Melee,
                        ProjectileSpeed: Fx.FromDouble(1.0 + Unit(ref rng) * 49.0),   // >0 avoids /0
                        SplashRadius: Fx.FromDouble(Unit(ref rng) * 4.0));
                }
                structs.Add(new StructureSpec(si, sTeam, sPos, sRadius, sHp, isCastle, weapon));
            }

            // Exercise the Slice-4 damage-variance sim consumer under the invariants (0..50% ⇒ off a third of
            // the time, on otherwise), so no-NaN / always-terminates / reproducible all hold with it engaged.
            int variancePct = Below(ref rng, 51);
            var p = new BattleParams(
                TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: 600,
                ArenaW: Fx.FromDouble(arena), ArenaH: Fx.FromDouble(arena), UnitCeiling: 200,
                Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
                DamageVariancePct: variancePct);

            var setup = new BattleSetup((ulong)(777 + s), "fuzz", units.MoveToImmutable(), structs.MoveToImmutable(), p);

            var (result, state) = BattleSim.ResolveWithState(setup);

            // always terminates within the hard cap
            Assert.InRange(result.TicksElapsed, 0, maxTicks);
            // no NaN / Inf ever entered state
            foreach (var v in state.Pos)
            {
                Assert.True(double.IsFinite(v.X.V), $"seed {s}: NaN/Inf X");
                Assert.True(double.IsFinite(v.Y.V), $"seed {s}: NaN/Inf Y");
            }
            // hash is a well-formed digest
            Assert.Matches("^[0-9a-f]{64}$", result.FinalStateHash);
            // reproducible: same setup → same hash
            Assert.Equal(result.FinalStateHash, BattleSim.Resolve(setup).FinalStateHash);
        }
    }

    // Scale fuzz (spec §9 / build plan): at the 200-unit ceiling — so the spatial grid is engaged (Auto > 100)
    // — including LOPSIDED (one-team) and STRUCTURE-ONLY (no mobile units) compositions, resolving must still
    // never crash, never admit a NaN/Inf, always terminate within the hard cap, and stay reproducible. The
    // sudden-death ramp (kept low here) guarantees termination of otherwise-stalemated crowds.
    [Fact]
    public void Scale_200Units_Lopsided_StructureOnly_NoNaN_Terminate_Reproducible()
    {
        const int arena = 120;
        for (int s = 0; s < 30; s++)
        {
            var rng = Pcg32.Seed((ulong)(60_000 + s), 11);
            int shape = s % 3;                             // 0 = two-sided, 1 = lopsided, 2 = structure-only
            int n = shape == 2 ? 0 : 150 + Below(ref rng, 70);   // 150..219 ⇒ past the ceiling sometimes (capped to 200)
            int maxTicks = 200 + Below(ref rng, 200);      // 200..399
            int suddenDeath = 80 + Below(ref rng, 60);     // ramp bites well before the cap

            var units = ImmutableArray.CreateBuilder<UnitSpec>(n);
            for (int i = 0; i < n; i++)
            {
                int team = shape == 1 ? 0 : Below(ref rng, 2);   // lopsided ⇒ all team 0 (no attackers)
                long hp  = 1 + Below(ref rng, 200);
                long atk = Below(ref rng, 40);
                int cd   = 1 + Below(ref rng, 15);
                bool ranged = Below(ref rng, 3) == 0;
                bool splash = ranged && Below(ref rng, 2) == 1;
                var stats = new UnitStats(
                    hp, atk, cd,
                    Range: Fx.FromDouble(ranged ? 6.0 + Unit(ref rng) * 18.0 : 0.5 + Unit(ref rng) * 3.0),
                    Speed: Fx.FromDouble(0.2 + Unit(ref rng) * 1.3),
                    Attack: ranged ? AttackKind.Projectile : AttackKind.Melee,
                    ProjectileSpeed: Fx.FromDouble(ranged ? 2.0 + Unit(ref rng) * 40.0 : 0.0),
                    SplashRadius: Fx.FromDouble(splash ? 1.0 + Unit(ref rng) * 6.0 : 0.0));
                var pos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                units.Add(new UnitSpec(i, team, pos, "scale", 1, stats));
            }

            var structs = ImmutableArray.CreateBuilder<StructureSpec>();
            // a defender Capital most of the time (so attackers advance + breach under the grid at scale)
            if (Below(ref rng, 4) != 0)
            {
                var capPos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                structs.Add(new StructureSpec(0, 0, capPos, Fx.FromDouble(2.0 + Unit(ref rng) * 3.0), 100, true, null));
            }
            int towers = Below(ref rng, 4);
            for (int t = 0; t < towers; t++)
            {
                int si = structs.Count;
                int sTeam = Below(ref rng, 2);
                bool armed = Below(ref rng, 2) == 1;
                UnitStats? weapon = armed
                    ? new UnitStats(1, 1 + Below(ref rng, 25), 1 + Below(ref rng, 12),
                        Fx.FromDouble(4.0 + Unit(ref rng) * 20.0), Fx.Zero,
                        Below(ref rng, 2) == 1 ? AttackKind.Projectile : AttackKind.Melee,
                        Fx.FromDouble(2.0 + Unit(ref rng) * 40.0), Fx.FromDouble(Unit(ref rng) * 5.0))
                    : null;
                var sPos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                structs.Add(new StructureSpec(si, sTeam, sPos, Fx.FromDouble(0.5 + Unit(ref rng) * 3.0),
                                              1 + Below(ref rng, 500), false, weapon, Below(ref rng, 5) == 0));
            }

            int variancePct = Below(ref rng, 41);
            var p = new BattleParams(
                TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: suddenDeath,
                ArenaW: Fx.FromDouble(arena), ArenaH: Fx.FromDouble(arena), UnitCeiling: 200,
                Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
                DamageVariancePct: variancePct);

            var setup = new BattleSetup((ulong)(888 + s), "scale", units.MoveToImmutable(), structs.ToImmutable(), p);

            var (result, state) = BattleSim.ResolveWithState(setup);

            Assert.InRange(result.TicksElapsed, 0, maxTicks);          // always terminates
            foreach (var v in state.Pos)
            {
                Assert.True(double.IsFinite(v.X.V), $"scale seed {s}: NaN/Inf X");
                Assert.True(double.IsFinite(v.Y.V), $"scale seed {s}: NaN/Inf Y");
            }
            Assert.Matches("^[0-9a-f]{64}$", result.FinalStateHash);
            Assert.Equal(result.FinalStateHash, BattleSim.Resolve(setup).FinalStateHash);   // reproducible
        }
    }

    // Summoning fuzz (Slice-6 / summoning-spec §11): random setups with UNIT summoners (some recursive — a
    // spawned unit that itself summons) and PRODUCER structures, over a mix of ceilings small enough to force
    // reserve exhaustion. Resolving must never crash, never admit a NaN/Inf (reserve slots included), always
    // terminate within the hard cap, and stay reproducible — and the fates must stay a strictly-ascending,
    // in-range, unique set of SlotIndices (exclude-reserve: a never-activated reserve slot gets NO fate, and a
    // spawned ID stays below the ceiling). The sudden-death ramp bites early, but even without it the hard cap
    // bounds the loop; the real target here is determinism + no-crash under recursive summoning.
    [Fact]
    public void Summoners_RecursiveAndProducer_NoNaN_Terminate_Reproducible_FatesWellFormed()
    {
        const int arena = 60;
        for (int s = 0; s < 40; s++)
        {
            var rng = Pcg32.Seed((ulong)(70_000 + s), 11);
            int maxTicks    = 150 + Below(ref rng, 150);   // 150..299
            int suddenDeath = 40 + Below(ref rng, 40);      // ramp bites early
            int ceiling     = 16 + Below(ref rng, 48);      // 16..63: small ⇒ reserve exhaustion exercised

            int n = 2 + Below(ref rng, 8);                  // 2..9 initial units
            var units = ImmutableArray.CreateBuilder<UnitSpec>(n);
            for (int i = 0; i < n; i++)
            {
                int team = Below(ref rng, 2);
                bool summoner = Below(ref rng, 2) == 1;      // ~half summon (recursion depth up to 2)
                var stats = RandomUnit(ref rng, summoner ? 2 : 0);
                var pos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                units.Add(new UnitSpec(i, team, pos, "sum", 1, stats));
            }

            var structs = ImmutableArray.CreateBuilder<StructureSpec>();
            if (Below(ref rng, 4) != 0)                      // a defender Capital most of the time
                structs.Add(new StructureSpec(0, 0, new Vec2(Fx.FromDouble(arena - 4), Fx.FromDouble(arena / 2.0)),
                                              Fx.FromDouble(2.0 + Unit(ref rng) * 2.0), 100, true, null));
            int producers = Below(ref rng, 3);              // 0..2 producer barracks
            for (int t = 0; t < producers; t++)
            {
                int si = structs.Count;
                int sTeam = Below(ref rng, 2);
                var sPos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                var spawned = RandomUnit(ref rng, 1);
                var offset  = new Vec2(Fx.FromDouble(Unit(ref rng) * 2 - 1), Fx.FromDouble(Unit(ref rng) * 2 - 1));
                var spawn = new SpawnSpec(spawned, 2 + Below(ref rng, 6), 3 + Below(ref rng, 10),
                                          1 + Below(ref rng, 3), Below(ref rng, 10), offset);   // MaxTotal 0 ⇒ uncapped
                structs.Add(new StructureSpec(si, sTeam, sPos, Fx.FromDouble(0.5 + Unit(ref rng) * 2.0),
                                              1 + Below(ref rng, 300), false, null, false, spawn));
            }

            var p = new BattleParams(20, maxTicks, suddenDeath, Fx.FromDouble(arena), Fx.FromDouble(arena), ceiling,
                                     MovementModel.Free2D, TargetingRule.NearestSticky, 5, Below(ref rng, 41));
            var setup = new BattleSetup((ulong)(999 + s), "sum", units.MoveToImmutable(), structs.ToImmutable(), p);

            var (result, state) = BattleSim.ResolveWithState(setup);

            Assert.InRange(result.TicksElapsed, 0, maxTicks);
            foreach (var v in state.Pos)
            {
                Assert.True(double.IsFinite(v.X.V), $"summoner seed {s}: NaN/Inf X");
                Assert.True(double.IsFinite(v.Y.V), $"summoner seed {s}: NaN/Inf Y");
            }
            Assert.Matches("^[0-9a-f]{64}$", result.FinalStateHash);
            Assert.Equal(result.FinalStateHash, BattleSim.Resolve(setup).FinalStateHash);     // reproducible

            // Fates: strictly ascending, unique, in-range SlotIndices (exclude-reserve — no fate for a
            // never-activated reserve slot, and every spawned ID stays below the ceiling).
            int prev = -1;
            foreach (var f in result.UnitFates)
            {
                Assert.True(f.SlotIndex > prev, $"summoner seed {s}: fates not ascending/unique");
                Assert.InRange(f.SlotIndex, 0, ceiling - 1);
                prev = f.SlotIndex;
            }
        }
    }

    // A random unit, optionally a summoner (recursive up to <paramref name="summonDepth"/> levels). Bounded by
    // depth and the per-level coin flip, so the nesting is finite.
    private static UnitStats RandomUnit(ref RngState rng, int summonDepth)
    {
        long hp  = 10 + Below(ref rng, 100);
        long atk = Below(ref rng, 30);
        int  cd  = 1 + Below(ref rng, 12);
        bool ranged = Below(ref rng, 3) == 0;
        SpawnSpec? spawn = null;
        if (summonDepth > 0 && Below(ref rng, 2) == 1)
        {
            var child  = RandomUnit(ref rng, summonDepth - 1);
            var offset = new Vec2(Fx.FromDouble(Unit(ref rng) * 2 - 1), Fx.FromDouble(Unit(ref rng) * 2 - 1));
            spawn = new SpawnSpec(child, 2 + Below(ref rng, 6), 3 + Below(ref rng, 8),
                                  1 + Below(ref rng, 2), Below(ref rng, 8), offset);
        }
        return new UnitStats(
            hp, atk, cd,
            Range: Fx.FromDouble(ranged ? 5.0 + Unit(ref rng) * 15.0 : 0.5 + Unit(ref rng) * 3.0),
            Speed: Fx.FromDouble(0.2 + Unit(ref rng) * 1.2),
            Attack: ranged ? AttackKind.Projectile : AttackKind.Melee,
            ProjectileSpeed: Fx.FromDouble(ranged ? 2.0 + Unit(ref rng) * 30.0 : 0.0),
            SplashRadius: Fx.FromDouble(ranged && Below(ref rng, 2) == 1 ? 1.0 + Unit(ref rng) * 4.0 : 0.0),
            Spawn: spawn);
    }

    private static int Below(ref RngState s, uint bound)
    {
        var (ns, v) = Pcg32.NextBelow(s, bound);
        s = ns;
        return (int)v;
    }

    private static double Unit(ref RngState s)       // uniform in [0,1)
    {
        var (ns, v) = Pcg32.Next(s);
        s = ns;
        return v / 4294967296.0;
    }
}
