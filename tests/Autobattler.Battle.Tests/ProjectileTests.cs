using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Slice 2 behavioral tests: ranged attacks, homing projectiles, orphan-on-death (fizzle), dead-shooter
/// shots still landing, and AoE/splash. Units are static (speed 0) and placed with comfortable margins so
/// the placeholder movement jitter (±0.001/tick, X only) cannot flip an arrival tick or a radius decision;
/// the exact edge-of-radius <c>&lt;=</c> boundary is asserted directly against <see cref="BattleSim.WithinRadius"/>.
/// Arrival-tick math (spec §8): ticks-to-arrive = ceil(distance / projectileSpeed / dt), dt = 1 / TickHz = 0.05.
/// </summary>
public class ProjectileTests
{
    private static UnitStats Melee(long hp, long atk, int cd, double range = 2.0) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(0), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static UnitStats Ranged(long hp, long atk, int cd, double projSpeed, double splash = 0.0, double range = 200.0) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(0), AttackKind.Projectile, Fx.FromDouble(projSpeed), Fx.FromDouble(splash));

    private static BattleParams P(int maxTicks) => new(
        TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: 600,
        ArenaW: Fx.FromDouble(1000), ArenaH: Fx.FromDouble(1000), UnitCeiling: 200,
        Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5);

    private static BattleSetup Setup(int maxTicks, params UnitSpec[] units) =>
        new(1UL, "test", ImmutableArray.Create(units), ImmutableArray<StructureSpec>.Empty, P(maxTicks));

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats stats) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "test", 1, stats);

    private static UnitFate Fate(BattleResult r, int slot)
    {
        foreach (var f in r.UnitFates) if (f.SlotIndex == slot) return f;
        throw new Xunit.Sdk.XunitException($"no fate for slot {slot}");
    }

    // --- ranged kill lands on the COMPUTED arrival tick --------------------------------------------

    [Fact]
    public void RangedKill_AppliesOnComputedArrivalTick()
    {
        // distance 12, projectileSpeed 100 ⇒ fly = ceil(12 / 100 / 0.05) = ceil(2.4) = 3 ⇒ arrival tick 3.
        static BattleSetup Scenario(int maxTicks) => Setup(maxTicks,
            U(0, 0, 10, 10, Ranged(hp: 1000, atk: 1000, cd: 1000, projSpeed: 100)),
            U(1, 1, 22, 10, Melee(hp: 100, atk: 0, cd: 5)));

        // Stop BEFORE arrival (ticks 0,1,2): nothing has landed, defender alive.
        var before = BattleSim.Resolve(Scenario(3));
        Assert.Equal(3, before.TicksElapsed);
        Assert.True(Fate(before, 1).Survived);

        // Run past arrival: defender dies exactly on tick 3 ⇒ 4 ticks elapsed, shooter credited the kill.
        var after = BattleSim.Resolve(Scenario(6));
        Assert.Equal(BattleOutcome.Cleared, after.Outcome);   // the lone attacker (team B) killed ⇒ wave cleared
        Assert.Equal(4, after.TicksElapsed);
        Assert.False(Fate(after, 1).Survived);
        Assert.Equal(0L, Fate(after, 1).RemainingHp);
        Assert.Equal(1, Fate(after, 0).Kills);
    }

    // --- orphaned projectile fizzles (target dead before arrival) ----------------------------------

    [Fact]
    public void OrphanedProjectile_Fizzles_NoDamageApplied()
    {
        // S1 lobs a slow shot at T (arrival tick 5); S2 melees T dead on tick 0. T2 keeps team B alive so
        // the battle runs past tick 5. S1 fires once (huge cd) ⇒ its only projectile is the orphaned one.
        var r = BattleSim.Resolve(Setup(10,
            U(0, 0, 10, 10, Ranged(hp: 1000, atk: 1000, cd: 1000, projSpeed: 9)),   // dist 2 ⇒ ceil(2/9/0.05)=5
            U(1, 1, 12, 10, Melee(hp: 50, atk: 0, cd: 5)),                           // T, killed tick 0
            U(2, 0, 13, 10, Melee(hp: 1000, atk: 100, cd: 1000, range: 5)),          // S2 melee kills T
            U(3, 1, 90, 90, Melee(hp: 100, atk: 0, cd: 5))));                        // T2, far & untouched

        Assert.False(Fate(r, 1).Survived);                 // T killed by the melee
        Assert.True(Fate(r, 3).Survived);                  // T2 untouched...
        Assert.Equal(100L, Fate(r, 3).RemainingHp);        // ...the orphaned shot applied NO damage
        Assert.Equal(0, Fate(r, 0).Kills);                 // the fizzled shot killed nobody
        Assert.Equal(1, Fate(r, 2).Kills);                 // the melee got the kill
    }

    // --- a dead shooter's in-flight shot still lands -----------------------------------------------

    [Fact]
    public void DeadShooter_ShotStillLands()
    {
        // S fires at T (its nearest enemy, dist 2 ⇒ arrival tick 5) then is meleed dead on tick 0 by K2,
        // which reaches S from farther away (dist 20) via a long melee range, so T stays S's target.
        // S0b keeps team A alive past the shooter's death.
        static BattleSetup Scenario(int maxTicks) => Setup(maxTicks,
            U(0, 0, 10, 10, Ranged(hp: 10, atk: 1000, cd: 1000, projSpeed: 9)),      // dist to T = 2 ⇒ arrival tick 5
            U(1, 1, 12, 10, Melee(hp: 50, atk: 0, cd: 5)),                           // T (S's nearest enemy)
            U(2, 1, 10, 30, Melee(hp: 1000, atk: 100, cd: 1000, range: 25)),         // K2 kills S tick 0 from dist 20
            U(3, 0, 90, 90, Melee(hp: 100, atk: 0, cd: 5)));                         // S0b keeps team A alive

        // Before arrival (ticks 0..4): shooter already dead, but T not yet hit.
        var before = BattleSim.Resolve(Scenario(5));
        Assert.False(Fate(before, 0).Survived);            // shooter died tick 0
        Assert.True(Fate(before, 1).Survived);             // shot not yet arrived

        // Past arrival: the dead shooter's shot lands on tick 5 and kills T — still credited to the shooter.
        var after = BattleSim.Resolve(Scenario(10));
        Assert.False(Fate(after, 0).Survived);             // shooter still dead
        Assert.False(Fate(after, 1).Survived);             // T killed by the in-flight shot
        Assert.Equal(0L, Fate(after, 1).RemainingHp);
        Assert.Equal(1, Fate(after, 0).Kills);             // dead shooter still credited the kill
    }

    // --- AoE / splash: all enemies in radius, friendly & far units spared --------------------------

    [Fact]
    public void Aoe_HitsEnemiesInRadius_SparesFriendlyAndFar()
    {
        // Splash radius 5, homing onto T at (50,50). Enemies at 0/2/3 are in; enemy at 40 is out; the
        // friendly at distance 1 is excluded by team, not distance.
        var r = BattleSim.Resolve(Setup(10,
            U(0, 0, 10, 10, Ranged(hp: 1000, atk: 1000, cd: 1000, projSpeed: 800, splash: 5)),
            U(1, 1, 50, 50, Melee(hp: 1, atk: 0, cd: 5)),      // T   (center)
            U(2, 1, 52, 50, Melee(hp: 1, atk: 0, cd: 5)),      // E1  dist 2 → hit
            U(3, 1, 50, 53, Melee(hp: 1, atk: 0, cd: 5)),      // E2  dist 3 → hit
            U(4, 1, 50, 90, Melee(hp: 1, atk: 0, cd: 5)),      // E3  dist 40 → spared
            U(5, 0, 51, 50, Melee(hp: 1, atk: 0, cd: 5))));    // F   friendly → spared

        Assert.False(Fate(r, 1).Survived);                 // T
        Assert.False(Fate(r, 2).Survived);                 // E1
        Assert.False(Fate(r, 3).Survived);                 // E2
        Assert.True(Fate(r, 4).Survived);                  // E3 out of radius
        Assert.True(Fate(r, 5).Survived);                  // friendly, same team as shooter
        Assert.Equal(3, Fate(r, 0).Kills);                 // shooter credited all three splash kills
    }

    // --- edge-of-radius boundary is INCLUSIVE (<=) — asserted directly, deterministically ----------

    [Fact]
    public void WithinRadius_EdgeIsInclusive()
    {
        var c = new Vec2(Fx.FromDouble(0), Fx.FromDouble(0));
        var p = new Vec2(Fx.FromDouble(3), Fx.FromDouble(4));             // distance exactly 5 (3-4-5)
        Assert.True(BattleSim.WithinRadius(c, p, Fx.FromDouble(5.0)));     // on boundary ⇒ IN
        Assert.True(BattleSim.WithinRadius(c, p, Fx.FromDouble(5.001)));   // just inside ⇒ IN
        Assert.False(BattleSim.WithinRadius(c, p, Fx.FromDouble(4.999)));  // just outside ⇒ OUT
        Assert.False(BattleSim.WithinRadius(c, new Vec2(Fx.FromDouble(6), Fx.FromDouble(8)), Fx.FromDouble(5.0))); // distance 10 ⇒ OUT
    }
}
