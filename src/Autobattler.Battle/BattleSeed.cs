using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Autobattler.Battle;

/// <summary>
/// <c>battleSeed = U64(SHA256(runSeed ‖ round ‖ battleIndex))</c>, all little-endian. Applied by the
/// ORCHESTRATOR (seam/meta, out of scope here); <see cref="BattleSim.Resolve"/> never knows "round".
/// </summary>
/// <remarks>
/// This is BattleSim's own derivation — it is NOT part of the copied engine kernel (<see cref="Pcg32"/>).
/// </remarks>
public static class BattleSeed
{
    public static ulong Derive(ulong runSeed, int round, int battleIndex)
    {
        Span<byte> b = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(b, runSeed);
        BinaryPrimitives.WriteInt32LittleEndian(b[8..], round);
        BinaryPrimitives.WriteInt32LittleEndian(b[12..], battleIndex);
        Span<byte> h = stackalloc byte[32];
        SHA256.HashData(b, h);
        return BinaryPrimitives.ReadUInt64LittleEndian(h);
    }
}
