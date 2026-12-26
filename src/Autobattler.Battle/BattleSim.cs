using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Autobattler.Battle;

/// <summary>
/// NEAR-EMPTY determinism harness (Slice 0). Grows into the full §4 tick loop
/// (retarget → move → attack → projectile-resolve → death → end-check) in later slices.
/// </summary>
/// <remarks>
/// Guarantee: the same <see cref="BattleSetup"/> ⇒ a byte-identical <c>FinalStateHash</c>,
/// in-process, on the same machine and build. All sim arithmetic goes through <see cref="Fx"/> /
/// <see cref="Vec2"/>; all hashing through <see cref="Hash"/>; iteration is always by ascending
/// <c>SlotIndex</c>; there is no <c>Dictionary</c>/<c>HashSet</c> in simulated state.
/// </remarks>
public static class BattleSim
{
    public static BattleResult Resolve(BattleSetup setup)
    {
        int n = setup.Units.Length;
        var pos  = new Vec2[n];
        var team = new int[n];
        for (int i = 0; i < n; i++) { pos[i] = setup.Units[i].Pos; team[i] = setup.Units[i].Team; }

        var sim      = Pcg32.Seed(setup.Seed, 1);    // gameplay stream (id 1)
        var cosmetic = Pcg32.Seed(setup.Seed, 2);    // view-only (id 2); must NOT affect the hash

        var p = setup.Params;
        for (int tick = 0; tick < p.MaxTicks; tick++)
        {
            var next = new Vec2[n];
            for (int i = 0; i < n; i++)              // ascending SlotIndex order
            {
                int tgt = NearestEnemy(i, pos, team);                       // O(n^2); spatial grid lands in Slice 5
                Vec2 step = tgt < 0 ? pos[i] : pos[i].StepToward(pos[tgt], p.Speed);

                // PLACEHOLDER sim-stream consumer so seed-sensitivity (gate 5) is meaningful before
                // combat exists. Per the spec, once real combat lands the sim stream feeds damage
                // variance / crit and movement becomes deterministic (no jitter) — REMOVE this then.
                uint j;
                (sim, j) = Jitter(sim);
                step += new Vec2(Fx.FromInt((int)j % 3 - 1) * new Fx(0.001), Fx.FromInt(0));

                step += Separation(i, pos, team);                           // capped nudge, deterministic
                next[i] = step.Clamp(p.ArenaW, p.ArenaH);
            }
            pos = next;

            // Cosmetic draws prove stream separation: they must never touch the hash (gate 4).
            for (int c = 0; c < setup.CosmeticDrawsPerTick; c++) { (cosmetic, _) = Pcg32.Next(cosmetic); }
        }

        int survivors = n;                            // near-empty: no deaths yet (Slice 1 adds them)
        int outcome = Placeholder(pos, team);
        return new BattleResult(outcome, p.MaxTicks, survivors, Hash(pos, team, sim, p.MaxTicks));
    }

    private static (RngState, uint) Jitter(RngState s) => Pcg32.NextBelow(s, 3);

    private static int NearestEnemy(int i, Vec2[] pos, int[] team)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int k = 0; k < pos.Length; k++)          // ascending SlotIndex; lower index wins ties
        {
            if (team[k] == team[i]) continue;
            double d = (pos[k] - pos[i]).LenSq.V;
            if (d < bestD) { bestD = d; best = k; }
        }
        return best;
    }

    private static Vec2 Separation(int i, Vec2[] pos, int[] team)
    {
        var push   = new Vec2(new Fx(0), new Fx(0));
        var origin = new Vec2(new Fx(0), new Fx(0));
        var cap    = new Fx(0.05);
        for (int k = 0; k < pos.Length; k++)
        {
            if (k == i || team[k] != team[i]) continue;
            var d = pos[i] - pos[k];
            double lenSq = d.LenSq.V;
            if (lenSq < 1.0 && lenSq > 1e-9)
                push += d.StepToward(origin, cap) * new Fx(-1);
        }
        return push;
    }

    private static int Placeholder(Vec2[] pos, int[] team)
    {
        double a = 0, b = 0;
        for (int i = 0; i < pos.Length; i++) { if (team[i] == 0) a += pos[i].X.V; else b += pos[i].X.V; }
        return a >= b ? 0 : 1;
    }

    /// <summary>
    /// Canonical state hash: fixed field order, explicit LITTLE-ENDIAN (never <c>BitConverter</c>),
    /// no map iteration. Slice 1+ extends the per-entity layout (hp, cooldown, targetSlot, alive,
    /// then structures) — any change re-pins golden hashes deliberately, via PR.
    /// </summary>
    internal static string Hash(Vec2[] pos, int[] team, RngState sim, int ticks)
    {
        var buf = new byte[pos.Length * (8 + 8 + 4) + 8 + 8 + 4];
        int o = 0;
        void W8(long v) { BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(o), v); o += 8; }
        void W4(int v)  { BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o), v); o += 4; }

        for (int i = 0; i < pos.Length; i++) { W8(pos[i].X.Bits); W8(pos[i].Y.Bits); W4(team[i]); }
        W8(unchecked((long)sim.State));
        W8(unchecked((long)sim.Stream));
        W4(ticks);
        return Convert.ToHexStringLower(SHA256.HashData(buf));
    }
}
