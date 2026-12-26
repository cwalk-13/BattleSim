using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Slice 1 behavioral tests: hand-authored melee scenarios with KNOWN inputs and EXACT asserted outputs
/// (winner, exact remaining HP, exact TicksElapsed, exact kills, exact PlayerLifeDamage). Units are placed
/// already within range with margin, so the placeholder movement jitter / separation cannot perturb the
/// combat math — only cooldowns and flat damage drive these outcomes.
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

        Assert.Equal(BattleOutcome.TeamAWin, r.Outcome);
        Assert.Equal(16, r.TicksElapsed);              // decided in tick index 15 ⇒ 16 ticks ran
        Assert.Equal(0, r.PlayerLifeDamage);           // team A (the player) won

        var a = Fate(r, 0);
        Assert.True(a.Survived);
        Assert.Equal(20L, a.RemainingHp);
        Assert.Equal(1, a.Kills);

        var b = Fate(r, 1);
        Assert.False(b.Survived);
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

        Assert.Equal(BattleOutcome.Draw, r.Outcome);
        Assert.Equal(1, r.TicksElapsed);
        Assert.Equal(0, r.PlayerLifeDamage);

        var a = Fate(r, 0);
        var b = Fate(r, 1);
        Assert.False(a.Survived);
        Assert.False(b.Survived);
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

    // --- outcome rules -----------------------------------------------------------------------------

    [Fact]
    public void Outcome_PlayerUnitsWiped_IsLoss_WithLifeDamage()
    {
        // A is fragile (10 hp), B hits for 30 ⇒ A dies tick 0 while B survives. A's blow still lands (5).
        var r = BattleSim.Resolve(Setup(10,
            U(0, 0, 10, 10, Melee(hp: 10, atk: 5, cd: 5)),
            U(1, 1, 11, 10, Melee(hp: 100, atk: 30, cd: 5))));

        Assert.Equal(BattleOutcome.TeamBWin, r.Outcome);
        Assert.Equal(1, r.TicksElapsed);
        Assert.Equal(1, r.PlayerLifeDamage);           // min(20, ceil(1 surviving enemy / 2)) = 1

        Assert.False(Fate(r, 0).Survived);
        var b = Fate(r, 1);
        Assert.True(b.Survived);
        Assert.Equal(95L, b.RemainingHp);
        Assert.Equal(1, b.Kills);
    }

    [Fact]
    public void Outcome_Timeout_BothAlive_EqualFraction_IsDraw()
    {
        // Neither deals damage ⇒ both end at full HP ⇒ equal surviving-HP fraction ⇒ Draw.
        var r = BattleSim.Resolve(Setup(5,
            U(0, 0, 10, 10, Melee(hp: 100, atk: 0, cd: 5)),
            U(1, 1, 11, 10, Melee(hp: 100, atk: 0, cd: 5))));

        Assert.Equal(BattleOutcome.Draw, r.Outcome);
        Assert.Equal(5, r.TicksElapsed);
        Assert.Equal(0, r.PlayerLifeDamage);
        Assert.Equal(100L, Fate(r, 0).RemainingHp);
        Assert.Equal(100L, Fate(r, 1).RemainingHp);
    }

    [Fact]
    public void Outcome_Timeout_DecidedByHpFraction_PlayerLoses()
    {
        // Only B deals damage; nobody dies ⇒ timeout, B has the greater surviving-HP fraction ⇒ TeamBWin.
        var r = BattleSim.Resolve(Setup(11,
            U(0, 0, 10, 10, Melee(hp: 1000, atk: 0, cd: 5, range: 3)),
            U(1, 1, 11, 10, Melee(hp: 1000, atk: 10, cd: 5, range: 3))));

        Assert.Equal(BattleOutcome.TeamBWin, r.Outcome);
        Assert.Equal(11, r.TicksElapsed);
        Assert.Equal(1, r.PlayerLifeDamage);
        Assert.Equal(970L, Fate(r, 0).RemainingHp);    // A took 3×10
        Assert.Equal(1000L, Fate(r, 1).RemainingHp);
    }

    [Fact]
    public void LifeDamage_ScalesWithSurvivingEnemyCount()
    {
        // 1 fragile player unit vs 6 enemies (each 1 atk) ⇒ player dies tick 0, 6 enemies survive.
        // PlayerLifeDamage = min(20, ceil(6/2)) = 3.
        var r = BattleSim.Resolve(Setup(10,
            U(0, 0, 10.0, 10.0, Melee(hp: 1, atk: 0, cd: 5)),
            U(1, 1, 10.5, 10.0, Melee(hp: 100, atk: 1, cd: 5)),
            U(2, 1, 11.0, 10.0, Melee(hp: 100, atk: 1, cd: 5)),
            U(3, 1, 9.5, 10.0, Melee(hp: 100, atk: 1, cd: 5)),
            U(4, 1, 9.0, 10.0, Melee(hp: 100, atk: 1, cd: 5)),
            U(5, 1, 10.0, 10.5, Melee(hp: 100, atk: 1, cd: 5)),
            U(6, 1, 10.0, 9.5, Melee(hp: 100, atk: 1, cd: 5))));

        Assert.Equal(BattleOutcome.TeamBWin, r.Outcome);
        Assert.Equal(1, r.TicksElapsed);
        Assert.Equal(3, r.PlayerLifeDamage);
        Assert.False(Fate(r, 0).Survived);
    }
}
