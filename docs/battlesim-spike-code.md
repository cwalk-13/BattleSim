# BattleSim — spike skeleton code

**What this is:** the proven near-empty determinism harness from the de-risking spike, assembled as a clean,
compiling starting point for the new repo. It implements the §10 types (near-empty), the two-stream PRNG, the
`Fx`/`Vec2` math seam, the canonical state hash, a near-empty `Resolve`, and the four determinism gates.

**Provenance / caveats — read before trusting any line:**

- The `Fx`, `Vec2`, `Hash`, the near-empty types, and the `Resolve` loop are reconstructed from the spike code
  the agent pasted — faithful, but treat this as a clean skeleton to start from, not the exact throwaway bytes
  that passed the gates. If you want those exact files, pull them from the originating session's scratchpad.
- `Pcg32`'s method bodies were elided in the paste as "copy verbatim from the engine's
  `src/TabletopEngine.Core/Rng.cs`." Filled in here is the **canonical PCG XSH-RR 64/32** algorithm (which is
  what the spec pins). **The engine's `Rng.cs` is the source of truth** — copy that file into the new repo and
  verify this matches it. (Battle determinism only needs *a* fixed, specified generator; it does not require the
  battle stream to byte-match the meta's stream. Matching the engine's is for tidiness/reuse.)
- The hash here uses **explicit little-endian** (`BinaryPrimitives`) and **signed-zero canonicalization**, per
  the finalized spec (v1.1) — the spike used `BitConverter`. Use this version; it's the pinned layout.
- The near-empty `Resolve` keeps a tiny **sim-stream jitter** on movement. That's a *placeholder* so the four
  gates (esp. seed-sensitivity) are meaningful before combat exists. Per the spec, once real combat lands the
  sim stream feeds **damage variance/crit** and movement itself becomes deterministic (no jitter). Remove the
  jitter at that point.

Target framework: .NET 10. Namespace `Autobattler.Battle` throughout (adjust to taste).

---

## RNG — Pcg32 (canonical PCG XSH-RR 64/32) + two-stream + battleSeed

```csharp
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Autobattler.Battle;

// 16 bytes: State + Inc (Inc is the odd increment derived from a stream id).
public readonly record struct RngState(ulong State, ulong Inc);

// PCG XSH-RR 64/32. Verify against the engine's src/TabletopEngine.Core/Rng.cs (the source of truth).
// Pure functional form: (RngState) -> (RngState, uint). No System.Random anywhere.
public static class Pcg32
{
    private const ulong Multiplier = 6364136223846793005UL;

    public static RngState Seed(ulong initState, ulong initSeq)
    {
        var s = new RngState(0UL, (initSeq << 1) | 1UL);
        s = Advance(s);                             // discard first output, canonical srandom sequence
        s = s with { State = s.State + initState };
        s = Advance(s);
        return s;
    }

    public static (RngState State, uint Value) Next(RngState s)
    {
        ulong old = s.State;
        var next = new RngState(old * Multiplier + s.Inc, s.Inc);
        uint xorshifted = (uint)(((old >> 18) ^ old) >> 27);
        int rot = (int)(old >> 59);
        uint value = (xorshifted >> rot) | (xorshifted << ((-rot) & 31));
        return (next, value);
    }

    // Unbiased bounded draw via rejection (bound > 0).
    public static (RngState State, uint Value) NextBelow(RngState s, uint bound)
    {
        uint threshold = (uint)((0u - bound) % bound);   // (2^32 - bound) % bound
        while (true)
        {
            var (ns, r) = Next(s);
            s = ns;
            if (r >= threshold) return (s, r % bound);
        }
    }

    private static RngState Advance(RngState s) => s with { State = s.State * Multiplier + s.Inc };
}

public static class BattleSeed
{
    // battleSeed = U64(SHA256(runSeed ‖ round ‖ battleIndex)), all little-endian.
    // Applied by the ORCHESTRATOR; Resolve never knows "round".
    public static ulong Derive(ulong runSeed, int round, int battleIndex)
    {
        Span<byte> b = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(b, runSeed);
        BinaryPrimitives.WriteInt32LittleEndian(b[8..], round);
        BinaryPrimitives.WriteInt32LittleEndian(b[12..], battleIndex);
        Span<byte> h = stackalloc byte[32];
        SHA256.HashData(b, h);
        return BinaryPrimitives.ReadUInt64LittleEndian(h);
    }
}
```

## Math seam — Fx + Vec2 (v1 = double; v2 swaps internals only)

```csharp
namespace Autobattler.Battle;

// v1 backs Fx with double. A cross-machine v2 reimplements ONLY this type's internals
// (long raw at a fixed scale, integer ops, integer sqrt) and the hash byte layout.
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

    // Hash key: canonicalize signed zero (-0.0 and +0.0 share a value but differ in bits).
    // NaN/Inf must never reach here — the fuzz asserts no-NaN as an invariant.
    public long Bits => BitConverter.DoubleToInt64Bits(V == 0.0 ? 0.0 : V);
}

public readonly struct Vec2
{
    public readonly Fx X, Y;
    public Vec2(Fx x, Fx y) { X = x; Y = y; }

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, Fx k)   => new(a.X * k, a.Y * k);

    public Fx LenSq => X * X + Y * Y;                            // compare squared distances; no sqrt

    public Vec2 StepToward(Vec2 t, Fx dist)
    {
        var d = t - this;
        var l = Fx.Sqrt(d.LenSq);
        return l.V <= 1e-9 ? this : this + d * (dist / l);
    }

    public Vec2 Clamp(Fx w, Fx h) => new(X.Clamp(Fx.FromInt(0), w), Y.Clamp(Fx.FromInt(0), h));
}
```

## Near-empty types (spike scope)

```csharp
using System.Collections.Immutable;

namespace Autobattler.Battle;

// NOTE: near-empty. The spec's §10 grows these — per-unit UnitStats, StructureSpec, BattleOutcome enum,
// full BattleResult with fates. CosmeticDrawsPerTick below is a TEST KNOB (proves stream separation) and
// is dropped once ResolveTraced owns cosmetic draws.
public sealed record UnitSpec(int SlotIndex, int Team, Vec2 Pos);

public sealed record BattleParams(int TickHz, int MaxTicks, Fx ArenaW, Fx ArenaH, Fx Speed);

public sealed record BattleSetup(
    ulong Seed, string RulesetHash,
    ImmutableArray<UnitSpec> Units, BattleParams Params,
    int CosmeticDrawsPerTick = 0);                   // test knob only (stream-separation proof)

public sealed record BattleResult(int Outcome, int TicksElapsed, int Survivors, string FinalStateHash);
```

## Near-empty Resolve + canonical hash

```csharp
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Autobattler.Battle;

public static class BattleSim
{
    public static BattleResult Resolve(BattleSetup setup)
    {
        int n = setup.Units.Length;
        var pos  = new Vec2[n];
        var team = new int[n];
        for (int i = 0; i < n; i++) { pos[i] = setup.Units[i].Pos; team[i] = setup.Units[i].Team; }

        var sim      = Pcg32.Seed(setup.Seed, 1);    // gameplay stream
        var cosmetic = Pcg32.Seed(setup.Seed, 2);    // view-only; must NOT affect the hash

        var p = setup.Params;
        for (int tick = 0; tick < p.MaxTicks; tick++)
        {
            var next = new Vec2[n];
            for (int i = 0; i < n; i++)
            {
                int tgt = NearestEnemy(i, pos, team);                       // O(n^2); grid above ~100 later
                Vec2 step = tgt < 0 ? pos[i] : pos[i].StepToward(pos[tgt], p.Speed);

                // PLACEHOLDER sim-stream consumer so seed-sensitivity is meaningful pre-combat.
                // Replaced by combat damage-variance later; movement then carries no RNG (spec).
                (sim, uint j) = Jitter(sim);
                step += new Vec2(Fx.FromInt((int)j % 3 - 1) * new Fx(0.001), Fx.FromInt(0));

                step += Separation(i, pos, team);                            // capped nudge, deterministic
                next[i] = step.Clamp(p.ArenaW, p.ArenaH);
            }
            pos = next;

            // cosmetic draws: prove they never touch the hash
            for (int c = 0; c < setup.CosmeticDrawsPerTick; c++) { (cosmetic, _) = Pcg32.Next(cosmetic); }
        }

        int survivors = n;                                                   // near-empty: no deaths yet
        int outcome = Placeholder(pos, team);                                // compare summed x
        return new BattleResult(outcome, p.MaxTicks, survivors, Hash(pos, team, sim, p.MaxTicks));
    }

    private static (RngState, uint) Jitter(RngState s) => Pcg32.NextBelow(s, 3);

    private static int NearestEnemy(int i, Vec2[] pos, int[] team)
    {
        int best = -1; double bestD = double.MaxValue;
        for (int k = 0; k < pos.Length; k++)                                 // ascending SlotIndex order
        {
            if (team[k] == team[i]) continue;
            double d = (pos[k] - pos[i]).LenSq.V;
            if (d < bestD) { bestD = d; best = k; }                          // tiebreak: lower index wins
        }
        return best;
    }

    private static Vec2 Separation(int i, Vec2[] pos, int[] team)
    {
        var push = new Vec2(new Fx(0), new Fx(0));
        var cap  = new Fx(0.05);
        for (int k = 0; k < pos.Length; k++)
        {
            if (k == i || team[k] != team[i]) continue;
            var d = pos[i] - pos[k];
            if (d.LenSq.V < 1.0 && d.LenSq.V > 1e-9)
                push += d.StepToward(new Vec2(new Fx(0), new Fx(0)), cap) * new Fx(-1);
        }
        return push;
    }

    private static int Placeholder(Vec2[] pos, int[] team)
    {
        double a = 0, b = 0;
        for (int i = 0; i < pos.Length; i++) { if (team[i] == 0) a += pos[i].X.V; else b += pos[i].X.V; }
        return a >= b ? 0 : 1;
    }

    // Canonical state hash: fixed field order, LITTLE-ENDIAN, no map iteration.
    private static string Hash(Vec2[] pos, int[] team, RngState sim, int ticks)
    {
        var buf = new byte[pos.Length * (8 + 8 + 4) + 8 + 8 + 4];
        int o = 0;
        void W8(long v) { BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(o), v); o += 8; }
        void W4(int v)  { BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o), v); o += 4; }

        for (int i = 0; i < pos.Length; i++) { W8(pos[i].X.Bits); W8(pos[i].Y.Bits); W4(team[i]); }
        W8((long)sim.State); W8((long)sim.Inc); W4(ticks);
        return Convert.ToHexStringLower(SHA256.HashData(buf));
    }
}
```

## The four determinism gates (the spike's proofs — keep as permanent tests)

```csharp
using System.Collections.Immutable;
using Autobattler.Battle;

static BattleSetup MakeSetup(ulong seed, int cosmetic = 0)
{
    var rng = new Random((int)seed);
    var units = Enumerable.Range(0, 100).Select(i => new UnitSpec(
        i, i % 2, new Vec2(new Fx(rng.NextDouble() * 50), new Fx(rng.NextDouble() * 50)))).ToImmutableArray();
    var p = new BattleParams(TickHz: 20, MaxTicks: 300, ArenaW: new Fx(50), ArenaH: new Fx(50), Speed: new Fx(0.2));
    return new BattleSetup(seed, "ruleset-v0", units, p, cosmetic);
}

// PROOF 1 — same setup, 2000 runs, in-process => one hash
var s = MakeSetup(7);
var h1 = BattleSim.Resolve(s).FinalStateHash;
for (int i = 0; i < 2000; i++)
    if (BattleSim.Resolve(s).FinalStateHash != h1) throw new Exception("PROOF 1 FAILED: unstable");

// PROOF 2 — fuzz 500 random setups x2 => each pair identical AND set highly distinct
var hashes = new HashSet<string>();
for (int i = 0; i < 500; i++)
{
    var fs = MakeSetup((ulong)(1000 + i));
    var a = BattleSim.Resolve(fs).FinalStateHash;
    var b = BattleSim.Resolve(fs).FinalStateHash;
    if (a != b) throw new Exception($"PROOF 2 FAILED: setup {i} unstable");
    hashes.Add(a);
}
if (hashes.Count < 450) throw new Exception("PROOF 2 FAILED: not input-sensitive");

// PROOF 3 — cosmetic-stream separation: 0 vs many cosmetic draws => same hash
if (BattleSim.Resolve(MakeSetup(7, 0)).FinalStateHash != BattleSim.Resolve(MakeSetup(7, 37)).FinalStateHash)
    throw new Exception("PROOF 3 FAILED: cosmetic stream leaked into sim");

// PROOF 4 — seed sensitivity: different seeds => different hash (relies on the placeholder jitter until combat)
if (BattleSim.Resolve(MakeSetup(1)).FinalStateHash == BattleSim.Resolve(MakeSetup(2)).FinalStateHash)
    throw new Exception("PROOF 4 FAILED: seed-insensitive");

Console.WriteLine("All 4 determinism gates green.");
```

> **A fifth gate the spec (v1.1) adds:** fresh-*process* reproducibility — run the same setup in two separate
> process invocations and compare the hash (in-process ×2000 can mask JIT/static-init ordering). Add it as a
> tiny script that launches the resolver twice and diffs the printed hash.

---

*Reconstructed from the spike snippets + the finalized spec (v1.1). `Pcg32` = canonical PCG XSH-RR 64/32;
verify against the engine's `Rng.cs`. Hash is little-endian + signed-zero-canonical per the spec. The movement
jitter is a placeholder sim-RNG consumer, removed when real combat adds damage variance.*
