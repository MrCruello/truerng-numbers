using System.Text;
using System.Text.RegularExpressions;

namespace TrueRng.Core.Generators;

public enum WordSeparator { Space, Hyphen, Dot, None }

public sealed record PassphraseRules(int Words = 6, WordSeparator Separator = WordSeparator.Space, bool Capitalise = false)
{
    public const int MaxWords = 100;
    public string Join => Separator switch { WordSeparator.Space => " ", WordSeparator.Hyphen => "-", WordSeparator.Dot => ".", _ => "" };
}

/// <summary>A Diceware word list: one of the built-in ones, or the user's own.</summary>
public sealed partial class WordList
{
    public const int MinWords = 1000, MaxFileBytes = 4 << 20;

    /// <summary>Built-in lists, by the code used on the command line. Sources and licences are in THIRD-PARTY-NOTICES.md.</summary>
    public static readonly (string Code, string Name)[] Languages =
    [
        ("en", "English"), ("fr", "French"), ("de", "German"), ("es", "Spanish"), ("it", "Italian"), ("pt-br", "Portuguese (Brazil)"), ("ca", "Catalan"),
    ];

    private readonly string[] _words, _capitalised;

    private WordList(string[] words) => (_words, _capitalised) = (words, [.. words.Select(Capital)]);

    public IReadOnlyList<string> Words => _words;

    public static WordList Load(string code)
    {
        string? known = Languages.Select(l => l.Code).FirstOrDefault(c => c.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (known is null) throw new SettingException($"The language must be one of: {string.Join(", ", Languages.Select(l => l.Code))}.");
        using var stream = typeof(WordList).Assembly.GetManifestResourceStream($"words.{known}.txt")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

    public static WordList LoadFile(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes) throw new SettingException("That file is too large to be a word list (over 4 MB).");
        try { return Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(File.ReadAllBytes(path))); }
        catch (DecoderFallbackException) { throw new SettingException("The word list must be saved as UTF-8 text."); }
    }

    /// <summary>
    /// Reads one word per line, with or without dice numbers such as "11111 abacus".
    /// In a numbered list, other lines (titles, signatures) are ignored.
    /// </summary>
    public static WordList Parse(string text)
    {
        string[] lines = [.. text.TrimStart('\uFEFF').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        var numbered = lines.Select(l => Numbered().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToArray();
        string[] words = numbered.Length >= MinWords ? numbered : lines;
        if (words.FirstOrDefault(w => w.Length > 64 || w.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) is string bad)
            throw new SettingException($"A word list needs one word per line. This line isn't a single word: \"{(bad.Length > 40 ? bad[..40] + "…" : bad)}\"");
        if (words.Length < MinWords) throw new SettingException($"The word list has {words.Length:N0} words. At least {MinWords:N0} are needed for a strong passphrase.");
        if (words.GroupBy(w => w, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new SettingException($"The word list has \"{twice.Key}\" more than once, which would make passphrases weaker than shown.");
        return new WordList(words);
    }

    /// <summary>Entropy of the passphrase as printed. Words that become equal when capitalised are counted as one.</summary>
    public double EntropyBits(PassphraseRules rules)
    {
        double perWord = Pick(rules).GroupBy(w => w, StringComparer.Ordinal).Sum(g => (double)g.Count() / _words.Length * Math.Log2((double)_words.Length / g.Count()));
        return rules.Words * perWord;
    }

    public void Check(PassphraseRules rules)
    {
        if (rules.Words is < 1 or > PassphraseRules.MaxWords) throw new SettingException($"A passphrase must have between 1 and {PassphraseRules.MaxWords} words.");
        if (rules.Words > 1 && !CanBeSplit(rules))
            throw new SettingException(rules.Join.Length == 0
                ? "Some words in this list begin with other words in it, so joining them would make weaker passphrases. Use a separator, or capitalise each word."
                : "Some words in this list contain that separator, which could make passphrases weaker. Choose another separator.");
    }

    /// <summary>True if every passphrase can be read back in only one way, so different draws never print the same.</summary>
    private bool CanBeSplit(PassphraseRules rules)
    {
        string[] words = Pick(rules);
        if (rules.Join.Length > 0 && !words.Any(w => w.Contains(rules.Join, StringComparison.Ordinal))) return true;
        if (words.All(w => char.IsUpper(w[0]) && !w.Skip(1).Any(char.IsUpper))) return true;
        string[] sorted = [.. words.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return !Enumerable.Range(1, sorted.Length - 1).Any(i => sorted[i].StartsWith(sorted[i - 1], StringComparison.Ordinal));
    }

    private string[] Pick(PassphraseRules rules) => rules.Capitalise ? _capitalised : _words;

    public List<string> Passphrases(RandomReader r, PassphraseRules rules, int count)
    {
        Numbers.CheckCount(count);
        Check(rules);
        string[] words = Pick(rules);
        return [.. Enumerable.Range(0, count).Select(_ => string.Join(rules.Join, Enumerable.Range(0, rules.Words).Select(_ => words[r.Below(words.Length)])))];
    }

    private static string Capital(string w) => char.ToUpperInvariant(w[0]) + w[1..];

    [GeneratedRegex(@"^[1-6]{4,7}[.:]?\s+(\S+)$")]
    private static partial Regex Numbered();
}
