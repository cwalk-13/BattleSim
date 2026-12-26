using System.Collections.Immutable;

namespace Autobattler.Battle;

// Input + output contract (spec §10). Slice 1 introduces the full §10 shapes for the types combat
// touches — UnitStats / UnitSpec / BattleParams — so the input contract is stable and later slices add
// *behaviour*, not type migrations. Fields a later slice consumes are carried now and flagged below.
//
// Deferred, by design (cohesive subsystems, introduced with their slice):
//   - Structures (StructureSpec, BattleSetup.Structures, BattleResult.StructureFates) → Slice 3.
//   - Projectiles (AttackKind.Projectile behaviour, UnitStats.ProjectileSpeed/SplashRadius use) → Slice 2.
//   - IMovementStrategy selection via BattleParams.Movement → Slice 4 (Slice 1 runs Free2D inline).
//   - Sudden-death ramp (BattleParams.SuddenDeathTick) + UnitCeiling enforcement → Slice 5.
//
// CosmeticDrawsPerTick is a TEST KNOB proving sim/cosmetic stream separation (gate 4); it is dropped
// once ResolveTraced owns cosmetic draws (rendering phase).

public enum MovementModel { Free2D, Lane, Side1D }   // v1 implements Free2D (Slice 4 extracts the strategy)
public enum TargetingRule { NearestSticky }          // v1 (implemented in Slice 1)
public enum AttackKind    { Melee, Projectile }       // Slice 1 implements Melee; Projectile → Slice 2

/// <summary>
/// Per-unit stats, resolved from archetype+level+synergies by the (out-of-scope) seam — the sim treats
/// them as final and is synergy-agnostic. HP/damage are <see cref="long"/> (roguelike multipliers
/// overflow <see cref="int"/>). <c>ProjectileSpeed</c>/<c>SplashRadius</c> are consumed in Slice 2.
/// </summary>
public sealed record UnitStats(
    long MaxHp, long Atk, int CooldownTicks, Fx Range, Fx Speed,
    AttackKind Attack, Fx ProjectileSpeed, Fx SplashRadius);

/// <summary>
/// A combatant placed on the field. <c>SlotIndex</c> is the deterministic identity and iteration key;
/// <c>Archetype</c>/<c>Level</c> are seam metadata the sim does not read.
/// </summary>
public sealed record UnitSpec(
    int SlotIndex, int Team, Vec2 Pos, string Archetype, int Level, UnitStats Stats);

/// <summary>
/// Battle-wide knobs. <c>SuddenDeathTick</c>/<c>UnitCeiling</c> are carried for Slice 5; <c>Movement</c>
/// is carried for Slice 4 (Slice 1 runs <see cref="MovementModel.Free2D"/> inline); <c>Targeting</c> and
/// <c>RetargetEveryTicks</c> are consumed now (spec §7). Per-unit <c>Speed</c> lives on <see cref="UnitStats"/>.
/// </summary>
public sealed record BattleParams(
    int TickHz, int MaxTicks, int SuddenDeathTick,
    Fx ArenaW, Fx ArenaH, int UnitCeiling,
    MovementModel Movement, TargetingRule Targeting, int RetargetEveryTicks);

public sealed record BattleSetup(
    ulong Seed,
    string RulesetHash,
    ImmutableArray<UnitSpec> Units,
    BattleParams Params,
    int CosmeticDrawsPerTick = 0);

public enum BattleOutcome { TeamAWin, TeamBWin, Draw }

/// <summary>Per-unit result. <c>RemainingHp</c> is clamped at 0 for the dead; <c>Kills</c> counts enemies this unit landed the lethal tick's first blow on (spec-silent; see BattleSim).</summary>
public sealed record UnitFate(int SlotIndex, bool Survived, long RemainingHp, int Kills);

/// <summary>
/// Output contract (spec §10, Slice 1 subset). <c>StructureFates</c> is added in Slice 3. <c>PlayerLifeDamage</c>
/// is the scalar re-entry (§11): team A is "the player".
/// </summary>
public sealed record BattleResult(
    BattleOutcome Outcome, int TicksElapsed,
    ImmutableArray<UnitFate> UnitFates,
    int PlayerLifeDamage,
    string FinalStateHash);
