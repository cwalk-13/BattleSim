using System.Collections.Immutable;

namespace Autobattler.Battle;

// Input + output contract (spec §10). Slice 1 introduces the full §10 shapes for the types combat
// touches — UnitStats / UnitSpec / BattleParams — so the input contract is stable and later slices add
// *behaviour*, not type migrations. Fields a later slice consumes are carried now and flagged below.
//
// Deferred, by design (cohesive subsystems, introduced with their slice):
//   - Structures (StructureSpec, BattleSetup.Structures, BattleResult.StructureFates) → Slice 3 (DONE).
//   - Projectiles (AttackKind.Projectile behaviour, UnitStats.ProjectileSpeed/SplashRadius use) → Slice 2.
//   - IMovementStrategy selection via BattleParams.Movement → Slice 4 (Slice 1 runs Free2D inline).
//   - Sudden-death ramp (BattleParams.SuddenDeathTick) + UnitCeiling enforcement → Slice 5.
//   - Mid-battle spawning (SpawnSpec on UnitStats/StructureSpec) → Slice 6 (decided IN; see
//     docs/battlesim-summoning-spec.md). NOT added here.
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
/// A static field structure — a tower or a castle (spec §5/§10). It occupies space (a disc of
/// <see cref="Radius"/> that units clamp out of, §6), can be targeted and damaged like a unit, and — if
/// <see cref="Weapon"/> is non-null — attacks (an armed tower). A destroyed <see cref="IsCastle"/> castle
/// ends the battle (§11). <c>SlotIndex</c> is the deterministic identity/iteration key, in a space separate
/// from units'. <c>Weapon == null</c> ⇒ an inert wall/obstacle. (A producer's <c>SpawnSpec</c> is Slice 6.)
/// </summary>
public sealed record StructureSpec(
    int SlotIndex, int Team, Vec2 Pos, Fx Radius, long MaxHp, bool IsCastle, UnitStats? Weapon);

/// <summary>
/// Battle-wide knobs. <c>SuddenDeathTick</c>/<c>UnitCeiling</c> are carried for Slice 5; <c>Movement</c>
/// selects the <see cref="IMovementStrategy"/> (Slice 4); <c>Targeting</c> and <c>RetargetEveryTicks</c> are
/// consumed now (spec §7). Per-unit <c>Speed</c> lives on <see cref="UnitStats"/>.
/// <para>
/// <c>DamageVariancePct</c> is the ruleset's optional damage-variance (spec §8: "± sim-stream variance … if
/// the ruleset defines it"), the genuine <c>sim</c>-stream combat consumer that replaces Slice 0–3's
/// placeholder movement jitter (Slice 4). <b>Default 0 ⇒ OFF ⇒ flat damage, and NOT A SINGLE sim draw</b>,
/// so default/production behaviour is fully deterministic-from-stats (proven by
/// <c>VarianceTests.VarianceOff_DrawsNothingFromSimStream</c>). When <c>&gt; 0</c>, each fired attack scales
/// its damage by a factor in <c>[100 − pct, 100 + pct] / 100</c> from one <c>sim</c> draw, in ascending-
/// SlotIndex attack order. It is a trailing optional so existing call sites are unaffected.
/// </para>
/// </summary>
public sealed record BattleParams(
    int TickHz, int MaxTicks, int SuddenDeathTick,
    Fx ArenaW, Fx ArenaH, int UnitCeiling,
    MovementModel Movement, TargetingRule Targeting, int RetargetEveryTicks,
    int DamageVariancePct = 0);

public sealed record BattleSetup(
    ulong Seed,
    string RulesetHash,
    ImmutableArray<UnitSpec> Units,
    ImmutableArray<StructureSpec> Structures,
    BattleParams Params,
    int CosmeticDrawsPerTick = 0);

public enum BattleOutcome { TeamAWin, TeamBWin, Draw }

/// <summary>Per-unit result. <c>RemainingHp</c> is clamped at 0 for the dead; <c>Kills</c> counts enemies this unit landed the lethal tick's first blow on (spec-silent; see BattleSim).</summary>
public sealed record UnitFate(int SlotIndex, bool Survived, long RemainingHp, int Kills);

/// <summary>Per-structure result (spec §10). <c>RemainingHp</c> is clamped at 0 for a destroyed structure.
/// Structures are not credited kills (the output carries no structure-kill count), per the §10 contract.</summary>
public sealed record StructureFate(int SlotIndex, bool Survived, long RemainingHp);

/// <summary>
/// Output contract (spec §10). <c>StructureFates</c> (Slice 3) carries one entry per structure in ascending
/// <c>SlotIndex</c>. <c>PlayerLifeDamage</c> is the scalar re-entry (§11): team A is "the player".
/// </summary>
public sealed record BattleResult(
    BattleOutcome Outcome, int TicksElapsed,
    ImmutableArray<UnitFate> UnitFates,
    ImmutableArray<StructureFate> StructureFates,
    int PlayerLifeDamage,
    string FinalStateHash);
