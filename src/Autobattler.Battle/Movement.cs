namespace Autobattler.Battle;

/// <summary>
/// Arena bounds a movement strategy clamps into (spec §6). Fixed-point; the min corner is (0,0) and the
/// max corner is (<see cref="W"/>, <see cref="H"/>). A tiny value type passed into <see cref="MoveContext"/>.
/// </summary>
public readonly struct ArenaBounds
{
    public readonly Fx W, H;
    public ArenaBounds(Fx w, Fx h) { W = w; H = h; }
}

/// <summary>
/// Read-only views of the battlefield a movement strategy may consult while computing ONE unit's step
/// (spec §6). They are <see cref="System.ReadOnlySpan{T}"/>s, so a strategy can read but never mutate
/// simulated state: the same-team neighbour SoA (for the separation nudge) and the living-structure
/// footprints (for the out-of-footprint clamp), plus the arena. Built once per tick over the tick-start
/// snapshot — never the half-written <c>next</c> buffer — so movement stays order-independent (spec §3/§4).
/// </summary>
internal readonly ref struct MoveContext
{
    public readonly ReadOnlySpan<Vec2> Pos;
    public readonly ReadOnlySpan<int>  Team;
    public readonly ReadOnlySpan<bool> Alive;
    public readonly ReadOnlySpan<Vec2> SPos;
    public readonly ReadOnlySpan<Fx>   SRadius;
    public readonly ReadOnlySpan<bool> SAlive;
    public readonly ArenaBounds Arena;

    // Optional Slice-5 spatial grid for the separation neighbour query, built this tick over the tick-start
    // snapshot (the same positions <see cref="Pos"/> wraps). When null, separation falls back to the O(n²)
    // scan — the two are byte-identical (the grid is a candidate accelerator only). GridScratch is a
    // caller-owned reusable buffer (length ≥ unit count) the query fills; sharing it keeps the path zero-alloc.
    public readonly SpatialGrid? Grid;
    public readonly int[]? GridScratch;

    public MoveContext(
        ReadOnlySpan<Vec2> pos, ReadOnlySpan<int> team, ReadOnlySpan<bool> alive,
        ReadOnlySpan<Vec2> sPos, ReadOnlySpan<Fx> sRadius, ReadOnlySpan<bool> sAlive, ArenaBounds arena,
        SpatialGrid? grid = null, int[]? gridScratch = null)
    {
        Pos = pos; Team = team; Alive = alive;
        SPos = sPos; SRadius = sRadius; SAlive = sAlive; Arena = arena;
        Grid = grid; GridScratch = gridScratch;
    }
}

/// <summary>
/// A pluggable movement model (spec §3/§6). Given a unit's current position, its already-resolved target
/// point and the distance to stop short at (<paramref name="stopAt"/> — <c>Range</c> for a unit target,
/// <c>Range + Radius</c> for a structure, decided by the caller), it returns the unit's next position for
/// this tick. <b>Fully deterministic — NO RNG:</b> once real combat lands the sim stream feeds damage
/// variance, never movement (spec §3). The loop makes no 2-D assumption beyond this return, so the
/// constrained <see cref="Lane"/> / <see cref="Side1D"/> drop-ins work against the identical seam.
/// </summary>
internal interface IMovementStrategy
{
    Vec2 NextPosition(int i, Vec2 current, Vec2 target, bool hasTarget, Fx speed, Fx stopAt, in MoveContext ctx);

    /// <summary>Select the strategy for a <see cref="MovementModel"/> (a switch, never a Dictionary; the
    /// instances are stateless singletons, so selection allocates nothing). v1 ships <see cref="Free2D"/>;
    /// Lane / Side1D are compiled-in constrained stubs.</summary>
    internal static IMovementStrategy For(MovementModel model) => model switch
    {
        MovementModel.Lane   => Lane.Instance,
        MovementModel.Side1D => Side1D.Instance,
        _                    => Free2D.Instance,       // Free2D is v1's default
    };
}

/// <summary>
/// v1 movement (spec §6): steer straight toward the target and stop at <c>stopAt</c>; add a capped
/// same-team separation nudge (so sprites don't fully stack); clamp into the arena; then clamp out of
/// living structure footprints (applied LAST, so the hashed/asserted post-move snapshot never has a living
/// unit strictly inside a living structure's disc). No boids, no pathfinding, no physics — and no RNG.
/// </summary>
internal sealed class Free2D : IMovementStrategy
{
    public static readonly Free2D Instance = new();
    private Free2D() { }

    // Authored fixed-point constant, converted ONCE (never via FromDouble inside the tick loop).
    private static readonly Fx SeparationCap = Fx.FromDouble(0.05);

    // The separation influence radius: neighbours strictly within 1.0 unit push apart (the predicate below is
    // lenSq < Fx.Scale). The grid query uses this radius to gather the candidate superset.
    private static readonly Fx SeparationRadius = Fx.FromInt(1);

    public Vec2 NextPosition(int i, Vec2 current, Vec2 target, bool hasTarget, Fx speed, Fx stopAt, in MoveContext ctx)
    {
        Vec2 step = hasTarget ? current.AdvanceToRange(target, speed, stopAt) : current;
        step += Separation(i, in ctx);
        step  = step.Clamp(ctx.Arena.W, ctx.Arena.H);
        step  = ClampOutOfStructures(step, ctx.SPos, ctx.SRadius, ctx.SAlive);
        return step;
    }

    /// <summary>Capped push AWAY from nearby LIVING same-team units within 1.0 unit, iterating ascending
    /// SlotIndex (spec §6 separation nudge — "so sprites don't fully stack"). For each such neighbour k the
    /// push gains a step of magnitude <see cref="SeparationCap"/> along (pos[i] − pos[k]), i.e. directly away
    /// from k; the per-tick sum is what spreads a crowd. Reads the tick-start snapshot, so it is independent
    /// of any other unit's move this tick, and iterates by SlotIndex, so it is order-deterministic. Dead
    /// units free their space (skipped).
    /// <para>
    /// Slice-4 hardening fix: Slices 0–3 computed <c>d.StepToward(origin, cap) * -1</c>, which is
    /// <c>−d + unit(d)·cap</c> — dominated by <c>−d</c>, so it pulled same-team units TOGETHER (two units
    /// 0.4 apart collapsed to coincident), the exact opposite of the spec. The correct capped away-push is
    /// <c>origin.StepToward(d, cap) = unit(d)·cap</c>. No pinned golden has a same-team adjacency, so this
    /// does not move them; it does change the (unpinned, property-asserted) determinism-gate trajectories.
    /// </para>
    /// <para>
    /// Slice-5 scale: when a <see cref="SpatialGrid"/> is supplied (large battles, spec §9) the same-team
    /// neighbours within 1.0 are gathered from the grid instead of scanned O(n²). The grid returns candidates
    /// in ascending <c>SlotIndex</c>, so the summation order — and thus the fixed-point result — is identical
    /// to the naive 0..n scan; the per-candidate predicate is byte-for-byte the same. Proven byte-identical by
    /// <c>GridEquivalenceTests</c>.
    /// </para></summary>
    private static Vec2 Separation(int i, in MoveContext ctx)
    {
        var push   = new Vec2(Fx.Zero, Fx.Zero);
        var origin = new Vec2(Fx.Zero, Fx.Zero);
        var pos    = ctx.Pos;
        var team   = ctx.Team;
        var alive  = ctx.Alive;

        if (ctx.Grid is { } grid && ctx.GridScratch is { } scratch)
        {
            int count = grid.Query(pos[i], SeparationRadius, scratch);  // candidate superset, ascending SlotIndex
            for (int qi = 0; qi < count; qi++)
            {
                int k = scratch[qi];
                if (k == i || !alive[k] || team[k] != team[i]) continue;
                var d = pos[i] - pos[k];
                long lenSq = d.LenSq.Raw;
                if (lenSq < Fx.Scale && lenSq > 0)
                    push += origin.StepToward(d, SeparationCap);
            }
            return push;
        }

        for (int k = 0; k < pos.Length; k++)                            // naive O(n²) reference (small battles)
        {
            if (k == i || !alive[k] || team[k] != team[i]) continue;   // dead units free their space
            var d = pos[i] - pos[k];                                    // from neighbour k toward unit i
            long lenSq = d.LenSq.Raw;                                   // 0 < lenSq < 1.0  (raw: 0 < lenSq < Scale)
            if (lenSq < Fx.Scale && lenSq > 0)
                push += origin.StepToward(d, SeparationCap);            // capped step AWAY from k (unit(d)·cap)
        }
        return push;
    }

    /// <summary>Push a point out of every LIVING structure footprint (a disc of Radius), iterating ascending
    /// SlotIndex (spec §6 "clamp out of structure footprints"; no pathfinding). A point strictly inside a
    /// disc is projected onto the circle boundary; a coincident point is pushed +X by Radius (deterministic).
    /// Fixed-point truncation can leave the result a hair inside, so footprint assertions allow a small
    /// tolerance. Dead structures free their footprint (skipped). <b>Internal</b> so the Slice-6 spawn path
    /// (<c>BattleSim</c>) can place a freshly-summoned unit out of footprints with the identical rule.</summary>
    internal static Vec2 ClampOutOfStructures(Vec2 pt, ReadOnlySpan<Vec2> sPos, ReadOnlySpan<Fx> sRadius, ReadOnlySpan<bool> sAlive)
    {
        for (int s = 0; s < sPos.Length; s++)
        {
            if (!sAlive[s]) continue;
            Fx r = sRadius[s];
            if (!(r > Fx.Zero)) continue;
            Vec2 d      = pt - sPos[s];
            long distSq = d.LenSq.Raw;
            long rSq    = (r * r).Raw;
            if (distSq >= rSq) continue;                 // outside or exactly on the boundary ⇒ leave
            if (distSq <= 0)
            {
                Fx pushedX = sPos[s].X + r;              // coincident centre: deterministic +X push (hoisted)
                pt = new Vec2(pushedX, sPos[s].Y);
            }
            else
            {
                pt = sPos[s].StepToward(pt, r);          // project onto the circle boundary
            }
        }
        return pt;
    }
}

/// <summary>
/// Lane movement (spec §6 "designed-for drop-in", not a tuned v1 model): a unit's x is pinned to its
/// column and it advances only along y toward the target, stopping at <c>stopAt</c>. Deliberately a STUB —
/// it exists to prove that the loop, targeting and combat assume no 2-D freedom beyond the strategy's
/// return (1-D = constrained 2-D, same core). No separation; deterministic; terminating.
/// </summary>
internal sealed class Lane : IMovementStrategy
{
    public static readonly Lane Instance = new();
    private Lane() { }

    public Vec2 NextPosition(int i, Vec2 current, Vec2 target, bool hasTarget, Fx speed, Fx stopAt, in MoveContext ctx)
    {
        if (!hasTarget) return current;
        var colTarget = new Vec2(current.X, target.Y);          // advance only along the column (same x)
        Vec2 stepped  = current.AdvanceToRange(colTarget, speed, stopAt);
        Vec2 clamped  = stepped.Clamp(ctx.Arena.W, ctx.Arena.H);
        return new Vec2(current.X, clamped.Y);                   // x stays pinned — no 2-D leak
    }
}

/// <summary>
/// Side1D movement (spec §6 "designed-for drop-in", not a tuned v1 model): movement on one axis — a unit's
/// y is pinned and it advances only along x toward the target, stopping at <c>stopAt</c>. The mirror of
/// <see cref="Lane"/>; also a STUB proving the seam is model-agnostic. Deterministic; terminating.
/// </summary>
internal sealed class Side1D : IMovementStrategy
{
    public static readonly Side1D Instance = new();
    private Side1D() { }

    public Vec2 NextPosition(int i, Vec2 current, Vec2 target, bool hasTarget, Fx speed, Fx stopAt, in MoveContext ctx)
    {
        if (!hasTarget) return current;
        var rowTarget = new Vec2(target.X, current.Y);          // advance only along the row (same y)
        Vec2 stepped  = current.AdvanceToRange(rowTarget, speed, stopAt);
        Vec2 clamped  = stepped.Clamp(ctx.Arena.W, ctx.Arena.H);
        return new Vec2(clamped.X, current.Y);                   // y stays pinned — no 2-D leak
    }
}
