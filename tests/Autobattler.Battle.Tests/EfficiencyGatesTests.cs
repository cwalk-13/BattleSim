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
/// <b>Deliberately NOT here (deferred to Slice 5, where the spatial grid gives a baseline to compare
/// against):</b> BenchmarkDotNet throughput/scaling numbers (ms/battle, ticks/s at N = 50/100/200/500),
/// the grid-vs-naive throughput comparison, the near-linear scaling-shape assertion, and cell-size tuning.
/// Those are tracked measurements with a recorded baseline + a &gt;20% regression alert, NOT hard gates —
/// a tight wall-clock gate would re-introduce exactly the flakiness this project has already paid for once.
/// </para>
/// <para>
/// <b>Scope note on the allocation gate.</b> It asserts the property for a <em>melee</em> steady state,
/// which is the sim's hot path and is already zero-alloc today (the <c>Fx</c>/<c>Vec2</c> value types, the
/// <c>ref struct MoveContext</c>, the <c>Array.Clear</c>-reused pending buffers and the double-buffered
/// position swap allocate nothing per tick). The one known per-tick allocator is projectile spawning —
/// <c>projectiles.Add(new Projectile(...))</c> grows a <c>List&lt;Projectile&gt;</c>, and resolved shots are
/// only flagged <c>Active=false</c>, never removed, so the list grows unbounded over a long projectile-heavy
/// battle. That is a Slice-5 follow-up (pool/compact, keeping resolve order byte-identical); until then this
/// gate deliberately covers the melee loop only. See docs/build-log.md and docs/battlesim-build-plan.md.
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
}
