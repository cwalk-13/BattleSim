using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Golden-hash regression (spec §12 / build plan): the <c>FinalStateHash</c> of frozen, fully-specified
/// scenarios is pinned in-repo. Hash STABILITY must always hold; the pinned VALUES change only when a
/// slice legitimately changes battle results, and only re-pinned deliberately with a one-line justification.
/// <para>
/// Re-pinned in Slice 4 (jitter removal). The placeholder movement jitter is gone, so these are now a
/// pure function of stats (variance stays OFF here, so there is not even a sim draw) — see the constants
/// below for the one-line justification.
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

    private static StructureSpec S(int slot, int team, double x, double y, double r, long hp, bool castle) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), Fx.FromDouble(r), hp, castle, null);

    // Frozen 1v1 (TeamAWin, A ends at 20 hp, 16 ticks). See CombatTests.OneVsOne_ExactWinner_Hp_And_Tick.
    // NO structures ⇒ the structure hash block is empty ⇒ these goldens are byte-identical to pre-Slice-3.
    private static BattleSetup OneVsOne() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(100, 30, 5)), U(1, 1, 11, 10, Melee(100, 20, 5))),
        ImmutableArray<StructureSpec>.Empty, P(30));

    // Frozen mutual kill (Draw, both die tick 0). See CombatTests.MutualKill_BothDie_OrderIndependent.
    private static BattleSetup MutualKill() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(30, 30, 5)), U(1, 1, 11, 10, Melee(30, 30, 5))),
        ImmutableArray<StructureSpec>.Empty, P(10));

    // Frozen castle battle (TeamBWin, A's castle destroyed tick 0, A's far unit survives). The FIRST
    // structure-bearing golden — it pins the Slice-3 hash layout (the appended per-structure hp/alive block).
    // See StructureTests.CastleDestroyed_IsImmediateLoss_EvenWithUnitsAlive.
    private static BattleSetup CastleFall() => new(1UL, "golden",
        ImmutableArray.Create(
            U(0, 0, 95, 95, Melee(100, 0, 5)),             // A's surviving far unit
            U(1, 1, 54, 50, Melee(1000, 100, 5))),         // B's destroyer
        ImmutableArray.Create(
            S(0, 0, 50, 50, 3, 100, castle: true)),        // A's castle (destroyed tick 0)
        P(10));

    // Re-pinned 2026-12-26 (Slice 4 — jitter removal). Justification — Slice 4 removed the placeholder
    // movement jitter, so units no longer carry the accumulated ±0.001/tick X perturbation and the sim stream
    // is no longer advanced by the per-tick jitter draw. This is a DELIBERATE behavior change (the jitter was
    // never real movement — spec §6 "Free2D has no RNG"), isolated from the IMovementStrategy extraction,
    // which is itself hash-neutral. The observable OUTCOMES are byte-identical to Slice 3 — OneVsOne →
    // TeamAWin, A at 20 hp, 16 ticks; MutualKill → Draw, both die tick 0; CastleFall → TeamBWin, A's castle
    // destroyed tick 0, A's far unit survives — all still asserted in CombatTests / StructureTests. Variance
    // is OFF (flat) in all three, so they consume zero sim draws. Prior Fx-v2/Slice-3 values were
    // ba41…59e0 / 3a7b…1d55 / cc43…10e9.
    private const string OneVsOneGolden   = "13f3260cd779654dd79b6407219115622ee2263a6d83407db8e86f273bee1484";
    private const string MutualKillGolden = "1d4eff942f8237aa9508c0813dd6e09cd970d5b3a5b8e0179d40278e4068459c";
    private const string CastleFallGolden = "80dbc741fdc01377c46b0e39b4cc23cb08e2f04bdab40f18b0f099dbbbfdb3e8";

    [Fact]
    public void OneVsOne_GoldenHash_Stable() =>
        Assert.Equal(OneVsOneGolden, BattleSim.Resolve(OneVsOne()).FinalStateHash);

    [Fact]
    public void MutualKill_GoldenHash_Stable() =>
        Assert.Equal(MutualKillGolden, BattleSim.Resolve(MutualKill()).FinalStateHash);

    [Fact]
    public void CastleFall_GoldenHash_Stable() =>
        Assert.Equal(CastleFallGolden, BattleSim.Resolve(CastleFall()).FinalStateHash);
}
