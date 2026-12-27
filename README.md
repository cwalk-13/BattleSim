# BattleSim

Simulates battles given a roster, stats, modifiers, seed, etc.

BattleSim is a **pure, headless, deterministic C# library**: it turns a fully-specified roster + seed
into a battle outcome and a reproducible state hash via one entry point,
`BattleSim.Resolve(BattleSetup) → BattleResult`. It is the battle half of a 9 Kings-style autobattler;
the meta game, the roster→battle seam, and rendering live elsewhere and are out of scope.

> **Status:** feature-complete v1. Slices 0–6 are built, green & reviewed — real melee + ranged/projectile
> + AoE combat, structures (towers/Capital), a pluggable movement seam, a spatial grid (byte-identical to
> the naive O(n²) reference), the sudden-death ramp, `UnitCeiling` enforcement, mid-battle summoning, and
> the `resolve setup.json → result.json` CLI. `dotnet build` / `dotnet test` are clean; all 7 determinism
> gates and both invariant fuzzes pass.

## Documentation

| Doc | What it is |
| --- | --- |
| [`docs/battlesim-spec.md`](docs/battlesim-spec.md) | The build contract (v1.1) — the authority. |
| [`docs/battlesim-build-plan.md`](docs/battlesim-build-plan.md) | Slice-by-slice plan: deliverables, tests, definition of done. |
| [`docs/build-log.md`](docs/build-log.md) | Running per-slice history — what each slice changed, decided, and flagged. |
| [`docs/battlesim-summoning-spec.md`](docs/battlesim-summoning-spec.md) | Mid-battle summoning spec (Slice 6). |
| [`docs/9-kings-reference.md`](docs/9-kings-reference.md) | The reproduction target — what 9 Kings does (not a build spec). |
| [`docs/autobattler-background.md`](docs/autobattler-background.md) | Architecture rationale (the "why"). |
| [`CLAUDE.md`](CLAUDE.md) | Working guidance, invariants, and scope for contributors (and Claude Code). |

## Layout

```
src/Autobattler.Battle/         the library (namespace + assembly + package id: Autobattler.Battle)
src/Autobattler.Battle.Cli/     minimal headless runner (fresh-process gate host + `resolve` CLI)
tests/Autobattler.Battle.Tests/ xUnit: behaviour, goldens, the 7 determinism gates, invariant fuzzes
```

## Build & test

```bash
dotnet build
```

```bash
dotnet test
```

Determinism is the product: the test suite includes permanent regression **gates** — same-setup stability,
fresh-process reproducibility, fuzz reproducibility + distinctness, cosmetic-stream separation, seed
sensitivity, the JIT-shape guard (+ its summoner-path variant), and the grid ≡ naive equivalence gate —
plus always-terminates / no-`NaN` invariant fuzzes. They run on every commit via CI.

## Consuming this library

The public contract a consumer needs:

- **Entry point:** `BattleSim.Resolve(BattleSetup setup) → BattleResult` (static). *(The spec reserves
  `ResolveTraced` for a rendering-only per-tick trace; it is not implemented in v1.)*
- **Input types:** `BattleSetup`, `UnitSpec`, `UnitStats`, `StructureSpec`, `SpawnSpec`, `BattleParams`.
- **Output types:** `BattleResult`, `UnitFate`, `StructureFate`.
- **Enums:** `MovementModel`, `TargetingRule`, `AttackKind`, `BattleOutcome`, `UnitDisposition`.
- **Math/RNG seam** (needed to build inputs / reproduce seeds): `Fx`, `Vec2`, `BattleSeed`, `Pcg32`, `RngState`.

All of the above live in the single namespace `Autobattler.Battle`. The library has **no third-party or
engine dependencies** — it targets `net10.0` and references nothing outside the BCL.

```csharp
using Autobattler.Battle;
using System.Collections.Immutable;

var setup = new BattleSetup(
    Seed: 7,
    RulesetHash: "demo",
    Units: ImmutableArray.Create(/* UnitSpec … */),
    Structures: ImmutableArray<StructureSpec>.Empty,
    Params: new BattleParams(
        TickHz: 30, MaxTicks: 3000, SuddenDeathTick: 2400,
        ArenaW: Fx.FromInt(100), ArenaH: Fx.FromInt(100), UnitCeiling: 512,
        Movement: MovementModel.Free2D, Targeting: TargetingRule.NearestSticky,
        RetargetEveryTicks: 5));

BattleResult result = BattleSim.Resolve(setup);
// result.Outcome, result.PlayerLifeDamage, result.FinalStateHash, result.UnitFates …
```

### As a project reference (git submodule)

Vendor the repo (e.g. as a submodule) and reference the library project directly — best when you want to
build BattleSim from source alongside your app:

```bash
git submodule add https://github.com/cwalk-13/BattleSim.git external/BattleSim
```

```xml
<ItemGroup>
  <ProjectReference Include="external/BattleSim/src/Autobattler.Battle/Autobattler.Battle.csproj" />
</ItemGroup>
```

### As a NuGet package

The library is packaged as `Autobattler.Battle`. Build the `.nupkg` from source:

```bash
dotnet pack src/Autobattler.Battle/Autobattler.Battle.csproj -c Release
```

That writes `Autobattler.Battle.<version>.nupkg` (+ a `.snupkg` symbols package) under
`src/Autobattler.Battle/bin/Release/`. Add it to a consumer from a local feed (the folder holding the
`.nupkg`) or from your package source once published:

```bash
dotnet add package Autobattler.Battle
```

## Determinism kernel

`src/Autobattler.Battle/Pcg32.cs` is a **verbatim copy** of the engine's `src/TabletopEngine.Core/Rng.cs`
(only the namespace differs — copied, never referenced; the library takes **no** dependency on the engine).
`Pcg32Tests.MatchesEngineRng` verifies it produces a sequence identical to a pristine copy of the engine
file (kept as a test-only oracle, `EngineRngReference.cs`), so the shared RNG can't drift.

> ⚠️ **If the engine's `Rng.cs` ever changes, re-copy _both_** the library copy (`Pcg32.cs`) **and** the
> test oracle (`EngineRngReference.cs`) — then confirm `MatchesEngineRng` still passes. **Never hand-edit
> either file**; they exist to stay byte-faithful to the engine kernel.
