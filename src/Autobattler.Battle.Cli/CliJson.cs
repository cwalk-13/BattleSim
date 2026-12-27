using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autobattler.Battle;

namespace Autobattler.Battle.Cli;

/// <summary>
/// JSON (de)serialization for the Slice-5 <c>resolve setup.json → result.json</c> CLI — the headless
/// verifier's building block. The sim is pure fixed-point; JSON uses plain doubles at the <b>authoring
/// boundary</b> only (spec §3: "doubles only at the authoring boundary"), mapped to <see cref="Fx"/> via
/// <see cref="Fx.FromDouble"/> on the way in. The resulting <see cref="BattleSetup"/> resolves to a
/// deterministic <c>FinalStateHash</c> like any other. Enums are read/written by name.
/// </summary>
internal static class CliJson
{
    private static readonly JsonSerializerOptions ReadOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,     // camelCase keys, matching the input convention
        Converters = { new JsonStringEnumConverter() },        // enum VALUES by name (Cleared / Breached / …)
    };

    public static BattleSetup ReadSetup(string json)
    {
        var dto = JsonSerializer.Deserialize<SetupDto>(json, ReadOpts)
                  ?? throw new FormatException("setup JSON deserialized to null");
        return dto.ToDomain();
    }

    public static string WriteResult(BattleResult r) =>
        JsonSerializer.Serialize(ResultDto.From(r), WriteOpts);

    // ---- input DTOs (plain doubles at the authoring boundary; mapped to Fx) --------------------------

    internal sealed class SetupDto
    {
        public ulong Seed { get; set; } = 1;
        public string RulesetHash { get; set; } = "";
        public ParamsDto Params { get; set; } = new();
        public List<UnitDto> Units { get; set; } = new();
        public List<StructureDto> Structures { get; set; } = new();
        public int CosmeticDrawsPerTick { get; set; }

        public BattleSetup ToDomain()
        {
            var units = ImmutableArray.CreateBuilder<UnitSpec>(Units.Count);
            foreach (var u in Units) units.Add(u.ToDomain());
            var structs = ImmutableArray.CreateBuilder<StructureSpec>(Structures.Count);
            foreach (var s in Structures) structs.Add(s.ToDomain());
            return new BattleSetup(Seed, RulesetHash, units.MoveToImmutable(), structs.MoveToImmutable(),
                                   Params.ToDomain(), CosmeticDrawsPerTick);
        }
    }

    internal sealed class ParamsDto
    {
        public int TickHz { get; set; } = 20;
        public int MaxTicks { get; set; } = 1200;
        public int SuddenDeathTick { get; set; } = 600;
        public double ArenaW { get; set; } = 100;
        public double ArenaH { get; set; } = 100;
        public int UnitCeiling { get; set; } = 200;
        public string Movement { get; set; } = "Free2D";
        public string Targeting { get; set; } = "NearestSticky";
        public int RetargetEveryTicks { get; set; } = 5;
        public int DamageVariancePct { get; set; }

        public BattleParams ToDomain() => new(
            TickHz, MaxTicks, SuddenDeathTick,
            Fx.FromDouble(ArenaW), Fx.FromDouble(ArenaH), UnitCeiling,
            Enum.Parse<MovementModel>(Movement, ignoreCase: true),
            Enum.Parse<TargetingRule>(Targeting, ignoreCase: true),
            RetargetEveryTicks, DamageVariancePct);
    }

    internal sealed class StatsDto
    {
        public long MaxHp { get; set; }
        public long Atk { get; set; }
        public int CooldownTicks { get; set; } = 1;
        public double Range { get; set; }
        public double Speed { get; set; }
        public string Attack { get; set; } = "Melee";
        public double ProjectileSpeed { get; set; }
        public double SplashRadius { get; set; }
        public SpawnDto? Spawn { get; set; }               // Slice-6: summoner unit (null = not a summoner)

        public UnitStats ToDomain() => new(
            MaxHp, Atk, CooldownTicks, Fx.FromDouble(Range), Fx.FromDouble(Speed),
            Enum.Parse<AttackKind>(Attack, ignoreCase: true),
            Fx.FromDouble(ProjectileSpeed), Fx.FromDouble(SplashRadius), Spawn?.ToDomain());
    }

    // Slice-6 SpawnSpec DTO. Spawned recurses through StatsDto (a spawned unit may itself summon). Offsets are
    // doubles at the authoring boundary → Fx, like every other geometry field.
    internal sealed class SpawnDto
    {
        public StatsDto Spawned { get; set; } = new();
        public int FirstSpawnTick { get; set; }
        public int IntervalTicks { get; set; } = 1;
        public int CountPerSpawn { get; set; } = 1;
        public int MaxTotal { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }

        public SpawnSpec ToDomain() => new(
            Spawned.ToDomain(), FirstSpawnTick, IntervalTicks, CountPerSpawn, MaxTotal,
            new Vec2(Fx.FromDouble(OffsetX), Fx.FromDouble(OffsetY)));
    }

    internal sealed class UnitDto
    {
        public int SlotIndex { get; set; }
        public int Team { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public string Archetype { get; set; } = "";
        public int Level { get; set; } = 1;
        public StatsDto Stats { get; set; } = new();

        public UnitSpec ToDomain() => new(
            SlotIndex, Team, new Vec2(Fx.FromDouble(X), Fx.FromDouble(Y)), Archetype, Level, Stats.ToDomain());
    }

    internal sealed class StructureDto
    {
        public int SlotIndex { get; set; }
        public int Team { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Radius { get; set; }
        public long MaxHp { get; set; }
        public bool IsCastle { get; set; }
        public bool Indestructible { get; set; }
        public StatsDto? Weapon { get; set; }
        public SpawnDto? Spawn { get; set; }               // Slice-6: producer structure (null = non-producer)

        public StructureSpec ToDomain() => new(
            SlotIndex, Team, new Vec2(Fx.FromDouble(X), Fx.FromDouble(Y)), Fx.FromDouble(Radius),
            MaxHp, IsCastle, Weapon?.ToDomain(), Indestructible, Spawn?.ToDomain());
    }

    // ---- output DTOs (enums written by name via JsonStringEnumConverter) -----------------------------

    internal sealed record ResultDto(
        BattleOutcome Outcome, int TicksElapsed, int PlayerLifeDamage, string FinalStateHash,
        List<UnitFateDto> UnitFates, List<StructureFateDto> StructureFates)
    {
        public static ResultDto From(BattleResult r)
        {
            var uf = new List<UnitFateDto>(r.UnitFates.Length);
            foreach (var f in r.UnitFates) uf.Add(new UnitFateDto(f.SlotIndex, f.Disposition, f.RemainingHp, f.Kills));
            var sf = new List<StructureFateDto>(r.StructureFates.Length);
            foreach (var f in r.StructureFates) sf.Add(new StructureFateDto(f.SlotIndex, f.Survived, f.RemainingHp));
            return new ResultDto(r.Outcome, r.TicksElapsed, r.PlayerLifeDamage, r.FinalStateHash, uf, sf);
        }
    }

    internal sealed record UnitFateDto(int SlotIndex, UnitDisposition Disposition, long RemainingHp, int Kills);
    internal sealed record StructureFateDto(int SlotIndex, bool Survived, long RemainingHp);
}
