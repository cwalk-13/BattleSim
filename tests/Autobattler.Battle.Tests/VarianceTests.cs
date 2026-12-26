using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Slice 4 — the ruleset damage-variance consumer (<c>BattleParams.DamageVariancePct</c>), the genuine
/// <c>sim</c>-stream combat consumer that replaced the placeholder movement jitter. These tests pin the
/// capability, not a frozen hash (the exact-assert / golden scenarios stay variance-OFF and bit-exact — see
/// <see cref="CombatTests"/> / <see cref="GoldenHashTests"/>).
/// <para>
/// Together with <c>DeterminismGatesTests.Gate4_CosmeticStreamSeparation</c> (cosmetic draws NEVER change the
/// hash) this is the pair that actually validates the two-stream split: a <c>sim</c> draw genuinely changes
/// the OUTCOME here, while a <c>cosmetic</c> draw never does.
/// </para>
/// </summary>
public class VarianceTests
{
    // One attacker (atk 100, fires once) vs a 1000-HP destructible tower it can reach but not destroy, so the
    // tower survives and its RemainingHp == 1000 − (the single rolled hit). A DESTRUCTIBLE tower (not a
    // castle: an IsCastle/Indestructible structure takes no damage in the wave-defense model). Nothing else
    // draws from the sim stream (attacker speed 0 ⇒ no movement; tower is inert), so the ONLY sim entropy is
    // this one roll.
    private static BattleSetup Hit(ulong seed, int variancePct) => new(
        seed, "variance",
        ImmutableArray.Create(
            new UnitSpec(0, 0, new Vec2(Fx.FromDouble(10), Fx.FromDouble(10)), "atk", 1,
                new UnitStats(1000, 100, 100, Fx.FromDouble(5), Fx.Zero, AttackKind.Melee, Fx.Zero, Fx.Zero))),
        ImmutableArray.Create(
            new StructureSpec(0, 1, new Vec2(Fx.FromDouble(13), Fx.FromDouble(10)), Fx.FromDouble(2), 1000, false, null)),
        new BattleParams(20, 2, 600, Fx.FromDouble(100), Fx.FromDouble(100), 200,
            MovementModel.Free2D, TargetingRule.NearestSticky, 5, variancePct));

    private static long CastleHp(BattleResult r)
    {
        foreach (var f in r.StructureFates) if (f.SlotIndex == 0) return f.RemainingHp;
        throw new Xunit.Sdk.XunitException("no structure fate for slot 0");
    }

    // OFF (default): flat damage AND not a single sim draw — so default/production behaviour is fully
    // deterministic-from-stats. The final sim state must equal the freshly-seeded stream (never advanced).
    [Fact]
    public void VarianceOff_IsFlat_AndDrawsNothingFromSimStream()
    {
        var (result, state) = BattleSim.ResolveWithState(Hit(1, variancePct: 0));
        Assert.Equal(900, CastleHp(result));                       // 1000 − flat 100
        Assert.Equal(Pcg32.Seed(1, 1), state.Sim);                 // zero sim draws ⇒ stream untouched
    }

    // ON: each hit rolls in [100−pct, 100+pct]% of atk from ONE sim draw. With atk 100 / pct 50 the hit is
    // the factor itself, so RemainingHp ∈ [850, 950]; the roll genuinely MOVES the outcome (not all seeds
    // land on the flat 900), it is reproducible per seed, and the sim stream is actually consumed.
    [Fact]
    public void VarianceOn_VariesDamage_WithinBand_ConsumesSimStream_AndIsReproducible()
    {
        var remaining = new HashSet<long>();
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (r1, st1) = BattleSim.ResolveWithState(Hit(seed, variancePct: 50));
            long hp = CastleHp(r1);
            Assert.InRange(hp, 850, 950);                          // damage stayed within the ±50% band
            Assert.NotEqual(Pcg32.Seed(seed, 1), st1.Sim);         // a sim draw actually happened
            Assert.Equal(r1.FinalStateHash,
                         BattleSim.Resolve(Hit(seed, 50)).FinalStateHash);   // reproducible per seed
            remaining.Add(hp);
        }
        // The sim draw drives the OUTCOME (the gameplay-path counterpart to Gate 5, and the live half of the
        // two-stream split): across seeds the surviving HP is not a single constant — different sim draws
        // reach different results.
        Assert.True(remaining.Count >= 2, $"expected seed-varying damage, got one value: {remaining.Count}");
    }
}
