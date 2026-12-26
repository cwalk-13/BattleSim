using System.Collections.Immutable;

namespace Autobattler.Battle;

// NEAR-EMPTY (Slice 0 scope). Spec §10 grows these in later slices: per-unit UnitStats,
// StructureSpec, AttackKind/MovementModel/TargetingRule enums, BattleOutcome, and a full
// BattleResult carrying UnitFate/StructureFate + PlayerLifeDamage.
//
// CosmeticDrawsPerTick is a TEST KNOB that proves sim/cosmetic stream separation (gate 4). It is
// dropped once ResolveTraced owns cosmetic draws (rendering phase).

public sealed record UnitSpec(int SlotIndex, int Team, Vec2 Pos);

public sealed record BattleParams(int TickHz, int MaxTicks, Fx ArenaW, Fx ArenaH, Fx Speed);

public sealed record BattleSetup(
    ulong Seed,
    string RulesetHash,
    ImmutableArray<UnitSpec> Units,
    BattleParams Params,
    int CosmeticDrawsPerTick = 0);

public sealed record BattleResult(int Outcome, int TicksElapsed, int Survivors, string FinalStateHash);
