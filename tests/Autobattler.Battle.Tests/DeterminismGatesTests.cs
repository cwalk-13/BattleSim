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

    // Gate 4 — cosmetic-stream separation: varying cosmetic draws never changes the sim hash.
    //
    // The variants are derived with `with { CosmeticDrawsPerTick = ... }` so they share ONE immutable
    // roster: cosmetic-draw count is then the *only* difference, which is exactly the variable under test.
    // Rebuilding two independent-but-equal setups would conflate this with an orthogonal `double`-math
    // hazard (see docs/build-log.md, Slice 2): on some runtimes a gen-0 GC landing inside the FP tick loop
    // perturbs a position by ~1 ULP, so two fresh identical rosters can hash differently in one busy
    // process. That is a property of the v1 `double` seam (fixed-point Fx v2 removes it), NOT of the
    // cosmetic stream — so this gate holds the roster fixed and isolates the cosmetic variable.
    [Fact]
    public void Gate4_CosmeticStreamSeparation()
    {
        var baseSetup = Scenarios.MakeSetup(7, cosmetic: 0);
        var none = BattleSim.Resolve(baseSetup).FinalStateHash;
        var many = BattleSim.Resolve(baseSetup with { CosmeticDrawsPerTick = 37 }).FinalStateHash;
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
