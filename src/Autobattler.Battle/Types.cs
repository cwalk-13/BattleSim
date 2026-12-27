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
//   - Mid-battle spawning (SpawnSpec on UnitStats/StructureSpec) → Slice 6 (DONE; decided IN; see
//     docs/battlesim-summoning-spec.md).
//
// CosmeticDrawsPerTick is a TEST KNOB proving sim/cosmetic stream separation (gate 4); it is dropped
// once ResolveTraced owns cosmetic draws (rendering phase).

public enum MovementModel { Free2D, Lane, Side1D }   // v1 implements Free2D (Slice 4 extracts the strategy)
public enum TargetingRule { NearestSticky }          // v1 (implemented in Slice 1)
public enum AttackKind    { Melee, Projectile }       // Slice 1 implements Melee; Projectile → Slice 2

/// <summary>
/// Describes what a summoner produces mid-battle (Slice 6; <c>docs/battlesim-summoning-spec.md</c>). Attach
/// it to a summoner <see cref="UnitStats.Spawn"/> or a producer <see cref="StructureSpec.Spawn"/> (null = not
/// a summoner). For v1 it embeds the fully-resolved <see cref="UnitStats"/> of the produced unit
/// (self-contained — the meta resolves archetype+level+synergies before building the <see cref="BattleSetup"/>,
/// exactly as for starting units), including that unit's own <c>Spawn</c> if it is itself a summoner (recursive
/// summoners are allowed, bounded by <see cref="MaxTotal"/> + <c>UnitCeiling</c> + the battle-length guards).
/// <para>
/// Cadence (summoning-spec §3/§5): the first spawn fires on tick <see cref="FirstSpawnTick"/> (counting from
/// the summoner's own creation for a mid-battle spawn), then every <see cref="IntervalTicks"/> ticks, producing
/// <see cref="CountPerSpawn"/> units each time, up to a per-summoner lifetime cap of <see cref="MaxTotal"/>
/// (<c>≤ 0</c> ⇒ no per-summoner cap — bounded only by the global <c>UnitCeiling</c>; prefer an explicit cap).
/// The spawned unit appears at <c>summoner.pos + <see cref="SpawnOffset"/></c> (clamped to the arena and out of
/// structure footprints), on the summoner's team. All deterministic — no RNG.
/// </para>
/// </summary>
public sealed record SpawnSpec(
    UnitStats Spawned, int FirstSpawnTick, int IntervalTicks, int CountPerSpawn, int MaxTotal, Vec2 SpawnOffset);

/// <summary>
/// Per-unit stats, resolved from archetype+level+synergies by the (out-of-scope) seam — the sim treats
/// them as final and is synergy-agnostic. HP/damage are <see cref="long"/> (roguelike multipliers
/// overflow <see cref="int"/>). <c>ProjectileSpeed</c>/<c>SplashRadius</c> are consumed in Slice 2.
/// <c>Spawn</c> (Slice 6, trailing optional) makes the unit a summoner (null = not a summoner).
/// </summary>
public sealed record UnitStats(
    long MaxHp, long Atk, int CooldownTicks, Fx Range, Fx Speed,
    AttackKind Attack, Fx ProjectileSpeed, Fx SplashRadius,
    SpawnSpec? Spawn = null);

/// <summary>
/// A combatant placed on the field. <c>SlotIndex</c> is the deterministic identity and iteration key;
/// <c>Archetype</c>/<c>Level</c> are seam metadata the sim does not read.
/// </summary>
public sealed record UnitSpec(
    int SlotIndex, int Team, Vec2 Pos, string Archetype, int Level, UnitStats Stats);

/// <summary>
/// A static field structure — a tower or the Capital (spec §5/§10). It occupies space (a disc of
/// <see cref="Radius"/> that units clamp out of, §6), can be targeted and damaged like a unit, and — if
/// <see cref="Weapon"/> is non-null — attacks (an armed tower). <c>SlotIndex</c> is the deterministic
/// identity/iteration key, in a space separate from units'. <c>Weapon == null</c> ⇒ an inert wall/obstacle.
/// (A producer's <c>SpawnSpec</c> is Slice 6.)
/// <para>
/// <b>Wave-defense model (combat-model reconciliation; spec §11, reference §B.1):</b> the DEFENDER's
/// <see cref="IsCastle"/> structure is the <b>Capital</b> — the attacking wave's objective. It is a pure
/// objective: <b>indestructible</b> (its <c>MaxHp</c> is ignored, it never takes damage and is never a
/// target), and an enemy unit that reaches its <see cref="Radius"/> <b>breaches</b> it (removed on arrival,
/// one life lost — §11). <see cref="Indestructible"/> marks any OTHER structure (e.g. a 9 Kings tower) the
/// same way: never targeted, never damaged, always standing; set it <c>false</c> for a destructible wall.
/// <see cref="IsCastle"/> implies indestructible regardless of the flag.
/// </para>
/// <para>
/// <b>Producer structures (Slice 6):</b> a non-null <see cref="Spawn"/> makes the structure a producer
/// (a barracks / portal) that spawns units on cadence — orthogonal to <see cref="Weapon"/>, so a structure
/// can be inert, armed, a producer, or armed+producer. A destroyed producer stops spawning; units it already
/// produced fight on. See <c>docs/battlesim-summoning-spec.md</c>.
/// </para>
/// </summary>
public sealed record StructureSpec(
    int SlotIndex, int Team, Vec2 Pos, Fx Radius, long MaxHp, bool IsCastle, UnitStats? Weapon,
    bool Indestructible = false, SpawnSpec? Spawn = null);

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

/// <summary>
/// Single-battle outcome in the asymmetric wave-defense model (spec §11, reference §B.1): the attacking
/// wave (team B) is either <see cref="Cleared"/> — not one attacker reached the Capital — or it
/// <see cref="Breached"/> — at least one did. There is no symmetric win and no draw; the real payload is
/// <see cref="BattleResult.PlayerLifeDamage"/> (the breach count), and <c>Cleared ⟺ PlayerLifeDamage == 0</c>
/// — the enum is kept for readability/telemetry. (The lives POOL and run loss/win live in the meta, not here.)
/// </summary>
public enum BattleOutcome { Cleared, Breached }

/// <summary>How a unit left the battle: <see cref="Survived"/> (alive at the end), <see cref="Killed"/>
/// (reduced to ≤0 HP by combat — the defense working), or <see cref="Breached"/> (an attacker that reached
/// the Capital and was removed — a life lost). Lets telemetry/meta tell a defensive kill from a breach.</summary>
public enum UnitDisposition { Survived, Killed, Breached }

/// <summary>Per-unit result. <c>Disposition</c> is how the unit left the battle; <c>RemainingHp</c> is clamped
/// at 0 for the killed (a breached attacker reports the HP it broke through with); <c>Kills</c> counts enemies
/// this unit landed the lethal tick's first blow on (spec-silent; see BattleSim). <c>Survived</c> is a
/// convenience = <c>Disposition == Survived</c>.</summary>
public sealed record UnitFate(int SlotIndex, UnitDisposition Disposition, long RemainingHp, int Kills)
{
    public bool Survived => Disposition == UnitDisposition.Survived;
}

/// <summary>Per-structure result (spec §10). <c>RemainingHp</c> is clamped at 0 for a destroyed structure;
/// an indestructible structure / the Capital always survives at its <c>MaxHp</c>. Structures are not
/// credited kills (the output carries no structure-kill count), per the §10 contract.</summary>
public sealed record StructureFate(int SlotIndex, bool Survived, long RemainingHp);

/// <summary>
/// Output contract (spec §10). <c>StructureFates</c> (Slice 3) carries one entry per structure in ascending
/// <c>SlotIndex</c>. <c>PlayerLifeDamage</c> is the scalar re-entry (§11): the number of enemy units that
/// breached the defender's (team A, "the player") Capital — one life lost per arrival.
/// </summary>
public sealed record BattleResult(
    BattleOutcome Outcome, int TicksElapsed,
    ImmutableArray<UnitFate> UnitFates,
    ImmutableArray<StructureFate> StructureFates,
    int PlayerLifeDamage,
    string FinalStateHash);
