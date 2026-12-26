# BattleSim

Simulates battles given a roster, stats, modifiers, seed, etc.

BattleSim is a **pure, headless, deterministic C# library**: it turns a fully-specified roster + seed
into a battle outcome and a reproducible state hash via one entry point,
`BattleSim.Resolve(BattleSetup) → BattleResult`. It is the battle half of a 9 Kings-style autobattler;
the meta game, the roster→battle seam, and rendering live elsewhere and are out of scope.

> **Status:** Slice 0 (bootstrap + determinism harness) scaffolded. The sim is *near-empty* — the real
> combat loop (HP, cooldowns, attacks, projectiles, structures, movement strategies, spatial grid) is
> built slice by slice in later work. See the build plan.

## Documentation

| Doc | What it is |
| --- | --- |
| [`docs/battlesim-spec.md`](docs/battlesim-spec.md) | The build contract (v1.1) — the authority. |
| [`docs/battlesim-build-plan.md`](docs/battlesim-build-plan.md) | Slice-by-slice plan: deliverables, tests, definition of done. |
| [`docs/battlesim-spike-code.md`](docs/battlesim-spike-code.md) | The proven skeleton this scaffold is built from. |
| [`docs/autobattler-background.md`](docs/autobattler-background.md) | Architecture rationale (the "why"). |
| [`CLAUDE.md`](CLAUDE.md) | Working guidance, invariants, and scope for contributors (and Claude Code). |

## Layout

```
src/Autobattler.Battle/        the library (namespace Autobattler.Battle)
src/Autobattler.Battle.Cli/    minimal headless runner (prints a FinalStateHash; fresh-process gate + future resolve CLI)
tests/Autobattler.Battle.Tests/ xUnit: Pcg32 KAT, Fx/Vec2, hash sanity, and the 5 determinism gates
```

## Build & test

```bash
dotnet build
```

```bash
dotnet test
```

Determinism is the product: the test suite includes five permanent regression **gates** (same-setup
stability, fresh-process reproducibility, fuzz reproducibility + distinctness, cosmetic-stream
separation, seed sensitivity) that run on every commit via CI.

## Determinism kernel

`src/Autobattler.Battle/Pcg32.cs` is a **verbatim copy** of the engine's `src/TabletopEngine.Core/Rng.cs`
(only the namespace differs — copied, never referenced). `Pcg32Tests.MatchesEngineRng` verifies it
produces a sequence identical to a pristine copy of the engine file (kept as a test oracle), so the
shared RNG can't drift. If the engine's `Rng.cs` changes, re-copy `Pcg32.cs` and the oracle rather than
hand-editing them.
