using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Golden-hash regression (spec §12 / build plan): the <c>FinalStateHash</c> of frozen, fully-specified
/// scenarios is pinned in-repo. Hash STABILITY must always hold; the pinned VALUES change only when a
/// slice legitimately changes battle results, and only re-pinned deliberately with a one-line justification.
/// <para>
/// Re-pinned in Slice 6 (mid-battle summoning): the canonical hash layout gained two per-summoner fields —
/// <c>spawnCooldown</c> and <c>spawnedSoFar</c> — appended to EVERY unit's and structure's block (they read 0
/// for these non-summoner scenarios, but the extra bytes move the digest). This is a pure LAYOUT re-pin: the
/// three scenarios' observable outcomes are byte-identical to the prior (wave-defense) run — still asserted in
/// CombatTests / WaveDefenseTests — and none of them summons. (Prior wave-defense values were OneVsOne
/// 13f3…1484, MutualKill 1d4e…459c, CapitalBreach 1544…ae8e.)
/// </para>
/// </summary>
public class GoldenHashTests
{
    private static UnitStats Melee(long hp, long atk, int cd, double range = 2.0, double speed = 0.5) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.FromDouble(0), Fx.FromDouble(0));

    private static BattleParams P(int maxTicks) => new(
        20, maxTicks, 600, Fx.FromDouble(100), Fx.FromDouble(100), 200,
        MovementModel.Free2D, TargetingRule.NearestSticky, 5);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "golden", 1, s);

    private static StructureSpec S(int slot, int team, double x, double y, double r, long hp, bool castle) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), Fx.FromDouble(r), hp, castle, null);

    // Frozen 1v1 (Cleared, A ends at 20 hp, 16 ticks). See CombatTests.OneVsOne_ExactWinner_Hp_And_Tick.
    // NO structures ⇒ the structure hash block is empty ⇒ these goldens are byte-identical to pre-Slice-3.
    private static BattleSetup OneVsOne() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(100, 30, 5)), U(1, 1, 11, 10, Melee(100, 20, 5))),
        ImmutableArray<StructureSpec>.Empty, P(30));

    // Frozen mutual kill (Cleared, both die tick 0). See CombatTests.MutualKill_BothDie_OrderIndependent.
    private static BattleSetup MutualKill() => new(1UL, "golden",
        ImmutableArray.Create(U(0, 0, 10, 10, Melee(30, 30, 5)), U(1, 1, 11, 10, Melee(30, 30, 5))),
        ImmutableArray<StructureSpec>.Empty, P(10));

    // Frozen Capital-breach battle (Breached, PlayerLifeDamage 1): a lone attacker (team B) advances into
    // the defender's indestructible Capital and breaches it. The structure-bearing golden — it pins the hash
    // layout with an INDESTRUCTIBLE structure (sHp stays MaxHp, sAlive stays true) plus a breached (removed)
    // attacker. See WaveDefenseTests. (Replaces the retired symmetric CastleFall scenario.)
    private static BattleSetup CapitalBreach() => new(1UL, "golden",
        ImmutableArray.Create(
            U(1, 1, 54, 50, Melee(100, 0, 5))),            // attacker advances to the Capital and breaches
        ImmutableArray.Create(
            S(0, 0, 50, 50, 3, 100, castle: true)),        // defender Capital (indestructible objective)
        P(10));

    // Re-pinned in Slice 6 (mid-battle summoning). Justification: the hash layout gained the two per-summoner
    // fields (spawnCooldown, spawnedSoFar) on every unit AND structure block (summoning-spec §3); they are 0
    // here (no summoners), but the added bytes change the digest — a LAYOUT re-pin, not a behavior change.
    // Outcomes are byte-identical to the wave-defense run and still asserted in CombatTests/WaveDefenseTests;
    // variance is OFF in all three ⇒ zero sim draws. Prior values: OneVsOne 13f3…1484, MutualKill 1d4e…459c,
    // CapitalBreach 1544…ae8e.
    private const string OneVsOneGolden     = "e91411625c4cfeae3043df257bb4950e8a1434173df2a1270a1aa69adab4d325";
    private const string MutualKillGolden   = "36a2cf1b6b1b5c1a91b59d5b6517f503127d582ba5e9799d87e223d56368ba8a";
    private const string CapitalBreachGolden = "747253afc6bd3e6d3e0978dcc36ca89d4dfaa7e70809a3f4ade372aca34f11eb";

    [Fact]
    public void OneVsOne_GoldenHash_Stable() =>
        Assert.Equal(OneVsOneGolden, BattleSim.Resolve(OneVsOne()).FinalStateHash);

    [Fact]
    public void MutualKill_GoldenHash_Stable() =>
        Assert.Equal(MutualKillGolden, BattleSim.Resolve(MutualKill()).FinalStateHash);

    [Fact]
    public void CapitalBreach_GoldenHash_Stable() =>
        Assert.Equal(CapitalBreachGolden, BattleSim.Resolve(CapitalBreach()).FinalStateHash);

    // -------------------------------------------------------------------------------------------------------
    //  Combat-contract-version guard (trace-replay-plan §6 addendum). BattleSim.CombatContractVersion is a
    //  downstream consumer's COMBAT-identity tag — separate from the package SemVer — so it must bump IFF the
    //  combat/hash contract changes, i.e. iff a golden re-pins. This guard makes that mechanical.
    //
    //  The ledger is APPEND-ONLY, one row per combat-rev, each pinning the golden set that rev produces (never
    //  edit a past row — same discipline as the build log). The guard asserts (a) CombatContractVersion equals
    //  the HEAD row's rev and (b) the head row's goldens still reproduce live. So a real combat change moves a
    //  live hash ⇒ (b) reddens ⇒ the only correct fix is to APPEND a new (rev+1, newGoldens) row ⇒ the head rev
    //  rises ⇒ (a) then forces CombatContractVersion to be bumped in lockstep. Conversely, bumping the const
    //  without appending a row reddens (a). That is the "bump iff goldens re-pin" rule with teeth.
    // -------------------------------------------------------------------------------------------------------
    private static readonly (int Rev, string OneVsOne, string MutualKill, string CapitalBreach)[] ContractLedger =
    {
        (1, OneVsOneGolden, MutualKillGolden, CapitalBreachGolden),   // combat-rev 1 — the v1.0.0 / v1.1.0 contract
    };

    [Fact]
    public void CombatContractVersion_MatchesLedgerHead_AndLedgerReproduces()
    {
        var head = ContractLedger[^1];
        int declaredRev = BattleSim.CombatContractVersion;        // via a local (not a bare const) so xUnit2000 stays quiet
        Assert.Equal(head.Rev, declaredRev);                                                  // const == latest combat-rev
        Assert.Equal(head.OneVsOne, BattleSim.Resolve(OneVsOne()).FinalStateHash);            // head row still the live
        Assert.Equal(head.MutualKill, BattleSim.Resolve(MutualKill()).FinalStateHash);        // combat identity — a combat
        Assert.Equal(head.CapitalBreach, BattleSim.Resolve(CapitalBreach()).FinalStateHash);  // change forces a new row
    }
}
