using System.Text;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;

namespace TrueRng.Core.Otp;

public enum PadCharset { Letters, Digits, Hex }
public enum PadPaper { A4, Letter }

/// <param name="ReplyPair">Adds a second pad for messages in the other direction.</param>
/// <param name="OneSided">Leaves the back of every pad page blank, so each leaf holds one page.</param>
public sealed record PadSettings(int Pages = 50, PadCharset Charset = PadCharset.Letters, int GroupsPerLine = 5, int Lines = 10,
    PadPaper Paper = PadPaper.A4, bool Booklet = true, bool WorkRows = true, bool Reference = true, bool ReplyPair = false, bool OneSided = false)
{
    public const int GroupSize = 5;
    public int CharactersPerPage => GroupsPerLine * Lines * GroupSize;
    public string Alphabet => Charset switch { PadCharset.Letters => "ABCDEFGHIJKLMNOPQRSTUVWXYZ", PadCharset.Digits => "0123456789", _ => "0123456789ABCDEF" };

    public void Validate()
    {
        if (Pages is < 1 or > 1000) throw new SettingException("Number of pages must be between 1 and 1000.");
        if (GroupsPerLine is < 1 or > 12) throw new SettingException("Groups per line must be between 1 and 12.");
        if (Lines is < 1 or > 60) throw new SettingException("Lines per page must be between 1 and 60.");
        PadPrinter.FontSize(this);
    }
}

/// <summary>One pad's key material. Dispose clears it from memory.</summary>
public sealed class Pad : IDisposable
{
    public string Id { get; }
    public PadSettings Settings { get; }
    public bool IsDemo { get; }
    private readonly char[] _characters;

    private Pad(string id, PadSettings settings, bool demo, char[] characters)
    {
        (Id, Settings, IsDemo, _characters) = (id, settings, demo, characters);
    }

    public ReadOnlySpan<char> Page(int index) => _characters.AsSpan(index * Settings.CharactersPerPage, Settings.CharactersPerPage);

    public string Group(int page, int line, int group) =>
        new(Page(page).Slice((line * Settings.GroupsPerLine + group) * PadSettings.GroupSize, PadSettings.GroupSize));

    public static Pad Create(IRandomSource source, PadSettings s, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        s.Validate();
        if (!source.IsTrueEntropy)
            throw new SettingException("One-time pads need true entropy. Stretched (Fast) output would no longer be a one-time pad.");
        var r = new RandomReader(source, ct);
        string id = string.Concat(Enumerable.Range(0, 6).Select(_ => (char)('A' + r.Below(26))));
        var characters = new char[s.Pages * s.CharactersPerPage];
        try
        {
            string alphabet = s.Alphabet;
            for (int i = 0; i < characters.Length; i++)
            {
                characters[i] = alphabet[r.Below(alphabet.Length)];
                if (i % 1000 == 0) progress?.Report((double)i / characters.Length);
            }
            return new Pad(id, s, source.IsDemo, characters);
        }
        catch { Array.Clear(characters); throw; }
    }

    public void Dispose() => Array.Clear(_characters);
}

public static class PadFiles
{
    /// <summary>
    /// Creates the pad(s) and writes matching OUT and IN copies next to <paramref name="path"/>:
    /// name-1-OUT and name-1-IN, plus name-2-… for replies. Returns the files written.
    /// </summary>
    public static IReadOnlyList<string> Write(IRandomSource source, PadSettings s, string path, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        path = ResultWriter.OutputPath(path, source.IsDemo);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".pdf" or ".txt")) throw new SettingException("Save a one-time pad as .pdf or .txt.");
        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        int pairs = s.ReplyPair ? 2 : 1;
        var targets = Enumerable.Range(1, pairs).SelectMany(p => new[] { $"{stem}-{p}-OUT{extension}", $"{stem}-{p}-IN{extension}" }).ToList();
        // An existing pad may be the only partner of a printed copy, so never overwrite one.
        if (targets.FirstOrDefault(File.Exists) is string existing) throw new SettingException($"{existing} already exists. Choose another name.");

        var written = new List<string>();
        try
        {
            foreach (var (suffix, content) in Create(source, s, extension, progress, ct))
            {
                string file = stem + suffix;
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                {
                    written.Add(file);
                    stream.Write(content);
                }
                Array.Clear(content);
            }
            return written;
        }
        catch
        {
            foreach (string f in written) File.Delete(f);
            throw;
        }
    }

    /// <summary>Makes the same files in memory, named "-1-OUT.pdf" and so on. The caller should clear the content after use.</summary>
    public static IEnumerable<(string Suffix, byte[] Content)> Create(IRandomSource source, PadSettings s, string extension,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        for (int pair = 1; pair <= (s.ReplyPair ? 2 : 1); pair++)
        {
            using var pad = Pad.Create(source, s, progress, ct);
            foreach (bool sender in new[] { true, false })
                yield return ($"-{pair}-{(sender ? "OUT" : "IN")}{extension}",
                    extension == ".pdf" ? PadPrinter.Pdf(pad, sender, pair) : Encoding.UTF8.GetBytes(PadPrinter.Text(pad, sender, pair)));
        }
    }
}
