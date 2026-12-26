using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Behavioral tests for the asymmetric wave-defense model (combat-model reconciliation; spec §11, reference
/// §B.1). Team A (0) is the DEFENDER and owns an indestructible <b>Capital</b> (a team-0 <c>IsCastle</c>
/// structure); team B (1) is the attacking WAVE. An attacker that reaches the Capital's <c>Radius</c> is
/// removed on arrival and costs one life (<c>PlayerLifeDamage</c>); the wave is <c>Cleared</c> only if none
/// do. There is no symmetric win and no draw. These assert EXACT breach counts, dispositions and ticks.
/// </summary>
public class WaveDefenseTests
{
    private static UnitStats Unit(long hp, long atk, int cd, double range = 2.0, double speed = 0.0) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static BattleParams P(int maxTicks, double arena = 1000) => new(
        TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: 600,
        ArenaW: Fx.FromDouble(arena), ArenaH: Fx.FromDouble(arena), UnitCeiling: 200,
        Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats stats) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "wave", 1, stats);

    // The defender's Capital (team 0, IsCastle ⇒ indestructible breach objective; its MaxHp is ignored).
    private static StructureSpec Capital(int slot, double x, double y, double radius, long hp = 1) =>
        new(slot, 0, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), Fx.FromDouble(radius), hp, IsCastle: true, Weapon: null);

    private static StructureSpec Tower(int slot, int team, double x, double y, double radius, long hp, bool indestructible) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), Fx.FromDouble(radius), hp, IsCastle: false, Weapon: null, Indestructible: indestructible);

    private static BattleSetup Setup(int maxTicks, UnitSpec[] units, StructureSpec[] structs) =>
        new(1UL, "wave", ImmutableArray.Create(units), ImmutableArray.Create(structs), P(maxTicks));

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

    // --- an attacker that reaches the Capital breaches it: removed on arrival, one life lost --------

    [Fact]
    public void AttackerInsideCapital_BreachesTick0_CostsOneLife()
    {
        // The attacker starts INSIDE the Capital's radius (dist 2 < r 5) ⇒ it breaches on tick 0. The Capital
        // is indestructible — it survives at its MaxHp, proving a breach is reaching it, not destroying it.
        var r = BattleSim.Resolve(Setup(10,
            units:   new[] { U(0, 1, 52, 50, Unit(hp: 100, atk: 0, cd: 5)) },
            structs: new[] { Capital(0, 50, 50, radius: 5, hp: 100) }));

        Assert.Equal(BattleOutcome.Breached, r.Outcome);
        Assert.Equal(1, r.PlayerLifeDamage);
        Assert.Equal(1, r.TicksElapsed);
        Assert.Equal(UnitDisposition.Breached, UFate(r, 0).Disposition);
        Assert.True(SFate(r, 0).Survived);                 // the Capital is indestructible
        Assert.Equal(100L, SFate(r, 0).RemainingHp);
    }

    // --- PlayerLifeDamage equals the number of attackers that breached -----------------------------

    [Fact]
    public void MultipleAttackersBreach_LifeDamageEqualsCount()
    {
        // Three attackers all start within the Capital radius ⇒ three breaches tick 0 ⇒ PlayerLifeDamage 3.
        var r = BattleSim.Resolve(Setup(10,
            units: new[]
            {
                U(0, 1, 45, 50, Unit(100, 0, 5)),
                U(1, 1, 55, 50, Unit(100, 0, 5)),
                U(2, 1, 50, 55, Unit(100, 0, 5)),
            },
            structs: new[] { Capital(0, 50, 50, radius: 10, hp: 100) }));

        Assert.Equal(BattleOutcome.Breached, r.Outcome);
        Assert.Equal(3, r.PlayerLifeDamage);
        Assert.Equal(1, r.TicksElapsed);
        Assert.All(r.UnitFates, f => Assert.Equal(UnitDisposition.Breached, f.Disposition));
    }

    // --- the defense kills the attacker before it reaches the Capital ⇒ Cleared, no life lost -------

    [Fact]
    public void DefenseKillsAttacker_BeforeBreach_IsCleared()
    {
        // A defender one-shots the lone attacker on tick 0 (death resolves before breach), so it is Killed,
        // never reaches the Capital, and no life is lost.
        var r = BattleSim.Resolve(Setup(10,
            units: new[]
            {
                U(0, 0, 50, 45, Unit(hp: 1000, atk: 1000, cd: 5, range: 50)),   // defender one-shot
                U(1, 1, 50, 40, Unit(hp: 100,  atk: 0,    cd: 5, speed: 1.0)),  // attacker advancing to the Capital
            },
            structs: new[] { Capital(0, 50, 50, radius: 3, hp: 100) }));

        Assert.Equal(BattleOutcome.Cleared, r.Outcome);
        Assert.Equal(0, r.PlayerLifeDamage);
        Assert.Equal(1, r.TicksElapsed);
        Assert.Equal(UnitDisposition.Killed, UFate(r, 1).Disposition);
        Assert.True(SFate(r, 0).Survived);
    }

    // --- an indestructible structure is never targeted and never damaged ---------------------------

    [Fact]
    public void IndestructibleTower_NeverTargetedOrDamaged()
    {
        // A high-attack attacker, with ONLY an indestructible tower as a would-be enemy and no Capital, finds
        // no valid target (invulnerable structures are not targetable) and never attacks. The tower stands at
        // full HP; the attacker survives un-breached; with no wave objective the battle runs to the cap.
        var r = BattleSim.Resolve(Setup(5,
            units:   new[] { U(0, 1, 55, 50, Unit(hp: 100, atk: 1000, cd: 1, range: 50)) },
            structs: new[] { Tower(0, 0, 50, 50, radius: 2, hp: 5, indestructible: true) }));

        Assert.Equal(BattleOutcome.Cleared, r.Outcome);
        Assert.Equal(0, r.PlayerLifeDamage);
        Assert.Equal(5, r.TicksElapsed);
        Assert.Equal(UnitDisposition.Survived, UFate(r, 0).Disposition);
        Assert.True(SFate(r, 0).Survived);
        Assert.Equal(5L, SFate(r, 0).RemainingHp);         // indestructible ⇒ undamaged at MaxHp
    }

    // --- an attacker advances to the Capital over several ticks, then breaches ---------------------

    [Fact]
    public void AttackerAdvancesToCapital_ThenBreaches()
    {
        // The attacker starts at dist 6 and advances at speed 1.0 toward the Capital (r 3). Fixed-point
        // truncation makes each step a hair under 1.0, so it reaches the footprint boundary one tick later
        // than the exact 6→5→4→3 would suggest — it breaches on tick 3 ⇒ 4 ticks elapsed.
        var r = BattleSim.Resolve(Setup(20,
            units:   new[] { U(0, 1, 56, 50, Unit(hp: 100, atk: 0, cd: 5, range: 2, speed: 1.0)) },
            structs: new[] { Capital(0, 50, 50, radius: 3, hp: 100) }));

        Assert.Equal(BattleOutcome.Breached, r.Outcome);
        Assert.Equal(1, r.PlayerLifeDamage);
        Assert.Equal(UnitDisposition.Breached, UFate(r, 0).Disposition);
        Assert.Equal(4, r.TicksElapsed);
    }
}
