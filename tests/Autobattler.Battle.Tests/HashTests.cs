using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Hash sanity: identical state → identical hash; any single hashed field change → a different hash.
/// Exercises the internal canonical <see cref="BattleSim.Hash"/> directly (InternalsVisibleTo). The layout
/// is {x.Bits, y.Bits, hp, cooldown, targetSlot, alive, spawnCooldown, spawnedSoFar} per unit, then
/// {hp, alive, spawnCooldown, spawnedSoFar} per structure, then {sim.State, sim.Stream, tick}. Team / radius
/// / isCastle are NOT hashed (spec §3); the two per-summoner fields (Slice-6) ARE. With zero structures the
/// structure block is empty. The first arg is the PRESENT unit count (highWater) — here the full array.
/// </summary>
public class HashTests
{
    private sealed record St(
        Vec2[] Pos, long[] Hp, int[] Cd, int[] Tgt, bool[] Alive, int[] SpawnCd, int[] SpawnedSoFar,
        long[] SHp, bool[] SAlive, int[] SSpawnCd, int[] SSpawnedSoFar, RngState Sim, int Tick);

    private static St Baseline()
    {
        var pos    = new[] { new Vec2(Fx.FromDouble(1), Fx.FromDouble(2)), new Vec2(Fx.FromDouble(3), Fx.FromDouble(4)) };
        var hp     = new long[] { 100, 80 };
        var cd     = new[] { 3, 0 };
        var tgt    = new[] { 1, 0 };
        var alive  = new[] { true, true };
        var spCd   = new[] { 0, 0 };             // Slice-6 per-summoner (0 for these non-summoners)
        var spSoFar= new[] { 0, 0 };
        var sHp    = new long[] { 500, 250 };    // two structures in the baseline state
        var sAlive = new[] { true, true };
        var sSpCd  = new[] { 0, 0 };             // Slice-6 per-producer (0 for these non-producers)
        var sSpSoFar = new[] { 0, 0 };
        var sim    = Pcg32.Seed(5UL, 1UL);
        return new St(pos, hp, cd, tgt, alive, spCd, spSoFar, sHp, sAlive, sSpCd, sSpSoFar, sim, 120);
    }

    private static string H(St s) => BattleSim.Hash(
        s.Pos.Length, s.Pos, s.Hp, s.Cd, s.Tgt, s.Alive, s.SpawnCd, s.SpawnedSoFar,
        s.SHp, s.SAlive, s.SSpawnCd, s.SSpawnedSoFar, s.Sim, s.Tick);

    [Fact]
    public void IdenticalState_SameHash() => Assert.Equal(H(Baseline()), H(Baseline()));

    [Fact]
    public void PositionChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.Pos[0] = new Vec2(Fx.FromDouble(1.01), Fx.FromDouble(2));   // a representable delta (> fixed-point resolution)
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void HpChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.Hp[1] = 79;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void CooldownChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.Cd[0] = 2;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void TargetSlotChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.Tgt[0] = -1;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void AliveChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.Alive[1] = false;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void SpawnCooldownChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.SpawnCd[0] = 7;                     // Slice-6: per-summoner spawn countdown is hashed
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void SpawnedSoFarChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.SpawnedSoFar[1] = 1;                // Slice-6: per-summoner produced-count is hashed
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void StructureHpChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.SHp[0] = 499;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void StructureAliveChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.SAlive[1] = false;
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void StructureSpawnStateChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        s.SSpawnCd[0] = 3;                    // Slice-6: producer-structure spawn state is hashed
        Assert.NotEqual(baseline, H(s));
    }

    [Fact]
    public void StructureBlock_IsAppended_EmptyDiffersFromNonEmpty()
    {
        // The structure block is appended after the unit block. With m = 0 it contributes NO bytes, so the
        // same unit state with empty structure arrays hashes differently from the 2-structure baseline — and
        // (combined with the unchanged-shape goldens) proves a unit-only setup keeps the no-structure layout.
        var s = Baseline();
        string noStructs = BattleSim.Hash(
            s.Pos.Length, s.Pos, s.Hp, s.Cd, s.Tgt, s.Alive, s.SpawnCd, s.SpawnedSoFar,
            Array.Empty<long>(), Array.Empty<bool>(), Array.Empty<int>(), Array.Empty<int>(), s.Sim, s.Tick);
        Assert.NotEqual(H(s), noStructs);
    }

    [Fact]
    public void PresentRegion_ReserveSlotsExcluded_ChangeHashOnlyWhenCounted()
    {
        // The Slice-6 hash covers only the PRESENT region [0, highWater). A reserve slot beyond highWater is
        // not hashed, so flipping it changes nothing until highWater grows to include it.
        var s = Baseline();
        // Extend every array by one canonical-zeroed reserve slot, but keep highWater = 2 (the present count).
        var pos2 = new[] { s.Pos[0], s.Pos[1], new Vec2(Fx.Zero, Fx.Zero) };
        string present2 = BattleSim.Hash(
            2, pos2, Grow(s.Hp), Grow(s.Cd), Grow(s.Tgt, -1), Grow(s.Alive), Grow(s.SpawnCd), Grow(s.SpawnedSoFar),
            s.SHp, s.SAlive, s.SSpawnCd, s.SSpawnedSoFar, s.Sim, s.Tick);
        Assert.Equal(H(s), present2);                        // reserve slot excluded ⇒ identical
        // Now count the reserve slot (highWater = 3): it enters the hash ⇒ different.
        string present3 = BattleSim.Hash(
            3, pos2, Grow(s.Hp), Grow(s.Cd), Grow(s.Tgt, -1), Grow(s.Alive), Grow(s.SpawnCd), Grow(s.SpawnedSoFar),
            s.SHp, s.SAlive, s.SSpawnCd, s.SSpawnedSoFar, s.Sim, s.Tick);
        Assert.NotEqual(H(s), present3);
    }

    [Fact]
    public void TickChange_DifferentHash()
    {
        var s = Baseline();
        Assert.NotEqual(H(s), H(s with { Tick = s.Tick + 1 }));
    }

    [Fact]
    public void RngStateChange_DifferentHash()
    {
        var s = Baseline();
        var baseline = H(s);
        (var sim2, _) = Pcg32.Next(s.Sim);
        Assert.NotEqual(baseline, H(s with { Sim = sim2 }));
    }

    private static long[] Grow(long[] a) { var r = new long[a.Length + 1]; Array.Copy(a, r, a.Length); return r; }
    private static int[]  Grow(int[]  a, int fill = 0) { var r = new int[a.Length + 1]; Array.Copy(a, r, a.Length); r[^1] = fill; return r; }
    private static bool[] Grow(bool[] a) { var r = new bool[a.Length + 1]; Array.Copy(a, r, a.Length); return r; }
}
