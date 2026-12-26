using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Slice-5 battle-length guards and the unit ceiling (spec §9). The sudden-death ramp forces a
/// never-resolving battle to a decision before the <c>MaxTicks</c> hard cap by dealing an escalating
/// fraction of MaxHp to every living MOBILE unit (both sides; never the Capital/towers); the ceiling caps
/// the simulated roster deterministically.
/// </summary>
public class SuddenDeathAndCeilingTests
{
    private static UnitStats Harmless(long hp) =>
        new(hp, 0, 5, Fx.FromDouble(2), Fx.Zero, AttackKind.Melee, Fx.Zero, Fx.Zero);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "guard", 1, s);

    private static BattleParams P(int maxTicks, int suddenDeathTick, int unitCeiling = 200) => new(
        TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: suddenDeathTick,
        ArenaW: Fx.FromDouble(100), ArenaH: Fx.FromDouble(100), UnitCeiling: unitCeiling,
        Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5);

    private static BattleSetup Setup(BattleParams p, params UnitSpec[] units) =>
        new(1UL, "guard", ImmutableArray.Create(units), ImmutableArray<StructureSpec>.Empty, p);

    private static UnitFate Fate(BattleResult r, int slot)
    {
        foreach (var f in r.UnitFates) if (f.SlotIndex == slot) return f;
        throw new Xunit.Sdk.XunitException($"no fate for slot {slot}");
    }

    // --- without sudden death a harmless stalemate runs the full cap; with it, the ramp terminates it -------

    [Fact]
    public void SuddenDeath_TerminatesANeverResolvingBattle_BeforeHardCap()
    {
        // Two harmless units in range of each other (Atk 0 ⇒ no one ever dies in combat) and NO Capital ⇒
        // nothing to breach. Without sudden death this runs the full 1000-tick hard cap.
        var noRamp = BattleSim.Resolve(Setup(P(maxTicks: 1000, suddenDeathTick: 1_000_000),
            U(0, 0, 10, 10, Harmless(100)), U(1, 1, 11, 10, Harmless(100))));
        Assert.Equal(1000, noRamp.TicksElapsed);
        Assert.Equal(BattleOutcome.Cleared, noRamp.Outcome);

        // With sudden death at tick 10, the 2%/tick escalating ramp removes 100 HP by its 10th tick
        // (2+4+…+20 = 110 ≥ 100), killing the team-B unit at tick 19 ⇒ 20 ticks elapsed — far short of the cap.
        var ramp = BattleSim.Resolve(Setup(P(maxTicks: 1000, suddenDeathTick: 10),
            U(0, 0, 10, 10, Harmless(100)), U(1, 1, 11, 10, Harmless(100))));
        Assert.Equal(20, ramp.TicksElapsed);
        Assert.Equal(BattleOutcome.Cleared, ramp.Outcome);              // ramp death is not a breach
        Assert.Equal(UnitDisposition.Killed, Fate(ramp, 0).Disposition);
        Assert.Equal(UnitDisposition.Killed, Fate(ramp, 1).Disposition);
    }

    // --- the ramp ESCALATES: each successive sudden-death tick removes strictly more HP ---------------------

    [Fact]
    public void SuddenDeath_DamageEscalates_EachTick()
    {
        // One tanky, harmless team-B unit (no enemy, no Capital ⇒ it only ever takes ramp damage) with
        // SuddenDeathTick 5. Resolving to successive caps shows the per-tick ramp growing: 2% then 4% then 6%
        // of MaxHp (20 000 / 40 000 / 60 000 of 1 000 000) — remaining HP 980 000 → 940 000 → 880 000.
        static BattleSetup Tank(int maxTicks) => new(1UL, "ramp",
            ImmutableArray.Create(U(0, 1, 50, 50, Harmless(1_000_000))),
            ImmutableArray<StructureSpec>.Empty, P(maxTicks, suddenDeathTick: 5));

        long hp6 = Fate(BattleSim.Resolve(Tank(6)), 0).RemainingHp;    // 1 ramp tick  (k=1, 2%)
        long hp7 = Fate(BattleSim.Resolve(Tank(7)), 0).RemainingHp;    // 2 ramp ticks (k=2, +4%)
        long hp8 = Fate(BattleSim.Resolve(Tank(8)), 0).RemainingHp;    // 3 ramp ticks (k=3, +6%)

        Assert.Equal(980_000, hp6);
        Assert.Equal(940_000, hp7);
        Assert.Equal(880_000, hp8);
        Assert.True((hp7 - hp8) > (hp6 - hp7), "ramp damage per tick must escalate");
    }

    // --- UnitCeiling: a roster over the ceiling is deterministically capped to the lowest SlotIndices -------

    [Fact]
    public void UnitCeiling_CapsRoster_ToLowestSlotIndices_Deterministically()
    {
        // Six units, ceiling 4 ⇒ exactly the four lowest SlotIndices (0..3) are simulated; 4 and 5 are omitted.
        var p = P(maxTicks: 20, suddenDeathTick: 1_000_000, unitCeiling: 4);
        var setup = Setup(p,
            U(0, 0, 10, 10, Harmless(100)), U(1, 1, 11, 10, Harmless(100)),
            U(2, 0, 12, 10, Harmless(100)), U(3, 1, 13, 10, Harmless(100)),
            U(4, 0, 14, 10, Harmless(100)), U(5, 1, 15, 10, Harmless(100)));

        var r = BattleSim.Resolve(setup);
        Assert.Equal(4, r.UnitFates.Length);
        var slots = r.UnitFates.Select(f => f.SlotIndex).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 0, 1, 2, 3 }, slots);                     // the four lowest SlotIndices kept
        Assert.DoesNotContain(r.UnitFates, f => f.SlotIndex is 4 or 5);

        // deterministic: byte-identical hash across runs
        Assert.Equal(r.FinalStateHash, BattleSim.Resolve(setup).FinalStateHash);
    }
}
