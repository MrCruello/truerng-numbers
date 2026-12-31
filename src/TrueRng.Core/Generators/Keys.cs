using System.Numerics;

namespace TrueRng.Core.Generators;

public sealed record PasswordRules(int Length = 20, bool Lower = true, bool Upper = true, bool Digits = true, bool Symbols = true,
    bool AvoidLookalikes = false, bool RequireEachKind = true)
{
    internal string[] Kinds()
    {
        string Clean(string s) => AvoidLookalikes ? new string([.. s.Where(c => !"Il1O0o|`'\"".Contains(c))]) : s;
        var kinds = new List<string>();
        if (Lower) kinds.Add(Clean("abcdefghijklmnopqrstuvwxyz"));
        if (Upper) kinds.Add(Clean("ABCDEFGHIJKLMNOPQRSTUVWXYZ"));
        if (Digits) kinds.Add(Clean("0123456789"));
        if (Symbols) kinds.Add(Clean("!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~"));
        return [.. kinds];
    }

    /// <summary>log2 of the exact number of passwords these rules allow.</summary>
    public double EntropyBits()
    {
        int[] sizes = [.. Kinds().Select(k => k.Length)];
        int all = sizes.Sum();
        if (all == 0 || Length < 1) return 0;
        if (!RequireEachKind) return Length * Math.Log2(all);
        BigInteger allowed = 0;   // inclusion–exclusion over the kinds left out
        for (int mask = 0; mask < 1 << sizes.Length; mask++)
        {
            int left = all - sizes.Where((_, i) => (mask >> i & 1) == 1).Sum();
            allowed += (BitOperations.PopCount((uint)mask) % 2 == 0 ? 1 : -1) * BigInteger.Pow(left, Length);
        }
        return allowed.Sign <= 0 ? 0 : BigInteger.Log(allowed, 2);
    }
}

public enum ByteFormat { Hex, Base64, Binary }

public static class Keys
{
    public static List<string> Bytes(RandomReader r, int length, ByteFormat format, int count)
    {
        Numbers.CheckCount(count);
        if (length is < 1 or > 1 << 20) throw new SettingException("Length must be between 1 and 1,048,576 bytes.");
        if ((long)length * count > 1 << 26) throw new SettingException("That is more than 64 MB in total. Ask for less.");
        return [.. Enumerable.Range(0, count).Select(_ =>
        {
            byte[] b = r.Bytes(length);
            return format switch
            {
                ByteFormat.Hex => Convert.ToHexStringLower(b),
                ByteFormat.Base64 => Convert.ToBase64String(b),
                _ => string.Concat(b.Select(x => x.ToString("b8"))),
            };
        })];
    }

    public static List<string> Passwords(RandomReader r, PasswordRules rules, int count)
    {
        Numbers.CheckCount(count);
        string[] kinds = rules.Kinds();
        if (kinds.Length == 0) throw new SettingException("Choose at least one kind of character.");
        if (rules.Length is < 1 or > 1024) throw new SettingException("Password length must be between 1 and 1024.");
        if (rules.RequireEachKind && rules.Length < kinds.Length) throw new SettingException($"At least {kinds.Length} characters are needed to include every kind.");
        string all = string.Concat(kinds);
        return [.. Enumerable.Range(0, count).Select(_ =>
        {
            // Redraw the whole password until it qualifies, so every allowed one is equally likely.
            while (true)
            {
                r.Token.ThrowIfCancellationRequested();
                string p = string.Create(rules.Length, (r, all), static (span, s) =>
                {
                    for (int i = 0; i < span.Length; i++) span[i] = s.all[s.r.Below(s.all.Length)];
                });
                if (!rules.RequireEachKind || kinds.All(k => p.AsSpan().IndexOfAny(k) >= 0)) return p;
            }
        })];
    }

    public static List<string> Pins(RandomReader r, int digits, int count)
    {
        Numbers.CheckCount(count);
        if (digits is < 1 or > 64) throw new SettingException("PIN length must be between 1 and 64.");
        return [.. Enumerable.Range(0, count).Select(_ => string.Concat(Enumerable.Range(0, digits).Select(_ => (char)('0' + r.Below(10)))))];
    }

    public static List<string> Uuids(RandomReader r, int count)
    {
        Numbers.CheckCount(count);
        return [.. Enumerable.Range(0, count).Select(_ =>
        {
            byte[] b = r.Bytes(16);
            b[6] = (byte)((b[6] & 0x0F) | 0x40);
            b[8] = (byte)((b[8] & 0x3F) | 0x80);
            return new Guid(b, bigEndian: true).ToString();
        })];
    }
}
