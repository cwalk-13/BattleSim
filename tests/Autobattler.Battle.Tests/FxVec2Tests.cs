using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Unit tests for the fixed-point (v2) <see cref="Fx"/> / <see cref="Vec2"/> math seam. <c>Fx</c> is a
/// <c>long</c> raw at <c>Scale = 2^16</c>: exact results (integers, scale-friendly ratios) are asserted
/// exactly on <c>.Raw</c>; irrational results (Sqrt, normalized steps) within the ~1.5e-5 fixed-point
/// resolution. <c>Isqrt</c> is checked by its defining floor property (no float reference) plus the Int128
/// path. (Tests reach the internal <c>FromRaw</c>/<c>Isqrt</c> via InternalsVisibleTo.)
/// </summary>
public class FxVec2Tests
{
    [Fact]
    public void Fx_RawScale_RepresentsValue()
    {
        Assert.Equal(1L << 16, Fx.Scale);
        Assert.Equal(65536L, Fx.FromInt(1).Raw);
        Assert.Equal(0L, Fx.Zero.Raw);
        Assert.Equal(-65536L, Fx.FromInt(-1).Raw);
        Assert.Equal(98304L, Fx.FromDouble(1.5).Raw);          // 1.5 * 65536
    }

    [Fact]
    public void Fx_Arithmetic_ExactAtScale()
    {
        Assert.Equal(5.0, (Fx.FromInt(2) + Fx.FromInt(3)).V, 12);
        Assert.Equal(-1.0, (Fx.FromInt(2) - Fx.FromInt(3)).V, 12);
        Assert.Equal(6.0, (Fx.FromInt(2) * Fx.FromInt(3)).V, 12);   // exact
        Assert.Equal(2.0, (Fx.FromInt(6) / Fx.FromInt(3)).V, 12);   // exact
        Assert.True(Fx.FromInt(2) < Fx.FromInt(3));
        Assert.True(Fx.FromInt(3) > Fx.FromInt(2));
        Assert.True(Fx.FromInt(3) >= Fx.FromInt(3));
        Assert.True(Fx.FromInt(3) <= Fx.FromInt(3));
    }

    [Fact]
    public void Fx_MulDiv_TruncateTowardZero()
    {
        // 0.5 * (3/65536) = 1.5/65536 → truncates toward zero to raw 1; the negative to raw -1 (not -2).
        Assert.Equal(1L, (Fx.FromDouble(0.5) * Fx.FromRaw(3)).Raw);
        Assert.Equal(-1L, (Fx.FromRaw(-3) * Fx.FromDouble(0.5)).Raw);
    }

    [Fact]
    public void Fx_MinMaxClamp()
    {
        Assert.Equal(2.0, Fx.Min(Fx.FromInt(2), Fx.FromInt(3)).V, 12);
        Assert.Equal(3.0, Fx.Max(Fx.FromInt(2), Fx.FromInt(3)).V, 12);
        Assert.Equal(5.0, Fx.FromInt(10).Clamp(Fx.FromInt(0), Fx.FromInt(5)).V, 12);   // above hi
        Assert.Equal(0.0, Fx.FromInt(-10).Clamp(Fx.FromInt(0), Fx.FromInt(5)).V, 12);  // below lo
    }

    [Fact]
    public void Fx_Sqrt_PerfectSquaresExact_OthersWithinResolution()
    {
        Assert.Equal(0.0, Fx.Sqrt(Fx.Zero).V, 12);
        Assert.Equal(3.0, Fx.Sqrt(Fx.FromInt(9)).V, 12);
        Assert.Equal(5.0, Fx.Sqrt(Fx.FromInt(25)).V, 12);
        Assert.Equal(Math.Sqrt(2.0), Fx.Sqrt(Fx.FromInt(2)).V, 4);      // ~1.41421 within resolution
        Assert.Equal(Fx.Zero.Raw, Fx.Sqrt(Fx.FromRaw(-5)).Raw);        // non-positive ⇒ 0 (never a real LenSq)
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(8, 2)]
    [InlineData(9, 3)]
    [InlineData(15, 3)]
    [InlineData(16, 4)]
    [InlineData(1_000_000, 1000)]
    public void Isqrt_KnownValues(long n, long expected) => Assert.Equal(expected, Fx.Isqrt(n));

    [Fact]
    public void Isqrt_SatisfiesFloorProperty_IncludingInt128Path()
    {
        for (long n = 0; n < 300_000; n += 13)
        {
            long r = Fx.Isqrt(n);
            Assert.True(r * r <= n, $"{r}^2 > {n}");
            Assert.True((r + 1) * (r + 1) > n, $"({r}+1)^2 <= {n}");
        }
        // Large Int128 inputs whose root still fits in long (the sim's sqrt intermediate tops out ~8.6e15,
        // far below this; isqrt returns a long, so inputs whose root exceeds long.MaxValue are out of domain).
        foreach (Int128 n in new Int128[] { (Int128)1 << 100, ((Int128)1 << 100) + 1, 123_456_789_012_345L })
        {
            long r = Fx.Isqrt(n);
            Assert.True((Int128)r * r <= n);
            Assert.True((Int128)(r + 1) * (r + 1) > n);
        }
    }

    [Fact]
    public void Fx_Bits_IsRaw_NoSignedZero()
    {
        Assert.Equal(Fx.FromInt(7).Raw, Fx.FromInt(7).Bits);               // Bits is the raw long
        Assert.Equal(0L, Fx.Zero.Bits);
        Assert.Equal(Fx.FromDouble(0.0).Bits, Fx.FromDouble(-0.0).Bits);   // fixed point: no signed zero
    }

    [Fact]
    public void Vec2_Arithmetic_And_LenSq()
    {
        var a = new Vec2(Fx.FromInt(1), Fx.FromInt(2));
        var b = new Vec2(Fx.FromInt(3), Fx.FromInt(4));
        Assert.Equal(4.0, (a + b).X.V, 12);
        Assert.Equal(6.0, (a + b).Y.V, 12);
        Assert.Equal(-2.0, (a - b).X.V, 12);
        Assert.Equal(3.0, (a * Fx.FromInt(3)).X.V, 12);
        Assert.Equal(25.0, new Vec2(Fx.FromInt(3), Fx.FromInt(4)).LenSq.V, 12);    // exact 3-4-5
    }

    [Fact]
    public void Vec2_StepToward_MovesApproxByDistance()
    {
        var from = new Vec2(Fx.Zero, Fx.Zero);
        var to   = new Vec2(Fx.FromInt(10), Fx.Zero);
        var step = from.StepToward(to, Fx.FromInt(2));
        Assert.Equal(2.0, step.X.V, 3);        // fixed point: within resolution of 2.0
        Assert.Equal(0.0, step.Y.V, 12);
    }

    [Fact]
    public void Vec2_StepToward_ZeroDistance_IsGuarded()
    {
        var p = new Vec2(Fx.FromInt(5), Fx.FromInt(7));
        var step = p.StepToward(p, Fx.FromInt(1));    // target == self → no divide, returns self
        Assert.Equal(5.0, step.X.V, 12);
        Assert.Equal(7.0, step.Y.V, 12);
    }

    [Fact]
    public void Vec2_Clamp_KeepsInBounds()
    {
        var c = new Vec2(Fx.FromInt(-3), Fx.FromInt(99)).Clamp(Fx.FromInt(50), Fx.FromInt(50));
        Assert.Equal(0.0, c.X.V, 12);
        Assert.Equal(50.0, c.Y.V, 12);
    }
}
