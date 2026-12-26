using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Golden-hash regression (spec §12 / build plan): the <c>FinalStateHash</c> of frozen, fully-specified
/// scenarios is pinned in-repo. Hash STABILITY must always hold; the pinned VALUES change only when a
/// slice legitimately changes battle results, and only re-pinned deliberately with a one-line justification.
/// <para>
/// Slice 1 is the first pin (Slice 0 pinned none). These values still include the placeholder movement
/// jitter's contribution; they will be re-pinned in Slice 4 when the jitter is removed.
/// </para>
/// </summary>
public class GoldenHashTests
{
    private static UnitStats Melee(long hp, long atk, int cd, double range = 2.0, double speed = 0.5) =>
        new(hp, atk, cd, new Fx(range), new Fx(speed), AttackKind.Melee, new Fx(0), new Fx(0));

    private static BattleParams P(int maxTicks) => new(
        20, maxTicks, 600, new Fx(100), new Fx(100), 200,
        MovementModel.Free2D, TargetingRule.NearestSticky, 5);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
        new(slot, team, new Vec2(new Fx(x), new Fx(y)), "golden", 1, s);

    // Frozen 1v1 (TeamAWin, A ends at 20 hp, 16 ticks). See CombatTests.OneVsOne_ExactWinner_Hp_And_Tick.
    private static BattleSetup OneVsOne() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(100, 30, 5)), U(1, 1, 11, 10, Melee(100, 20, 5))), P(30));

    // Frozen mutual kill (Draw, both die tick 0). See CombatTests.MutualKill_BothDie_OrderIndependent.
    private static BattleSetup MutualKill() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(30, 30, 5)), U(1, 1, 11, 10, Melee(30, 30, 5))), P(10));

    // Pinned 2026-12-25 (Slice 1): first battle-result goldens. Justification — Slice 1 introduces real
    // melee combat and the extended per-unit hash layout {x,y,hp,cooldown,targetSlot,alive}, so these are
    // new baselines, not a change to a prior value (Slice 0 pinned none).
    private const string OneVsOneGolden = "bb3a4ae1ca8269436e25c6c18333079793f4948f83f49c13e8b229f4d25991fc";
    private const string MutualKillGolden = "de642bca372cf0c283d4110964545c05fda9c9e0e298b15836898da05d3ca17a";

    [Fact]
    public void OneVsOne_GoldenHash_Stable() =>
        Assert.Equal(OneVsOneGolden, BattleSim.Resolve(OneVsOne()).FinalStateHash);

    [Fact]
    public void MutualKill_GoldenHash_Stable() =>
        Assert.Equal(MutualKillGolden, BattleSim.Resolve(MutualKill()).FinalStateHash);
}
