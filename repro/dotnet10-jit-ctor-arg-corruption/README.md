# .NET 10 ARM64 JIT — inline `i % 2` constructor argument clobbered to `-1`

Minimal, self-contained reproduction of an optimized-codegen defect found while building BattleSim.
This directory is the **durable evidence** the Fx v2 build-log entry rests on, kept in-repo so the
finding (and the production workaround it justifies) can be re-verified at any time.

## What it shows

Building a record in a tight loop and passing an **inline arithmetic expression (`i % 2`)** directly as a
constructor argument: once the enclosing method tiers up to optimized (tier-1) codegen — onset around loop
iteration **120** — the store for that argument is clobbered. The field ends up `-1` (all-bits-set) on the
lanes where `i % 2` should be `1`.

- **100% safe managed code.** Single-threaded. Default GC. No test framework, reflection, `unsafe`,
  `Span`/`stackalloc`, or shared mutable state.
- **Reproduces ~100% after warm-up:** `199880 / 200000` builds corrupted, first failure at iteration 120.
- **It is a codegen defect, not a data race.** `Parallel.For` *masks* it (0 / 200000) — the opposite of a
  race signature — because the parallel lambda body is compiled down a different path.
- **Disappears** under `Debug`, `<Optimize>false</Optimize>`, or `DOTNET_TieredCompilation=0` — i.e. only the
  optimizing JIT is affected.

## Run it

```bash
dotnet run -c Release
```

Exit code `1` and a `FAIL:` line mean the defect reproduced; `0` / `PASS:` means the running runtime is not
affected (e.g. a fixed build, or tiering disabled).

## Observed on

| Runtime | Arch | OS | Result |
| --- | --- | --- | --- |
| .NET 10.0.15 | arm64 | macOS 15.7.4 | `199880/200000`, first bad iter 120 |
| .NET 10.0.16 | arm64 | macOS 15.7.4 | identical |

SDK: `10.0.404`. Not yet tested on x64, Linux/Windows, or .NET 9 and earlier (so "regression?" is unknown).

## Why this is in BattleSim

BattleSim's determinism guarantee (same `BattleSetup` ⇒ byte-identical `FinalStateHash`) was intermittently
failing for *independently-built, value-identical* setups. The cause bisected to exactly this shape:
`Scenarios.MakeSetup` passed `i % 2` inline as the `Team` argument of a `UnitSpec` record constructor in a
hot build loop, so the builder silently emitted `Team = -1` on some units after tier-up. Two "identical"
setups were therefore not identical.

The fix in the product is to **hoist inline arithmetic out of constructor/method arguments in hot loops**
(see `src/Autobattler.Battle.Cli/Scenarios.cs` and the three defensive hoists in
`src/Autobattler.Battle/BattleSim.cs`). The permanent single-threaded `Gate6` regression test
(`tests/Autobattler.Battle.Tests/DeterminismGatesTests.cs`) goes red at ~iteration 120 if the hoist is ever
removed. Full arc: `docs/build-log.md`, the "Fx v2" entry.

## Upstream

Draft bug report: [`ISSUE.md`](ISSUE.md). Filed at dotnet/runtime: _<link to be added once filed>_.
