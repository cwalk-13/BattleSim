// Minimal, self-contained repro for a .NET 10 (ARM64) optimized-codegen defect.
//
// Building a record in a tight loop and passing an inline `i % 2` as one of its constructor
// arguments: once the enclosing method tiers up to optimized (tier-1) codegen — onset around
// loop iteration 120 — the store for that argument is clobbered, and the field ends up -1
// (all-bits-set) on the lanes where `i % 2` should be 1.
//
// 100% safe managed code. Single-threaded. Default GC. No test framework, no reflection, no unsafe.
// Expected : every element's Team == i % 2  (i.e. 0,1,0,1,...).
// Observed : after warm-up, odd lanes read -1 instead of 1.
//
// Run:  dotnet run -c Release
//
// Observed on (macOS, Arm64):
//   .NET 10.0.15  -> bad builds ~199880/200000, first bad at iteration ~120
//   .NET 10.0.16  -> identical
// Does NOT reproduce under Debug / DOTNET_TieredCompilation=0 / <Optimize>false</Optimize> (the defect
// is in the optimizing JIT), and is MASKED by Parallel.For (the parallel lambda body takes a different
// codegen path — a data race would show the opposite, so this rules a race out).

using System.Runtime.InteropServices;

const int Builds = 200_000;
const int Lanes = 40;

Console.WriteLine($"Runtime: {RuntimeInformation.FrameworkDescription}  arch={RuntimeInformation.ProcessArchitecture}");
Console.WriteLine($"Building {Builds:N0} arrays of {Lanes} records; each Team argument is the inline expression `i % 2`.\n");

static long Raw(int i) => (long)i << 16;

int badBuilds = 0, firstBadIteration = -1;
string firstBadPattern = "";

for (int it = 0; it < Builds; it++)
{
    var arr = new UnitSpec[Lanes];
    for (int i = 0; i < Lanes; i++)
        arr[i] = new UnitSpec(i, i % 2, new Vec2(new Fx(Raw(i)), new Fx(Raw(i))), "melee", 1);

    for (int i = 0; i < Lanes; i++)
    {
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
}

Console.WriteLine($"bad builds        = {badBuilds:N0} / {Builds:N0}");
Console.WriteLine($"first bad at iter = {firstBadIteration}");
if (firstBadPattern.Length > 0)
    Console.WriteLine($"first bad Team[]  = {firstBadPattern}");

Console.WriteLine();
Console.WriteLine(badBuilds == 0
    ? "PASS: no corruption observed (expected on a fixed runtime, under Debug, or with TieredCompilation=0)."
    : "FAIL: inline `i % 2` constructor argument was miscompiled (defect reproduced).");

return badBuilds == 0 ? 0 : 1;

// Minimal stand-ins for the shapes from the originating project (BattleSim): a readonly-struct
// fixed-point scalar, a readonly-struct 2-vector, and a sealed record with an int field fed by `i % 2`.
readonly struct Fx { public readonly long Raw; public Fx(long raw) => Raw = raw; }
readonly struct Vec2 { public readonly Fx X, Y; public Vec2(Fx x, Fx y) { X = x; Y = y; } }
sealed record UnitSpec(int SlotIndex, int Team, Vec2 Pos, string Archetype, int Level);
