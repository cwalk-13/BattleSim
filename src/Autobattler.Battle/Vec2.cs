namespace Autobattler.Battle;

/// <summary>2-D vector over the <see cref="Fx"/> math seam. Compares squared lengths (no sqrt) where possible.</summary>
public readonly struct Vec2
{
    public readonly Fx X, Y;
    public Vec2(Fx x, Fx y) { X = x; Y = y; }

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, Fx k)   => new(a.X * k, a.Y * k);

    public Fx LenSq => X * X + Y * Y;                            // compare squared distances; no sqrt

    /// <summary>Step from this point toward <paramref name="t"/> by <paramref name="dist"/>; guarded against a zero-distance divide.</summary>
    public Vec2 StepToward(Vec2 t, Fx dist)
    {
        var d = t - this;
        var l = Fx.Sqrt(d.LenSq);
        return l.V <= 1e-9 ? this : this + d * (dist / l);
    }

    public Vec2 Clamp(Fx w, Fx h) => new(X.Clamp(Fx.FromInt(0), w), Y.Clamp(Fx.FromInt(0), h));
}
