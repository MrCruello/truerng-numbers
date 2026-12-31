using System.Globalization;
using System.Numerics;

namespace TrueRng.Core.Generators;

/// <summary>A setting the user can correct. The message is shown as is.</summary>
public sealed class SettingException(string message) : Exception(message);

public static class Numbers
{
    public const int MaxCount = 1_000_000;

    public static void CheckCount(int count)
    {
        if (count is < 1 or > MaxCount) throw new SettingException($"Count must be between 1 and {MaxCount:N0}.");
    }

    public static List<BigInteger> Integers(RandomReader r, BigInteger min, BigInteger max, int count, bool unique = false, bool sort = false)
    {
        CheckCount(count);
        if (min > max) throw new SettingException("Minimum must not be greater than maximum.");
        BigInteger range = max - min + 1;
        if (range.GetBitLength() > 4097) throw new SettingException("That range is too large (the limit is 4096 bits).");
        if (unique && range < count) throw new SettingException($"Only {range} different values exist in that range, so {count} without repeats is impossible.");
        var result = new List<BigInteger>(count);
        // Sparse Fisher–Yates: only displaced positions are stored, so any range size works.
        var moved = unique ? new Dictionary<BigInteger, BigInteger>() : null;
        for (int i = 0; i < count; i++)
        {
            r.Token.ThrowIfCancellationRequested();
            if (moved is null) { result.Add(min + r.Below(range)); continue; }
            BigInteger j = i + r.Below(range - i);
            result.Add(min + moved.GetValueOrDefault(j, j));
            moved[j] = moved.GetValueOrDefault(i, i);
            moved.Remove(i);
        }
        if (sort) result.Sort();
        return result;
    }

    /// <summary>Uniform over every value with the given number of decimals in [min, max].</summary>
    public static List<string> Decimals(RandomReader r, decimal min, decimal max, int places, int count)
    {
        CheckCount(count);
        CheckPlaces(places, 28);
        if (min > max) throw new SettingException("Minimum must not be greater than maximum.");
        BigInteger lo = Scale(min, places, roundUp: true), hi = Scale(max, places, roundUp: false);
        if (lo > hi) throw new SettingException($"No value with {places} decimal places lies in that range.");
        var result = new List<string>(count);
        for (int i = 0; i < count; i++) result.Add(Fixed(lo + r.Below(hi - lo + 1), places));
        return result;
    }

    public static List<string> Normal(RandomReader r, double mean, double sd, int places, int count)
    {
        CheckCount(count);
        CheckPlaces(places, 15);
        if (!double.IsFinite(mean) || !double.IsFinite(sd) || sd <= 0) throw new SettingException("Standard deviation must be greater than zero.");
        var result = new List<string>(count);
        while (result.Count < count)
        {
            var (a, b) = GaussianPair(r.UnitExclusiveZero(), r.UnitExclusiveZero());
            result.Add(Fixed(mean + sd * a, places));
            if (result.Count < count) result.Add(Fixed(mean + sd * b, places));
        }
        return result;
    }

    public static List<string> Exponential(RandomReader r, double rate, int places, int count)
    {
        CheckCount(count);
        CheckPlaces(places, 15);
        if (!double.IsFinite(rate) || rate <= 0) throw new SettingException("Rate must be greater than zero.");
        var result = new List<string>(count);
        for (int i = 0; i < count; i++) result.Add(Fixed(Math.Abs(Math.Log(r.UnitExclusiveZero())) / rate, places));
        return result;
    }

    /// <summary>Box–Muller transform of two uniforms in (0, 1].</summary>
    internal static (double, double) GaussianPair(double u, double v)
    {
        double radius = Math.Sqrt(-2 * Math.Log(u));
        var (sin, cos) = Math.SinCos(2 * Math.PI * v);
        return (radius * cos, radius * sin);
    }

    private static void CheckPlaces(int places, int max)
    {
        if (places < 0 || places > max) throw new SettingException($"Decimal places must be between 0 and {max}.");
    }

    private static string Fixed(double v, int places) => v.ToString("F" + places, CultureInfo.InvariantCulture);

    private static BigInteger Scale(decimal v, int places, bool roundUp)
    {
        int[] parts = decimal.GetBits(v);
        BigInteger digits = ((BigInteger)(uint)parts[2] << 64) | ((BigInteger)(uint)parts[1] << 32) | (uint)parts[0];
        if (parts[3] < 0) digits = -digits;
        int shift = places - ((parts[3] >> 16) & 0xFF);
        if (shift >= 0) return digits * BigInteger.Pow(10, shift);
        BigInteger unit = BigInteger.Pow(10, -shift), q = BigInteger.DivRem(digits, unit, out var rest);
        if (rest > 0 && roundUp) q++;
        if (rest < 0 && !roundUp) q--;
        return q;
    }

    private static string Fixed(BigInteger scaled, int places)
    {
        string s = BigInteger.Abs(scaled).ToString(CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
        if (places > 0) s = s[..^places] + "." + s[^places..];
        return scaled.Sign < 0 ? "-" + s : s;
    }
}
