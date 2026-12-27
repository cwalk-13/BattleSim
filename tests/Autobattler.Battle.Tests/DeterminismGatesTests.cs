using System.Diagnostics;
using Autobattler.Battle;
using Autobattler.Battle.Cli;

namespace Autobattler.Battle.Tests;

/// <summary>
/// The determinism gates — PERMANENT regression tests (spec §12, build plan). Run on every change;
/// never rewritten per slice. Slice 0 wires all five on the near-empty sim. When a later slice
/// legitimately changes results, equality/distinctness still hold; only pinned golden values (if any)
/// are re-pinned deliberately via PR.
/// </summary>
public class DeterminismGatesTests
{
    // Gate 1 — same setup, >= 2000 in-process runs => exactly one hash.
    [Fact]
    public void Gate1_SameSetup_OneHash_InProcess()
    {
        var setup = Scenarios.MakeSetup(7);
        var h0 = BattleSim.Resolve(setup).FinalStateHash;
        for (int i = 0; i < 2000; i++)
            Assert.Equal(h0, BattleSim.Resolve(setup).FinalStateHash);
    }

    // Gate 2 — fresh-PROCESS reproducibility: the same setup resolved in two separate process
    // invocations yields the same hash (in-process x2000 can mask JIT / static-init ordering).
    [Fact]
    public void Gate2_FreshProcess_Reproducible()
    {
        var h1 = RunCliHash(seed: 7);
        var h2 = RunCliHash(seed: 7);
        Assert.Matches("^[0-9a-f]{64}$", h1);     // sanity: really a sha256 hex digest
        Assert.Equal(h1, h2);
    }

    // Gate 3 — fuzz >= 500 setups x2 => each pair identical AND the hash set is highly distinct.
    [Fact]
    public void Gate3_Fuzz_ReproducibleAndDistinct()
    {
        var hashes = new HashSet<string>();
        for (int i = 0; i < 500; i++)
        {
            var fs = Scenarios.MakeSetup((ulong)(1000 + i));
            var a = BattleSim.Resolve(fs).FinalStateHash;
            var b = BattleSim.Resolve(fs).FinalStateHash;
            Assert.Equal(a, b);                    // reproducible
            hashes.Add(a);
        }
        Assert.True(hashes.Count >= 450, $"expected highly-distinct hashes, got {hashes.Count}/500");
    }

    // Gate 4 — cosmetic-stream separation: varying cosmetic draws never changes the sim hash. Two
    // independently-built setups differing only in CosmeticDrawsPerTick must hash identically. (In Slice 2
    // this flaked and was WRONGLY blamed on GC/FP double drift; the true, single cause was the MakeSetup
    // builder corrupting `Team` via a miscompiled inline `i % 2` ctor argument — see docs/build-log.md
    // "Fx v2". With that hoisted and Fx now integer, the direct two-build form is stable — see Gate 6.)
    [Fact]
    public void Gate4_CosmeticStreamSeparation()
    {
        var none = BattleSim.Resolve(Scenarios.MakeSetup(7, cosmetic: 0)).FinalStateHash;
        var many = BattleSim.Resolve(Scenarios.MakeSetup(7, cosmetic: 37)).FinalStateHash;
        Assert.Equal(none, many);
    }

    // Gate 5 — seed sensitivity: different seeds => different hash.
    // (Near-empty sim: carried by placement + the placeholder movement jitter until combat lands.)
    [Fact]
    public void Gate5_SeedSensitivity()
    {
        var h1 = BattleSim.Resolve(Scenarios.MakeSetup(1)).FinalStateHash;
        var h2 = BattleSim.Resolve(Scenarios.MakeSetup(2)).FinalStateHash;
        Assert.NotEqual(h1, h2);
    }

    // Gate 6 — independent-build reproducibility, SINGLE-THREADED past warm-up. THE gate guarding the real
    // Slice-2 bug (NOT GC/FP — that was a misdiagnosis; see docs/build-log.md "Fx v2"): a .NET 10 ARM64
    // optimized-codegen defect that clobbered an inline `i % 2` ctor argument in Scenarios.MakeSetup, storing
    // Team = -1 after the builder method tiers up (onset ~iteration 120) and making two value-identical
    // setups hash differently. It builds N value-identical setups INDEPENDENTLY (fresh allocations each),
    // resolves each, and asserts a single hash.
    //
    // ⚠ MUST STAY SINGLE-THREADED, with N well past ~120. A single thread running enough iterations is the
    // ONLY configuration that reaches the miscompiled tier-1 codegen; wrapping this in Parallel.For MASKS the
    // defect (observed 0/200000 under Parallel.For vs ~100% single-threaded — the parallel lambda compiles
    // down a different path). So do NOT "modernize" this into a Parallel.For, and do NOT drop N below a few
    // hundred: either change turns this into a false-safety test that no longer guards what it exists to
    // guard. The gen-0 churn + forced collections are kept (harmless, and they cover the original GC-pressure
    // dimension). With the MakeSetup ctor-arg hoist in place this is rock-solid; REMOVE that hoist and this
    // goes red at ~iteration 120.
    [Fact]
    public void Gate6_IndependentBuilds_OneHash_SingleThreadedPastWarmup()
    {
        const int n = 1000;                                      // well past the ~120 tier-up onset
        var hashes = new HashSet<string>();
        for (int i = 0; i < n; i++)
        {
            var setup = Scenarios.MakeSetup(7);                  // independently built, value-identical each time
            var garbage = new long[8192]; GC.KeepAlive(garbage); // churn gen-0 around the resolve
            hashes.Add(BattleSim.Resolve(setup).FinalStateHash);
            if ((i & 15) == 0) GC.Collect();                     // interleave collections with resolves
        }
        Assert.True(hashes.Count == 1,
            $"expected ONE hash over {n} independent single-threaded builds, got {hashes.Count} " +
            "(a count > 1 means the .NET 10 builder codegen defect resurfaced — see docs/build-log.md \"Fx v2\")");
    }

    // Gate 6 (SUMMONER variant) — the Slice-6 guard. The spawn phase constructs records (the activated unit,
    // any projectile from a spawned ranged unit) in the same hot tiered loop shape that miscompiled in Slice 2,
    // so summoning needs its OWN independent-build-one-hash gate. Same discipline as Gate 6: SINGLE-THREADED,
    // N well past the ~120 tier-up onset, gen-0 churn + forced collections. The summoner setup actually spawns
    // (producer barracks + a recursive unit summoner), so the spawn path's codegen is exercised every resolve.
    //
    // ⚠ MUST STAY SINGLE-THREADED (a Parallel.For would mask the defect — see Gate6) and N well past ~120.
    [Fact]
    public void Gate6Summoner_IndependentBuilds_OneHash_SingleThreadedPastWarmup()
    {
        const int n = 1000;
        var hashes = new HashSet<string>();
        for (int i = 0; i < n; i++)
        {
            var setup = Scenarios.MakeSummonerSetup(7);          // independently built, value-identical each time
            var garbage = new long[8192]; GC.KeepAlive(garbage); // churn gen-0 around the resolve
            hashes.Add(BattleSim.Resolve(setup).FinalStateHash);
            if ((i & 15) == 0) GC.Collect();
        }
        Assert.True(hashes.Count == 1,
            $"expected ONE hash over {n} independent single-threaded SUMMONER builds, got {hashes.Count} " +
            "(> 1 ⇒ a determinism defect in the spawn path or its builder — see docs/build-log.md \"Slice 6\")");
    }

    // --- fresh-process helper: run the Cli as a child process and read back the printed hash ---

    private static string RunCliHash(ulong seed)
    {
        string dll = LocateCliDll();
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(dll);
        psi.ArgumentList.Add("--seed");
        psi.ArgumentList.Add(seed.ToString());

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("failed to start dotnet");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(60_000), "CLI did not exit within 60s");
        Assert.True(proc.ExitCode == 0, $"CLI exited {proc.ExitCode}: {stderr}");
        return stdout.Trim();
    }

    private static string LocateCliDll()
    {
        string baseDir = AppContext.BaseDirectory;
        string config = baseDir.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}")
            ? "Release" : "Debug";

        var dir = new DirectoryInfo(baseDir);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BattleSim.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        string dll = Path.Combine(
            dir!.FullName, "src", "Autobattler.Battle.Cli", "bin", config, "net10.0",
            "Autobattler.Battle.Cli.dll");
        Assert.True(File.Exists(dll), $"CLI dll not found at '{dll}' — ensure the Cli project built.");
        return dll;
    }
}
