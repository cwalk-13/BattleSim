using System.Collections.Immutable;

namespace Autobattler.Battle;

// ===========================================================================================================
//  Trace / replay — the RENDERING-ONLY side output of BattleSim.ResolveTraced (spec §10).
//
//  Everything here is EYES-ONLY. It is produced by a read-only recorder bolted onto the one authoritative
//  Resolve loop (BattleSim.ResolveCore<TRec>); it never feeds back into the sim, never draws from a PRNG, and
//  is ABSENT from Resolve and from the FinalStateHash. ResolveTraced(setup).Result is byte-identical to
//  Resolve(setup) — the equivalence gate (TracedEquivalenceTests) pins that. Positions are f32 RENDER values
//  (converted from Fx only at this boundary); only BattleReplay.Result is ever authoritative / verifiable.
//  See docs/trace-replay-plan.md.
// ===========================================================================================================

/// <summary>The kind of a cosmetic <see cref="ReplayEvent"/> (spec §10). Melee attacks emit a single
/// <see cref="Hit"/> (damage lands the same tick); ranged attacks emit <see cref="Fired"/> at fire time and a
/// <see cref="Hit"/> per victim on the arrival tick.</summary>
public enum ReplayEventKind : byte { Fired, Hit, Died, Breached, Spawned }

/// <summary>Marks which of a <see cref="ReplayEvent"/>'s two actor operands (<c>A</c>, <c>B</c>) is a
/// STRUCTURE rather than a unit (both index their own ascending-<c>SlotIndex</c> space).</summary>
[Flags]
public enum ReplayActorFlags : byte { None = 0, AIsStructure = 1, BIsStructure = 2 }

/// <summary>
/// One cosmetic event, tagged with the 0-based sim <see cref="Tick"/> it occurred in — i.e. it happened during
/// the transition from <c>Frames[Tick]</c> to <c>Frames[Tick + 1]</c>, so a renderer fires it while
/// interpolating between those two frames. Operand meaning depends on <see cref="Kind"/>:
/// <list type="bullet">
/// <item><see cref="ReplayEventKind.Fired"/>: <c>A</c> = shooter, <c>B</c> = target, <c>(X,Y)</c> = shooter
///   position, <c>Amount</c> = projectile arrival tick.</item>
/// <item><see cref="ReplayEventKind.Hit"/>: <c>A</c> = victim, <c>B</c> = shooter, <c>(X,Y)</c> = victim
///   position, <c>Amount</c> = damage applied.</item>
/// <item><see cref="ReplayEventKind.Died"/>: <c>A</c> = victim, <c>B</c> = killer unit (or <c>-1</c>),
///   <c>(X,Y)</c> = death position.</item>
/// <item><see cref="ReplayEventKind.Breached"/>: <c>A</c> = attacker unit, <c>B</c> = Capital structure,
///   <c>(X,Y)</c> = breach position. (The count of these equals <see cref="BattleResult.PlayerLifeDamage"/> —
///   a free cross-check for the renderer.)</item>
/// <item><see cref="ReplayEventKind.Spawned"/>: <c>A</c> = new unit, <c>B</c> = summoner, <c>(X,Y)</c> = spawn
///   position.</item>
/// </list>
/// <see cref="Flags"/> says whether <c>A</c> / <c>B</c> is a structure.
/// </summary>
public readonly record struct ReplayEvent(
    int Tick, ReplayEventKind Kind, ReplayActorFlags Flags,
    int A, int B, float X, float Y, long Amount);

/// <summary>Self-describing replay header. <see cref="ReplayFormatVersion"/> is INDEPENDENT of the sim/hash
/// version — the trace is eyes-only, so a schema change never affects verification, only stored-replay
/// compatibility (no persisted format ships in v1.1; this is forward-room). <see cref="FrameCount"/> ==
/// <c>1 + TicksElapsed</c> (the opening formation, then one frame per simulated tick).</summary>
public sealed record ReplayHeader(
    int ReplayFormatVersion,
    int FrameCount,
    int TicksElapsed,
    int TickHz,
    float ArenaW, float ArenaH,
    int UnitCeiling,
    int StructureCount,
    string FinalStateHash);

/// <summary>
/// Flat struct-of-arrays backing for every frame's per-entity data (one allocation set per replay, not one
/// array per frame). A <see cref="TickFrame"/> is a lightweight view indexing into these columns via
/// <see cref="FrameOffset"/> (a prefix sum: frame <c>t</c> owns unit entries
/// <c>[FrameOffset[t], FrameOffset[t+1])</c>). Each frame records only the PRESENT region <c>[0, highWater)</c>
/// that tick (so pre-summon ticks are cheaper and never-activated reserve slots are excluded — the
/// exclude-reserve invariant). Structure layout is static (one entry per structure); only
/// <see cref="StructHp"/> / <see cref="StructAlive"/> vary per frame (indexed <c>frame*StructureCount + s</c>).
/// Positions are f32 render values.
/// </summary>
public sealed class ReplayColumns
{
    public int FrameCount { get; init; }
    public int StructureCount { get; init; }

    // Per-frame unit columns (length == FrameOffset[FrameCount]); indexed via FrameOffset.
    public ImmutableArray<int> FrameOffset { get; init; }      // [FrameCount + 1] prefix sum
    public ImmutableArray<int> UnitSlot { get; init; }         // external SlotIndex
    public ImmutableArray<float> UnitX { get; init; }
    public ImmutableArray<float> UnitY { get; init; }
    public ImmutableArray<long> UnitHp { get; init; }
    public ImmutableArray<byte> UnitFlags { get; init; }       // bit0 = alive, bit1 = team

    // Static structure layout (length == StructureCount).
    public ImmutableArray<int> StructSlot { get; init; }
    public ImmutableArray<int> StructTeam { get; init; }
    public ImmutableArray<float> StructX { get; init; }
    public ImmutableArray<float> StructY { get; init; }
    public ImmutableArray<float> StructRadius { get; init; }
    public ImmutableArray<long> StructMaxHp { get; init; }
    public ImmutableArray<byte> StructStaticFlags { get; init; } // bit0 = isCastle, bit1 = indestructible, bit2 = armed

    // Per-frame structure dynamic (length == FrameCount * StructureCount).
    public ImmutableArray<long> StructHp { get; init; }
    public ImmutableArray<byte> StructAlive { get; init; }       // 0/1
}

/// <summary>
/// A read-only view of one tick's recorded state, indexing into the shared <see cref="ReplayColumns"/> (spec
/// §10's <c>TickFrame</c>). <see cref="Tick"/> is the frame index: frame 0 is the opening formation; frame
/// <c>t+1</c> is the fully-settled state AFTER simulated tick <c>t</c>. The unit entries are the present
/// region <c>[0, highWater)</c> that tick (dead / breached units remain, with <see cref="Alive"/> false, so a
/// renderer can show corpses before removing them on the matching <see cref="ReplayEventKind.Died"/> /
/// <see cref="ReplayEventKind.Breached"/> event).
/// </summary>
public readonly struct TickFrame
{
    private readonly ReplayColumns _c;
    private readonly int _off;

    public int Tick { get; }
    public int UnitCount { get; }

    internal TickFrame(ReplayColumns c, int tick, int off, int count)
    {
        _c = c; Tick = tick; _off = off; UnitCount = count;
    }

    public int Slot(int k) => _c.UnitSlot[_off + k];
    public float X(int k) => _c.UnitX[_off + k];
    public float Y(int k) => _c.UnitY[_off + k];
    public long Hp(int k) => _c.UnitHp[_off + k];
    public bool Alive(int k) => (_c.UnitFlags[_off + k] & 1) != 0;
    public int Team(int k) => (_c.UnitFlags[_off + k] >> 1) & 1;

    public int StructureCount => _c.StructureCount;
    public long StructHp(int s) => _c.StructHp[Tick * _c.StructureCount + s];
    public bool StructAlive(int s) => _c.StructAlive[Tick * _c.StructureCount + s] != 0;
}

/// <summary>
/// The eyes-only replay handed back by <see cref="BattleSim.ResolveTraced"/> (spec §10). <see cref="Result"/>
/// is byte-identical to <see cref="BattleSim.Resolve"/> for the same setup (same <c>FinalStateHash</c> and
/// <c>PlayerLifeDamage</c>) — it is the ONLY authoritative / verifiable part. <see cref="Frames"/> and
/// <see cref="Events"/> are derived render data and never enter any hash.
/// </summary>
public sealed record BattleReplay(
    BattleResult Result,
    ReplayHeader Header,
    ReplayColumns Columns,
    ImmutableArray<TickFrame> Frames,
    ImmutableArray<ReplayEvent> Events);

// -----------------------------------------------------------------------------------------------------------
//  Recorder seam. IBattleRecorder is the set of read-only hooks the one Resolve loop calls (§2 of the plan).
//  ResolveCore<TRec> is generic over a STRUCT recorder so the JIT monomorphizes each path: with NullRecorder
//  every hook inlines to nothing (Resolve's codegen is unchanged — goldens + the zero-alloc gate prove it);
//  with FrameRecorder the same source loop records. No hook writes sim state, reorders anything, or draws RNG.
// -----------------------------------------------------------------------------------------------------------

/// <summary>Read-only recording hooks called from the one authoritative Resolve loop. Implementations MUST
/// NOT mutate sim state, draw from any PRNG, or change control flow (they only read + copy). See the §2
/// insertion-point table in <c>docs/trace-replay-plan.md</c>.</summary>
internal interface IBattleRecorder
{
    /// <summary>Static setup, before the tick loop: header fields + the (ascending-SlotIndex) structure layout.</summary>
    void Begin(int tickHz, Fx arenaW, Fx arenaH, int unitCeiling,
               Vec2[] sPos, Fx[] sRadius, int[] sTeam, bool[] sIsCastle, bool[] sInvuln,
               UnitStats?[] sWeapon, int[] sExtSlot, int structureCount);

    /// <summary>One positional frame over the present region <c>[0, presentCount)</c>. Called once before the
    /// loop (the opening formation) and once at the end of each tick body, before the end-check.</summary>
    void Frame(Vec2[] pos, long[] hp, bool[] alive, int[] team, int[] extSlot, int presentCount,
               long[] sHp, bool[] sAlive, int structureCount);

    void Fired(int tick, int shooter, bool shooterIsStruct, int target, bool targetIsStruct, int arrivalTick, Vec2 from);
    void Hit(int tick, int victim, bool victimIsStruct, int shooter, bool shooterIsStruct, long damage, Vec2 at);
    void Died(int tick, int victim, bool victimIsStruct, int killer, Vec2 at);
    void Breached(int tick, int attacker, int capital, Vec2 at);
    void Spawned(int tick, int fromSlot, int toSlot, int summoner, bool summonerIsStruct, Vec2[] pos);
}

/// <summary>The no-op recorder for the authoritative path. Empty struct ⇒ every call inlines away, so
/// <c>ResolveCore&lt;NullRecorder&gt;</c> is codegen-equivalent to the untraced loop (the goldens + the
/// per-tick zero-alloc gate are the proof). It records nothing and allocates nothing.</summary>
internal struct NullRecorder : IBattleRecorder
{
    public void Begin(int tickHz, Fx arenaW, Fx arenaH, int unitCeiling,
                      Vec2[] sPos, Fx[] sRadius, int[] sTeam, bool[] sIsCastle, bool[] sInvuln,
                      UnitStats?[] sWeapon, int[] sExtSlot, int structureCount) { }
    public void Frame(Vec2[] pos, long[] hp, bool[] alive, int[] team, int[] extSlot, int presentCount,
                      long[] sHp, bool[] sAlive, int structureCount) { }
    public void Fired(int tick, int shooter, bool shooterIsStruct, int target, bool targetIsStruct, int arrivalTick, Vec2 from) { }
    public void Hit(int tick, int victim, bool victimIsStruct, int shooter, bool shooterIsStruct, long damage, Vec2 at) { }
    public void Died(int tick, int victim, bool victimIsStruct, int killer, Vec2 at) { }
    public void Breached(int tick, int attacker, int capital, Vec2 at) { }
    public void Spawned(int tick, int fromSlot, int toSlot, int summoner, bool summonerIsStruct, Vec2[] pos) { }
}

/// <summary>The real recorder: accumulates per-tick positional frames (columnar SoA) + the cosmetic event
/// stream, then materializes a <see cref="BattleReplay"/>. A struct (so <c>ResolveCore</c> stays non-boxing)
/// holding reference-type buffers; passed by <c>ref</c> so its frame counter persists across hook calls.</summary>
internal struct FrameRecorder : IBattleRecorder
{
    internal const int FormatVersion = 1;

    private readonly List<int> _frameOffset;     // prefix sum; starts [0]
    private readonly List<int> _unitSlot;
    private readonly List<float> _unitX, _unitY;
    private readonly List<long> _unitHp;
    private readonly List<byte> _unitFlags;
    private readonly List<long> _sHp;            // per-frame structure dynamic (frame-major)
    private readonly List<byte> _sAlive;
    private readonly List<ReplayEvent> _events;

    private int _frameCount;
    private int _tickHz;
    private float _arenaW, _arenaH;
    private int _ceiling;

    // Static structure layout (filled in Begin).
    private int _m;
    private int[] _sSlot, _sTeam;
    private float[] _sX, _sY, _sR;
    private long[] _sMaxHp;
    private byte[] _sStaticFlags;

    public FrameRecorder(BattleSetup setup)
    {
        int ceilingHint = setup.Params.UnitCeiling > 0 ? setup.Params.UnitCeiling : setup.Units.Length;
        int frameHint = Math.Max(1, setup.Params.MaxTicks + 1);
        int unitEntryHint = Math.Min(ceilingHint, Math.Max(setup.Units.Length, 1)) * Math.Min(frameHint, 256);

        _frameOffset = new List<int>(frameHint + 1) { 0 };
        _unitSlot = new List<int>(unitEntryHint);
        _unitX = new List<float>(unitEntryHint);
        _unitY = new List<float>(unitEntryHint);
        _unitHp = new List<long>(unitEntryHint);
        _unitFlags = new List<byte>(unitEntryHint);
        _sHp = new List<long>();
        _sAlive = new List<byte>();
        _events = new List<ReplayEvent>();

        _frameCount = 0;
        _tickHz = 0; _arenaW = 0; _arenaH = 0; _ceiling = ceilingHint;
        _m = 0;
        _sSlot = Array.Empty<int>(); _sTeam = Array.Empty<int>();
        _sX = Array.Empty<float>(); _sY = Array.Empty<float>(); _sR = Array.Empty<float>();
        _sMaxHp = Array.Empty<long>(); _sStaticFlags = Array.Empty<byte>();
    }

    private static float F(Fx v) => (float)v.V;

    public void Begin(int tickHz, Fx arenaW, Fx arenaH, int unitCeiling,
                      Vec2[] sPos, Fx[] sRadius, int[] sTeam, bool[] sIsCastle, bool[] sInvuln,
                      UnitStats?[] sWeapon, int[] sExtSlot, int structureCount)
    {
        _tickHz = tickHz; _arenaW = F(arenaW); _arenaH = F(arenaH); _ceiling = unitCeiling;
        _m = structureCount;
        _sSlot = new int[_m]; _sTeam = new int[_m];
        _sX = new float[_m]; _sY = new float[_m]; _sR = new float[_m];
        _sMaxHp = new long[_m]; _sStaticFlags = new byte[_m];
        for (int s = 0; s < _m; s++)
        {
            _sSlot[s] = sExtSlot[s]; _sTeam[s] = sTeam[s];
            _sX[s] = F(sPos[s].X); _sY[s] = F(sPos[s].Y); _sR[s] = F(sRadius[s]);
            int flags = (sIsCastle[s] ? 1 : 0) | (sInvuln[s] ? 2 : 0) | (sWeapon[s] is not null ? 4 : 0);
            _sStaticFlags[s] = (byte)flags;
            _sMaxHp[s] = 0;   // overwritten with the opening HP (== MaxHp) on frame 0 — see Frame(...)
        }
    }

    public void Frame(Vec2[] pos, long[] hp, bool[] alive, int[] team, int[] extSlot, int presentCount,
                      long[] sHp, bool[] sAlive, int structureCount)
    {
        for (int i = 0; i < presentCount; i++)
        {
            _unitSlot.Add(extSlot[i]);
            _unitX.Add(F(pos[i].X));
            _unitY.Add(F(pos[i].Y));
            _unitHp.Add(hp[i]);
            int flags = (alive[i] ? 1 : 0) | ((team[i] & 1) << 1);
            _unitFlags.Add((byte)flags);
        }
        _frameOffset.Add(_unitSlot.Count);

        for (int s = 0; s < structureCount; s++)
        {
            _sHp.Add(sHp[s]);
            _sAlive.Add((byte)(sAlive[s] ? 1 : 0));
        }
        // Opening-frame structure hp is the MaxHp (structures start at full / invulnerable MaxHp).
        if (_frameCount == 0)
            for (int s = 0; s < structureCount; s++) _sMaxHp[s] = sHp[s];

        _frameCount++;
    }

    private static ReplayActorFlags Flags(bool a, bool b) =>
        (a ? ReplayActorFlags.AIsStructure : 0) | (b ? ReplayActorFlags.BIsStructure : 0);

    public void Fired(int tick, int shooter, bool shooterIsStruct, int target, bool targetIsStruct, int arrivalTick, Vec2 from) =>
        _events.Add(new ReplayEvent(tick, ReplayEventKind.Fired, Flags(shooterIsStruct, targetIsStruct),
                                    shooter, target, F(from.X), F(from.Y), arrivalTick));

    public void Hit(int tick, int victim, bool victimIsStruct, int shooter, bool shooterIsStruct, long damage, Vec2 at) =>
        _events.Add(new ReplayEvent(tick, ReplayEventKind.Hit, Flags(victimIsStruct, shooterIsStruct),
                                    victim, shooter, F(at.X), F(at.Y), damage));

    public void Died(int tick, int victim, bool victimIsStruct, int killer, Vec2 at) =>
        _events.Add(new ReplayEvent(tick, ReplayEventKind.Died, Flags(victimIsStruct, false),
                                    victim, killer, F(at.X), F(at.Y), 0));

    public void Breached(int tick, int attacker, int capital, Vec2 at) =>
        _events.Add(new ReplayEvent(tick, ReplayEventKind.Breached, Flags(false, true),
                                    attacker, capital, F(at.X), F(at.Y), 0));

    public void Spawned(int tick, int fromSlot, int toSlot, int summoner, bool summonerIsStruct, Vec2[] pos)
    {
        var flags = Flags(false, summonerIsStruct);
        for (int ns = fromSlot; ns < toSlot; ns++)
            _events.Add(new ReplayEvent(tick, ReplayEventKind.Spawned, flags,
                                        ns, summoner, F(pos[ns].X), F(pos[ns].Y), 0));
    }

    public BattleReplay ToReplay(BattleResult result, BattleSetup setup)
    {
        var columns = new ReplayColumns
        {
            FrameCount = _frameCount,
            StructureCount = _m,
            FrameOffset = _frameOffset.ToImmutableArray(),
            UnitSlot = _unitSlot.ToImmutableArray(),
            UnitX = _unitX.ToImmutableArray(),
            UnitY = _unitY.ToImmutableArray(),
            UnitHp = _unitHp.ToImmutableArray(),
            UnitFlags = _unitFlags.ToImmutableArray(),
            StructSlot = ImmutableArray.Create(_sSlot),
            StructTeam = ImmutableArray.Create(_sTeam),
            StructX = ImmutableArray.Create(_sX),
            StructY = ImmutableArray.Create(_sY),
            StructRadius = ImmutableArray.Create(_sR),
            StructMaxHp = ImmutableArray.Create(_sMaxHp),
            StructStaticFlags = ImmutableArray.Create(_sStaticFlags),
            StructHp = _sHp.ToImmutableArray(),
            StructAlive = _sAlive.ToImmutableArray(),
        };

        var framesBuilder = ImmutableArray.CreateBuilder<TickFrame>(_frameCount);
        for (int k = 0; k < _frameCount; k++)
            framesBuilder.Add(new TickFrame(columns, k, _frameOffset[k], _frameOffset[k + 1] - _frameOffset[k]));

        var header = new ReplayHeader(
            FormatVersion, _frameCount, result.TicksElapsed, _tickHz, _arenaW, _arenaH,
            _ceiling, _m, result.FinalStateHash);

        return new BattleReplay(result, header, columns, framesBuilder.MoveToImmutable(), _events.ToImmutableArray());
    }
}
