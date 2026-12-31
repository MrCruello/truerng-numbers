using System.Numerics;
using System.Security.Cryptography;

namespace TrueRng.Core.Generators;

public static class Primes
{
    public const int MinBits = 8, MaxBits = 4096, Rounds = 40;
    private static readonly int[] Small = Sieve(8192);

    /// <summary>A random integer with exactly the given number of bits (the top bit is 1).</summary>
    public static BigInteger Integer(RandomReader r, int bits)
    {
        if (bits is < 1 or > MaxBits) throw new SettingException($"Bit length must be between 1 and {MaxBits}.");
        return (BigInteger.One << (bits - 1)) | r.BigBits(bits - 1);
    }

    /// <summary>A probable prime with exactly the given number of bits.</summary>
    public static BigInteger Prime(RandomReader r, int bits)
    {
        if (bits is < MinBits or > MaxBits) throw new SettingException($"Prime length must be between {MinBits} and {MaxBits} bits.");
        // Up to 512 bits every candidate is drawn fresh, so all primes are equally likely. Above
        // that, search upwards from a random start as OpenSSL does; fresh draws would take
        // megabits of entropy per prime, and the resulting bias is negligible.
        if (bits <= 512)
        {
            while (true)
            {
                r.Token.ThrowIfCancellationRequested();
                BigInteger c = Integer(r, bits) | 1;
                if (PassesTrialDivision(c) && IsProbablePrime(c)) return c;
            }
        }
        while (true)
        {
            BigInteger start = Integer(r, bits) | 1;
            if (Search(start, bits, r.Token) is BigInteger p) return p;
        }
    }

    private static BigInteger? Search(BigInteger start, int bits, CancellationToken ct)
    {
        int[] residues = [.. Small.Select(p => (int)(start % p))];
        var batch = new List<BigInteger>();
        int width = Math.Max(1, Environment.ProcessorCount);
        for (int offset = 0; offset < 1 << 20; offset += 2)
        {
            bool survives = true;
            for (int i = 1; i < Small.Length && survives; i++) survives = (residues[i] + offset) % Small[i] != 0;
            if (survives) batch.Add(start + offset);
            if (batch.Count < width) continue;
            ct.ThrowIfCancellationRequested();
            var ok = new bool[batch.Count];
            Parallel.For(0, batch.Count, i => ok[i] = MillerRabin(batch[i], 2));
            for (int i = 0; i < ok.Length; i++)
                if (ok[i] && batch[i].GetBitLength() == bits && IsProbablePrime(batch[i], ct)) return batch[i];
            batch.Clear();
        }
        return null;
    }

    private static bool PassesTrialDivision(BigInteger n)
    {
        foreach (int p in Small)
        {
            if (n == p) return true;
            if (n % p == 0) return false;
        }
        return true;
    }

    /// <summary>40 Miller–Rabin rounds. Test bases only affect the check, so they come from the system generator.</summary>
    public static bool IsProbablePrime(BigInteger n, CancellationToken ct = default)
    {
        if (n < 2) return false;
        if (n < 4) return true;
        if (n.IsEven) return false;
        var bases = new BigInteger[Rounds];
        byte[] buffer = new byte[n.GetByteCount() + 8];
        for (int i = 0; i < Rounds; i++)
        {
            RandomNumberGenerator.Fill(buffer);
            bases[i] = 2 + new BigInteger(buffer, isUnsigned: true) % (n - 3);
        }
        if (n.GetBitLength() < 512) return bases.All(a => MillerRabin(n, a));
        return Parallel.ForEach(bases, new ParallelOptions { CancellationToken = ct },
            (a, state) => { if (!MillerRabin(n, a)) state.Stop(); }).IsCompleted;
    }

    private static bool MillerRabin(BigInteger n, BigInteger a)
    {
        BigInteger d = n - 1;
        int s = (int)BigInteger.TrailingZeroCount(d);
        BigInteger x = BigInteger.ModPow(a, d >> s, n);
        if (x.IsOne || x == n - 1) return true;
        for (int i = 1; i < s; i++)
        {
            x = x * x % n;
            if (x == n - 1) return true;
        }
        return false;
    }

    private static int[] Sieve(int limit)
    {
        var composite = new bool[limit];
        var primes = new List<int>();
        for (int i = 2; i < limit; i++)
        {
            if (composite[i]) continue;
            primes.Add(i);
            for (int j = i * i; j < limit; j += i) composite[j] = true;
        }
        return [.. primes];
    }
}
