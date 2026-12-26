using System.Collections.Immutable;
using System.Diagnostics;
using Autobattler.Battle;
using Autobattler.Battle.Cli;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Efficiency gates — permanent regression tests, in the spirit of the determinism gates but guarding
/// <em>performance</em> rather than correctness (spec §9, build plan "Testing philosophy").
/// <para>
/// The two kept here are the <b>robust/precise</b> ones that are safe to run on every change (including a
/// slow CI runner), per the efficiency analysis:
/// </para>
/// <list type="number">
/// <item><b>Allocation gate (firm, CPU-independent).</b> The steady-state tick loop must allocate
/// <b>zero</b> managed bytes per tick. Measured by differencing — see <see cref="AllocationGate_MeleeTickLoop_IsZeroAllocPerTick"/>.
/// Allocation counts do not vary with CPU speed, so this is a hard gate: a per-tick <c>new</c>, a LINQ call,
/// or a captured closure sneaking into the loop turns it red immediately.</item>
/// <item><b>Wall-clock safety ceiling (loose, catastrophic-regression net).</b> A 200-unit battle resolves
/// well under a generous bound — see <see cref="WallClockCeiling_200UnitBattle_ResolvesWellUnderBudget"/>.
/// It is kept far above the real number so it never flakes; it exists only to catch an accidental O(n³).</item>
/// </list>
/// <para>
/// <b>Slice-5 additions.</b> The zero-alloc gate now also covers the <em>gridded 200-unit separation</em>
/// loop (<see cref="AllocationGate_GridSeparation_200Units_IsZeroAllocPerTick"/>) and the <em>ranged</em>
/// projectile loop (<see cref="AllocationGate_RangedTickLoop_IsZeroAllocPerTick"/>) now that the projectile
/// list is compacted (it no longer grows unbounded). A loose grid-vs-naive throughput tracker
/// (<see cref="GridThroughput_200SparseUnits_NotDramaticallySlowerThanNaive"/>) stands in for the
/// BenchmarkDotNet harness: a full statistical ms/battle baseline at N = 50/100/200/500 is intentionally
/// deferred (it needs a separate project + dependency), the in-process tracker catches the gross regressions
/// (a grid degenerating to O(n²)) without the flakiness a precise wall-clock gate would reintroduce.
/// </para>
/// </summary>
public class EfficiencyGatesTests
{
    // --- Gate A: the steady-state (melee) tick loop allocates zero bytes per tick -------------------------

    [Fact]
    public void AllocationGate_MeleeTickLoop_IsZeroAllocPerTick()
    {
        // A NON-TERMINATING melee steady state (every unit Atk 0 ⇒ nobody dies ⇒ neither team is ever
        // defeated ⇒ the battle runs the FULL MaxTicks). Every tick exercises the real hot path —
        // retarget → move (advance/hold + separation + clamp) → attack (melee, in range, cooldown-gated) →
        // death (no deaths) → end-check — so a per-tick allocation anywhere in that path would show up.
        const int shortTicks = 500;
        const int longTicks  = 2500;
        var shortSetup = MakeMeleeSteadyState(units: 8, ticks: shortTicks);
        var longSetup  = MakeMeleeSteadyState(units: 8, ticks: longTicks);

        // Sanity: both run to the full cap (non-terminating), so the ONLY difference between a short and a
        // long resolve is the extra (longTicks − shortTicks) iterations of the tick loop.
        Assert.Equal(shortTicks, BattleSim.Resolve(shortSetup).TicksElapsed);
        Assert.Equal(longTicks,  BattleSim.Resolve(longSetup).TicksElapsed);

        // Warm up hard so tiered JIT has fully kicked in (well past the ~120-call tier-1 onset this project
        // documents) on EXACTLY the code paths we are about to measure — otherwise a first-touch JIT
        // allocation could land inside a measured resolve and be misattributed to the loop.
        for (int w = 0; w < 200; w++)
        {
            BattleSim.Resolve(shortSetup);
            BattleSim.Resolve(longSetup);
        }

        // Measure the per-tick MARGINAL allocation by DIFFERENCING two resolves of the same steady state at
        // different tick counts. The one-time setup/teardown cost (the SoA arrays, the sort comparer+closure,
        // the projectile List object, the fate ImmutableArray builders, the SHA-256 hash buffer) depends on
        // unit/structure COUNT — identical for both setups (n=8, m=0) — not on tick count, so it cancels,
        // leaving only what the extra ticks allocate. GC.GetAllocatedBytesForCurrentThread() is thread-local
        // and exact (it counts this thread's managed allocations, immune to other threads and to CPU speed),
        // which is what makes this a reliable HARD gate.
        //
        // We take the MINIMUM allocation across samples for each tick count independently. A stray tiered
        // re-compilation can only ADD bytes to a given sample, so the minimum is the true floor
        // (oneTime + perTick·ticks). If the loop is genuinely zero-alloc, minShort == minLong (both equal the
        // identical one-time cost) and the marginal is exactly 0; if it allocates k bytes/tick, the marginal
        // is k·(longTicks − shortTicks) > 0 in EVERY sample, so the minimum can't hide it.
        long minShort = long.MaxValue;
        long minLong  = long.MaxValue;
        for (int s = 0; s < 8; s++)
        {
            long b = GC.GetAllocatedBytesForCurrentThread();
            BattleSim.Resolve(shortSetup);
            long m = GC.GetAllocatedBytesForCurrentThread();
            BattleSim.Resolve(longSetup);
            long e = GC.GetAllocatedBytesForCurrentThread();
            minShort = Math.Min(minShort, m - b);
            minLong  = Math.Min(minLong,  e - m);
        }

        long marginal = minLong - minShort;                       // bytes attributable to the extra ticks
        double perTick = (double)marginal / (longTicks - shortTicks);
        Assert.True(marginal == 0,
            $"steady-state tick loop allocated {marginal} bytes over {longTicks - shortTicks} extra ticks " +
            $"(~{perTick:F3} bytes/tick); expected 0. A per-tick `new`, LINQ, boxing, or captured-closure " +
            "delegate has entered the hot path — find and remove it (see EfficiencyGatesTests).");
    }

    // --- Gate B: a 200-unit battle resolves well under a loose wall-clock ceiling -------------------------

    // A deliberately GENEROUS catastrophic-regression net, not a precision measurement. The real resolve is
    // on the order of tens of milliseconds; this bound sits ~10×+ above it so it never false-fails on a slow
    // CI runner or a Debug build, while still turning red if someone reintroduces an O(n³) blow-up. The
    // precise throughput/scaling numbers are BenchmarkDotNet's job in Slice 5, tracked against a baseline —
    // NOT a hard gate (see the class summary).
    private const long BudgetMs = 2000;

    [Fact]
    public void WallClockCeiling_200UnitBattle_ResolvesWellUnderBudget()
    {
        // The shared gate/CLI scenario at the spec's 200-unit ceiling, run to the 60 s hard cap (1200 ticks).
        var setup = Scenarios.MakeSetup(seed: 7, units: 200, ticks: 1200);

        BattleSim.Resolve(setup);                                 // warm (JIT); we time the second resolve

        var sw = Stopwatch.StartNew();
        var result = BattleSim.Resolve(setup);
        sw.Stop();

        Assert.Matches("^[0-9a-f]{64}$", result.FinalStateHash);  // sanity: it really resolved a battle
        Assert.True(sw.ElapsedMilliseconds < BudgetMs,
            $"200-unit battle took {sw.ElapsedMilliseconds} ms, over the loose {BudgetMs} ms ceiling. This " +
            "is a catastrophic-regression net (~10× the real number), so breaching it means an algorithmic " +
            "blow-up (e.g. an accidental O(n³)), not ordinary jitter — investigate before relaxing it.");
    }

    // --- Gate A2: the gridded 200-unit separation loop is zero-alloc per tick ----------------------------

    [Fact]
    public void AllocationGate_GridSeparation_200Units_IsZeroAllocPerTick()
    {
        // 200-unit non-terminating melee steady state ⇒ Auto selects the spatial grid (n > 100). The grid is
        // allocated ONCE per resolve and rebuilt/queried each tick via reused buffers (Array.Clear/Copy, a
        // shared scratch), so the per-tick marginal must still be zero. Differencing cancels the one-time grid
        // allocation (identical n for both tick counts). Fewer/shorter resolves than the cheap n=8 gates, since
        // each 200-unit resolve is far more work and Resolve is already tier-1 hot from the earlier tests.
        const int shortTicks = 150;
        const int longTicks  = 450;
        var shortSetup = MakeMeleeSteadyState(units: 200, ticks: shortTicks);
        var longSetup  = MakeMeleeSteadyState(units: 200, ticks: longTicks);

        Assert.Equal(shortTicks, BattleSim.Resolve(shortSetup).TicksElapsed);
        Assert.Equal(longTicks,  BattleSim.Resolve(longSetup).TicksElapsed);

        AssertZeroMarginalAlloc(shortSetup, longSetup, shortTicks, longTicks, "gridded 200-unit separation", warmup: 20);
    }

    // --- Gate A3: the ranged (projectile) steady state is zero-alloc per tick (post projectile-compaction) -

    [Fact]
    public void AllocationGate_RangedTickLoop_IsZeroAllocPerTick()
    {
        // A non-terminating RANGED steady state: harmless (Atk 0) shooters fire every cooldown, projectiles
        // fly and resolve continuously. Before Slice 5 the in-flight List<Projectile> grew unbounded (a
        // per-tick allocator) so this path was excluded; with order-preserving compaction the in-flight count
        // is bounded, the list capacity settles during warmup, and the extra ticks allocate nothing — so the
        // marginal per-tick allocation is zero. (The one-time list growth to steady-state capacity is identical
        // for both tick counts and cancels in the differencing.)
        const int shortTicks = 500;
        const int longTicks  = 2500;
        var shortSetup = MakeRangedSteadyState(units: 8, ticks: shortTicks);
        var longSetup  = MakeRangedSteadyState(units: 8, ticks: longTicks);

        Assert.Equal(shortTicks, BattleSim.Resolve(shortSetup).TicksElapsed);
        Assert.Equal(longTicks,  BattleSim.Resolve(longSetup).TicksElapsed);

        AssertZeroMarginalAlloc(shortSetup, longSetup, shortTicks, longTicks, "ranged projectile");
    }

    // --- Tracked (loose) grid-vs-naive throughput at 200 sparse units ------------------------------------

    // A catastrophic-regression net, NOT a precision benchmark (BenchmarkDotNet territory — see the class
    // summary). On a SPARSE 200-unit field the grid's separation query touches a handful of neighbours where
    // the naive scan touches ~100, so the grid should be comparable-or-faster; we only assert it is not
    // DRAMATICALLY slower (min-of-samples, a generous 3× bound) so an accidental de-optimization or a grid
    // that degenerates to O(n²) shows up, while ordinary timing jitter never flakes it.
    [Fact]
    public void GridThroughput_200SparseUnits_NotDramaticallySlowerThanNaive()
    {
        var setup = MakeSparseSteadyState(units: 200, ticks: 400);

        // sanity: the grid is a perf change only — identical result at this scale
        var naiveRes = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceNaive).Result;
        var gridRes  = BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceGrid).Result;
        Assert.Equal(naiveRes.FinalStateHash, gridRes.FinalStateHash);

        for (int w = 0; w < 5; w++)   // warm both paths past tier-up
        {
            BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceNaive);
            BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceGrid);
        }

        long naiveMin = long.MaxValue, gridMin = long.MaxValue;
        for (int s = 0; s < 5; s++)
        {
            var swN = Stopwatch.StartNew();
            BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceNaive);
            swN.Stop();
            var swG = Stopwatch.StartNew();
            BattleSim.ResolveWithState(setup, BattleSim.GridMode.ForceGrid);
            swG.Stop();
            naiveMin = Math.Min(naiveMin, swN.ElapsedTicks);
            gridMin  = Math.Min(gridMin,  swG.ElapsedTicks);
        }

        Assert.True(gridMin <= naiveMin * 3,
            $"grid ({gridMin} ticks) was > 3× the naive path ({naiveMin} ticks) at 200 sparse units — the grid " +
            "should be comparable-or-faster here, so this suggests it degenerated toward O(n²); investigate " +
            "(this is a loose net, not a precise benchmark — relax only with a real cause).");
    }

    // --- shared differencing helper ----------------------------------------------------------------------

    private static void AssertZeroMarginalAlloc(
        BattleSetup shortSetup, BattleSetup longSetup, int shortTicks, int longTicks, string label, int warmup = 200)
    {
        for (int w = 0; w < warmup; w++)
        {
            BattleSim.Resolve(shortSetup);
            BattleSim.Resolve(longSetup);
        }

        long minShort = long.MaxValue, minLong = long.MaxValue;
        for (int s = 0; s < 8; s++)
        {
            long b = GC.GetAllocatedBytesForCurrentThread();
            BattleSim.Resolve(shortSetup);
            long m = GC.GetAllocatedBytesForCurrentThread();
            BattleSim.Resolve(longSetup);
            long e = GC.GetAllocatedBytesForCurrentThread();
            minShort = Math.Min(minShort, m - b);
            minLong  = Math.Min(minLong,  e - m);
        }

        long marginal = minLong - minShort;
        double perTick = (double)marginal / (longTicks - shortTicks);
        Assert.True(marginal == 0,
            $"{label} tick loop allocated {marginal} bytes over {longTicks - shortTicks} extra ticks " +
            $"(~{perTick:F3} bytes/tick); expected 0. A per-tick `new`, LINQ, boxing, or a growing collection " +
            "has entered the hot path — find and remove it (see EfficiencyGatesTests).");
    }

    // --- helper: the non-terminating melee steady state --------------------------------------------------

    /// <summary>
    /// A static melee crowd that never resolves: <paramref name="units"/> units (teams interleaved by
    /// <c>i % 2</c>), each with <c>Atk 0</c> so no one dies and the battle runs the full
    /// <paramref name="ticks"/>. Teams sit 1.0 apart in x (≤ the 1.5 range, so every unit holds in range of
    /// an enemy and keeps attacking for 0 damage); same-team units sit 3.0 apart in y (&gt; the 1.0
    /// separation radius, so nothing drifts and the crowd is genuinely steady). Variance off, no structures,
    /// no projectiles — the pure melee hot path. All coordinates/stats use exact integer <c>Fx</c>.
    /// </summary>
    private static BattleSetup MakeMeleeSteadyState(int units, int ticks)
    {
        var stats = new UnitStats(
            MaxHp: 100, Atk: 0, CooldownTicks: 3,
            Range: Fx.FromFraction(3, 2), Speed: Fx.FromFraction(1, 2),   // 1.5 range, 0.5 speed
            Attack: AttackKind.Melee, ProjectileSpeed: Fx.Zero, SplashRadius: Fx.Zero);

        var b = ImmutableArray.CreateBuilder<UnitSpec>(units);
        for (int i = 0; i < units; i++)
        {
            int team = i % 2;                       // hoisted — JIT-SHAPE GUARD (no inline arith in ctor args)
            int x    = 10 + team;                   // team 0 at x=10, team 1 at x=11 → 1.0 apart (in range)
            int y    = (i / 2) * 3;                 // same-team pairs 3.0 apart in y → no separation drift
            var pos  = new Vec2(Fx.FromInt(x), Fx.FromInt(y));
            b.Add(new UnitSpec(i, team, pos, "steady", 1, stats));
        }

        var p = new BattleParams(
            TickHz: 20, MaxTicks: ticks, SuddenDeathTick: int.MaxValue,   // SuddenDeathTick unused pre-Slice 5
            ArenaW: Fx.FromInt(50), ArenaH: Fx.FromInt(50), UnitCeiling: 200,
            Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
            DamageVariancePct: 0);                  // variance OFF ⇒ flat damage, zero sim draws

        return new BattleSetup(
            1UL, "efficiency-steady-state", b.MoveToImmutable(), ImmutableArray<StructureSpec>.Empty, p);
    }

    /// <summary>
    /// A non-terminating RANGED steady state: <paramref name="units"/> harmless (Atk 0) shooters in two
    /// facing columns, each continuously firing homing projectiles at an enemy in range. Projectiles are born
    /// and resolved every few ticks, so the in-flight list churns — exercising the projectile hot path and the
    /// order-preserving compaction. No deaths (Atk 0) ⇒ runs the full <paramref name="ticks"/>. Exact integer
    /// <c>Fx</c>; variance off; no structures; no sudden death.
    /// </summary>
    private static BattleSetup MakeRangedSteadyState(int units, int ticks)
    {
        // projSpeed 50, dist 10 ⇒ fly = ceil(10 / 50 / 0.05) = 4 ticks; cd 3 ⇒ a small, bounded in-flight set.
        var stats = new UnitStats(
            MaxHp: 1_000_000, Atk: 0, CooldownTicks: 3,
            Range: Fx.FromInt(50), Speed: Fx.Zero,                        // in range, static (no separation drift)
            Attack: AttackKind.Projectile, ProjectileSpeed: Fx.FromInt(50), SplashRadius: Fx.Zero);

        var b = ImmutableArray.CreateBuilder<UnitSpec>(units);
        for (int i = 0; i < units; i++)
        {
            int team = i % 2;                       // hoisted — JIT-SHAPE GUARD
            int x    = 10 + team * 10;              // team 0 at x=10, team 1 at x=20 → 10 apart (in range)
            int y    = (i / 2) * 5;                 // same-team 5 apart in y (> 1.0 separation radius)
            var pos  = new Vec2(Fx.FromInt(x), Fx.FromInt(y));
            b.Add(new UnitSpec(i, team, pos, "ranged-steady", 1, stats));
        }

        var p = new BattleParams(
            TickHz: 20, MaxTicks: ticks, SuddenDeathTick: int.MaxValue,
            ArenaW: Fx.FromInt(200), ArenaH: Fx.FromInt(200), UnitCeiling: 200,
            Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
            DamageVariancePct: 0);

        return new BattleSetup(
            1UL, "ranged-steady-state", b.MoveToImmutable(), ImmutableArray<StructureSpec>.Empty, p);
    }

    /// <summary>
    /// A non-terminating SPARSE melee steady state for the throughput tracker: <paramref name="units"/>
    /// harmless units on a wide 4.0-spacing lattice (same-team neighbours well outside the 1.0 nudge radius),
    /// so the separation query is genuinely sparse — the regime where the grid should beat the naive scan.
    /// Teams face across 1.0 in x so everyone holds in range (Atk 0 ⇒ no deaths). Exact integer <c>Fx</c>.
    /// </summary>
    private static BattleSetup MakeSparseSteadyState(int units, int ticks)
    {
        var stats = new UnitStats(
            MaxHp: 100, Atk: 0, CooldownTicks: 5,
            Range: Fx.FromFraction(3, 2), Speed: Fx.FromFraction(1, 2),
            Attack: AttackKind.Melee, ProjectileSpeed: Fx.Zero, SplashRadius: Fx.Zero);

        var b = ImmutableArray.CreateBuilder<UnitSpec>(units);
        for (int i = 0; i < units; i++)
        {
            int team = i % 2;                       // hoisted — JIT-SHAPE GUARD
            int col  = i / 2;                       // same-team column index
            int x    = 10 + team;                   // teams 1.0 apart in x (in range of each other)
            int y    = col * 4;                     // 4.0 apart in y ⇒ sparse (no neighbour within 1.0)
            var pos  = new Vec2(Fx.FromInt(x), Fx.FromInt(y));
            b.Add(new UnitSpec(i, team, pos, "sparse", 1, stats));
        }

        int side = units * 2 + 20;                  // arena comfortably larger than the lattice extent
        var p = new BattleParams(
            TickHz: 20, MaxTicks: ticks, SuddenDeathTick: int.MaxValue,
            ArenaW: Fx.FromInt(side), ArenaH: Fx.FromInt(side), UnitCeiling: 200,
            Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
            DamageVariancePct: 0);

        return new BattleSetup(
            1UL, "sparse-steady-state", b.MoveToImmutable(), ImmutableArray<StructureSpec>.Empty, p);
    }
}
