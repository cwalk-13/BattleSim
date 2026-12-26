namespace Autobattler.Battle;

/// <summary>
/// Fixed-point math seam (v2). Backed by a <see cref="long"/> <see cref="Raw"/> value at <see cref="Scale"/>
/// = 2^16; the represented number is <c>Raw / 65536</c>. All simulation arithmetic is therefore integer
/// math, which — unlike the v1 <c>double</c> backing — cannot be perturbed by a GC safepoint, FMA
/// contraction, or ARM-vs-x64 codegen. The <c>FinalStateHash</c> is thus byte-identical for any
/// value-identical setup, in-process under GC and parallelism alike (the whole class of FP divergence the
/// Slice-2 build-log flagged is closed). Doubles appear ONLY at the authoring boundary
/// (<see cref="FromDouble"/>), never inside <c>Resolve</c>.
///
/// <para><b>Scale.</b> 2^16 gives a resolution of 1/65536 ≈ 1.5e-5 — far finer than the smallest authored
/// quantity (the 1e-3 movement jitter) — while keeping multiply/divide a single integer op. Rounding is
/// <b>truncate toward zero</b>, applied consistently (<see cref="op_Multiply"/> / <see cref="op_Division"/>
/// via C# <see cref="Int128"/> division).</para>
///
/// <para><b>Overflow analysis (scale 2^16).</b> Multiply and divide form their product in <see cref="Int128"/>,
/// so the product of any two <c>long</c> raws (|product| &lt; 2^126) never overflows the intermediate; only
/// the final <c>long</c> result must be in range. The tightest spot is <see cref="Sqrt"/>'s intermediate
/// <c>Raw*Scale</c> (also <see cref="Int128"/>). Working in raws: a coordinate <c>c</c> has raw
/// <c>c·2^16</c>; <c>LenSq</c> ≈ <c>2·c²·2^16</c>; the sqrt intermediate ≈ <c>2·c²·2^32</c>. Keeping that
/// under <c>long.MaxValue</c> (~9.2e18) needs <c>c ≲ 32000</c> — comfortably above every arena in use (≤1000).
/// Beyond that the <c>LenSq</c> long itself would saturate first; callers with larger arenas want a coarser
/// scale or a wider state type. HP/damage are a separate <c>long</c> path and never flow through <c>Fx</c>.</para>
/// </summary>
public readonly struct Fx
{
    /// <summary>Fixed-point scale: the represented value is <see cref="Raw"/> / <c>Scale</c>.</summary>
    public const long Scale = 1L << 16;          // 65536

    /// <summary>The raw fixed-point integer. Represented value = <c>Raw / Scale</c>.</summary>
    public readonly long Raw;

    private Fx(long raw) => Raw = raw;

    /// <summary>Internal raw construction (the only way to mint an <see cref="Fx"/> from an exact integer raw).</summary>
    internal static Fx FromRaw(long raw) => new(raw);

    /// <summary>Exact integer → fixed point (<c>i · Scale</c>). No rounding.</summary>
    public static Fx FromInt(int i) => new((long)i << 16);

    /// <summary>
    /// Authoring-boundary conversion from a <see cref="double"/> (round to nearest, ties away from zero).
    /// NEVER call it inside the tick loop — hoist authored constants out so no double arithmetic runs during
    /// <c>Resolve</c>. It is byte-reproducible for values whose <c>v·Scale</c> is not near a rounding
    /// half-boundary (every exact authored constant — 1.5, 50, 0.001, …); for values derived from data
    /// (an RNG draw, a computed fraction) prefer <see cref="FromFraction"/>, whose pure integer math cannot
    /// be perturbed by a GC safepoint and so keeps independently-built setups byte-identical.
    /// </summary>
    public static Fx FromDouble(double v) => new((long)System.Math.Round(v * Scale, System.MidpointRounding.AwayFromZero));

    /// <summary>
    /// Authoring-boundary EXACT integer-ratio conversion: the value <c>numerator / denominator</c>, as a
    /// fixed-point raw (truncated toward zero). Pure integer math (product formed in <see cref="Int128"/>),
    /// so — unlike <see cref="FromDouble"/> on a non-exact value — it is byte-reproducible under any GC
    /// pressure. Use it when an authored value comes from integer data (e.g. an RNG draw scaled to an arena)
    /// so independently-built setups stay byte-identical. <paramref name="denominator"/> must be non-zero.
    /// </summary>
    public static Fx FromFraction(long numerator, long denominator) =>
        new((long)((Int128)numerator * Scale / denominator));

    /// <summary>The fixed-point zero (raw 0).</summary>
    public static readonly Fx Zero = new(0);

    /// <summary>Convenience double VIEW (<c>Raw / Scale</c>) for authoring and test assertions — derived, not
    /// the backing store, and never used inside <c>Resolve</c>.</summary>
    public double V => (double)Raw / Scale;

    public static Fx operator +(Fx a, Fx b) => new(a.Raw + b.Raw);
    public static Fx operator -(Fx a, Fx b) => new(a.Raw - b.Raw);

    /// <summary>Fixed-point multiply: <c>(a·b)/Scale</c>. The product is formed in <see cref="Int128"/> so it
    /// never overflows the intermediate; division truncates toward zero (same convention as divide).</summary>
    public static Fx operator *(Fx a, Fx b) => new((long)((Int128)a.Raw * b.Raw / Scale));

    /// <summary>Fixed-point divide: <c>(a·Scale)/b</c>. Numerator formed in <see cref="Int128"/>; truncates
    /// toward zero. Division by zero throws (callers guard denominators that can be zero).</summary>
    public static Fx operator /(Fx a, Fx b) => new((long)((Int128)a.Raw * Scale / b.Raw));

    public static bool operator <(Fx a, Fx b)  => a.Raw <  b.Raw;
    public static bool operator >(Fx a, Fx b)  => a.Raw >  b.Raw;
    public static bool operator <=(Fx a, Fx b) => a.Raw <= b.Raw;
    public static bool operator >=(Fx a, Fx b) => a.Raw >= b.Raw;

    public static Fx Min(Fx a, Fx b) => a.Raw <= b.Raw ? a : b;
    public static Fx Max(Fx a, Fx b) => a.Raw >= b.Raw ? a : b;
    public Fx Clamp(Fx lo, Fx hi) => Max(lo, Min(this, hi));

    /// <summary>
    /// Deterministic fixed-point square root: <c>Sqrt(a).Raw = isqrt(a.Raw · Scale)</c>, so the represented
    /// result is √a. The intermediate <c>a.Raw · Scale</c> overflows <c>long</c> for large lengths, so it is
    /// formed in <see cref="Int128"/>. A non-positive input (never a real squared length) ⇒ 0.
    /// </summary>
    public static Fx Sqrt(Fx a) => a.Raw <= 0 ? Zero : new(Isqrt((Int128)a.Raw * Scale));

    /// <summary><c>floor(√n)</c> for <c>n ≥ 0</c>, computed bit-by-bit over <see cref="Int128"/> — exact, no
    /// float. (Reference-checked against <c>(long)Math.Sqrt</c> in the unit tests; never used in the sim.)</summary>
    internal static long Isqrt(Int128 n)
    {
        if (n <= 0) return 0;
        Int128 res = 0;
        Int128 bit = (Int128)1 << 126;               // highest power of four ≤ 2^126
        while (bit > n) bit >>= 2;
        while (bit != 0)
        {
            if (n >= res + bit) { n -= res + bit; res = (res >> 1) + bit; }
            else                  res >>= 1;
            bit >>= 2;
        }
        return (long)res;
    }

    /// <summary>Hash key: the raw fixed-point value itself. Fixed point has no signed zero and no NaN, so the
    /// v1 <c>DoubleToInt64Bits</c> signed-zero canonicalization is gone. The hash byte-layout *shape* is
    /// unchanged (still 8 little-endian bytes per coordinate); only the *values* differ, so position-dependent
    /// goldens re-pin once.</summary>
    public long Bits => Raw;
}
