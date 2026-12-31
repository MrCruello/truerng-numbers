using System.Globalization;
using System.Numerics;
using TrueRng.Core.Audio;
using TrueRng.Core.Generators;
using TrueRng.Core.Otp;

namespace TrueRng.Core.Commands;

/// <summary>Turns named settings into work. Shared by the command line and the web page.</summary>
public static class Command
{
        /// <summary>Reads a command's settings and returns the job. <paramref name="ownList"/> loads the "wordlist" setting.</summary>
    public static Func<RandomReader, List<string>> List(string command, Options o, int count, Func<string, WordList> ownList)
    {
        switch (command)
        {
            case "int":
            {
                BigInteger min = o.Big("min", 1), max = o.Big("max", 100);
                bool unique = o.Flag("unique"), sort = o.Flag("sort");
                return r => [.. Numbers.Integers(r, min, max, count, unique, sort).Select(v => v.ToString(CultureInfo.InvariantCulture))];
            }
            case "decimal":
            {
                int places = o.Int("places", 6);
                switch (o.Text("shape", "uniform").ToLowerInvariant())
                {
                    case "uniform": { decimal min = o.Decimal("min", 0), max = o.Decimal("max", 1); return r => Numbers.Decimals(r, min, max, places, count); }
                    case "normal": { double mean = o.Double("mean", 0), sd = o.Double("sd", 1); return r => Numbers.Normal(r, mean, sd, places, count); }
                    case "exponential": { double rate = o.Double("rate", 1); return r => Numbers.Exponential(r, rate, places, count); }
                    default: throw new SettingException($"{o.Name("shape")} must be uniform, normal or exponential.");
                }
            }
            case "dice": { string roll = o.Text("roll", "d6"); return r => Games.Dice(r, roll, count); }
            case "coin": return r => Games.Coins(r, count);
            case "cards": { int deal = o.Int("deal", 5); bool jokers = o.Flag("jokers"); return r => Games.Cards(r, deal, jokers, count); }
            case "lottery":
            {
                Lottery game;
                if (o.Text("game") is string id)
                    game = Lottery.Presets.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                        ?? throw new SettingException($"{o.Name("game")} must be one of: {string.Join(", ", Lottery.Presets.Select(p => p.Id))}.");
                else game = new("custom", "Custom", o.Int("pick", 6), o.Int("pool", 49), o.Int("bonus", 0), o.Int("bonus-pool", 10));
                return r => Games.Draw(r, game, count);
            }
            case "bytes": { int length = o.Int("length", 32); var encoding = o.Choice("encoding", ByteFormat.Hex); return r => Keys.Bytes(r, length, encoding, count); }
            case "password": { var rules = Password(o); return r => Keys.Passwords(r, rules, count); }
            case "diceware":
            {
                var (list, rules) = Passphrase(o, ownList);
                list.Check(rules);
                return r => list.Passphrases(r, rules, count);
            }
            case "pin": { int length = o.Int("length", 6); return r => Keys.Pins(r, length, count); }
            case "uuid": return r => Keys.Uuids(r, count);
            case "prime":
            {
                int bits = o.Int("bits", 256);
                bool integer = o.Flag("integer"), hex = o.Flag("hex");
                Numbers.CheckCount(count);
                return r => [.. Enumerable.Range(0, count).Select(_ => integer ? Primes.Integer(r, bits) : Primes.Prime(r, bits))
                    .Select(v => hex ? v.ToString("x", CultureInfo.InvariantCulture).TrimStart('0') : v.ToString(CultureInfo.InvariantCulture))];
            }
            default: throw new SettingException($"Unknown command \"{command}\". Run truerng-cli --help.");
        }
    }

    public static PasswordRules Password(Options o) => new(o.Int("length", 20), !o.Flag("no-lower"), !o.Flag("no-upper"), !o.Flag("no-digits"), !o.Flag("no-symbols"),
        o.Flag("avoid-lookalikes"), !o.Flag("any-mix"));

    public static (WordList List, PassphraseRules Rules) Passphrase(Options o, Func<string, WordList> ownList)
    {
        string? own = o.Text("wordlist"), language = o.Text("lang");
        if (own is not null && language is not null) throw new SettingException($"Choose {o.Name("lang")} or {o.Name("wordlist")}, not both.");
        var rules = new PassphraseRules(o.Int("words", 6), o.Choice("separator", WordSeparator.Space), o.Flag("capitalise"));
        return (own is not null ? ownList(own) : WordList.Load(language ?? "en"), rules);
    }

    public static (NoiseSettings Settings, bool Fast) Noise(Options o, NoiseFormat format)
    {
        var settings = new NoiseSettings(o.Time("length"), o.Int("rate", 44100), o.Flag("stereo") ? 2 : 1, o.Double("volume", 50) / 100,
            o.Choice("shape", NoiseShape.Uniform), format, format == NoiseFormat.Mp3 ? o.Int("kbps", 192) : 192);
        bool fast = o.Flag("fast");
        settings.Validate();
        return (settings, fast);
    }

    public static PadSettings Pad(Options o)
    {
        bool single = o.Flag("single");
        if (o.Flag("booklet") && single) throw new SettingException($"Choose {o.Name("booklet")} or {o.Name("single")}, not both.");
        var settings = new PadSettings(o.Int("pages", 50), o.Choice("charset", PadCharset.Letters), o.Int("groups", 5), o.Int("lines", 10),
            o.Choice("paper", PadPaper.A4), !single, !o.Flag("no-work-rows"), !o.Flag("no-reference"), o.Flag("reply-pair"), o.Flag("one-sided"));
        settings.Validate();
        return settings;
    }
}
