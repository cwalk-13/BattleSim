using System.Collections.Immutable;
using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

/// <summary>
/// Slice 4 — the pluggable <c>IMovementStrategy</c> seam (spec §6). Free2D is v1; Lane / Side1D are
/// constrained drop-ins. These prove (a) nothing in the loop / targeting / combat assumes 2-D freedom beyond
/// the strategy's return — swapping the strategy constrains movement to one axis with no other change — and
/// (b) Free2D's separation nudge now spreads a crowd (capped, ascending-SlotIndex, deterministic).
/// </summary>
public class MovementStrategyTests
{
    private static UnitStats M(long hp, long atk, int cd, double range, double speed) =>
        new(hp, atk, cd, Fx.FromDouble(range), Fx.FromDouble(speed), AttackKind.Melee, Fx.Zero, Fx.Zero);

    private static UnitSpec U(int slot, int team, double x, double y, UnitStats s) =>
        new(slot, team, new Vec2(Fx.FromDouble(x), Fx.FromDouble(y)), "move", 1, s);

    private static BattleParams P(int ticks, MovementModel mv) => new(
        20, ticks, 600, Fx.FromDouble(50), Fx.FromDouble(50), 200, mv, TargetingRule.NearestSticky, 5);

    // A harmless chaser (speed 2, atk 0) pursuing a static harmless enemy OFF its column/row at (40,40), so a
    // 2-D model moves on both axes while a 1-D model must pin one. Nobody dies ⇒ runs the full 5 ticks.
    private static BattleSetup Chase(MovementModel mv) => new(
        1UL, "move",
        ImmutableArray.Create(
            U(0, 0, 10.0, 10.0, M(1000, 0, 100, 1.0, 2.0)),
            U(1, 1, 40.0, 40.0, M(1000, 0, 100, 1.0, 0.0))),
        ImmutableArray<StructureSpec>.Empty, P(5, mv));

    // Free2D control: the chaser advances on BOTH axes toward (40,40) — so the 1-D pins below are meaningful.
    [Fact]
    public void Free2D_MovesOnBothAxes()
    {
        var (_, st) = BattleSim.ResolveWithState(Chase(MovementModel.Free2D));
        Assert.True(st.Pos[0].X.V > 10.0, "Free2D should advance x");
        Assert.True(st.Pos[0].Y.V > 10.0, "Free2D should advance y");
    }

    // No 2-D leak (Lane): x is pinned to the unit's column; only y advances toward the target. Same loop,
    // same targeting, same combat — only the strategy differs.
    [Fact]
    public void Lane_PinsX_AdvancesTowardTargetY()
    {
        var (_, st) = BattleSim.ResolveWithState(Chase(MovementModel.Lane));
        Assert.Equal(Fx.FromDouble(10.0).Raw, st.Pos[0].X.Raw);     // x stays EXACTLY on the column
        Assert.True(st.Pos[0].Y.V > 10.0, "Lane should advance y toward the target");
    }

    // No 2-D leak (Side1D): the mirror — y is pinned; only x advances.
    [Fact]
    public void Side1D_PinsY_AdvancesTowardTargetX()
    {
        var (_, st) = BattleSim.ResolveWithState(Chase(MovementModel.Side1D));
        Assert.Equal(Fx.FromDouble(10.0).Raw, st.Pos[0].Y.Raw);     // y stays EXACTLY on the row
        Assert.True(st.Pos[0].X.V > 10.0, "Side1D should advance x toward the target");
    }

    // Separation (spec §6): two LIVING same-team units 0.4 apart push APART — symmetrically (lower slot to −x,
    // higher to +x), capped (they settle just past the 1.0 threshold rather than flying apart), deterministic.
    // A far static harmless enemy keeps both sides undefeated so the battle runs; the pair's huge range keeps
    // them "in range" (no chase), isolating the separation nudge as the only mover.
    private static BattleSetup SepPair() => new(
        1UL, "sep",
        ImmutableArray.Create(
            U(0, 0, 20.0, 20.0, M(1000, 0, 100, 100.0, 1.0)),
            U(1, 0, 20.4, 20.0, M(1000, 0, 100, 100.0, 1.0)),
            U(2, 1, 45.0, 45.0, M(1000, 0, 100, 1.0, 0.0))),
        ImmutableArray<StructureSpec>.Empty, P(10, MovementModel.Free2D));

    [Fact]
    public void Separation_PushesSameTeamUnitsApart_Capped_AndDeterministic()
    {
        var setup = SepPair();
        var (r, st) = BattleSim.ResolveWithState(setup);

        double x0 = st.Pos[0].X.V, x1 = st.Pos[1].X.V;
        double dx = x1 - x0;
        Assert.True(x0 < 20.0, $"lower-slot unit should be pushed toward −x, got {x0}");
        Assert.True(x1 > 20.4, $"higher-slot unit should be pushed toward +x, got {x1}");
        Assert.True(dx > 0.4, $"units should end farther apart than 0.4, got {dx}");   // pushed APART
        Assert.True(dx < 1.5, $"separation is capped; should settle near 1.0, got {dx}"); // capped, not flung
        Assert.Equal(20.0, st.Pos[0].Y.V, 3);                                             // nudge is x-only here
        Assert.Equal(20.0, st.Pos[1].Y.V, 3);

        Assert.Equal(r.FinalStateHash, BattleSim.Resolve(setup).FinalStateHash);          // deterministic
    }
}
