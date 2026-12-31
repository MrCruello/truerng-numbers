using System.Buffers.Binary;
using System.Numerics;

namespace TrueRng.Core.Entropy;

/// <summary>
/// Keccak-f[1600] sponge, matching upstream Keccak/KeccakF-1600-reference.c
/// (absorb = XOR into the start of the state, then permute; extract = copy, no permute).
/// </summary>
public sealed class Keccak1600
{
    public const int StateBytes = 200;
    private static readonly int[] Rho = BuildRho();
    private static readonly ulong[] RoundConstants = BuildRoundConstants();
    private readonly ulong[] _a = new ulong[25];

    public void Absorb(ReadOnlySpan<byte> data)
    {
        if (data.Length % 8 != 0 || data.Length > StateBytes)
            throw new ArgumentException("Data must be whole 64-bit lanes and fit the state.", nameof(data));
        for (int i = 0; i < data.Length / 8; i++)
            _a[i] ^= BinaryPrimitives.ReadUInt64LittleEndian(data[(i * 8)..]);
        Permute();
    }

    public void Extract(Span<byte> output)
    {
        if (output.Length > StateBytes) throw new ArgumentException("Too long.", nameof(output));
        Span<byte> lane = stackalloc byte[8];
        for (int i = 0; i < output.Length; i += 8)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(lane, _a[i / 8]);
            lane[..Math.Min(8, output.Length - i)].CopyTo(output[i..]);
        }
        lane.Clear();
    }

    public void Clear() => Array.Clear(_a);

    public void Permute()
    {
        Span<ulong> c = stackalloc ulong[5];
        Span<ulong> b = stackalloc ulong[25];
        foreach (ulong rc in RoundConstants)
        {
            for (int x = 0; x < 5; x++)
                c[x] = _a[x] ^ _a[x + 5] ^ _a[x + 10] ^ _a[x + 15] ^ _a[x + 20];
            for (int x = 0; x < 5; x++)
            {
                ulong d = BitOperations.RotateLeft(c[(x + 1) % 5], 1) ^ c[(x + 4) % 5];
                for (int y = 0; y < 25; y += 5) _a[x + y] ^= d;
            }
            for (int x = 0; x < 5; x++)
                for (int y = 0; y < 5; y++)
                    b[y + 5 * ((2 * x + 3 * y) % 5)] = BitOperations.RotateLeft(_a[x + 5 * y], Rho[x + 5 * y]);
            for (int y = 0; y < 25; y += 5)
                for (int x = 0; x < 5; x++)
                    _a[x + y] = b[x + y] ^ (~b[(x + 1) % 5 + y] & b[(x + 2) % 5 + y]);
            _a[0] ^= rc;
        }
    }

    private static int[] BuildRho()
    {
        var rho = new int[25];
        int x = 1, y = 0;
        for (int t = 0; t < 24; t++)
        {
            rho[x + 5 * y] = (t + 1) * (t + 2) / 2 % 64;
            (x, y) = (y, (2 * x + 3 * y) % 5);
        }
        return rho;
    }

    private static ulong[] BuildRoundConstants()
    {
        var rc = new ulong[24];
        byte lfsr = 1;
        for (int i = 0; i < 24; i++)
            for (int j = 0; j < 7; j++)
            {
                bool bit = (lfsr & 1) != 0;
                lfsr = (byte)((lfsr & 0x80) != 0 ? (lfsr << 1) ^ 0x71 : lfsr << 1);
                if (bit) rc[i] ^= 1UL << ((1 << j) - 1);
            }
        return rc;
    }
}
