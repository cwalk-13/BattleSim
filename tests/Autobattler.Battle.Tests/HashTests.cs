using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Hash sanity: identical state → identical hash; any single hashed field change → a different hash.
/// Exercises the internal canonical <see cref="BattleSim.Hash"/> directly (InternalsVisibleTo). The
/// Slice 1 layout per unit is {x.Bits, y.Bits, hp, cooldown, targetSlot, alive}; team is NOT hashed (spec §3).
/// </summary>
public class HashTests
{
    private static (Vec2[] pos, long[] hp, int[] cd, int[] tgt, bool[] alive, RngState sim, int tick) Baseline()
    {
        var pos   = new[] { new Vec2(Fx.FromDouble(1), Fx.FromDouble(2)), new Vec2(Fx.FromDouble(3), Fx.FromDouble(4)) };
        var hp    = new long[] { 100, 80 };
        var cd    = new[] { 3, 0 };
        var tgt   = new[] { 1, 0 };
        var alive = new[] { true, true };
        var sim   = Pcg32.Seed(5UL, 1UL);
        return (pos, hp, cd, tgt, alive, sim, 120);
    }

    private static string H((Vec2[] pos, long[] hp, int[] cd, int[] tgt, bool[] alive, RngState sim, int tick) s)
        => BattleSim.Hash(s.pos, s.hp, s.cd, s.tgt, s.alive, s.sim, s.tick);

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
    public void TickChange_DifferentHash()
    {
        var s = Baseline();
        Assert.NotEqual(H(s), H((s.pos, s.hp, s.cd, s.tgt, s.alive, s.sim, s.tick + 1)));
    }

    [Fact]
    public void RngStateChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        (var sim2, _) = Pcg32.Next(s.sim);
        Assert.NotEqual(baseline, H((s.pos, s.hp, s.cd, s.tgt, s.alive, sim2, s.tick)));
    }
}
