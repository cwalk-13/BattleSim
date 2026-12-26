using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Golden-hash regression (spec §12 / build plan): the <c>FinalStateHash</c> of frozen, fully-specified
/// scenarios is pinned in-repo. Hash STABILITY must always hold; the pinned VALUES change only when a
/// slice legitimately changes battle results, and only re-pinned deliberately with a one-line justification.
/// <para>
/// Re-pinned in the combat-model reconciliation (wave-defense). See the constants below for the one-line
/// justification: the no-Capital melee goldens (<see cref="OneVsOne"/> / <see cref="MutualKill"/>) are
/// unchanged (attackers fall back to nearest-enemy pursuit, identical trajectory), while the old symmetric
/// CastleFall scenario is retired for a <see cref="CapitalBreach"/> scenario (the Capital is now an
/// indestructible breach objective, not a destructible castle), so that value is replaced.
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

    // Frozen 1v1 (Cleared, A ends at 20 hp, 16 ticks). See CombatTests.OneVsOne_ExactWinner_Hp_And_Tick.
    // NO structures ⇒ the structure hash block is empty ⇒ these goldens are byte-identical to pre-Slice-3.
    private static BattleSetup OneVsOne() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(100, 30, 5)), U(1, 1, 11, 10, Melee(100, 20, 5))),
        ImmutableArray<StructureSpec>.Empty, P(30));

    // Frozen mutual kill (Cleared, both die tick 0). See CombatTests.MutualKill_BothDie_OrderIndependent.
    private static BattleSetup MutualKill() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(30, 30, 5)), U(1, 1, 11, 10, Melee(30, 30, 5))),
        ImmutableArray<StructureSpec>.Empty, P(10));

    // Frozen Capital-breach battle (Breached, PlayerLifeDamage 1): a lone attacker (team B) advances into
    // the defender's indestructible Capital and breaches it. The structure-bearing golden — it pins the hash
    // layout with an INDESTRUCTIBLE structure (sHp stays MaxHp, sAlive stays true) plus a breached (removed)
    // attacker. See WaveDefenseTests. (Replaces the retired symmetric CastleFall scenario.)
    private static BattleSetup CapitalBreach() => new(1UL, "golden",
        ImmutableArray.Create(
            U(1, 1, 54, 50, Melee(100, 0, 5))),            // attacker advances to the Capital and breaches
        ImmutableArray.Create(
            S(0, 0, 50, 50, 3, 100, castle: true)),        // defender Capital (indestructible objective)
        P(10));

    // Re-pinned in the combat-model reconciliation (wave-defense; spec §11, reference §B.1). Justification —
    // OneVsOne / MutualKill have NO Capital, so the attacker (team B) falls back to nearest-enemy pursuit —
    // byte-identical movement and combat to the prior (Slice-4) run — hence their VALUES ARE UNCHANGED
    // (13f3…1484 / 1d4e…459c); only their asserted OUTCOME changed (TeamAWin/Draw → Cleared), which the hash
    // never encoded. CapitalBreach REPLACES the old CastleFall: the Capital is now an indestructible breach
    // objective (not a destructible castle), so the scenario and its hash are new (prior CastleFall was
    // 80db…b3e8). Variance is OFF in all three ⇒ zero sim draws.
    private const string OneVsOneGolden     = "13f3260cd779654dd79b6407219115622ee2263a6d83407db8e86f273bee1484";
    private const string MutualKillGolden   = "1d4eff942f8237aa9508c0813dd6e09cd970d5b3a5b8e0179d40278e4068459c";
    private const string CapitalBreachGolden = "1544f53b5efb04929de6126bfd33f727b152eed2c1a67db7acf541ac372eae8e";

    [Fact]
    public void OneVsOne_GoldenHash_Stable() =>
        Assert.Equal(OneVsOneGolden, BattleSim.Resolve(OneVsOne()).FinalStateHash);

    [Fact]
    public void MutualKill_GoldenHash_Stable() =>
        Assert.Equal(MutualKillGolden, BattleSim.Resolve(MutualKill()).FinalStateHash);

    [Fact]
    public void CapitalBreach_GoldenHash_Stable() =>
        Assert.Equal(CapitalBreachGolden, BattleSim.Resolve(CapitalBreach()).FinalStateHash);
}
