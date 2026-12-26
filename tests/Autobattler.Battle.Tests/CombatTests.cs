using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Melee-mechanics behavioral tests: hand-authored scenarios with KNOWN inputs and EXACT asserted outputs
/// (disposition, exact remaining HP, exact TicksElapsed, exact kills). These use NO Capital, so they exercise
/// the symmetric-ish fallback: attackers (team B) with no objective pursue the nearest enemy exactly as
/// defenders do, and the wave is "resolved" when no team-B unit is left alive. The asymmetric breach /
/// life-damage behaviour (which needs a Capital) lives in <see cref="WaveDefenseTests"/>.
/// <para>Units are placed already within range with margin, so separation cannot perturb the combat math —
/// only cooldowns and flat damage drive these outcomes. A key no-Capital invariant asserted here: a
/// surviving attacker costs NO life (only a breach does), so these all resolve to <c>Cleared</c>.</para>
/// </summary>
public class CombatTests
{
    // --- scenario builders -------------------------------------------------------------------------

    private static UnitStats Melee(long hp, long atk, int cd, double range = 2.0, double speed = 0.5) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static BattleParams P(int maxTicks) => new(
        TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: 600,
        ArenaW: Fx.FromDouble(100), ArenaH: Fx.FromDouble(100), UnitCeiling: 200,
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

    // --- 1v1: exact winner, remaining HP, tick count -----------------------------------------------

    [Fact]
    public void OneVsOne_ExactWinner_Hp_And_Tick()
    {
        // A (30 atk) vs B (20 atk), both 100 hp, cd 5, in range. Both fire on ticks 0,5,10,15.
        // By tick 15: A has dealt 4×30=120 ⇒ B dead; B has dealt 4×20=80 ⇒ A at 20. Both land on tick 15
        // (simultaneity), so B's final blow still applies: A ends at 100-80 = 20.
        var r = BattleSim.Resolve(Setup(30,
            U(0, 0, 10, 10, Melee(hp: 100, atk: 30, cd: 5)),
            U(1, 1, 11, 10, Melee(hp: 100, atk: 20, cd: 5))));

        Assert.Equal(BattleOutcome.Cleared, r.Outcome);   // the attacker (B) was killed, never breached ⇒ Cleared
        Assert.Equal(16, r.TicksElapsed);              // decided in tick index 15 ⇒ 16 ticks ran
        Assert.Equal(0, r.PlayerLifeDamage);           // no breach ⇒ no life lost

        var a = Fate(r, 0);
        Assert.Equal(UnitDisposition.Survived, a.Disposition);
        Assert.Equal(20L, a.RemainingHp);
        Assert.Equal(1, a.Kills);

        var b = Fate(r, 1);
        Assert.Equal(UnitDisposition.Killed, b.Disposition);
        Assert.Equal(0L, b.RemainingHp);
        Assert.Equal(0, b.Kills);
    }

    // --- mutual kill: both land a lethal blow the same tick, both die ------------------------------

    [Fact]
    public void MutualKill_BothDie_OrderIndependent()
    {
        // Each 30 hp, 30 atk, in range, cd 5 ⇒ both fire on tick 0 and both reach 0 hp the same tick.
        var r = BattleSim.Resolve(Setup(10,
            U(0, 0, 10, 10, Melee(hp: 30, atk: 30, cd: 5)),
            U(1, 1, 11, 10, Melee(hp: 30, atk: 30, cd: 5))));

        Assert.Equal(BattleOutcome.Cleared, r.Outcome);   // attacker B died (not breached) ⇒ Cleared
        Assert.Equal(1, r.TicksElapsed);
        Assert.Equal(0, r.PlayerLifeDamage);

        var a = Fate(r, 0);
        var b = Fate(r, 1);
        Assert.Equal(UnitDisposition.Killed, a.Disposition);
        Assert.Equal(UnitDisposition.Killed, b.Disposition);
        Assert.Equal(0L, a.RemainingHp);
        Assert.Equal(0L, b.RemainingHp);
        Assert.Equal(1, a.Kills);                      // each credited with the other's death
        Assert.Equal(1, b.Kills);
    }

    // --- cooldown timing: a cd-5 attacker fires exactly on ticks 0,5,10 ----------------------------

    [Theory]
    [InlineData(1, 990)]    // ticks 0            ⇒ 1 hit
    [InlineData(6, 980)]    // ticks 0,5          ⇒ 2 hits
    [InlineData(11, 970)]   // ticks 0,5,10       ⇒ 3 hits
    public void CooldownTiming_FiresEveryFiveTicks(int maxTicks, long expectedDefenderHp)
    {
        // Attacker: 10 atk, cd 5. Defender: 0 atk (harmless), huge hp ⇒ nobody dies, battle times out,
        // and the defender's remaining HP reveals exactly how many times the attacker fired.
        var r = BattleSim.Resolve(Setup(maxTicks,
            U(0, 0, 10, 10, Melee(hp: 1000, atk: 10, cd: 5, range: 3)),
            U(1, 1, 11, 10, Melee(hp: 1000, atk: 0, cd: 5, range: 3))));

        Assert.Equal(maxTicks, r.TicksElapsed);
        Assert.Equal(expectedDefenderHp, Fate(r, 1).RemainingHp);
    }

    // --- no-Capital outcome semantics (the model change: only a breach costs a life) ----------------

    [Fact]
    public void NoCapital_DefenderKilled_AttackerSurvives_IsCleared_NoLifeLost()
    {
        // Defender A (team 0, fragile) dies tick 0 to attacker B (team 1); A's blow still lands (5).
        // With NO Capital, B has nothing to breach — so a SURVIVING attacker costs ZERO lives (the heart of
        // the wave-defense correction: lives are lost only by reaching the Capital, never by mere survival).
        // The battle runs to the cap because the wave (B) is never cleared.
        var r = BattleSim.Resolve(Setup(10,
            U(0, 0, 10, 10, Melee(hp: 10, atk: 5, cd: 5)),
            U(1, 1, 11, 10, Melee(hp: 100, atk: 30, cd: 5))));

        Assert.Equal(BattleOutcome.Cleared, r.Outcome);
        Assert.Equal(0, r.PlayerLifeDamage);           // no Capital ⇒ no breach ⇒ no life lost
        Assert.Equal(10, r.TicksElapsed);              // B survives the whole time ⇒ ran to the cap

        var a = Fate(r, 0);
        Assert.Equal(UnitDisposition.Killed, a.Disposition);
        Assert.Equal(0L, a.RemainingHp);

        var b = Fate(r, 1);
        Assert.Equal(UnitDisposition.Survived, b.Disposition);
        Assert.Equal(95L, b.RemainingHp);
        Assert.Equal(1, b.Kills);
    }

    [Fact]
    public void NoCapital_HarmlessStalemate_IsCleared_BothSurvive()
    {
        // Neither deals damage ⇒ both live to the cap. No Draw in the wave-defense model: with no breach it
        // is simply Cleared, and both units end at full HP as Survivors.
        var r = BattleSim.Resolve(Setup(5,
            U(0, 0, 10, 10, Melee(hp: 100, atk: 0, cd: 5)),
            U(1, 1, 11, 10, Melee(hp: 100, atk: 0, cd: 5))));

        Assert.Equal(BattleOutcome.Cleared, r.Outcome);
        Assert.Equal(5, r.TicksElapsed);
        Assert.Equal(0, r.PlayerLifeDamage);
        Assert.Equal(UnitDisposition.Survived, Fate(r, 0).Disposition);
        Assert.Equal(UnitDisposition.Survived, Fate(r, 1).Disposition);
        Assert.Equal(100L, Fate(r, 0).RemainingHp);
        Assert.Equal(100L, Fate(r, 1).RemainingHp);
    }
}
