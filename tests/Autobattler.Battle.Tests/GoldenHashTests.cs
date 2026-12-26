using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Golden-hash regression (spec §12 / build plan): the <c>FinalStateHash</c> of frozen, fully-specified
/// scenarios is pinned in-repo. Hash STABILITY must always hold; the pinned VALUES change only when a
/// slice legitimately changes battle results, and only re-pinned deliberately with a one-line justification.
/// <para>
/// Re-pinned in the fixed-point Fx v2 slice (see below). These values still include the placeholder
/// movement jitter's contribution; they will be re-pinned again in Slice 4 when the jitter is removed.
/// </para>
/// </summary>
public class GoldenHashTests
{
    private static UnitStats Melee(long hp, long atk, int cd, double range = 2.0, double speed = 0.5) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static BattleParams P(int maxTicks) => new(
        20, maxTicks, 600, Fx.FromDouble(100), Fx.FromDouble(100), 200,
        MovementModel.Free2D, TargetingRule.NearestSticky, 5);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "golden", 1, s);

    // Frozen 1v1 (TeamAWin, A ends at 20 hp, 16 ticks). See CombatTests.OneVsOne_ExactWinner_Hp_And_Tick.
    private static BattleSetup OneVsOne() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(100, 30, 5)), U(1, 1, 11, 10, Melee(100, 20, 5))), P(30));

    // Frozen mutual kill (Draw, both die tick 0). See CombatTests.MutualKill_BothDie_OrderIndependent.
    private static BattleSetup MutualKill() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(30, 30, 5)), U(1, 1, 11, 10, Melee(30, 30, 5))), P(10));

    // Re-pinned 2026-12-26 (fixed-point Fx v2). Justification — Fx moved from double to a long fixed-point
    // raw (Scale 2^16), so every position's hashed Bits changed representation. This is a REPRESENTATION
    // change, not a behavior change: both scenarios' observable outcomes are byte-identical to Slice 1
    // (OneVsOne → TeamAWin, A at 20 hp, 16 ticks; MutualKill → Draw, both die tick 0 — asserted in
    // CombatTests). Prior Slice-1 values were bb3a…991fc / de64…a17a.
    private const string OneVsOneGolden = "ba412ac4c54e853a2493f4286f8ee436bdbb83ad24e50e5257da7d6c189959e0";
    private const string MutualKillGolden = "3a7bf2bb1ad355557c6f08971cfc37a50ae86dba38467fb6888ff0eee2e51d55";

    [Fact]
    public void OneVsOne_GoldenHash_Stable() =>
        Assert.Equal(OneVsOneGolden, BattleSim.Resolve(OneVsOne()).FinalStateHash);

    [Fact]
    public void MutualKill_GoldenHash_Stable() =>
        Assert.Equal(MutualKillGolden, BattleSim.Resolve(MutualKill()).FinalStateHash);
}
