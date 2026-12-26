using Autobattler.Battle;
using Autobattler.Battle.Cli;

// Headless runner.
//
//   Autobattler.Battle.Cli resolve <setup.json> <result.json>                      → writes the result JSON,
//                                                                                     echoes FinalStateHash on stdout
//   Autobattler.Battle.Cli --seed <ulong> [--units N] [--ticks N] [--cosmetic N]   → prints FinalStateHash
//   Autobattler.Battle.Cli --kat                                                   → prints the Pcg32 KAT sequence
//
// `resolve` is the Slice-5 verifier building block: a fully-specified setup (JSON, doubles at the authoring
// boundary) in, a BattleResult (JSON) out, plus the hash on stdout for scripting. `--seed` drives the
// fresh-process determinism gate. Output is ONLY the requested value(s) on stdout, so callers can parse it.

if (args.Length > 0 && args[0] == "resolve")
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("usage: resolve <setup.json> <result.json>");
        Environment.Exit(2);
        return;
    }

    string inPath  = args[1];
    string outPath = args[2];
    BattleSetup resolveSetup;
    try
    {
        resolveSetup = CliJson.ReadSetup(File.ReadAllText(inPath));
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"failed to read setup '{inPath}': {ex.Message}");
        Environment.Exit(1);
        return;
    }

    var result = BattleSim.Resolve(resolveSetup);
    File.WriteAllText(outPath, CliJson.WriteResult(result));
    Console.WriteLine(result.FinalStateHash);         // echo the hash for scripting / fresh-process checks
    return;
}

if (args.Length > 0 && args[0] == "--kat")
{
    // Debug aid: dump the canonical Pcg32 known-answer sequence (seed 42, seq 54). Use this to
    // re-pin the KAT and, once the engine's Rng.cs is available, to compare the two generators.
    var k = Pcg32.Seed(42UL, 54UL);
    for (int i = 0; i < 8; i++) { uint v; (k, v) = Pcg32.Next(k); Console.WriteLine(v); }
    return;
}

ulong seed = 1;
int units = 40, ticks = 120, cosmetic = 0;

for (int i = 0; i < args.Length - 1; i++)
{
    switch (args[i])
    {
        case "--seed":     seed     = ulong.Parse(args[++i]); break;
        case "--units":    units    = int.Parse(args[++i]);   break;
        case "--ticks":    ticks    = int.Parse(args[++i]);   break;
        case "--cosmetic": cosmetic = int.Parse(args[++i]);   break;
    }
}

var setup = Scenarios.MakeSetup(seed, units, ticks, cosmetic);
Console.WriteLine(BattleSim.Resolve(setup).FinalStateHash);
