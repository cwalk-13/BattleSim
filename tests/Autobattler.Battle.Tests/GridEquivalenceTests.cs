using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// The key Slice-5 test (build plan): the spatial grid is a <b>performance change only</b>. For many random
/// setups — small and LARGE (past the ~100-unit crossover), with and without a Capital, melee + ranged + AoE,
/// with armed / indestructible structures, and with the sudden-death ramp sometimes active — resolving via the
/// grid path (<see cref="BattleSim.GridMode.ForceGrid"/>) must produce a <b>byte-identical</b>
/// <c>FinalStateHash</c> to the O(n²) naive reference (<see cref="BattleSim.GridMode.ForceNaive"/>). Both the
/// separation neighbour query and the AoE splash query are gridded; nearest-enemy stays O(n²) in both modes.
/// </summary>
public class GridEquivalenceTests
{
    [Fact]
    public void Grid_Equals_Naive_ByteIdentical_OverRandomSetups()
    {
        for (int s = 0; s < 150; s++)
        {
            var setup = RandomSetup((ulong)(90_000 + s));
            var naive = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceNaive).Result;
            var grid  = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceGrid).Result;

            Assert.Equal(naive.FinalStateHash, grid.FinalStateHash);     // byte-identical hash is the real gate
            Assert.Equal(naive.Outcome, grid.Outcome);                   // and every observable agrees
            Assert.Equal(naive.TicksElapsed, grid.TicksElapsed);
            Assert.Equal(naive.PlayerLifeDamage, grid.PlayerLifeDamage);
        }
    }

    // A tightly PACKED same-team crowd (hundreds of units inside each other's 1.0 separation radius) is where a
    // grid that mis-sized a cell or missed a ring of neighbours would diverge from the naive full scan. Pin
    // byte-identity on exactly that stress.
    [Fact]
    public void Grid_Equals_Naive_DenseSeparationCrowd()
    {
        var setup = DenseCrowd(units: 180, maxTicks: 60);
        var naive = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceNaive).Result;
        var grid  = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceGrid).Result;
        Assert.Equal(naive.FinalStateHash, grid.FinalStateHash);
    }

    // Large splash radii spanning many grid cells exercise the gridded AoE query (multi-ring cell gather).
    [Fact]
    public void Grid_Equals_Naive_LargeAoeBarrage()
    {
        var setup = AoeBarrage();
        var naive = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceNaive).Result;
        var grid  = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceGrid).Result;
        Assert.Equal(naive.FinalStateHash, grid.FinalStateHash);
    }

    // --- setup factories --------------------------------------------------------------------------------

    private static BattleSetup RandomSetup(ulong seed)
    {
        var rng = Pcg32.Seed(seed, 13);
        double arena = 60 + Below(ref rng, 80);              // 60..139
        int n        = 2 + Below(ref rng, 180);              // 2..181 — spans the grid crossover
        int maxTicks = 30 + Below(ref rng, 180);             // 30..209
        bool ramp    = Below(ref rng, 2) == 1;               // half exercise the ramp (identical under both paths)
        int sudden   = ramp ? 15 + Below(ref rng, 40) : 1_000_000;
        int variance = Below(ref rng, 41);                   // 0..40%

        var units = ImmutableArray.CreateBuilder<UnitSpec>(n);
        for (int i = 0; i < n; i++)
        {
            int team     = Below(ref rng, 2);
            long hp      = 1 + Below(ref rng, 150);
            long atk     = Below(ref rng, 40);
            int cd       = 1 + Below(ref rng, 12);
            bool ranged  = Below(ref rng, 3) == 0;           // ~1/3 ranged/AoE
            bool splash  = ranged && Below(ref rng, 2) == 1;
            var stats = new UnitStats(
                hp, atk, cd,
                Range: Fx.FromDouble(ranged ? 6.0 + Unit(ref rng) * 18.0 : 0.5 + Unit(ref rng) * 3.0),
                Speed: Fx.FromDouble(0.2 + Unit(ref rng) * 1.3),
                Attack: ranged ? AttackKind.Projectile : AttackKind.Melee,
                ProjectileSpeed: Fx.FromDouble(ranged ? 2.0 + Unit(ref rng) * 40.0 : 0.0),
                SplashRadius: Fx.FromDouble(splash ? 1.0 + Unit(ref rng) * 6.0 : 0.0));
            var pos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
            units.Add(new UnitSpec(i, team, pos, "eq", 1, stats));
        }

        var structs = ImmutableArray.CreateBuilder<StructureSpec>();
        if (Below(ref rng, 2) == 1)                           // ~half get a defender Capital (team 0)
        {
            var capPos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
            structs.Add(new StructureSpec(0, 0, capPos, Fx.FromDouble(2.0 + Unit(ref rng) * 3.0), 100, true, null));
        }
        int towers = Below(ref rng, 3);                       // 0..2 extra structures
        for (int t = 0; t < towers; t++)
        {
            int si    = structs.Count;
            int sTeam = Below(ref rng, 2);
            bool armed = Below(ref rng, 2) == 1;
            UnitStats? weapon = armed
                ? new UnitStats(1, 1 + Below(ref rng, 20), 1 + Below(ref rng, 10),
                    Fx.FromDouble(4.0 + Unit(ref rng) * 15.0), Fx.Zero,
                    Below(ref rng, 2) == 1 ? AttackKind.Projectile : AttackKind.Melee,
                    Fx.FromDouble(2.0 + Unit(ref rng) * 30.0), Fx.FromDouble(Unit(ref rng) * 4.0))
                : null;
            var sPos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
            bool indestructible = Below(ref rng, 4) == 0;
            structs.Add(new StructureSpec(si, sTeam, sPos, Fx.FromDouble(0.5 + Unit(ref rng) * 3.0),
                                          1 + Below(ref rng, 400), false, weapon, indestructible));
        }

        var p = new BattleParams(20, maxTicks, sudden, Fx.FromDouble(arena), Fx.FromDouble(arena), 200,
            MovementModel.Free2D, TargetingRule.NearestSticky, 5, variance);
        return new BattleSetup(seed, "eq", units.MoveToImmutable(), structs.ToImmutable(), p);
    }

    private static BattleSetup DenseCrowd(int units, int maxTicks)
    {
        // A fine 0.5-spacing lattice in a small arena: every unit has several same-team neighbours inside the
        // 1.0 separation radius, so the separation query is heavily exercised. Harmless (Atk 0) ⇒ runs the full
        // MaxTicks (non-terminating), so the whole run is a separation stress.
        var stats = new UnitStats(100, 0, 3, Fx.FromFraction(3, 2), Fx.FromFraction(1, 2),
            AttackKind.Melee, Fx.Zero, Fx.Zero);
        int side = (int)Math.Ceiling(Math.Sqrt(units));
        var b = ImmutableArray.CreateBuilder<UnitSpec>(units);
        for (int i = 0; i < units; i++)
        {
            int gx = i % side, gy = i / side;
            int team = (gx + gy) % 2;                         // checkerboard teams (hoisted)
            var pos = new Vec2(Fx.FromFraction(gx, 2), Fx.FromFraction(gy, 2));   // 0.5 spacing
            b.Add(new UnitSpec(i, team, pos, "crowd", 1, stats));
        }
        var p = new BattleParams(20, maxTicks, 1_000_000, Fx.FromInt(side), Fx.FromInt(side), 200,
            MovementModel.Free2D, TargetingRule.NearestSticky, 5, 0);
        return new BattleSetup(42UL, "dense", b.MoveToImmutable(), ImmutableArray<StructureSpec>.Empty, p);
    }

    private static BattleSetup AoeBarrage()
    {
        // A spread-out field of fragile targets plus a handful of large-splash shooters, so each splash spans
        // many grid cells (the multi-ring gather). Enough units (> crossover) that the grid is genuinely used.
        const double arena = 100;
        var rng = Pcg32.Seed(321UL, 13);
        int targets = 140;
        var b = ImmutableArray.CreateBuilder<UnitSpec>(targets + 6);
        for (int i = 0; i < targets; i++)
        {
            var tStats = new UnitStats(5, 0, 5, Fx.FromDouble(1), Fx.FromDouble(0.3),
                AttackKind.Melee, Fx.Zero, Fx.Zero);
            var pos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
            b.Add(new UnitSpec(i, 1, pos, "tgt", 1, tStats));         // team 1 targets
        }
        for (int k = 0; k < 6; k++)                                  // team 0 big-splash shooters
        {
            var sStats = new UnitStats(1000, 20, 4, Fx.FromDouble(200), Fx.FromDouble(0),
                AttackKind.Projectile, Fx.FromDouble(60), Fx.FromDouble(8.0 + k));   // splash 8..13
            var pos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
            b.Add(new UnitSpec(targets + k, 0, pos, "boom", 1, sStats));
        }
        var p = new BattleParams(20, 40, 1_000_000, Fx.FromDouble(arena), Fx.FromDouble(arena), 200,
            MovementModel.Free2D, TargetingRule.NearestSticky, 5, 0);
        return new BattleSetup(321UL, "aoe", b.MoveToImmutable(), ImmutableArray<StructureSpec>.Empty, p);
    }

    private static int Below(ref RngState s, uint bound)
    {
        var (ns, v) = Pcg32.NextBelow(s, bound);
        s = ns;
        return (int)v;
    }

    private static double Unit(ref RngState s)
    {
        var (ns, v) = Pcg32.Next(s);
        s = ns;
        return v / 4294967296.0;
    }
}
