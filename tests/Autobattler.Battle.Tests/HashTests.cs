using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Hash sanity: identical state → identical hash; any single field change → a different hash.
/// Exercises the internal canonical <see cref="BattleSim.Hash"/> directly (InternalsVisibleTo).
/// </summary>
public class HashTests
{
    private static (Vec2[] pos, int[] team, RngState sim, int ticks) Baseline()
    {
        var pos  = new[] { new Vec2(new Fx(1), new Fx(2)), new Vec2(new Fx(3), new Fx(4)) };
        var team = new[] { 0, 1 };
        var sim  = Pcg32.Seed(5UL, 1UL);
        return (pos, team, sim, 120);
    }

    [Fact]
    public void IdenticalState_SameHash()
    {
        var (p1, t1, s1, k1) = Baseline();
        var (p2, t2, s2, k2) = Baseline();
        Assert.Equal(BattleSim.Hash(p1, t1, s1, k1), BattleSim.Hash(p2, t2, s2, k2));
    }

    [Fact]
    public void PositionChange_DifferentHash()
    {
        var (p, t, s, k) = Baseline();
        var baseline = BattleSim.Hash(p, t, s, k);
        p[0] = new Vec2(new Fx(1.0000001), new Fx(2));
        Assert.NotEqual(baseline, BattleSim.Hash(p, t, s, k));
    }

    [Fact]
    public void TeamChange_DifferentHash()
    {
        var (p, t, s, k) = Baseline();
        var baseline = BattleSim.Hash(p, t, s, k);
        t[1] = 0;
        Assert.NotEqual(baseline, BattleSim.Hash(p, t, s, k));
    }

    [Fact]
    public void TickChange_DifferentHash()
    {
        var (p, t, s, k) = Baseline();
        Assert.NotEqual(BattleSim.Hash(p, t, s, k), BattleSim.Hash(p, t, s, k + 1));
    }

    [Fact]
    public void RngStateChange_DifferentHash()
    {
        var (p, t, s, k) = Baseline();
        var baseline = BattleSim.Hash(p, t, s, k);
        (var s2, _) = Pcg32.Next(s);
        Assert.NotEqual(baseline, BattleSim.Hash(p, t, s2, k));
    }
}
