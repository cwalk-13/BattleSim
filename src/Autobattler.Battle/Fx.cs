namespace Autobattler.Battle;

/// <summary>
/// Math seam. v1 backs <see cref="Fx"/> with <see cref="double"/>. A cross-machine v2 reimplements
/// ONLY this type's internals (a <c>long</c> raw at a fixed scale, integer ops, integer sqrt) and the
/// hash byte layout; <c>Resolve</c> / movement / targeting / combat stay untouched. Keep that seam intact.
/// </summary>
public readonly struct Fx
{
    public readonly double V;
    public Fx(double v) => V = v;
    public static Fx FromInt(int i) => new(i);

    public static Fx operator +(Fx a, Fx b) => new(a.V + b.V);
    public static Fx operator -(Fx a, Fx b) => new(a.V - b.V);
    public static Fx operator *(Fx a, Fx b) => new(a.V * b.V);
    public static Fx operator /(Fx a, Fx b) => new(a.V / b.V);
    public static bool operator <(Fx a, Fx b) => a.V < b.V;
    public static bool operator >(Fx a, Fx b) => a.V > b.V;

    public static Fx Min(Fx a, Fx b) => a.V <= b.V ? a : b;
    public static Fx Max(Fx a, Fx b) => a.V >= b.V ? a : b;
    public Fx Clamp(Fx lo, Fx hi) => Max(lo, Min(this, hi));
    public static Fx Sqrt(Fx a) => new(Math.Sqrt(a.V));          // v2: integer sqrt

    /// <summary>
    /// Hash key. Canonicalizes signed zero (<c>-0.0</c> and <c>+0.0</c> share a value but differ in
    /// bits). NaN/Inf must never reach here — the fuzz asserts no-NaN as a state invariant.
    /// </summary>
    public long Bits => BitConverter.DoubleToInt64Bits(V == 0.0 ? 0.0 : V);
}
