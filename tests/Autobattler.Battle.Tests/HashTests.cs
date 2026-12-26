using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Hash sanity: identical state → identical hash; any single hashed field change → a different hash.
/// Exercises the internal canonical <see cref="BattleSim.Hash"/> directly (InternalsVisibleTo). The layout
/// is {x.Bits, y.Bits, hp, cooldown, targetSlot, alive} per unit, then {hp, alive} per structure, then
/// {sim.State, sim.Stream, tick}. Team / radius / isCastle are NOT hashed (spec §3). With zero structures
/// the structure block is empty, so a unit-only hash is byte-identical to the pre-Slice-3 layout.
/// </summary>
public class HashTests
{
    private static (Vec2[] pos, long[] hp, int[] cd, int[] tgt, bool[] alive, long[] sHp, bool[] sAlive, RngState sim, int tick) Baseline()
    {
        var pos    = new[] { new Vec2(Fx.FromDouble(1), Fx.FromDouble(2)), new Vec2(Fx.FromDouble(3), Fx.FromDouble(4)) };
        var hp     = new long[] { 100, 80 };
        var cd     = new[] { 3, 0 };
        var tgt    = new[] { 1, 0 };
        var alive  = new[] { true, true };
        var sHp    = new long[] { 500, 250 };    // two structures in the baseline state
        var sAlive = new[] { true, true };
        var sim    = Pcg32.Seed(5UL, 1UL);
        return (pos, hp, cd, tgt, alive, sHp, sAlive, sim, 120);
    }

    private static string H((Vec2[] pos, long[] hp, int[] cd, int[] tgt, bool[] alive, long[] sHp, bool[] sAlive, RngState sim, int tick) s)
        => BattleSim.Hash(s.pos, s.hp, s.cd, s.tgt, s.alive, s.sHp, s.sAlive, s.sim, s.tick);

    [Fact]
    public void IdenticalState_SameHash() => Assert.Equal(H(Baseline()), H(Baseline()));

    [Fact]
    public void PositionChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.pos[0] = new Vec2(Fx.FromDouble(1.01), Fx.FromDouble(2));   // a representable delta (> fixed-point resolution)
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void HpChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.hp[1] = 79;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void CooldownChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.cd[0] = 2;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void TargetSlotChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.tgt[0] = -1;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void AliveChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.alive[1] = false;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void StructureHpChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.sHp[0] = 499;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void StructureAliveChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.sAlive[1] = false;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void StructureBlock_IsAppended_EmptyDiffersFromNonEmpty()
    {
        // The structure block is appended after the unit block. With m = 0 it contributes NO bytes, so the
        // same unit state with empty structure arrays hashes differently from the 2-structure baseline — and
        // (combined with the unchanged Slice-1/2 goldens) proves a unit-only setup keeps the pre-Slice-3 hash.
        var s = Baseline();
        string noStructs = BattleSim.Hash(s.pos, s.hp, s.cd, s.tgt, s.alive,
                                          Array.Empty<long>(), Array.Empty<bool>(), s.sim, s.tick);
        Assert.NotEqual(H(s), noStructs);
    }

    [Fact]
    public void TickChange_DifferentHash()
    {
        var s = Baseline();
        Assert.NotEqual(H(s), H((s.pos, s.hp, s.cd, s.tgt, s.alive, s.sHp, s.sAlive, s.sim, s.tick + 1)));
    }

    [Fact]
    public void RngStateChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        (var sim2, _) = Pcg32.Next(s.sim);
        Assert.NotEqual(baseline, H((s.pos, s.hp, s.cd, s.tgt, s.alive, s.sHp, s.sAlive, sim2, s.tick)));
    }
}
