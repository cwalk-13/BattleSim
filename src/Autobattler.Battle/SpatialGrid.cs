namespace Autobattler.Battle;

/// <summary>
/// A uniform spatial-hash grid over unit positions (spec §9), the Slice-5 scale accelerator for the two
/// per-tick <b>radius queries</b> that are O(n²) naively: the movement <b>separation</b> nudge (neighbours
/// within 1.0 unit) and projectile <b>AoE</b> (enemies within <c>SplashRadius</c>). Nearest-enemy targeting
/// deliberately stays O(n²) (it re-picks only every <c>RetargetEveryTicks</c>; the agreed Slice-5 scope).
/// <para>
/// <b>Byte-identical to the naive reference — by construction.</b> A query returns a <em>superset</em> of
/// candidates (every item whose cell overlaps the query disc) which the caller filters with the <em>exact</em>
/// same predicate it used naively; candidates come back in ascending <c>SlotIndex</c> (the determinism
/// contract), and each item lives in exactly one cell so it is never double-counted. Cell size is therefore
/// a pure performance knob that cannot change a result — proven over random setups by
/// <c>GridEquivalenceTests</c>. Both consumers (separation sums, AoE writes per distinct target) are also
/// integer-additive and order-independent, so the result would hold even without the sort; the sort is kept
/// to honour the "sort grid candidates by SlotIndex" rule literally and guard any future order-dependent use.
/// </para>
/// <para>
/// <b>Allocation-free after construction.</b> All working arrays are allocated once (sized to the unit
/// ceiling and a bounded cell count) and reused by <see cref="Build"/>/<see cref="Query"/> every tick via
/// <c>Array.Clear</c>/<c>Array.Copy</c> — so a gridded steady state stays zero-alloc per tick (the efficiency
/// gate). Cell count is bounded by capping the grid at <see cref="MaxGridDim"/> cells per axis (cell size
/// grows with the arena), so memory is independent of arena size. Not hashed; rebuilt each tick from the
/// tick-start snapshot, so it holds no cross-run or cross-tick state.
/// </para>
/// </summary>
internal sealed class SpatialGrid
{
    // Cols/rows are capped here so the dense CSR arrays stay O(MaxGridDim²) regardless of arena size; when the
    // arena is larger than MaxGridDim cells of 1.0, the cell grows (coarser grid, more candidates per query,
    // still correct). 128 ⇒ ≤ 129² = 16 641 cells.
    private const int MaxGridDim = 128;

    private readonly int[] _counts;      // [maxCells]      per-cell population (transient, per Build)
    private readonly int[] _cellStart;   // [maxCells + 1]  CSR offsets: cell c owns _items[_cellStart[c].._cellStart[c+1])
    private readonly int[] _cursor;      // [maxCells]      scatter write-cursors (transient, per Build)
    private readonly int[] _items;       // [maxN]          alive item indices grouped by cell, ascending within a cell
    private readonly int[] _cellOf;      // [maxN]          cell index per item for this Build (-1 = dead/skipped)

    private long _cellRaw;               // cell size in Fx raw units
    private int _cols, _rows, _cellCount;

    public SpatialGrid(int maxN)
    {
        int maxCells = (MaxGridDim + 1) * (MaxGridDim + 1);
        _counts    = new int[maxCells];
        _cellStart = new int[maxCells + 1];
        _cursor    = new int[maxCells];
        _items     = new int[Math.Max(1, maxN)];
        _cellOf    = new int[Math.Max(1, maxN)];
    }

    /// <summary>Rebuild the grid over a position/alive snapshot (counting sort into cells). Dead items are
    /// omitted — they free their space, exactly as the naive loops skip them. Allocates nothing.</summary>
    public void Build(Vec2[] pos, bool[] alive, int n, Fx arenaW, Fx arenaH)
    {
        long maxDim = Math.Max(arenaW.Raw, arenaH.Raw);
        if (maxDim < Fx.Scale) maxDim = Fx.Scale;                        // at least one 1.0 cell
        // Square cell ≥ 1.0 (the separation unit), coarsened so cols/rows ≤ MaxGridDim.
        _cellRaw = Math.Max(Fx.Scale, (maxDim + MaxGridDim - 1) / MaxGridDim);
        _cols = (int)(arenaW.Raw / _cellRaw) + 1;
        _rows = (int)(arenaH.Raw / _cellRaw) + 1;
        if (_cols < 1) _cols = 1;
        if (_rows < 1) _rows = 1;
        _cellCount = _cols * _rows;

        Array.Clear(_counts, 0, _cellCount);
        for (int i = 0; i < n; i++)
        {
            if (!alive[i]) { _cellOf[i] = -1; continue; }
            int cx = Axis(pos[i].X.Raw, _cols);
            int cy = Axis(pos[i].Y.Raw, _rows);
            int c  = cy * _cols + cx;
            _cellOf[i] = c;
            _counts[c]++;
        }

        _cellStart[0] = 0;
        for (int c = 0; c < _cellCount; c++) _cellStart[c + 1] = _cellStart[c] + _counts[c];

        Array.Copy(_cellStart, _cursor, _cellCount);                     // write-cursors start at each cell's offset
        for (int i = 0; i < n; i++)                                      // scatter in ascending i ⇒ each cell's slice is ascending
        {
            int c = _cellOf[i];
            if (c >= 0) _items[_cursor[c]++] = i;
        }
    }

    /// <summary>Fill <paramref name="scratch"/> (caller-owned, length ≥ n) with the candidate item indices
    /// whose cell overlaps the disc of <paramref name="radius"/> around <paramref name="center"/>, in
    /// ascending <c>SlotIndex</c>; returns the count. Candidates are a superset of the true in-radius set —
    /// the caller applies the exact distance predicate. Allocates nothing.</summary>
    public int Query(Vec2 center, Fx radius, int[] scratch)
    {
        long r = radius.Raw;
        if (r < 0) r = 0;
        int loX = LoAxis(center.X.Raw - r);
        int hiX = HiAxis(center.X.Raw + r, _cols);
        int loY = LoAxis(center.Y.Raw - r);
        int hiY = HiAxis(center.Y.Raw + r, _rows);

        int count = 0;
        for (int cy = loY; cy <= hiY; cy++)
        {
            int rowBase = cy * _cols;
            for (int cx = loX; cx <= hiX; cx++)
            {
                int c = rowBase + cx;
                for (int k = _cellStart[c]; k < _cellStart[c + 1]; k++)
                    scratch[count++] = _items[k];
            }
        }
        Array.Sort(scratch, 0, count);                                   // ascending SlotIndex (determinism contract)
        return count;
    }

    private int Axis(long raw, int dim)
    {
        long a = raw / _cellRaw;
        if (a < 0) return 0;
        if (a >= dim) return dim - 1;
        return (int)a;
    }

    private int LoAxis(long raw)
    {
        if (raw <= 0) return 0;
        long a = raw / _cellRaw;
        return (int)a;                                                   // already ≥ 0; hi-clamp handled per-axis below
    }

    private int HiAxis(long raw, int dim)
    {
        if (raw < 0) return 0;
        long a = raw / _cellRaw;
        if (a >= dim) return dim - 1;
        return (int)a;
    }
}
