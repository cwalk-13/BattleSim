using Autobattler.Battle;
using Autobattler.Battle.Cli;

// Minimal headless runner for the fresh-process determinism gate (Slice 0). Slice 5 grows this into
// the real `resolve setup.json -> result.json` CLI.
//
//   Autobattler.Battle.Cli --seed <ulong> [--units N] [--ticks N] [--cosmetic N]   → prints FinalStateHash
//   Autobattler.Battle.Cli --kat                                                   → prints the Pcg32 KAT sequence
//
// Output is ONLY the requested value(s) on stdout, so callers can parse it directly.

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
