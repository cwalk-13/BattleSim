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
        const int arena = 50;
        var place = Pcg32.Seed(seed, 7);

        // A single melee archetype: close to range, hit on a 10-tick cooldown. Enemies are interleaved by
        // team (i % 2) and placed uniformly, so the crowd actually fights. Every Fx is built with EXACT
        // integer math (FromInt / FromFraction) — no double conversion anywhere in the build — so the setup
        // is byte-identical on every independent build, under any GC pressure (determinism Gate 6).
        var melee = new UnitStats(
            MaxHp: 100, Atk: 12, CooldownTicks: 10,
            Range: Fx.FromFraction(3, 2), Speed: Fx.FromFraction(1, 2),   // 1.5, 0.5
            Attack: AttackKind.Melee, ProjectileSpeed: Fx.Zero, SplashRadius: Fx.Zero);

        var builder = ImmutableArray.CreateBuilder<UnitSpec>(units);
        for (int i = 0; i < units; i++)
        {
            Fx x, y;
            (place, x) = NextCoord(place, arena);
            (place, y) = NextCoord(place, arena);
            // NOTE: every record-constructor argument is hoisted into a local, NOT passed as an inline
            // expression. On .NET 10.0.15 (ARM64) the JIT's optimized codegen for this UnitSpec(...) call
            // intermittently clobbers the register holding an inline `i % 2`, storing Team = -1 after the
            // method tiers up (~100% of builds post-warmup). That corrupted the *builder's* output, so two
            // "identical" setups were not identical — which is what Gate 6 was actually catching (NOT Fx:
            // fixed-point is exact — see docs/build-log.md Fx v2 for the bisection). Hoisting to locals
            // sidesteps the bad codegen; do not re-inline these arguments.
            int team = i % 2;
            var pos = new Vec2(x, y);
            builder.Add(new UnitSpec(i, team, pos, "melee", 1, melee));
        }

        // One castle per team (Slice 3), so structures flow through EVERY determinism gate — the in-process
        // 2000-run gate, the fresh-process gate (this is the CLI's setup), the fuzz/distinctness gates, and
        // the single-threaded independent-build Gate 6. Inert (no Weapon), built with EXACT integer Fx so
        // every independent build is byte-identical; moderate HP so a crowd can chip but rarely destroy them
        // (the battle usually runs full-length). Placed near the arena edges, where their footprints still
        // clamp the units that spawn there. Ctor args are hoisted into locals (JIT-SHAPE GUARD).
        var structs = ImmutableArray.CreateBuilder<StructureSpec>(2);
        Fx   castleR  = Fx.FromInt(2);
        long castleHp = 5000;
        var  castleA  = new Vec2(Fx.FromInt(2), Fx.FromInt(25));
        var  castleB  = new Vec2(Fx.FromInt(arena - 2), Fx.FromInt(25));
        structs.Add(new StructureSpec(0, 0, castleA, castleR, castleHp, true, null));
        structs.Add(new StructureSpec(1, 1, castleB, castleR, castleHp, true, null));

        // DamageVariancePct 25 turns the sim stream into the REAL gameplay consumer (Slice 4): every melee
        // hit here rolls damage in [75%, 125%] from a sim draw, so seed sensitivity (Gate 5) and fuzz
        // distinctness (Gate 3) now hold because the sim stream genuinely changes the OUTCOME — not just the
        // removed placeholder jitter. Paired with Gate 4 (cosmetic draws never change the hash), this is what
        // actually validates the two-stream split. Deterministic per seed, so Gates 1/2/6 stay green.
        var p = new BattleParams(
            TickHz: 20, MaxTicks: ticks, SuddenDeathTick: 600,
            ArenaW: Fx.FromInt(arena), ArenaH: Fx.FromInt(arena), UnitCeiling: 200,
            Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
            DamageVariancePct: 25);

        return new BattleSetup(seed, "ruleset-v0", builder.MoveToImmutable(), structs.MoveToImmutable(), p, cosmetic);
    }

    /// <summary>
    /// A deterministic SUMMONER setup for the Slice-6 summoner variant of Gate 6 (independent builds → one
    /// hash). It must actually spawn so the spawn path's tiered hot-loop codegen is exercised; it stays small
    /// and terminating. Team 0 (defender) owns an indestructible Capital plus a <b>producer barracks</b> that
    /// summons defender grunts on cadence; team 1 (attacker) is a wave advancing on the Capital, one of whom
    /// is itself a <b>unit summoner</b> (an attacker that summons more attackers, keeping the wave alive and
    /// exercising both summoner kinds + recursion). Every <see cref="Fx"/> is EXACT integer math (FromInt /
    /// FromFraction) and every record-constructor argument is hoisted into a local (JIT-SHAPE GUARD), so each
    /// independent build is byte-identical under any GC pressure. UnitCeiling 40 gives reserve headroom while
    /// bounding the pool; the sudden-death ramp + MaxTotal caps guarantee termination.
    /// </summary>
    public static BattleSetup MakeSummonerSetup(ulong seed, int ticks = 200)
    {
        const int arena = 50;
        var place = Pcg32.Seed(seed, 7);

        var grunt = new UnitStats(
            MaxHp: 40, Atk: 8, CooldownTicks: 8,
            Range: Fx.FromFraction(3, 2), Speed: Fx.FromFraction(1, 2),
            Attack: AttackKind.Melee, ProjectileSpeed: Fx.Zero, SplashRadius: Fx.Zero);

        // A producer barracks (defender structure) that summons a grunt every 6 ticks, up to 6 total, one tile
        // below itself. Hoisted ctor args (JIT-SHAPE GUARD).
        var gruntOffset  = new Vec2(Fx.Zero, Fx.FromInt(1));
        var barracksSpawn = new SpawnSpec(grunt, FirstSpawnTick: 4, IntervalTicks: 6, CountPerSpawn: 1, MaxTotal: 6, SpawnOffset: gruntOffset);

        // An attacker that summons one more attacker every 8 ticks (MaxTotal 3) — the unit-summoner + recursion
        // path and a self-sustaining wave the defense must grind down (bounded by caps + the ramp).
        var reinforcement = new UnitStats(
            MaxHp: 30, Atk: 6, CooldownTicks: 10,
            Range: Fx.FromFraction(3, 2), Speed: Fx.FromFraction(1, 2),
            Attack: AttackKind.Melee, ProjectileSpeed: Fx.Zero, SplashRadius: Fx.Zero);
        var attackerOffset = new Vec2(Fx.FromInt(1), Fx.Zero);
        var attackerSpawn  = new SpawnSpec(reinforcement, FirstSpawnTick: 6, IntervalTicks: 8, CountPerSpawn: 1, MaxTotal: 3, SpawnOffset: attackerOffset);
        var summonerAttacker = reinforcement with { MaxHp = 60, Atk = 10, Spawn = attackerSpawn };

        // 8 attacker units (team 1), randomly placed on the left half, advancing on the defender Capital at the
        // right edge. The first is the summoner-attacker; the rest are plain. Ctor args hoisted.
        var builder = ImmutableArray.CreateBuilder<UnitSpec>(8);
        for (int i = 0; i < 8; i++)
        {
            Fx x, y;
            (place, x) = NextCoord(place, arena / 2);          // left half
            (place, y) = NextCoord(place, arena);
            int slot = i;
            const int team = 1;
            var pos = new Vec2(x, y);
            var who = i == 0 ? summonerAttacker : reinforcement;
            builder.Add(new UnitSpec(slot, team, pos, "attacker", 1, who));
        }

        // Defender structures: an indestructible Capital (the breach objective) + the producer barracks.
        var structs = ImmutableArray.CreateBuilder<StructureSpec>(2);
        var capitalPos  = new Vec2(Fx.FromInt(arena - 3), Fx.FromInt(arena / 2));
        var barracksPos = new Vec2(Fx.FromInt(arena - 6), Fx.FromInt(arena / 2));
        Fx  capitalR    = Fx.FromInt(3);
        Fx  barracksR   = Fx.FromInt(1);
        structs.Add(new StructureSpec(0, 0, capitalPos, capitalR, 1, IsCastle: true, Weapon: null));
        structs.Add(new StructureSpec(1, 0, barracksPos, barracksR, 500, IsCastle: false, Weapon: null,
                                      Indestructible: false, Spawn: barracksSpawn));

        var p = new BattleParams(
            TickHz: 20, MaxTicks: ticks, SuddenDeathTick: 120,
            ArenaW: Fx.FromInt(arena), ArenaH: Fx.FromInt(arena), UnitCeiling: 40,
            Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
            DamageVariancePct: 0);                               // variance OFF ⇒ deterministic-from-stats

        return new BattleSetup(seed, "ruleset-v0", builder.MoveToImmutable(), structs.MoveToImmutable(), p);
    }

    // (v / 2^32) · scale as an exact fixed-point Fx — pure integer math (no double), so placement is
    // byte-reproducible on every independent build. v ∈ [0, 2^32) ⇒ coordinate ∈ [0, scale).
    private static (RngState, Fx) NextCoord(RngState s, int scale)
    {
        var (ns, v) = Pcg32.Next(s);
        return (ns, Fx.FromFraction((long)v * scale, 1L << 32));
    }
}
