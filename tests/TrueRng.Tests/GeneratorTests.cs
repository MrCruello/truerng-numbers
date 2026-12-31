using System.Globalization;
using System.Numerics;
using TrueRng.Core;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;

namespace TrueRng.Tests;

/// <summary>Seeded and fast; stands in for the noise pipeline where only the generator is under test.</summary>
internal sealed class SeededSource(int seed, bool demo = false, bool isTrue = true) : IRandomSource
{
    private readonly Random _r = new(seed);
    public bool IsDemo => demo;
    public bool IsTrueEntropy => isTrue;
    public void Fill(Span<byte> b, CancellationToken ct = default) { ct.ThrowIfCancellationRequested(); _r.NextBytes(b); }
}

public class GeneratorTests
{
    private static RandomReader R(int seed = 1) => new(new SeededSource(seed));

    private static void Uniform(IEnumerable<int> values, int categories)
    {
        var counts = new int[categories];
        int n = 0;
        foreach (int v in values) { counts[v]++; n++; }
        double e = (double)n / categories, chi = counts.Sum(c => (c - e) * (c - e) / e);
        Assert.InRange((chi - (categories - 1)) / Math.Sqrt(2.0 * (categories - 1)), -5, 5);
    }

    [Theory]
    [InlineData(2)] [InlineData(3)] [InlineData(6)] [InlineData(10)] [InlineData(26)] [InlineData(100)]
    public void Below_is_uniform(int n)
    {
        var r = R(n);
        Uniform(Enumerable.Range(0, 200_000).Select(_ => r.Below(n)), n);
    }

    [Fact]
    public void Bits_cover_all_widths()
    {
        var r = R();
        for (int w = 0; w <= 64; w++)
        {
            ulong any = 0, all = ulong.MaxValue;
            for (int i = 0; i < 200; i++) { ulong v = r.Bits(w); any |= v; all &= v; }
            Assert.Equal(w == 64 ? ulong.MaxValue : (1UL << w) - 1, any);
            Assert.Equal(0UL, all);
        }
        Assert.Equal(0UL, r.Below(1UL));
    }

    [Fact]
    public void Integers_stay_in_range_and_reach_both_ends()
    {
        var v = Numbers.Integers(R(), -3, 3, 5000);
        Assert.Equal(-3, v.Min());
        Assert.Equal(3, v.Max());
        Uniform(v.Select(x => (int)x + 3), 7);
        BigInteger huge = BigInteger.Pow(10, 60);
        Assert.All(Numbers.Integers(R(), huge, huge + 5, 50), x => Assert.InRange(x, huge, huge + 5));
    }

    [Fact]
    public void Unique_integers_are_a_fair_permutation()
    {
        Assert.Equal(Enumerable.Range(1, 1000), Numbers.Integers(R(), 1, 1000, 1000, unique: true, sort: true).Select(x => (int)x));
        var r = R(5);
        var orders = Enumerable.Range(0, 60_000).Select(_ => Numbers.Integers(r, 0, 2, 3, unique: true)).Select(p => (int)(p[0] * 9 + p[1] * 3 + p[2])).ToList();
        int[] kinds = [.. orders.Distinct().Order()];
        Assert.Equal(6, kinds.Length);
        Uniform(orders.Select(o => Array.IndexOf(kinds, o)), 6);
        Assert.Equal(100_000, Numbers.Integers(R(), 0, BigInteger.Pow(2, 100), 100_000, unique: true).Distinct().Count());
        Assert.Throws<SettingException>(() => Numbers.Integers(R(), 1, 5, 6, unique: true));
        Assert.Throws<SettingException>(() => Numbers.Integers(R(), 5, 1, 1));
    }

    [Fact]
    public void Decimals_have_exact_places_and_bounds()
    {
        var v = Numbers.Decimals(R(), -0.25m, 0.251m, 2, 5000);
        Assert.All(v, s => Assert.Matches(@"^-?0\.\d\d$", s));
        Assert.Equal(-0.25m, v.Min(s => decimal.Parse(s, CultureInfo.InvariantCulture)));
        Assert.Equal(0.25m, v.Max(s => decimal.Parse(s, CultureInfo.InvariantCulture)));
        Assert.DoesNotContain("-0.00", v);
        Assert.Throws<SettingException>(() => Numbers.Decimals(R(), 0.11m, 0.19m, 1, 1));
        Assert.Equal("7", Numbers.Decimals(R(), 6.5m, 7.5m, 0, 1)[0]);
    }

    [Fact]
    public void Distributions_have_the_right_moments()
    {
        double[] n = [.. Numbers.Normal(R(), 100, 15, 6, 200_000).Select(s => double.Parse(s, CultureInfo.InvariantCulture))];
        double mean = n.Average(), sd = Math.Sqrt(n.Average(x => (x - mean) * (x - mean)));
        Assert.InRange(mean, 99.8, 100.2);
        Assert.InRange(sd, 14.8, 15.2);
        Assert.InRange(n.Count(x => Math.Abs(x - 100) < 15) / 200_000.0, 0.677, 0.688);
        double[] e = [.. Numbers.Exponential(R(), 2, 9, 200_000).Select(s => double.Parse(s, CultureInfo.InvariantCulture))];
        Assert.InRange(e.Average(), 0.493, 0.507);
        Assert.True(e.Min() >= 0);
        Assert.Throws<SettingException>(() => Numbers.Normal(R(), 0, 0, 2, 1));
        Assert.Throws<SettingException>(() => Numbers.Exponential(R(), double.NaN, 2, 1));
    }

    [Fact]
    public void Dice_coins_and_cards()
    {
        Uniform(Games.Dice(R(), "d6", 60_000).Select(s => int.Parse(s) - 1), 6);
        Assert.All(Games.Dice(R(), "3d6+2", 500), s =>
        {
            int[] p = [.. s.Split(" (+)".ToCharArray(), StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
            Assert.Equal(p[0], p.Skip(1).Sum());
            Assert.Equal(5, p.Length);
        });
        foreach (string bad in new[] { "", "d1", "0d6", "2x6", "d6+", "9999d6" }) Assert.Throws<SettingException>(() => Games.Dice(R(), bad, 1));
        Uniform(Games.Coins(R(), 10_000).Select(c => c == "Heads" ? 1 : 0), 2);
        Assert.Equal(52, Games.Cards(R(), 52, false, 1)[0].Split(' ').Distinct().Count());
        Assert.Equal(54, Games.Cards(R(), 54, true, 1)[0].Split(' ').Distinct().Count());
        Assert.Throws<SettingException>(() => Games.Cards(R(), 53, false, 1));
    }

    [Fact]
    public void Lottery_draws_follow_the_rules()
    {
        foreach (var g in Lottery.Presets)
            foreach (string line in Games.Draw(R(), g, 300))
            {
                int[][] sets = [.. line.Split('+').Select(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray())];
                Assert.Equal(g.Pick, sets[0].Distinct().Count());
                Assert.All(sets[0], b => Assert.InRange(b, 1, g.Pool));
                Assert.Equal(g.BonusPick, sets[1].Distinct().Count());
                Assert.All(sets[1], b => Assert.InRange(b, 1, g.BonusPool));
                if (g.BonusFromSamePool) Assert.Empty(sets[0].Intersect(sets[1]));
            }
        Assert.Throws<SettingException>(() => Games.Draw(R(), new("x", "x", 7, 6), 1));
    }

    [Fact]
    public void Byte_formats_and_uuids()
    {
        Assert.Matches("^[0-9a-f]{64}$", Keys.Bytes(R(), 32, ByteFormat.Hex, 1)[0]);
        Assert.Equal(32, Convert.FromBase64String(Keys.Bytes(R(), 32, ByteFormat.Base64, 1)[0]).Length);
        Assert.Matches("^[01]{24}$", Keys.Bytes(R(), 3, ByteFormat.Binary, 1)[0]);
        Assert.All(Keys.Uuids(R(), 500), u => Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", u));
        Uniform(Keys.Pins(R(), 4, 20_000).SelectMany(p => p).Select(c => c - '0'), 10);
    }

    [Fact]
    public void Passwords_follow_rules_and_report_exact_entropy()
    {
        Assert.All(Keys.Passwords(R(), new(8, AvoidLookalikes: true), 2000), p =>
        {
            Assert.Equal(8, p.Length);
            Assert.True(p.Any(char.IsLower) && p.Any(char.IsUpper) && p.Any(char.IsDigit) && p.Any(c => !char.IsLetterOrDigit(c)));
            Assert.DoesNotContain(p, c => "Il1O0o|`'\"".Contains(c));
        });
        Assert.Equal(20 * Math.Log2(94), new PasswordRules(RequireEachKind: false).EntropyBits(), 9);
        // Two characters, one digit and one lower-case letter: 2 * 26 * 10 possibilities.
        Assert.Equal(Math.Log2(520), new PasswordRules(2, Upper: false, Symbols: false).EntropyBits(), 9);
        Assert.Throws<SettingException>(() => Keys.Passwords(R(), new(3), 1));
        Assert.Throws<SettingException>(() => Keys.Passwords(R(), new(8, false, false, false, false), 1));
    }

    [Fact]
    public void Primality_of_known_numbers()
    {
        int[] sieve = [.. Enumerable.Range(2, 3000).Where(n => Enumerable.Range(2, (int)Math.Sqrt(n)).All(d => d >= n || n % d != 0))];
        Assert.Equal(sieve, Enumerable.Range(2, 3000).Where(n => Primes.IsProbablePrime(n)));
        foreach (int carmichael in new[] { 561, 41041, 825265, 321197185 }) Assert.False(Primes.IsProbablePrime(carmichael));
        Assert.True(Primes.IsProbablePrime(BigInteger.Pow(2, 521) - 1));
        Assert.False(Primes.IsProbablePrime(BigInteger.Pow(2, 523) - 1));
    }

    [Theory]
    [InlineData(8)] [InlineData(9)] [InlineData(64)] [InlineData(512)] [InlineData(513)] [InlineData(1024)]
    public void Primes_have_the_exact_length(int bits)
    {
        BigInteger p = Primes.Prime(R(bits), bits);
        Assert.Equal(bits, p.GetBitLength());
        Assert.True(Primes.IsProbablePrime(p));
        Assert.Equal(bits, Primes.Integer(R(), bits).GetBitLength());
    }

    [Fact]
    public void All_8_bit_primes_are_equally_likely()
    {
        int[] primes = [.. Enumerable.Range(128, 128).Where(n => Primes.IsProbablePrime(n))];
        var r = R(9);
        Uniform(Enumerable.Range(0, 20_000).Select(_ => Array.IndexOf(primes, (int)Primes.Prime(r, 8))), primes.Length);
    }

    [Fact]
    public void Results_are_formatted_and_demo_is_marked()
    {
        Assert.Equal($"1{Environment.NewLine}", ResultWriter.Format(["1"], TextFormat.Text, false));
        Assert.StartsWith("# DEMO", ResultWriter.Format(["1"], TextFormat.Csv, true));
        Assert.Contains("1,\"a\"\"b\"", ResultWriter.Format(["a\"b"], TextFormat.Csv, false));
        Assert.Contains("\"demo\": true", ResultWriter.Format(["1"], TextFormat.Json, true));
        Assert.Equal("DEMO-x.txt", Path.GetFileName(ResultWriter.OutputPath("x.txt", true)));
        Assert.Equal("x.txt", Path.GetFileName(ResultWriter.OutputPath("x.txt", false)));
    }
}
