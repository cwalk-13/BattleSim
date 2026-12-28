using System.Collections.Immutable;
using Autobattler.Battle;
using Autobattler.Battle.Cli;

namespace Autobattler.Battle.Tests;

/// <summary>
/// The TRACE/REPLAY EQUIVALENCE GATE (trace-replay-plan §5) — the deliverable that proves
/// <see cref="BattleSim.ResolveTraced"/> is the ONE authoritative <see cref="BattleSim.Resolve"/> loop with a
/// read-only recorder bolted on, not a second simulation. For every setup in a broad corpus it asserts that
/// <c>ResolveTraced(setup).Result</c> is <b>byte-identical</b> to <c>Resolve(setup)</c> across the <em>full</em>
/// <see cref="BattleResult"/> (hash, outcome, tick count, breach count, and every unit/structure fate) — so the
/// trace is a pure additive side output that never perturbs the sim or the <c>FinalStateHash</c>.
/// <para>
/// This is the hard-reject guard for the v1.1 trace seam: if any recorder hook so much as reordered a loop,
/// touched sim state, or drew from a PRNG, a traced result would diverge and this gate would redden. It also
/// pins the traced path against the three repo goldens, and sanity-checks the eyes-only side output: frame
/// count, event-tick ranges, and the Breached-event ⟺ <see cref="BattleResult.PlayerLifeDamage"/> reconciliation
/// (the renderer's free cross-check). The corpus mixes melee crowds + structures + damage-variance
/// (<see cref="Scenarios.MakeSetup"/>), summoners/producers/recursion (<see cref="Scenarios.MakeSummonerSetup"/>),
/// and a ranged/AoE/armed-tower fuzz so every recorder hook (Frame / Fired / Hit / Died / Breached / Spawned) is
/// actually exercised.
/// </para>
/// </summary>
public class TracedEquivalenceTests
{
    // ----- the core assertion: ResolveTraced(setup).Result is byte-identical to Resolve(setup) -----

    private static void AssertTracedEquivalent(BattleSetup setup)
    {
        var expected = BattleSim.Resolve(setup);
        var replay = BattleSim.ResolveTraced(setup);
        AssertResultsIdentical(expected, replay.Result);
        AssertReplaySane(replay);
    }

    private static void AssertResultsIdentical(BattleResult expected, BattleResult actual)
    {
        // The headline byte-identity: same seed → same digest and same scalar re-entry.
        Assert.Equal(expected.FinalStateHash, actual.FinalStateHash);
        Assert.Equal(expected.Outcome, actual.Outcome);
        Assert.Equal(expected.TicksElapsed, actual.TicksElapsed);
        Assert.Equal(expected.PlayerLifeDamage, actual.PlayerLifeDamage);

        // Per-entity fates element-wise (record '==' is reference-based for the ImmutableArray fields, so the
        // sequences must be walked — and the field-level walk is the stronger byte-identity check anyway).
        Assert.Equal(expected.UnitFates.Length, actual.UnitFates.Length);
        for (int i = 0; i < expected.UnitFates.Length; i++)
        {
            var e = expected.UnitFates[i];
            var a = actual.UnitFates[i];
            Assert.Equal(e.SlotIndex, a.SlotIndex);
            Assert.Equal(e.Disposition, a.Disposition);
            Assert.Equal(e.RemainingHp, a.RemainingHp);
            Assert.Equal(e.Kills, a.Kills);
        }

        Assert.Equal(expected.StructureFates.Length, actual.StructureFates.Length);
        for (int i = 0; i < expected.StructureFates.Length; i++)
        {
            var e = expected.StructureFates[i];
            var a = actual.StructureFates[i];
            Assert.Equal(e.SlotIndex, a.SlotIndex);
            Assert.Equal(e.Survived, a.Survived);
            Assert.Equal(e.RemainingHp, a.RemainingHp);
        }
    }

    // Light sanity on the eyes-only side output — NOT a verification path (only .Result is authoritative), but
    // the structural invariants the schema promises and a renderer relies on.
    private static void AssertReplaySane(BattleReplay replay)
    {
        var r = replay.Result;

        // One opening-formation frame, then one settled frame per simulated tick.
        Assert.Equal(1 + r.TicksElapsed, replay.Header.FrameCount);
        Assert.Equal(replay.Header.FrameCount, replay.Frames.Length);
        Assert.Equal(r.FinalStateHash, replay.Header.FinalStateHash);
        Assert.Equal(r.TicksElapsed, replay.Header.TicksElapsed);

        // Every event happens during a real tick transition Frames[t] → Frames[t+1], so t ∈ [0, TicksElapsed).
        foreach (var e in replay.Events)
            Assert.True(e.Tick >= 0 && e.Tick < r.TicksElapsed,
                $"replay event tick {e.Tick} outside [0,{r.TicksElapsed})");

        // The Breached event stream reconciles exactly with the authoritative breach count (§10 free check).
        int breached = 0;
        foreach (var e in replay.Events)
            if (e.Kind == ReplayEventKind.Breached) breached++;
        Assert.Equal(r.PlayerLifeDamage, breached);

        // Frame views are internally coherent (present-region counts are non-negative and match the offsets).
        for (int k = 0; k < replay.Frames.Length; k++)
            Assert.True(replay.Frames[k].UnitCount >= 0, $"frame {k} has negative unit count");
    }

    // =======================================================================================================
    //  Corpus 1 — the three repo goldens: traced result byte-identical AND still the pinned digest.
    // =======================================================================================================

    // GoldenHashTests is the single source of truth for these VALUES; they are duplicated here only so the gate
    // can prove the TRACED path reproduces them bit-for-bit. If a slice ever legitimately re-pins a golden,
    // update it in GoldenHashTests AND here (this will redden first, which is the intended tripwire).
    private const string OneVsOneGolden      = "e91411625c4cfeae3043df257bb4950e8a1434173df2a1270a1aa69adab4d325";
    private const string MutualKillGolden    = "36a2cf1b6b1b5c1a91b59d5b6517f503127d582ba5e9799d87e223d56368ba8a";
    private const string CapitalBreachGolden = "747253afc6bd3e6d3e0978dcc36ca89d4dfaa7e70809a3f4ade372aca34f11eb";

    private static UnitStats Melee(long hp, long atk, int cd, double range = 2.0, double speed = 0.5) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static BattleParams P(int maxTicks) => new(
        20, maxTicks, 600, Fx.FromDouble(100), Fx.FromDouble(100), 200,
        MovementModel.Free2D, TargetingRule.NearestSticky, 5);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "golden", 1, s);

    private static StructureSpec S(int slot, int team, double x, double y, double r, long hp, bool castle) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), Fx.FromDouble(r), hp, castle, null);

    private static BattleSetup OneVsOne() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(100, 30, 5)), U(1, 1, 11, 10, Melee(100, 20, 5))),
        ImmutableArray<StructureSpec>.Empty, P(30));

    private static BattleSetup MutualKill() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(30, 30, 5)), U(1, 1, 11, 10, Melee(30, 30, 5))),
        ImmutableArray<StructureSpec>.Empty, P(10));

    private static BattleSetup CapitalBreach() => new(1UL, "golden",
        ImmutableArray.Create(U(1, 1, 54, 50, Melee(100, 0, 5))),
        ImmutableArray.Create(S(0, 0, 50, 50, 3, 100, castle: true)),
        P(10));

    [Fact]
    public void Goldens_TracedResult_ByteIdentical_And_StillPinned()
    {
        var cases = new (BattleSetup Setup, string Golden)[]
        {
            (OneVsOne(), OneVsOneGolden),
            (MutualKill(), MutualKillGolden),
            (CapitalBreach(), CapitalBreachGolden),
        };
        foreach (var (setup, golden) in cases)
        {
            AssertTracedEquivalent(setup);
            Assert.Equal(golden, BattleSim.ResolveTraced(setup).Result.FinalStateHash);
        }
    }

    // =======================================================================================================
    //  Corpus 2 — the melee-crowd fuzz (the Gate-3 corpus: 40 units + castles + 25% damage variance, 500 seeds).
    // =======================================================================================================

    [Fact]
    public void MeleeCrowdCorpus_TracedResult_ByteIdentical()
    {
        for (int i = 0; i < 500; i++)
            AssertTracedEquivalent(Scenarios.MakeSetup((ulong)(1000 + i)));
    }

    // =======================================================================================================
    //  Corpus 3 — the summoner setup (producer barracks + recursive unit-summoner): exercises the Spawned hook.
    // =======================================================================================================

    [Fact]
    public void SummonerCorpus_TracedResult_ByteIdentical()
    {
        for (ulong seed = 0; seed < 40; seed++)
            AssertTracedEquivalent(Scenarios.MakeSummonerSetup(seed));
    }

    // =======================================================================================================
    //  Corpus 4 — a ranged / AoE / armed-tower fuzz, so the Fired, projectile-resolve Hit, AoE Hit and tower
    //  hooks are all covered (MakeSetup/MakeSummonerSetup are melee-only). Mirrors the InvariantFuzz
    //  RandomRosters shape; generated with Pcg32 (never System.Random) so the corpus is reproducible.
    // =======================================================================================================

    [Fact]
    public void RangedAoEFuzzCorpus_TracedResult_ByteIdentical()
    {
        const int arena = 50;
        for (int s = 0; s < 250; s++)
        {
            var rng = Pcg32.Seed((ulong)(120_000 + s), 11);
            int n = 2 + Below(ref rng, 11);                // 2..12 units
            int maxTicks = 40 + Below(ref rng, 160);       // 40..199

            var units = ImmutableArray.CreateBuilder<UnitSpec>(n);
            for (int i = 0; i < n; i++)
            {
                int team = Below(ref rng, 2);
                long hp = 1 + Below(ref rng, 200);
                long atk = Below(ref rng, 51);             // 0..50
                int cd = 1 + Below(ref rng, 20);
                bool ranged = Below(ref rng, 2) == 1;      // mix melee + ranged/AoE
                var stats = new UnitStats(
                    hp, atk, cd,
                    Range: Fx.FromDouble(ranged ? 5.0 + Unit(ref rng) * 20.0 : 0.5 + Unit(ref rng) * 4.5),
                    Speed: Fx.FromDouble(0.1 + Unit(ref rng) * 1.4),
                    Attack: ranged ? AttackKind.Projectile : AttackKind.Melee,
                    ProjectileSpeed: Fx.FromDouble(ranged ? 1.0 + Unit(ref rng) * 49.0 : 0.0),  // >0 avoids /0
                    SplashRadius: Fx.FromDouble(ranged ? Unit(ref rng) * 4.0 : 0.0));           // 0 = point hit
                var pos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                units.Add(new UnitSpec(i, team, pos, "fuzz", 1, stats));
            }

            // 0..3 structures: castles / inert walls / armed towers, per team — covers structure Hit, the
            // Capital breach, and armed-tower Fired/Hit under the equivalence gate.
            int ns = Below(ref rng, 4);
            var structs = ImmutableArray.CreateBuilder<StructureSpec>(ns);
            for (int si = 0; si < ns; si++)
            {
                int sTeam = Below(ref rng, 2);
                long sHp = 1 + Below(ref rng, 500);
                bool isCastle = Below(ref rng, 3) == 0;
                bool armed = Below(ref rng, 2) == 1;
                var sRadius = Fx.FromDouble(0.5 + Unit(ref rng) * 3.0);
                var sPos = new Vec2(Fx.FromDouble(Unit(ref rng) * arena), Fx.FromDouble(Unit(ref rng) * arena));
                UnitStats? weapon = null;
                if (armed)
                {
                    long watk = 1 + Below(ref rng, 30);
                    int wcd = 1 + Below(ref rng, 20);
                    bool wProj = Below(ref rng, 2) == 1;
                    weapon = new UnitStats(
                        MaxHp: 1, Atk: watk, CooldownTicks: wcd,
                        Range: Fx.FromDouble(3.0 + Unit(ref rng) * 20.0), Speed: Fx.Zero,
                        Attack: wProj ? AttackKind.Projectile : AttackKind.Melee,
                        ProjectileSpeed: Fx.FromDouble(1.0 + Unit(ref rng) * 49.0),
                        SplashRadius: Fx.FromDouble(Unit(ref rng) * 4.0));
                }
                structs.Add(new StructureSpec(si, sTeam, sPos, sRadius, sHp, isCastle, weapon));
            }

            int variancePct = Below(ref rng, 51);
            var p = new BattleParams(
                TickHz: 20, MaxTicks: maxTicks, SuddenDeathTick: 600,
                ArenaW: Fx.FromDouble(arena), ArenaH: Fx.FromDouble(arena), UnitCeiling: 200,
                Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky, RetargetEveryTicks: 5,
                DamageVariancePct: variancePct);

            var setup = new BattleSetup((ulong)(1_777 + s), "fuzz", units.MoveToImmutable(), structs.MoveToImmutable(), p);

            AssertTracedEquivalent(setup);
        }
    }

    // Traced-path reproducibility: ResolveTraced is itself deterministic (two traces of the same setup produce
    // the same authoritative result), so the recorder never introduces run-to-run variation.
    [Fact]
    public void TracedPath_IsReproducible()
    {
        var setup = Scenarios.MakeSetup(7);
        var a = BattleSim.ResolveTraced(setup).Result;
        var b = BattleSim.ResolveTraced(setup).Result;
        AssertResultsIdentical(a, b);
    }

    private static int Below(ref RngState s, uint bound)
    {
        var (ns, v) = Pcg32.NextBelow(s, bound);
        s = ns;
        return (int)v;
    }

    private static double Unit(ref RngState s)       // uniform in [0,1)
    {
        var (ns, v) = Pcg32.Next(s);
        s = ns;
        return v / 4294967296.0;
    }
}
