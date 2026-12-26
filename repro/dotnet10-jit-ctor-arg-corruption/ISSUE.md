# [JIT/ARM64] Inline `i % 2` passed as a constructor argument is clobbered to `-1` under optimized codegen

## Description

On .NET 10 / ARM64, constructing a record in a tight loop and passing an **inline arithmetic expression
(`i % 2`)** directly as one of its constructor arguments produces a wrong value once the enclosing method
tiers up to optimized (tier-1) codegen. The field receives `-1` (all-bits-set) on the iterations where
`i % 2` should be `1`.

The code is 100% safe managed C#, single-threaded, default GC — no `unsafe`, reflection, `Span`/`stackalloc`,
or threading. It reproduces ~100% of the time after warm-up.

## Reproduction

A complete, self-contained console program (`dotnet run -c Release`):

```csharp
using System.Runtime.InteropServices;

const int Builds = 200_000;
const int Lanes  = 40;

Console.WriteLine($"Runtime: {RuntimeInformation.FrameworkDescription}  arch={RuntimeInformation.ProcessArchitecture}");

static long Raw(int i) => (long)i << 16;

int badBuilds = 0, firstBadIteration = -1;
string firstBadPattern = "";

for (int it = 0; it < Builds; it++)
{
    var arr = new UnitSpec[Lanes];
    for (int i = 0; i < Lanes; i++)
        arr[i] = new UnitSpec(i, i % 2, new Vec2(new Fx(Raw(i)), new Fx(Raw(i))), "melee", 1);

    for (int i = 0; i < Lanes; i++)
        if (arr[i].Team != i % 2)
        {
            badBuilds++;
            if (firstBadIteration < 0)
            {
                firstBadIteration = it;
                firstBadPattern = string.Join(",", arr.Select(u => u.Team));
            }
            break;
        }
}

Console.WriteLine($"bad builds        = {badBuilds} / {Builds}");
Console.WriteLine($"first bad at iter = {firstBadIteration}");
if (firstBadPattern.Length > 0) Console.WriteLine($"first bad Team[]  = {firstBadPattern}");

readonly struct Fx   { public readonly long Raw; public Fx(long raw) => Raw = raw; }
readonly struct Vec2 { public readonly Fx X, Y; public Vec2(Fx x, Fx y) { X = x; Y = y; } }
sealed record UnitSpec(int SlotIndex, int Team, Vec2 Pos, string Archetype, int Level);
```

`.csproj` is a default `net10.0` console app with `<Optimize>true</Optimize>`.

## Expected behavior

Every element's `Team` equals `i % 2`, i.e. `0,1,0,1,…`. `bad builds = 0`.

## Actual behavior

```
bad builds        = 199880 / 200000
first bad at iter = 120
first bad Team[]  = 0,1,0,1,...,0,1,0,-1
```

The odd lanes (`i % 2 == 1`) intermittently read `-1`. The onset at iteration ~120 coincides with tier-1
recompilation of the loop method.

## Narrowing

- **Optimizer-only.** Does **not** reproduce under `Debug`, `<Optimize>false</Optimize>`, or
  `DOTNET_TieredCompilation=0`. Disappears with `[MethodImpl(MethodImplOptions.NoOptimization)]` on the
  method, and when the argument is hoisted into a local (`int team = i % 2;` then pass `team`).
- **Not a data race.** Single-threaded. Wrapping the outer loop in `Parallel.For` *masks* it (`0 / 200000`) —
  the opposite of a race signature — because the parallel lambda body is compiled down a different path.
- **Shape-sensitive.** Reproduces with the record constructed into both a plain array and an
  `ImmutableArray<T>.Builder`, and with a 3-field record even when the `Vec2` argument is a constant; the
  corrupted argument is specifically the inline `i % 2`. Extracting the construction into a small standalone
  method can make it clean, which is consistent with a register-allocation/codegen shape sensitivity.

## Configuration

- Runtime: **.NET 10.0.15** and **.NET 10.0.16** (both reproduce identically)
- SDK: 10.0.404
- Arch: **arm64**
- OS: macOS 15.7.4 (Darwin 24.6.0)

Not yet tested on x64, on Linux/Windows, or on .NET 9 and earlier — so whether this is a regression is
unknown.

## Impact

Silent data corruption from ordinary, safe, idiomatic C# (an inline expression as a constructor argument in a
hot loop). It surfaced as nondeterministic output in a library whose correctness depends on byte-identical
results; the workaround (hoist the argument into a local) is cheap but the failure is invisible until it bites.
