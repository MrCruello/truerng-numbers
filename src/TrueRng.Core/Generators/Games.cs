using System.Text.RegularExpressions;

namespace TrueRng.Core.Generators;

/// <param name="BonusFromSamePool">True when the bonus is another ball from the main drum.</param>
public sealed record Lottery(string Id, string Name, int Pick, int Pool, int BonusPick = 0, int BonusPool = 0, bool BonusFromSamePool = false)
{
    public static readonly Lottery[] Presets =
    [
        new("649", "Lotto 6/49 + bonus", 6, 49, 1, 49, true),
        new("euromillions", "EuroMillions 5/50 + 2/12", 5, 50, 2, 12),
        new("eurojackpot", "Eurojackpot 5/50 + 2/12", 5, 50, 2, 12),
        new("powerball", "Powerball (US) 5/69 + 1/26", 5, 69, 1, 26),
        new("megamillions", "Mega Millions 5/70 + 1/24", 5, 70, 1, 24),
        new("loto-fr", "Loto (France) 5/49 + 1/10", 5, 49, 1, 10),
    ];
}

public static partial class Games
{
    [GeneratedRegex(@"^\s*(\d{0,4})\s*d\s*(\d{1,6})\s*(?:([+-])\s*(\d{1,6}))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DicePattern();

    public static List<string> Dice(RandomReader r, string notation, int count)
    {
        Numbers.CheckCount(count);
        var m = DicePattern().Match(notation);
        if (!m.Success) throw new SettingException("Write dice as 2d6, d20 or 3d6+2.");
        int dice = m.Groups[1].Value.Length == 0 ? 1 : int.Parse(m.Groups[1].Value), sides = int.Parse(m.Groups[2].Value);
        int bonus = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) * (m.Groups[3].Value == "-" ? -1 : 1) : 0;
        if (dice is < 1 or > 1000 || sides < 2) throw new SettingException("Use 1 to 1000 dice with at least 2 sides.");
        return Repeat(count, () =>
        {
            int[] rolls = [.. Enumerable.Range(0, dice).Select(_ => r.Below(sides) + 1)];
            int total = rolls.Sum() + bonus;
            if (dice == 1 && bonus == 0) return $"{total}";
            string extra = bonus == 0 ? "" : bonus > 0 ? $" + {bonus}" : $" - {-bonus}";
            return $"{total}  ({string.Join(" + ", rolls)}{extra})";
        });
    }

    public static List<string> Coins(RandomReader r, int count)
    {
        Numbers.CheckCount(count);
        return Repeat(count, () => r.Bits(1) == 1 ? "Heads" : "Tails");
    }

    /// <summary>Shuffles a fresh deck for each result and deals from the top.</summary>
    public static List<string> Cards(RandomReader r, int deal, bool jokers, int count)
    {
        Numbers.CheckCount(count);
        string[] deck = [.. "♠♥♦♣".SelectMany(s => "A 2 3 4 5 6 7 8 9 10 J Q K".Split(' ').Select(v => v + s)),
                         .. jokers ? new[] { "Joker1", "Joker2" } : []];
        if (deal < 1 || deal > deck.Length) throw new SettingException($"Deal between 1 and {deck.Length} cards.");
        return Repeat(count, () =>
        {
            string[] cards = [.. deck];
            r.Shuffle<string>(cards);
            return string.Join(" ", cards.Take(deal));
        });
    }

    public static List<string> Draw(RandomReader r, Lottery g, int count)
    {
        Numbers.CheckCount(count);
        if (g.Pick < 1 || g.Pool < g.Pick || g.Pool > 1000) throw new SettingException("Pick at least 1 number, from a pool of up to 1000 that is large enough.");
        if (g.BonusPick < 0 || (g.BonusPick > 0 && (g.BonusFromSamePool ? g.Pool < g.Pick + g.BonusPick : g.BonusPool < g.BonusPick || g.BonusPool > 1000)))
            throw new SettingException("The bonus pool is too small, or larger than 1000.");
        return Repeat(count, () =>
        {
            int[] balls = Pool(r, g.Pool);
            string text = Join(balls.Take(g.Pick));
            if (g.BonusPick == 0) return text;
            var bonus = g.BonusFromSamePool ? balls.Skip(g.Pick).Take(g.BonusPick) : Pool(r, g.BonusPool).Take(g.BonusPick);
            return $"{text}  + {Join(bonus)}";
        });
    }

    private static int[] Pool(RandomReader r, int size)
    {
        int[] balls = [.. Enumerable.Range(1, size)];
        r.Shuffle<int>(balls);
        return balls;
    }

    private static string Join(IEnumerable<int> balls) => string.Join(" ", balls.Order().Select(b => b.ToString("00")));

    private static List<string> Repeat(int count, Func<string> make)
    {
        var list = new List<string>(count);
        for (int i = 0; i < count; i++) list.Add(make());
        return list;
    }
}
