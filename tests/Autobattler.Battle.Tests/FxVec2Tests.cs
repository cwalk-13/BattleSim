using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

public class FxVec2Tests
{
    [Fact]
    public void Fx_Arithmetic()
    {
        Assert.Equal(5.0, (new Fx(2) + new Fx(3)).V, 12);
        Assert.Equal(-1.0, (new Fx(2) - new Fx(3)).V, 12);
        Assert.Equal(6.0, (new Fx(2) * new Fx(3)).V, 12);
        Assert.Equal(2.0, (new Fx(6) / new Fx(3)).V, 12);
        Assert.True(new Fx(2) < new Fx(3));
        Assert.True(new Fx(3) > new Fx(2));
    }

    [Fact]
    public void Fx_MinMaxClampSqrt()
    {
        Assert.Equal(2.0, Fx.Min(new Fx(2), new Fx(3)).V, 12);
        Assert.Equal(3.0, Fx.Max(new Fx(2), new Fx(3)).V, 12);
        Assert.Equal(5.0, new Fx(10).Clamp(new Fx(0), new Fx(5)).V, 12);   // above hi
        Assert.Equal(0.0, new Fx(-10).Clamp(new Fx(0), new Fx(5)).V, 12);  // below lo
        Assert.Equal(3.0, Fx.Sqrt(new Fx(9)).V, 12);
    }

    [Fact]
    public void Fx_Bits_CanonicalizesSignedZero()
    {
        Assert.Equal(new Fx(0.0).Bits, new Fx(-0.0).Bits);
        // Prove the canonicalization is load-bearing: the raw double bits of -0.0 and +0.0 differ.
        Assert.NotEqual(BitConverter.DoubleToInt64Bits(0.0), BitConverter.DoubleToInt64Bits(-0.0));
    }

    [Fact]
    public void Vec2_Arithmetic_And_LenSq()
    {
        var a = new Vec2(new Fx(1), new Fx(2));
        var b = new Vec2(new Fx(3), new Fx(4));
        Assert.Equal(4.0, (a + b).X.V, 12);
        Assert.Equal(6.0, (a + b).Y.V, 12);
        Assert.Equal(-2.0, (a - b).X.V, 12);
        Assert.Equal(3.0, (a * new Fx(3)).X.V, 12);
        Assert.Equal(25.0, new Vec2(new Fx(3), new Fx(4)).LenSq.V, 12);    // 3-4-5 triangle
    }

    [Fact]
    public void Vec2_StepToward_MovesByDistance()
    {
        var from = new Vec2(new Fx(0), new Fx(0));
        var to   = new Vec2(new Fx(10), new Fx(0));
        var step = from.StepToward(to, new Fx(2));
        Assert.Equal(2.0, step.X.V, 9);
        Assert.Equal(0.0, step.Y.V, 9);
    }

    [Fact]
    public void Vec2_StepToward_ZeroDistance_IsGuarded()
    {
        var p = new Vec2(new Fx(5), new Fx(7));
        var step = p.StepToward(p, new Fx(1));    // target == self → no divide-by-zero, returns self
        Assert.Equal(5.0, step.X.V, 12);
        Assert.Equal(7.0, step.Y.V, 12);
        Assert.False(double.IsNaN(step.X.V));
        Assert.False(double.IsNaN(step.Y.V));
    }

    [Fact]
    public void Vec2_Clamp_KeepsInBounds()
    {
        var c = new Vec2(new Fx(-3), new Fx(99)).Clamp(new Fx(50), new Fx(50));
        Assert.Equal(0.0, c.X.V, 12);
        Assert.Equal(50.0, c.Y.V, 12);
    }
}
