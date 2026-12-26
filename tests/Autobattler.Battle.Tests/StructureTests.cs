using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Slice 3 behavioral tests: structures (towers / castle) as a second SoA — targetable and damageable,
/// armed towers that attack units, the castle outcome rule (destroyed castle ⇒ immediate loss), footprint
/// exclusion (units clamp out of structure discs), AoE sweeping enemy structures, and StructureFate output.
/// Units are static (speed 0) and placed with comfortable margins so the placeholder movement jitter
/// (±0.001/tick, X only) cannot flip an in-range or an arrival-tick decision; exact ticks/HP are asserted.
/// </summary>
public class StructureTests
{
    // --- builders ----------------------------------------------------------------------------------

    private static UnitStats Melee(long hp, long atk, int cd, double range = 2.0, double speed = 0.0) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static UnitStats Ranged(long hp, long atk, int cd, double projSpeed, double splash = 0.0, double range = 200.0, double speed = 0.0) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Projectile, Fx.FromDouble(projSpeed), Fx.FromDouble(splash));

    /// <summary>A tower weapon (MaxHp / Speed are unused by a structure — its HP is the structure's hp).</summary>
    private static UnitStats WeaponMelee(long atk, int cd, double range) =>
        new(1, atk, cd, Fx.FromDouble(range), Fx.FromDouble(0), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static UnitStats WeaponRanged(long atk, int cd, double projSpeed, double range, double splash = 0.0) =>
        new(1, atk, cd, Fx.FromDouble(range), Fx.FromDouble(0), AttackKind.Projectile, Fx.FromDouble(projSpeed), Fx.FromDouble(splash));

    private static BattleParams P(int maxTicks, double arena = 1000) => new(
        TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: 600,
        ArenaW: Fx.FromDouble(arena), ArenaH: Fx.FromDouble(arena), UnitCeiling: 200,
        Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats stats) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "test", 1, stats);

    private static StructureSpec S(int slot, int team, double x, double y, double radius, long hp, bool castle, UnitStats? weapon = null) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), Fx.FromDouble(radius), hp, castle, weapon);

    private static BattleSetup Setup(int maxTicks, UnitSpec[] units, StructureSpec[] structs, double arena = 1000) =>
        new(1UL, "test", ImmutableArray.Create(units), ImmutableArray.Create(structs), P(maxTicks, arena));

    private static UnitFate UFate(BattleResult r, int slot)
    {
        foreach (var f in r.UnitFates) if (f.SlotIndex == slot) return f;
        throw new Xunit.Sdk.XunitException($"no unit fate for slot {slot}");
    }

    private static StructureFate SFate(BattleResult r, int slot)
    {
        foreach (var f in r.StructureFates) if (f.SlotIndex == slot) return f;
        throw new Xunit.Sdk.XunitException($"no structure fate for slot {slot}");
    }

    // --- destroy a tower: StructureFate reports destroyed + an untouched tower's exact HP ------------

    [Fact]
    public void DestroyTower_ReportsStructureFate()
    {
        // A's static melee (atk 50, cd 5) destroys B's tower (hp 100) at dist 3 (effRange = range 2 + radius 1):
        // 50 on tick 0 (→50) and 50 on tick 5 (→0) ⇒ destroyed tick 5. A far harmless B unit keeps team B
        // from being defeated (no castle), so the battle doesn't end on the tower's death. A second far tower
        // is never touched ⇒ its RemainingHp == MaxHp.
        var r = BattleSim.Resolve(Setup(6,
            units: new[]
            {
                U(0, 0, 10, 10, Melee(hp: 1000, atk: 50, cd: 5, range: 2)),
                U(1, 1, 500, 500, Melee(hp: 100, atk: 0, cd: 5)),         // keeps team B alive
            },
            structs: new[]
            {
                S(0, 1, 13, 10, radius: 1, hp: 100, castle: false),       // destroyed tick 5
                S(1, 1, 900, 900, radius: 1, hp: 777, castle: false),     // far, untouched
            }));

        var tower = SFate(r, 0);
        Assert.False(tower.Survived);
        Assert.Equal(0L, tower.RemainingHp);

        var farTower = SFate(r, 1);
        Assert.True(farTower.Survived);
        Assert.Equal(777L, farTower.RemainingHp);          // untouched ⇒ exact MaxHp
    }

    // --- an armed tower kills an advancing unit on the computed arrival tick ------------------------

    [Fact]
    public void ArmedTower_KillsUnit_OnComputedArrivalTick()
    {
        // B's tower (ranged weapon, projSpeed 100) fires on tick 0 at A's unit at dist 12 ⇒
        // fly = ceil(12 / 100 / 0.05) = ceil(2.4) = 3 ⇒ the shot lands on tick 3. B also has a castle so B is
        // not "defeated" for lack of units; A has only the one unit, so A is defeated the tick it dies.
        static BattleSetup Scenario(int maxTicks) => Setup(maxTicks,
            units: new[] { U(0, 0, 50, 38, Melee(hp: 100, atk: 0, cd: 5)) },     // static, harmless target
            structs: new[]
            {
                S(0, 1, 50, 50, radius: 2, hp: 1000, castle: false, weapon: WeaponRanged(atk: 1000, cd: 1000, projSpeed: 100, range: 200)),
                S(1, 1, 50, 50, radius: 1, hp: 100000, castle: true),           // keeps team B undefeated
            });

        // Stop BEFORE arrival (ticks 0,1,2): the shot has not landed, the unit is alive.
        var before = BattleSim.Resolve(Scenario(3));
        Assert.Equal(3, before.TicksElapsed);
        Assert.True(UFate(before, 0).Survived);

        // Past arrival: the unit dies exactly on tick 3 ⇒ team A defeated ⇒ TeamBWin, 4 ticks elapsed.
        var after = BattleSim.Resolve(Scenario(6));
        Assert.Equal(BattleOutcome.TeamBWin, after.Outcome);
        Assert.Equal(4, after.TicksElapsed);
        Assert.False(UFate(after, 0).Survived);
        Assert.Equal(0L, UFate(after, 0).RemainingHp);
    }

    // --- a destroyed castle is an immediate loss, even with units still alive ----------------------

    [Fact]
    public void CastleDestroyed_IsImmediateLoss_EvenWithUnitsAlive()
    {
        // B's destroyer (atk 100) is in range of A's castle (hp 100) and levels it on tick 0. A still has a
        // living (far, harmless) unit — proving it is the CASTLE loss, not a unit wipe, that ends the battle.
        var r = BattleSim.Resolve(Setup(10,
            units: new[]
            {
                U(0, 0, 500, 500, Melee(hp: 100, atk: 0, cd: 5)),        // A's surviving unit (far)
                U(1, 1, 54, 50, Melee(hp: 1000, atk: 100, cd: 5, range: 2)),
            },
            structs: new[]
            {
                S(0, 0, 50, 50, radius: 3, hp: 100, castle: true),       // A's castle (destroyed tick 0)
            }));

        Assert.Equal(BattleOutcome.TeamBWin, r.Outcome);
        Assert.Equal(1, r.TicksElapsed);
        Assert.Equal(1, r.PlayerLifeDamage);               // min(20, ceil(1 surviving enemy unit / 2)) = 1

        var castle = SFate(r, 0);
        Assert.False(castle.Survived);
        Assert.Equal(0L, castle.RemainingHp);

        Assert.True(UFate(r, 0).Survived);                 // A's unit is still alive — the castle ended it
    }

    // --- units wiped but the castle stands ⇒ the battle does NOT end on the wipe tick --------------

    [Fact]
    public void CastleStands_UnitsWiped_BattleContinuesPastWipe()
    {
        // B kills A's only unit on tick 0, but A's castle (far, huge HP) still stands, so A is NOT defeated by
        // the unit wipe. B is static and can never reach the far castle, so the battle runs to the hard cap —
        // proving unit-wipe alone does not end a battle while a castle survives (spec §11).
        const int maxTicks = 5;
        var r = BattleSim.Resolve(Setup(maxTicks,
            units: new[]
            {
                U(0, 0, 50, 50, Melee(hp: 10, atk: 0, cd: 5)),           // A's fragile unit (dies tick 0)
                U(1, 1, 52, 50, Melee(hp: 1000, atk: 100, cd: 5, range: 2)),
            },
            structs: new[]
            {
                S(0, 0, 900, 900, radius: 3, hp: 100000, castle: true),  // A's castle — far, survives
            }));

        Assert.Equal(maxTicks, r.TicksElapsed);            // ran full: the wipe (tick 0) did NOT end it
        Assert.True(SFate(r, 0).Survived);                 // castle stood
        Assert.False(UFate(r, 0).Survived);                // A's unit was wiped
    }

    // --- footprint: a living unit never ends inside a living structure's disc ----------------------

    [Fact]
    public void Footprint_UnitIsClampedOutOfStructureDisc()
    {
        // A unit sitting inside a radius-5 structure disc (at dist 2) is clamped to the boundary each tick.
        // Geometry is axis-aligned (y constant; jitter is X-only) so the projection is exact up to fixed-point
        // truncation; assert it ends at >= radius from the centre (small tolerance for that truncation).
        var setup = Setup(3,
            units: new[]
            {
                U(0, 0, 52, 50, Melee(hp: 1000, atk: 0, cd: 5, range: 1)),   // starts INSIDE the disc
                U(1, 1, 900, 900, Melee(hp: 100, atk: 0, cd: 5)),            // keeps team B alive
            },
            structs: new[]
            {
                S(0, 1, 50, 50, radius: 5, hp: 100000, castle: false),
            });

        var (_, state) = BattleSim.ResolveWithState(setup);

        double dx = state.Pos[0].X.V - state.SPos[0].X.V;
        double dy = state.Pos[0].Y.V - state.SPos[0].Y.V;
        double dist = System.Math.Sqrt(dx * dx + dy * dy);
        Assert.True(dist >= state.SRadius[0].V - 1e-2, $"unit ended inside the footprint (dist {dist} < r {state.SRadius[0].V})");
    }

    // --- a unit targets a nearer enemy structure (a wall) over a farther enemy unit ----------------

    [Fact]
    public void NearestTarget_UnitAttacksNearerStructure()
    {
        // The wall (dist 2) is nearer than the far enemy unit (dist ~693), so the unit targets and chips the
        // wall: atk 20 on ticks 0,5,10 ⇒ 60 total ⇒ RemainingHp 940. (Proves structures join nearest-enemy.)
        var r = BattleSim.Resolve(Setup(11,
            units: new[]
            {
                U(0, 0, 10, 10, Melee(hp: 1000, atk: 20, cd: 5, range: 2)),
                U(1, 1, 500, 500, Melee(hp: 100, atk: 0, cd: 5)),        // far enemy unit (not targeted)
            },
            structs: new[]
            {
                S(0, 1, 12, 10, radius: 1, hp: 1000, castle: false),     // the nearer wall
            }));

        var wall = SFate(r, 0);
        Assert.True(wall.Survived);
        Assert.Equal(940L, wall.RemainingHp);
        Assert.Equal(100L, UFate(r, 1).RemainingHp);       // far enemy unit untouched
    }

    // --- AoE splash hits enemy structures too (not just enemy units), sparing friendlies -----------

    [Fact]
    public void Aoe_HitsEnemyStructure_SparesFriendlyStructure()
    {
        // Shooter's splash (radius 5) homes onto the nearest enemy unit at (50,50). Within the splash: that
        // unit (hp 1) and an enemy wall at dist 2 (hp 1) both die; a FRIENDLY structure at dist 2 is spared by
        // team, not distance. Arrival: dist ~56.57, projSpeed 800 ⇒ ceil(56.57/800/0.05)=ceil(1.41)=2.
        var r = BattleSim.Resolve(Setup(6,
            units: new[]
            {
                U(0, 0, 10, 10, Ranged(hp: 1000, atk: 1000, cd: 1000, projSpeed: 800, splash: 5)),
                U(1, 1, 50, 50, Melee(hp: 1, atk: 0, cd: 5)),            // nearest enemy ⇒ splash centre
            },
            structs: new[]
            {
                S(0, 1, 52, 50, radius: 1, hp: 1, castle: false),        // enemy wall, dist 2 ⇒ destroyed
                S(1, 0, 50, 52, radius: 1, hp: 5, castle: false),        // friendly, dist 2 ⇒ spared
            }));

        Assert.Equal(BattleOutcome.TeamAWin, r.Outcome);
        Assert.Equal(3, r.TicksElapsed);                   // landed tick 2 ⇒ 3 ticks
        Assert.False(UFate(r, 1).Survived);                // target unit
        Assert.False(SFate(r, 0).Survived);                // enemy wall destroyed by splash
        Assert.Equal(0L, SFate(r, 0).RemainingHp);
        Assert.True(SFate(r, 1).Survived);                 // friendly structure spared (team, not distance)
        Assert.Equal(5L, SFate(r, 1).RemainingHp);
    }

    // --- StructureFates: one per structure, ascending SlotIndex (input order is defensively sorted) -

    [Fact]
    public void StructureFates_AreReported_AscendingSlotIndex()
    {
        // Structures-only battle (no units); input slots are out of order (2,0,1) to exercise the sort.
        var r = BattleSim.Resolve(Setup(3,
            units: System.Array.Empty<UnitSpec>(),
            structs: new[]
            {
                S(2, 0, 100, 100, radius: 1, hp: 300, castle: false),
                S(0, 0, 200, 200, radius: 1, hp: 100, castle: false),
                S(1, 1, 300, 300, radius: 1, hp: 200, castle: false),
            }));

        Assert.Equal(3, r.StructureFates.Length);
        Assert.Equal(new[] { 0, 1, 2 }, r.StructureFates.Select(f => f.SlotIndex).ToArray());
        Assert.Equal(100L, SFate(r, 0).RemainingHp);       // all untouched ⇒ exact MaxHp, in ascending order
        Assert.Equal(200L, SFate(r, 1).RemainingHp);
        Assert.Equal(300L, SFate(r, 2).RemainingHp);
        Assert.All(r.StructureFates, f => Assert.True(f.Survived));
    }
}
