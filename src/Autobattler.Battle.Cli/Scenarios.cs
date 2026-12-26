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
/// byte-identical setup. Slice 1 gives every unit melee combat stats so the determinism gates exercise
/// real combat (HP/cooldowns/attacks/death). Sizes stay small to keep the 2000-run gate fast; scale to
/// 200 units arrives with Slice 5.
/// </remarks>
public static class Scenarios
{
    public static BattleSetup MakeSetup(ulong seed, int units = 40, int ticks = 120, int cosmetic = 0)
    {
        const double arena = 50.0;
        var place = Pcg32.Seed(seed, 7);

        // A single melee archetype: close to range, hit on a 10-tick cooldown. Enemies are interleaved by
        // team (i % 2) and placed uniformly, so the crowd actually fights.
        var melee = new UnitStats(
            MaxHp: 100, Atk: 12, CooldownTicks: 10,
            Range: new Fx(1.5), Speed: new Fx(0.5),
            Attack: AttackKind.Melee, ProjectileSpeed: new Fx(0), SplashRadius: new Fx(0));

        var builder = ImmutableArray.CreateBuilder<UnitSpec>(units);
        for (int i = 0; i < units; i++)
        {
            double x, y;
            (place, x) = NextCoord(place, arena);
            (place, y) = NextCoord(place, arena);
            builder.Add(new UnitSpec(i, i % 2, new Vec2(new Fx(x), new Fx(y)), "melee", 1, melee));
        }

        var p = new BattleParams(
            TickHz: 20, MaxTicks: ticks, SuddenDeathTick: 600,
            ArenaW: new Fx(arena), ArenaH: new Fx(arena), UnitCeiling: 200,
            Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5);

        return new BattleSetup(seed, "ruleset-v0", builder.MoveToImmutable(), p, cosmetic);
    }

    private static (RngState, double) NextCoord(RngState s, double scale)
    {
        var (ns, v) = Pcg32.Next(s);
        return (ns, v / 4294967296.0 * scale);        // v / 2^32 ∈ [0,1) → [0,scale)
    }
}
