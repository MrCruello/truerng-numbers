using System.Globalization;
using System.Numerics;
using System.Text;
using TrueRng.Core;
using TrueRng.Core.Audio;
using TrueRng.Core.Commands;
using TrueRng.Core.Device;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;
using TrueRng.Core.Otp;
using TrueRng.Web;

namespace TrueRng.Cli;

internal static class Program
{
    private const string Help = """
        truerng-cli: random numbers from a TrueRNG3 stick

        Usage: truerng-cli <command> [options]

          int       --min 1 --max 100 [--unique] [--sort]
          decimal   --min 0 --max 1 --places 6
                    --shape normal --mean 0 --sd 1  |  --shape exponential --rate 1
          dice      --roll 3d6+2
          coin
          cards     --deal 5 [--jokers]
          lottery   --game 649|euromillions|eurojackpot|powerball|megamillions|loto-fr
                    or --pick 6 --pool 49 [--bonus 1 --bonus-pool 10]
          bytes     --length 32 --encoding hex|base64|binary   (with --out x.bin: raw bytes)
          password  --length 20 [--no-lower] [--no-upper] [--no-digits] [--no-symbols]
                    [--avoid-lookalikes] [--any-mix]
          diceware  --words 6 --lang en|fr|de|es|it|pt-br|ca  or --wordlist my-list.txt
                    [--separator space|hyphen|dot|none] [--capitalise]
          pin       --length 6
          uuid
          prime     --bits 256 [--integer] [--hex]
          noise     --length 00:01:00 --out noise.wav|.flac|.mp3 [--rate 44100] [--stereo]
                    [--volume 50] [--shape uniform|gaussian] [--kbps 192] [--fast]
          otp       --out pad.pdf|pad.txt [--pages 50] [--charset letters|digits|hex]
                    [--groups 5] [--lines 10] [--paper a4|letter] [--booklet|--single]
                    [--reply-pair] [--one-sided] [--no-work-rows] [--no-reference]
          devices   List connected sticks
          serve     --port 8080 [--public-url https://rng.example.com]
                    Web page on this PC only, for use behind a reverse proxy. It has no sign-in.
          service install|uninstall   The same as a Windows service. Takes the options of serve.
          selftest  Check the stick's data and the final output

        Options for every generator:
          --count N              How many results (not for noise, otp)
          --format text|csv|json
          --out FILE             Write to a file instead of the screen
          --port-name COM5       Choose a stick by its COM port, if you have several
          --demo                 Simulated data, clearly marked. Not random enough for real use.

        otp always writes two matching copies, -OUT (sender) and -IN (receiver).
        noise --fast stretches the stick's entropy: quicker, but not true random.
        """;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h" or "/?" || args.Contains("--help"))
        {
            Console.WriteLine(Help);
            return args.Length == 0 ? 2 : 0;
        }
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        try
        {
            if (args[0] is "service") return ManageService(args, cancel.Token);
            return Run(args[0], new Options(args.Skip(1)), cancel.Token);
        }
        catch (SettingException e) { Console.Error.WriteLine("Error: " + e.Message); return 2; }
        catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled."); return 130; }
        catch (Exception e) when (e is NoiseException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            Console.Error.WriteLine("Error: " + e.Message);
            return 1;
        }
    }

    private static int Run(string command, Options o, CancellationToken ct)
    {
        bool demo = o.Flag("demo");
        string? portName = o.Text("port-name"), path = o.Text("out");

        // Options are read, and unknown ones refused, before the stick is opened.
        NoiseSession Open()
        {
            o.RejectUnused();
            if (demo) Console.Error.WriteLine("WARNING: " + ResultWriter.DemoNote + ".");
            return demo ? NoiseSession.OpenDemo() : NoiseSession.OpenStick(portName, ct: ct);
        }

        switch (command)
        {
            case "devices":
                o.RejectUnused();
                var sticks = TrueRngStick.List(new WindowsSerialDriver());
                if (sticks.Count == 0) throw new NoiseException("No TrueRNG3 stick was found.");
                foreach (var stick in sticks) Console.WriteLine(stick);
                return 0;

            case "serve":
            {
                var web = Web(o);
                o.RejectUnused();
                Serve(web, portName, demo, ct).GetAwaiter().GetResult();
                return 0;
            }

            case "selftest":
            {
                using var session = Open();
                var result = SelfTest.Run(session, new Report<string>(Console.Error.WriteLine), ct);
                Console.Write(result.Report);
                if (path is not null) File.WriteAllText(path, result.Report);
                return result.Passed ? 0 : 1;
            }

            case "noise":
            {
                if (path is null) throw new SettingException("--out is required, ending in .wav, .flac or .mp3.");
                var kind = Path.GetExtension(path).ToLowerInvariant() switch { ".mp3" => NoiseFormat.Mp3, ".flac" => NoiseFormat.Flac, ".wav" => NoiseFormat.Wav, _ => throw new SettingException("--out must end in .wav, .flac or .mp3.") };
                var (settings, fast) = Command.Noise(o, kind);
                using var session = Open();
                path = ResultWriter.OutputPath(path, demo);
                if (!fast && !demo) Console.Error.WriteLine($"Estimated time: {WhiteNoise.Estimate(settings, session.EntropyBitsPerSecond):h\\:mm\\:ss}. Press Ctrl+C to cancel.");
                if (fast) Console.Error.WriteLine("Fast mode: hardware-seeded, not true random.");
                WhiteNoise.Write(fast ? session.Fast : session.True, settings, path, Percent(), ct);
                Console.Error.WriteLine();
                Console.WriteLine(path);
                return 0;
            }

            case "otp":
            {
                if (path is null) throw new SettingException("--out is required, ending in .pdf or .txt.");
                var settings = Command.Pad(o);
                if (o.Int("copies", 2) != 2) throw new SettingException("A pad always has two copies: one for each person.");
                using var session = Open();
                foreach (string file in PadFiles.Write(session.True, settings, path, null, ct)) Console.WriteLine(file);
                Console.Error.WriteLine("Keep these files secret. Synced folders, backups and printer memory can keep copies, and deleting a file from an SSD may not erase it.");
                return 0;
            }
        }

        int count = o.Int("count", 1);
        var format = o.Choice("format", TextFormat.Text);
        Func<RandomReader, List<string>> generate = Command.List(command, o, count, WordList.LoadFile);
        bool raw = command == "bytes" && path is not null && Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase);
        int rawLength = raw ? o.Int("length", 32) : 0;
        using (var session = Open())
        {
            var reader = new RandomReader(session.True, ct);
            if (path is not null) path = ResultWriter.OutputPath(path, demo);
            if (raw)
            {
                if (count < 1 || rawLength < 1 || (long)rawLength * count > 1 << 30) throw new SettingException("Raw output must be between 1 byte and 1 GB.");
                using var file = File.Create(path!);
                var block = new byte[4096];
                for (long left = (long)rawLength * count; left > 0; left -= block.Length)
                {
                    var part = block.AsSpan(0, (int)Math.Min(left, block.Length));
                    reader.Fill(part);
                    file.Write(part);
                }
                Console.WriteLine(path);
                return 0;
            }
            string text = ResultWriter.Format(generate(reader), format, demo);
            if (path is null) Console.Write(text);
            else { File.WriteAllText(path, text, new UTF8Encoding(false)); Console.WriteLine(path); }
        }
        return 0;
    }

    private static WebSettings Web(Options o) => new(o.Int("port", WebSettings.DefaultPort), o.Text("public-url"));

    private static async Task Serve(WebSettings web, string? portName, bool demo, CancellationToken ct)
    {
        using var host = new StickHost(demo, c => demo ? NoiseSession.OpenDemo() : NoiseSession.OpenStick(portName, ct: c), TimeSpan.FromSeconds(30));
        await using var server = await WebServer.Start(web, host);
        if (demo) Console.Error.WriteLine("WARNING: " + ResultWriter.DemoNote + ".");
        Console.Error.WriteLine("There is no sign-in. Anyone who can reach this address can use it, so put it behind a reverse proxy that asks for one.");
        Console.WriteLine($"Listening on {web.LocalUrl}{(web.PublicUrl is null ? "" : $" for {web.PublicUrl}")}. Press Ctrl+C to stop.");
        await server.WaitForStop(ct);
    }

    private static int ManageService(string[] args, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new SettingException("Services are only available on Windows.");
        var o = new Options(args.Skip(2));
        switch (args.ElementAtOrDefault(1))
        {
            case "install":
                var (web, portName, demo) = (Web(o), o.Text("port-name"), o.Flag("demo"));
                o.RejectUnused();
                Service.Install(web, portName, demo, ct).GetAwaiter().GetResult();
                return 0;
            case "uninstall":
                o.RejectUnused();
                Service.Uninstall();
                return 0;
            default: throw new SettingException("Use \"service install\" or \"service uninstall\".");
        }
    }

    private static Report<double> Percent()
    {
        int last = -1;
        return new Report<double>(p =>
        {
            int now = (int)(p * 100);
            if (now != last) Console.Error.Write($"\r{last = now}%");
        });
    }

    private sealed class Report<T>(Action<T> action) : IProgress<T> { void IProgress<T>.Report(T value) => action(value); }
}
