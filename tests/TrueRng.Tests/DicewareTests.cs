using System.Security.Cryptography;
using TrueRng.Core.Commands;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;

namespace TrueRng.Tests;

public class DicewareTests
{
    /// <summary>Hands out bytes that make Below(8192) and Below(7776) return the given 13-bit values.</summary>
    private sealed class Dice(params int[] values) : IRandomSource
    {
        public bool IsDemo => false;
        public bool IsTrueEntropy => true;
        public void Fill(Span<byte> b, CancellationToken ct = default)
        {
            ulong word = 0;   // the reader takes bits from the low end
            for (int i = 0; i < values.Length; i++) word |= (ulong)values[i] << (13 * i);
            BitConverter.TryWriteBytes(b, word);
        }
    }

    // SHA-256 of the files as published by the EFF and the diceware project.
    [Theory]
    [InlineData("en", 7776, "abacus", "zoom")] [InlineData("fr", 7776, "abaisse", null)] [InlineData("de", 7776, "aalen", null)] [InlineData("es", 8192, "abadesa", null)]
    [InlineData("it", 8192, "abate", null)] [InlineData("pt-br", 7776, "abacate", null)] [InlineData("ca", 8192, "aaron", null)]
    public void Built_in_lists_are_complete(string code, int size, string first, string? last)
    {
        var list = WordList.Load(code.ToUpperInvariant());
        Assert.Equal(size, list.Words.Count);
        Assert.Equal(size, list.Words.Distinct().Count());
        Assert.Equal(first, list.Words[0]);
        if (last is not null) Assert.Equal(last, list.Words[^1]);
        Assert.All(list.Words, w => Assert.Matches("^[A-Za-z'-]{3,9}$", w));
        using var stream = typeof(WordList).Assembly.GetManifestResourceStream($"words.{code}.txt")!;
        Assert.Equal(Hashes[code], Convert.ToHexStringLower(SHA256.HashData(stream)));
    }

    private static readonly Dictionary<string, string> Hashes = new()
    {
        ["ca"] = "53b6b14d20315bb163ebe365e52b731d497388b8ff8314d3d5050b62c5c68432",
        ["de"] = "a4a33aa6a9fd93f3d35a8a12c5899308ce4cc8c92cab76556a411ca97b232537",
        ["en"] = "addd35536511597a02fa0a9ff1e5284677b8883b83e986e43f15a3db996b903e",
        ["es"] = "20e7e54f4d1fa1d7e23aca0d11002ef42b1ac140ff9f3494b8e2f5f0ad686c35",
        ["fr"] = "48014d49bbe0691fc82f0b6121f5e50db74b49501403571f80bd7b6e9fbbe022",
        ["it"] = "151de0dfd72bc0be91cc26b77b693957e04c0dd29991bd7fde84176244d7aac9",
        ["pt-br"] = "e03a241cb53f251c9124ca85886e0316490319cca0eaea2c53883e89cefcafba",
    };

    [Fact]
    public void Known_dice_give_known_words()
    {
        // 8000 is outside the 7,776-word list, so it must be thrown away rather than wrapped round.
        var r = new RandomReader(new Dice(0, 7775, 8000, 1));
        Assert.Equal(["abacus zoom abdomen"], WordList.Load("en").Passphrases(r, new(3), 1));
        r = new RandomReader(new Dice(0, 7775, 8000, 1));
        Assert.Equal(["Abacus-Zoom-Abdomen"], WordList.Load("en").Passphrases(r, new(3, WordSeparator.Hyphen, true), 1));
    }

    [Fact]
    public void Every_word_is_equally_likely()
    {
        var list = WordList.Load("en");
        var counts = list.Passphrases(new RandomReader(new SeededSource(11)), new(100), 7776).SelectMany(p => p.Split(' ')).CountBy(w => w).ToDictionary();
        Assert.Equal(7776, counts.Count);
        double chi = counts.Values.Sum(n => (n - 100.0) * (n - 100.0) / 100), z = (chi - 7775) / Math.Sqrt(2 * 7775);
        Assert.InRange(z, -5, 5);
    }

    [Fact]
    public void Strength_is_honest()
    {
        Assert.Equal(6 * Math.Log2(7776), WordList.Load("en").EntropyBits(new()), 9);
        Assert.Equal(6 * 13, WordList.Load("es").EntropyBits(new(6, WordSeparator.None, true)), 9);
        // The French list has "internet" and "Internet", which merge when capitalised.
        var fr = WordList.Load("fr");
        Assert.Equal(Math.Log2(7776), fr.EntropyBits(new(1)), 9);
        Assert.Equal(Math.Log2(7776) - 2.0 / 7776, fr.EntropyBits(new(1, Capitalise: true)), 9);
    }

    [Fact]
    public void Ambiguous_joins_are_refused()
    {
        foreach (var (code, _) in WordList.Languages)
            foreach (var separator in Enum.GetValues<WordSeparator>())
                foreach (bool capitalise in new[] { false, true })
                {
                    var rules = new PassphraseRules(4, separator, capitalise);
                    if (code == "fr" && separator == WordSeparator.None && !capitalise) Assert.Contains("Use a separator", Assert.Throws<SettingException>(() => WordList.Load(code).Check(rules)).Message);
                    else WordList.Load(code).Check(rules);
                }
        var words = Enumerable.Range(1000, 1000).Select(i => $"w{i}");
        var hyphens = WordList.Parse(string.Join('\n', words.Append("a").Append("a-w1000")));
        Assert.Throws<SettingException>(() => hyphens.Check(new(2, WordSeparator.Hyphen)));
        hyphens.Check(new(2, WordSeparator.Dot));
        hyphens.Check(new(1, WordSeparator.Hyphen));
        Assert.Throws<SettingException>(() => hyphens.Check(new(0)));
        Assert.Throws<SettingException>(() => hyphens.Check(new(101)));
        // Capitals only mark the start of a word if there are none inside it.
        Assert.Throws<SettingException>(() => WordList.Parse(string.Join('\n', words.Append("a").Append("aB").Append("b"))).Check(new(2, WordSeparator.None, true)));
    }

    [Fact]
    public void Own_lists_are_checked()
    {
        string[] words = [.. Enumerable.Range(0, 1296).Select(i => $"é{i:0000}")];
        string Numbered(int i) => string.Concat(new[] { 216, 36, 6, 1 }.Select(p => (char)('1' + i / p % 6)));
        Assert.Equal(words, WordList.Parse("\uFEFF" + string.Join("\r\n", words) + "\r\n\r\n").Words);
        // Numbered and signed, like the original Diceware list.
        string signed = "-----BEGIN PGP SIGNED MESSAGE-----\nHash: SHA1\n\n" + string.Join('\n', words.Select((w, i) => $"{Numbered(i)}\t{w}")) + "\n-----BEGIN PGP SIGNATURE-----\nabc\n";
        Assert.Equal(words, WordList.Parse(signed).Words);
        Assert.Contains("has 0 words", Assert.Throws<SettingException>(() => WordList.Parse("")).Message);
        Assert.Contains("\"é0005\" more than once", Assert.Throws<SettingException>(() => WordList.Parse(string.Join('\n', words.Append("é0005")))).Message);
        Assert.Contains("one word per line", Assert.Throws<SettingException>(() => WordList.Parse(string.Join('\n', words.Append("two words")))).Message);
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, [.. Enumerable.Repeat((byte)0xE9, 5000)]);
            Assert.Contains("UTF-8", Assert.Throws<SettingException>(() => WordList.LoadFile(file)).Message);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Options_are_read_the_same_way_for_web_and_command_line()
    {
        var web = new Options(new Dictionary<string, string> { ["lang"] = "de", ["words"] = "x" });
        Assert.Equal("\"words\" must be a whole number.", Assert.Throws<SettingException>(() => Command.List("diceware", web, 1, WordList.Parse)).Message);
        var cli = new Options(["--lang", "xx"]);
        Assert.Contains("en, fr, de, es, it, pt-br, ca", Assert.Throws<SettingException>(() => Command.List("diceware", cli, 1, WordList.LoadFile)).Message);
        cli = new Options(["--lang", "de", "--wordlist", "a.txt"]);
        Assert.Contains("not both", Assert.Throws<SettingException>(() => Command.List("diceware", cli, 1, WordList.LoadFile)).Message);
    }
}
