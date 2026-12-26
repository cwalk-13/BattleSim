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
