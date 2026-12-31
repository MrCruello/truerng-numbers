using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using TrueRng.Core.Entropy;

namespace TrueRng.Core.Generators;

/// <summary>Draws unbiased values from a source, a few bits at a time so entropy isn't wasted.</summary>
public sealed class RandomReader(IRandomSource source, CancellationToken ct = default)
{
    private readonly byte[] _word = new byte[8];
    private ulong _bits;
    private int _available;

    public IRandomSource Source => source;
    public CancellationToken Token => ct;

    public void Fill(Span<byte> buffer) => source.Fill(buffer, ct);

    public byte[] Bytes(int count)
    {
        var b = new byte[count];
        Fill(b);
        return b;
    }

    /// <summary>Returns 0–64 random bits.</summary>
    public ulong Bits(int count)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)count, 64u, nameof(count));
        ulong result = 0;
        while (count > 0)
        {
            if (_available == 0)
            {
                source.Fill(_word, ct);
                _bits = BinaryPrimitives.ReadUInt64LittleEndian(_word);
                CryptographicOperations.ZeroMemory(_word);
                _available = 64;
            }
            int take = Math.Min(count, _available);
            result = take == 64 ? _bits : (result << take) | (_bits & ((1UL << take) - 1));
            _bits = take == 64 ? 0 : _bits >> take;
            _available -= take;
            count -= take;
        }
        return result;
    }

    /// <summary>Uniform in [0, bound). Out-of-range draws are redrawn, so there is no modulo bias.</summary>
    public ulong Below(ulong bound)
    {
        ArgumentOutOfRangeException.ThrowIfZero(bound);
        int bits = 64 - BitOperations.LeadingZeroCount(bound - 1);
        ulong v;
        do v = Bits(bits); while (v >= bound);
        return v;
    }

    public int Below(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bound);
        return (int)Below((ulong)bound);
    }

    /// <summary>Uniform in [0, bound) for any size of bound.</summary>
    public BigInteger Below(BigInteger bound)
    {
        if (bound <= 0) throw new ArgumentOutOfRangeException(nameof(bound));
        if (bound <= ulong.MaxValue) return Below((ulong)bound);
        int bits = (int)(bound - 1).GetBitLength();
        BigInteger v;
        do v = BigBits(bits); while (v >= bound);
        return v;
    }

    public BigInteger BigBits(int bits)
    {
        if (bits <= 64) return Bits(bits);
        byte[] b = Bytes((bits + 7) / 8);
        if (bits % 8 != 0) b[^1] &= (byte)((1 << (bits % 8)) - 1);
        return new BigInteger(b, isUnsigned: true);
    }

    /// <summary>Uniform in (0, 1], with 53 random bits.</summary>
    public double UnitExclusiveZero() => (Bits(53) + 1) * (1.0 / (1UL << 53));

    public void Shuffle<T>(Span<T> items)
    {
        for (int i = items.Length - 1; i > 0; i--)
        {
            int j = Below(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
