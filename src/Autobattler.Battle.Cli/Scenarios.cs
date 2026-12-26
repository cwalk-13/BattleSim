using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Cli;

/// <summary>
/// Deterministic <see cref="BattleSetup"/> factory shared by the CLI (fresh-process gate) and the
/// in-process determinism gates, so there is one source of truth for a seed → setup mapping.
/// </summary>
/// <remarks>
/// Unit placement is seeded from <see cref="Pcg32"/> (placement stream id 7, distinct from sim/cosmetic)
/// — NEVER <see cref="System.Random"/> — so two fresh process invocations with the same seed build a
/// byte-identical setup. Sizes are kept small (near-empty sim) to keep the 2000-run gates fast; scale
/// to 200 units arrives with Slice 5.
/// </remarks>
public static class Scenarios
{
    public static BattleSetup MakeSetup(ulong seed, int units = 40, int ticks = 120, int cosmetic = 0)
    {
        const double arena = 50.0;
        var place = Pcg32.Seed(seed, 7);

        var builder = ImmutableArray.CreateBuilder<UnitSpec>(units);
        for (int i = 0; i < units; i++)
        {
            double x, y;
            (place, x) = NextCoord(place, arena);
            (place, y) = NextCoord(place, arena);
            builder.Add(new UnitSpec(i, i % 2, new Vec2(new Fx(x), new Fx(y))));
        }

        var p = new BattleParams(
            TickHz: 20, MaxTicks: ticks,
            ArenaW: new Fx(arena), ArenaH: new Fx(arena), Speed: new Fx(0.2));

        return new BattleSetup(seed, "ruleset-v0", builder.MoveToImmutable(), p, cosmetic);
    }

    private static (RngState, double) NextCoord(RngState s, double scale)
    {
        var (ns, v) = Pcg32.Next(s);
        return (ns, v / 4294967296.0 * scale);        // v / 2^32 ∈ [0,1) → [0,scale)
    }
}
