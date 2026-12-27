using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Behavioral tests for Slice-6 mid-battle summoning (docs/battlesim-summoning-spec.md §11), all with EXACT
/// asserted outputs — spawn ticks, ascending SlotIndices, stats/team, "spawns act from the next tick", the
/// producer-structure lifecycle, the exclude-reserve invariant, the ceiling drop, and recursion.
/// <para>
/// Discipline (as the exact-assert tests elsewhere): variance is OFF, the sudden-death ramp is OFF
/// (SuddenDeathTick &gt; MaxTicks), and geometry is chosen so separation / movement truncation can't perturb
/// the assertions. Small UnitCeilings keep the grid off (naive path) and the present hash region tiny.
/// </para>
/// </summary>
public class SummoningTests
{
    private static BattleParams P(int maxTicks, int ceiling) => new(
        TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: maxTicks + 1,     // ramp OFF
        ArenaW: Fx.FromDouble(100), ArenaH: Fx.FromDouble(100), UnitCeiling: ceiling,
        Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5);

    private static UnitStats Melee(long hp, long atk, int cd, double range, double speed, SpawnSpec? spawn = null) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.Zero, Fx.Zero, spawn);

    private static UnitStats Ranged(long hp, long atk, int cd, double range, double speed,
                                    double projSpeed, double splash, SpawnSpec? spawn = null) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed),
            AttackKind.Projectile, Fx.FromDouble(projSpeed), Fx.FromDouble(splash), spawn);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "sum", 1, s);

    private static SpawnSpec Spawn(UnitStats spawned, int first, int interval, int count, int max, double ox, double oy) =>
        new(spawned, first, interval, count, max, new Vec2(Fx.FromDouble(ox), Fx.FromDouble(oy)));

    private static BattleSetup Setup(int maxTicks, int ceiling, UnitSpec[] units, params StructureSpec[] structs) =>
        new(1UL, "sum", ImmutableArray.Create(units),
            structs.Length == 0 ? ImmutableArray<StructureSpec>.Empty : ImmutableArray.Create(structs),
            P(maxTicks, ceiling));

    // A unit summoner producing grunts at EXACT ticks, into ascending reserve SlotIndices, with the SPAWNED
    // stats/team — and a spawned grunt first deals damage the tick AFTER its creation (not on it).
    //   D  = harmless defender dummy at (50,50); the grunts hit it.   S = attacker summoner at (50,60).
    //   grunt = attacker melee (atk 10), spawned coincident with D (offset (0,-10)) so it is in range at once.
    //   cadence FirstSpawnTick 2, Interval 5, Count 1, MaxTotal 3  ⇒ grunts on ticks 2, 7, 12 (slots 2,3,4).
    [Fact]
    public void UnitSummoner_SpawnsAtExactTicks_AscendingSlots_ActsFromNextTick()
    {
        UnitStats Grunt() => Melee(hp: 50, atk: 10, cd: 100, range: 2, speed: 0);
        var spawn = Spawn(Grunt(), first: 2, interval: 5, count: 1, max: 3, ox: 0, oy: -10);
        UnitSpec[] Units() =>
        [
            U(0, 0, 50, 50, Melee(hp: 100_000, atk: 0, cd: 10, range: 2, speed: 0)),   // D (defender dummy)
            U(1, 1, 50, 60, Melee(hp: 1_000, atk: 0, cd: 100, range: 1, speed: 0, spawn: spawn)),  // S (summoner)
        ];

        // Exact spawn ticks via the present-fate count at each horizon: spawns land on ticks 2, 7, 12.
        Assert.Equal(2, BattleSim.Resolve(Setup(2,  8, Units())).UnitFates.Length);   // before the 1st spawn
        Assert.Equal(3, BattleSim.Resolve(Setup(3,  8, Units())).UnitFates.Length);   // 1st spawn (tick 2)
        Assert.Equal(3, BattleSim.Resolve(Setup(7,  8, Units())).UnitFates.Length);   // still 1 (tick 7 not run)
        Assert.Equal(4, BattleSim.Resolve(Setup(8,  8, Units())).UnitFates.Length);   // 2nd spawn (tick 7)
        Assert.Equal(5, BattleSim.Resolve(Setup(13, 8, Units())).UnitFates.Length);   // 3rd spawn (tick 12)
        Assert.Equal(5, BattleSim.Resolve(Setup(20, 8, Units())).UnitFates.Length);   // MaxTotal 3 ⇒ no more

        // The first grunt occupies reserve slot 2 (ascending); the three grunts are slots 2, 3, 4.
        var full = BattleSim.Resolve(Setup(13, 8, Units()));
        Assert.Equal([0, 1, 2, 3, 4], full.UnitFates.Select(f => f.SlotIndex).ToArray());
        foreach (int slot in new[] { 2, 3, 4 })
        {
            var g = full.UnitFates[slot];
            Assert.True(g.Survived);
            Assert.Equal(50, g.RemainingHp);                 // spawned MaxHp (SPAWNED stats, not the summoner's)
        }

        // "Acts from the next tick": the grunt spawns on tick 2, so at MaxTicks 3 (ran ticks 0..2) D is still
        // untouched; at MaxTicks 4 (ran tick 3) the grunt has fired exactly once for its atk 10.
        Assert.Equal(100_000, BattleSim.Resolve(Setup(3, 8, Units())).UnitFates[0].RemainingHp);
        Assert.Equal(99_990,  BattleSim.Resolve(Setup(4, 8, Units())).UnitFates[0].RemainingHp);
    }

    // A producer structure spawns on cadence; a DESTROYED producer stops (already-spawned units persist);
    // an INDESTRUCTIBLE producer keeps going — the contrast at the same horizon.
    //   Destructible barracks (hp 100): attacker A (atk 40, cd 1, in range) destroys it at tick 2, after it
    //   has spawned exactly ONE grunt (FirstSpawnTick 1). Grunts land far away (offset (0,-30)) so the
    //   stationary A can never reach them ⇒ they persist untouched.
    [Fact]
    public void ProducerStructure_Spawns_StopsWhenDestroyed_PersistsAlready_IndestructibleKeepsGoing()
    {
        UnitStats Grunt() => Melee(hp: 500, atk: 0, cd: 10, range: 1, speed: 0);           // harmless, stationary
        var prod = Spawn(Grunt(), first: 1, interval: 3, count: 1, max: 10, ox: 0, oy: -30);
        UnitSpec[] Units() => [U(0, 1, 50, 52, Melee(hp: 1_000, atk: 40, cd: 1, range: 2, speed: 0))];  // attacker A

        StructureSpec Barracks(bool indestructible) =>
            new(0, 0, new Vec2(Fx.FromDouble(50), Fx.FromDouble(50)), Fx.FromDouble(1), 100,
                IsCastle: false, Weapon: null, Indestructible: indestructible, Spawn: prod);

        // Destructible: destroyed at tick 2 after one grunt (tick 1). Horizon 8.
        var dead = BattleSim.Resolve(Setup(8, 16, Units(), Barracks(false)));
        Assert.False(dead.StructureFates[0].Survived);        // barracks destroyed
        Assert.Equal(0, dead.StructureFates[0].RemainingHp);
        Assert.Equal(2, dead.UnitFates.Length);               // A + exactly ONE grunt (producer stopped on death)
        Assert.True(dead.UnitFates[1].Survived);              // the already-spawned grunt persists …
        Assert.Equal(500, dead.UnitFates[1].RemainingHp);     // … untouched (A can't reach it)

        // Indestructible: never dies ⇒ spawns on ticks 1, 4, 7 ⇒ three grunts by the same horizon 8.
        var alive = BattleSim.Resolve(Setup(8, 16, Units(), Barracks(true)));
        Assert.True(alive.StructureFates[0].Survived);
        Assert.Equal(100, alive.StructureFates[0].RemainingHp);   // invulnerable ⇒ full MaxHp
        Assert.Equal(4, alive.UnitFates.Length);                  // A + 3 grunts
        Assert.Equal([0, 1, 2, 3], alive.UnitFates.Select(f => f.SlotIndex).ToArray());
    }

    // Exclude-reserve (the one real correctness rule, summoning-spec §6): a not-yet-activated reserve slot is
    // never targeted, never damaged (including by AoE whose radius covers its zeroed (0,0) position), and
    // never counted in the outcome. A (attacker, team 1) is an AoE shooter AND a summoner that never fires
    // (FirstSpawnTick ≫ MaxTicks) — so the ceiling-sized reserve stays inactive at (0,0). A reserve slot sits
    // CLOSER to A than the real target T, so a targeting leak would make A shoot a dead slot (and T survive).
    [Fact]
    public void ExcludeReserve_NeverTargeted_NeverDamagedByAoe_NeverCounted()
    {
        var never = Spawn(Melee(1, 0, 1, 1, 0), first: 1_000, interval: 1, count: 1, max: 1, ox: 0, oy: 0);
        var a = U(0, 1, 1, 1, Ranged(hp: 1_000, atk: 10, cd: 100, range: 50, speed: 0,
                                     projSpeed: 100, splash: 50, spawn: never));   // AoE shooter + (inert) summoner
        var t = U(1, 0, 5, 5, Melee(hp: 1_000, atk: 0, cd: 10, range: 1, speed: 0));   // real target, farther than (0,0)
        const int ceiling = 8;

        var (result, state) = BattleSim.ResolveWithState(Setup(4, ceiling, [a, t]));

        // Reserve slots [initialN=2, ceiling) were never activated: inactive, zeroed, and NOT in the fates.
        for (int i = 2; i < ceiling; i++)
        {
            Assert.False(state.Alive[i]);
            Assert.Equal(0, state.Hp[i]);
            Assert.Equal(0, state.Pos[i].X.Raw);
            Assert.Equal(0, state.Pos[i].Y.Raw);
        }
        Assert.Equal(2, result.UnitFates.Length);                 // only A + T counted (reserve excluded)
        Assert.Equal([0, 1], result.UnitFates.Select(f => f.SlotIndex).ToArray());

        // The AoE (radius 50 centred on T, covering (0,0)) DID land on T — proving the exclusion is meaningful,
        // not a no-op: A found the farther REAL enemy T past the nearer dead reserve slots, and the splash over
        // the reserve's zeroed position dealt them nothing.
        Assert.Equal(990, result.UnitFates[1].RemainingHp);       // T took exactly one atk-10 hit
        Assert.True(result.UnitFates[0].Survived);                // A survives; no Capital ⇒ Cleared
        Assert.Equal(BattleOutcome.Cleared, result.Outcome);
        Assert.Equal(0, result.PlayerLifeDamage);
    }

    // Ceiling with spawns (summoning-spec §7): a summoner that would exceed UnitCeiling has the excess spawns
    // DROPPED silently and deterministically. Ceiling 6, one attacker summoner, Count 3 / Interval 1 / MaxTotal
    // 0 (uncapped) ⇒ it fills the 5 reserve slots (slots 1..5) and every later spawn is dropped. No crash; the
    // hash is stable across runs.
    [Fact]
    public void CeilingWithSpawns_ExcessDroppedDeterministically_HashStable()
    {
        UnitStats Grunt() => Melee(hp: 10, atk: 0, cd: 10, range: 1, speed: 0);
        var flood = Spawn(Grunt(), first: 1, interval: 1, count: 3, max: 0, ox: 0, oy: 1);   // uncapped, 3 per tick
        UnitSpec[] Units() => [U(0, 1, 10, 10, Melee(hp: 100, atk: 0, cd: 100, range: 1, speed: 0, spawn: flood))];

        var r1 = BattleSim.Resolve(Setup(10, 6, Units()));
        Assert.Equal(6, r1.UnitFates.Length);                     // 1 summoner + exactly 5 reserve slots filled
        Assert.Equal([0, 1, 2, 3, 4, 5], r1.UnitFates.Select(f => f.SlotIndex).ToArray());
        Assert.All(r1.UnitFates, f => Assert.True(f.Survived));

        var r2 = BattleSim.Resolve(Setup(10, 6, Units()));
        Assert.Equal(r1.FinalStateHash, r2.FinalStateHash);       // the drop is deterministic ⇒ stable hash
    }

    // Recursive summoners (summoning-spec §7/§9): a spawned unit that is itself a summoner summons in turn,
    // bounded by the caps/ceiling. S → C (tick 1) → G (tick 3): the grandchild appears, at ascending slots.
    [Fact]
    public void RecursiveSummoner_SpawnedUnitSummonsInTurn()
    {
        var g  = Melee(hp: 10, atk: 0, cd: 100, range: 1, speed: 0);
        var c  = Melee(hp: 50, atk: 0, cd: 100, range: 1, speed: 0,
                       spawn: Spawn(g, first: 1, interval: 100, count: 1, max: 1, ox: 0, oy: 1));
        var s  = Melee(hp: 100, atk: 0, cd: 100, range: 1, speed: 0,
                       spawn: Spawn(c, first: 1, interval: 100, count: 1, max: 1, ox: 0, oy: 1));
        UnitSpec[] Units() => [U(0, 1, 10, 10, s)];

        Assert.Equal(2, BattleSim.Resolve(Setup(2, 8, Units())).UnitFates.Length);   // S + child C (tick 1)
        Assert.Equal(2, BattleSim.Resolve(Setup(3, 8, Units())).UnitFates.Length);   // grandchild not until tick 3
        var r = BattleSim.Resolve(Setup(4, 8, Units()));
        Assert.Equal(3, r.UnitFates.Length);                                         // S + C + grandchild G
        Assert.Equal([0, 1, 2], r.UnitFates.Select(f => f.SlotIndex).ToArray());
    }
}
