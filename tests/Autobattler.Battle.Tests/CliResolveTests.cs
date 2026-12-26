using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// The Slice-5 <c>resolve setup.json → result.json</c> CLI — the headless verifier's building block. Proves
/// the JSON authoring boundary maps to the same deterministic result the library produces in-process, and
/// that it reproduces across fresh processes. The in-process setup is built from the same doubles as the JSON
/// (so the fixed-point hashes line up).
/// </summary>
public class CliResolveTests
{
    [Fact]
    public void Cli_Resolve_JsonSetup_MatchesInProcess_AndReproduces()
    {
        var expected = BuildSetupInProcess();
        var expectedResult = BattleSim.Resolve(expected);

        string dir = Path.Combine(Path.GetTempPath(), "battlesim-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string inPath   = Path.Combine(dir, "setup.json");
            string outPath  = Path.Combine(dir, "result.json");
            string out2Path = Path.Combine(dir, "result2.json");
            File.WriteAllText(inPath, SetupJson);

            string stdout = RunCliResolve(inPath, outPath);
            Assert.Equal(expectedResult.FinalStateHash, stdout.Trim());         // echoed hash == in-process

            using var doc = JsonDocument.Parse(File.ReadAllText(outPath));
            var root = doc.RootElement;
            Assert.Equal(expectedResult.FinalStateHash, root.GetProperty("finalStateHash").GetString());
            Assert.Equal(expectedResult.Outcome.ToString(), root.GetProperty("outcome").GetString());
            Assert.Equal(expectedResult.TicksElapsed, root.GetProperty("ticksElapsed").GetInt32());
            Assert.Equal(expectedResult.PlayerLifeDamage, root.GetProperty("playerLifeDamage").GetInt32());
            Assert.Equal(expectedResult.UnitFates.Length, root.GetProperty("unitFates").GetArrayLength());
            Assert.Equal(expectedResult.StructureFates.Length, root.GetProperty("structureFates").GetArrayLength());

            // reproducible across a second fresh process invocation
            string stdout2 = RunCliResolve(inPath, out2Path);
            Assert.Equal(stdout.Trim(), stdout2.Trim());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // In-process twin of SetupJson — same doubles ⇒ same Fx ⇒ same hash.
    private static BattleSetup BuildSetupInProcess()
    {
        UnitStats Melee(long hp, long atk, double range, double speed) =>
            new(hp, atk, 5, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

        UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
            new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), slot == 0 ? "def" : "atk", 1, s);

        var units = ImmutableArray.Create(
            U(0, 0, 50, 45, Melee(200, 100, 3, 0.5)),
            U(1, 1, 50, 40, Melee(100, 0, 2, 1.0)),
            U(2, 1, 50, 60, Melee(100, 0, 2, 1.0)));

        var structs = ImmutableArray.Create(
            new StructureSpec(0, 0, new Vec2(Fx.FromDouble(50), Fx.FromDouble(50)), Fx.FromDouble(3), 100, true, null));

        var p = new BattleParams(20, 200, 1_000_000, Fx.FromDouble(100), Fx.FromDouble(100), 200,
            MovementModel.Free2D, TargetingRule.NearestSticky, 5, 0);

        return new BattleSetup(7UL, "cli-test", units, structs, p);
    }

    private const string SetupJson = """
    {
      "seed": 7,
      "rulesetHash": "cli-test",
      "params": {
        "tickHz": 20, "maxTicks": 200, "suddenDeathTick": 1000000,
        "arenaW": 100, "arenaH": 100, "unitCeiling": 200,
        "movement": "Free2D", "targeting": "NearestSticky", "retargetEveryTicks": 5,
        "damageVariancePct": 0
      },
      "units": [
        {"slotIndex":0,"team":0,"x":50,"y":45,"archetype":"def","level":1,
         "stats":{"maxHp":200,"atk":100,"cooldownTicks":5,"range":3,"speed":0.5,"attack":"Melee","projectileSpeed":0,"splashRadius":0}},
        {"slotIndex":1,"team":1,"x":50,"y":40,"archetype":"atk","level":1,
         "stats":{"maxHp":100,"atk":0,"cooldownTicks":5,"range":2,"speed":1.0,"attack":"Melee","projectileSpeed":0,"splashRadius":0}},
        {"slotIndex":2,"team":1,"x":50,"y":60,"archetype":"atk","level":1,
         "stats":{"maxHp":100,"atk":0,"cooldownTicks":5,"range":2,"speed":1.0,"attack":"Melee","projectileSpeed":0,"splashRadius":0}}
      ],
      "structures": [
        {"slotIndex":0,"team":0,"x":50,"y":50,"radius":3,"maxHp":100,"isCastle":true,"indestructible":false,"weapon":null}
      ],
      "cosmeticDrawsPerTick": 0
    }
    """;

    private static string RunCliResolve(string inPath, string outPath)
    {
        string dll = LocateCliDll();
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(dll);
        psi.ArgumentList.Add("resolve");
        psi.ArgumentList.Add(inPath);
        psi.ArgumentList.Add(outPath);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("failed to start dotnet");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(60_000), "CLI did not exit within 60s");
        Assert.True(proc.ExitCode == 0, $"CLI exited {proc.ExitCode}: {stderr}");
        return stdout;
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
