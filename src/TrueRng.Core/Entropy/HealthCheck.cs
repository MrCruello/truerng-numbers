using System.Numerics;
using System.Security.Cryptography;

namespace TrueRng.Core.Entropy;

/// <summary>
/// Watches the stick's bytes for faults with the two continuous tests of NIST SP 800-90B section 4.4,
/// plus a check for repeated blocks. The stick whitens its output internally, so its true entropy
/// can't be measured from outside: these tests catch gross faults, not a subtle loss of entropy.
/// </summary>
public sealed class HealthCheck
{
    /// <summary>Entropy credited per byte. The vendor claims close to 8; half of that is relied on.</summary>
    public const int AssumedBitsPerByte = 4;
    /// <summary>At the assumed entropy, a healthy source trips a test about once in 2^30 tries. At 8 bits it practically never does.</summary>
    public const int FalseAlarmBits = 30;
    public const int WindowBytes = 512;

    /// <summary>Repetition count test: this many equal bytes in a row is a fault.</summary>
    public static readonly int RepetitionLimit = 1 + (FalseAlarmBits + AssumedBitsPerByte - 1) / AssumedBitsPerByte;
    /// <summary>Adaptive proportion test: this many of one byte value in a window is a fault.</summary>
    public static readonly int ProportionLimit = CriticalCount(WindowBytes, Math.Pow(2, -AssumedBitsPerByte), Math.Pow(2, -FalseAlarmBits));

    private readonly int[] _counts = new int[256];
    private byte[] _previousBlock = [];
    private int _last = -1, _run, _inWindow;
    private long _ones;

    public long TotalBytes { get; private set; }
    public double OnesFraction => TotalBytes == 0 ? 0 : _ones / (TotalBytes * 8.0);
    /// <summary>What went wrong, or null. A fault is permanent.</summary>
    public string? Fault { get; private set; }

    /// <summary>Checks one block. Returns false on a fault, after which nothing from the source should be used.</summary>
    public bool Add(ReadOnlySpan<byte> block)
    {
        if (Fault is not null) return false;
        // Only a digest is kept, so that used random data doesn't linger in memory.
        byte[] digest = SHA256.HashData(block);
        if (digest.AsSpan().SequenceEqual(_previousBlock)) Fault = "the same block of data arrived twice in a row";
        _previousBlock = digest;

        foreach (byte b in block)
        {
            TotalBytes++;
            _ones += BitOperations.PopCount(b);
            _run = b == _last ? _run + 1 : 1;
            _last = b;
            // SP 800-90B counts only a window's first value. Counting all of them is stricter.
            if (++_counts[b] >= ProportionLimit) Fault ??= $"one byte value appeared {ProportionLimit} times within {WindowBytes} bytes";
            if (_run >= RepetitionLimit) Fault ??= $"{RepetitionLimit} identical bytes arrived in a row";
            if (++_inWindow == WindowBytes)
            {
                Array.Clear(_counts);
                _inWindow = 0;
            }
        }
        return Fault is null;
    }

    /// <summary>Smallest count whose chance of being reached in n draws of probability p is at most alpha.</summary>
    internal static int CriticalCount(int n, double p, double alpha)
    {
        // Sums the binomial tail from the top down, where the terms are smallest.
        double tail = 0, logChoose = 0, logP = Math.Log(p), logQ = Math.Log(1 - p);
        for (int k = n; k > 0; k--)
        {
            tail += Math.Exp(logChoose + k * logP + (n - k) * logQ);
            if (tail > alpha) return k + 1;
            logChoose += Math.Log(k) - Math.Log(n - k + 1);
        }
        return 1;
    }
}
