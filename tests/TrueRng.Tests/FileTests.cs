using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using TrueRng.Core.Audio;
using TrueRng.Core.Generators;
using TrueRng.Core.Otp;

namespace TrueRng.Tests;

public sealed class FileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("truerng-tests-").FullName;
    private string At(string name) => Path.Combine(_dir, name);
    public void Dispose() => Directory.Delete(_dir, true);

    private static short[] Pcm(byte[] wav) => [.. Enumerable.Range(0, (wav.Length - 44) / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + i * 2)))];

    [Theory]
    [InlineData(8000, 1)] [InlineData(44100, 2)] [InlineData(96000, 1)]
    public void Wav_has_a_correct_header_and_exact_length(int rate, int channels)
    {
        var s = new NoiseSettings(TimeSpan.FromSeconds(1.5), rate, channels);
        WhiteNoise.Write(new SeededSource(1), s, At("n.wav"));
        byte[] w = File.ReadAllBytes(At("n.wav"));
        Assert.Equal(44 + (int)(1.5 * rate) * channels * 2, w.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(w, 0, 4));
        Assert.Equal(w.Length - 8, BitConverter.ToInt32(w, 4));
        Assert.Equal(channels, BitConverter.ToInt16(w, 22));
        Assert.Equal(rate, BitConverter.ToInt32(w, 24));
        Assert.Equal(rate * channels * 2, BitConverter.ToInt32(w, 28));
        Assert.Equal(w.Length - 44, BitConverter.ToInt32(w, 40));
        Assert.Equal([At("n.wav")], Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData(NoiseShape.Uniform, 0.5 / 1.7320508)]
    [InlineData(NoiseShape.Gaussian, 0.5 / 4)]
    public void Noise_is_white_with_the_expected_level(NoiseShape shape, double rms)
    {
        WhiteNoise.Write(new SeededSource(2), new(TimeSpan.FromSeconds(6), Shape: shape), At("n.wav"));
        double[] x = [.. Pcm(File.ReadAllBytes(At("n.wav"))).Select(v => v / 32768.0)];
        double power = x.Average(v => v * v);
        Assert.InRange(Math.Sqrt(power), rms * 0.98, rms * 1.02);
        Assert.InRange(x.Average(), -0.005, 0.005);
        for (int lag = 1; lag <= 20; lag++)
            Assert.InRange(Enumerable.Range(0, x.Length - lag).Average(i => x[i] * x[i + lag]) / power, -0.012, 0.012);
        // Averaged spectrum in 8 equal bands: each should hold an eighth of the power.
        const int n = 256;
        var bands = new double[8];
        for (int block = 0; block < 800; block++)
            for (int k = 1; k <= 120; k++)
            {
                Complex sum = 0;
                for (int i = 0; i < n; i++) sum += x[block * n + i] * Complex.FromPolarCoordinates(1, -2 * Math.PI * k * i / n);
                bands[(k - 1) / 15] += sum.Magnitude * sum.Magnitude;
            }
        Assert.All(bands, b => Assert.InRange(b / bands.Sum(), 0.115, 0.135));
    }

    [Theory]
    [InlineData(1, 44100, 192)] [InlineData(2, 48000, 320)] [InlineData(2, 32000, 128)]
    public void Mp3_has_the_right_number_of_frames(int channels, int rate, int kbps)
    {
        WhiteNoise.Write(new SeededSource(3), new(TimeSpan.FromSeconds(3), rate, channels, Format: NoiseFormat.Mp3, Mp3Kbps: kbps), At("n.mp3"));
        byte[] b = File.ReadAllBytes(At("n.mp3"));
        int at = 0, frames = 0;
        while (at + 4 <= b.Length)
        {
            Assert.True(b[at] == 0xFF && (b[at + 1] & 0xFE) == 0xFA, $"No MPEG-1 Layer III frame at {at}");
            int br = new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }[b[at + 2] >> 4];
            int sr = new[] { 44100, 48000, 32000 }[(b[at + 2] >> 2) & 3];
            Assert.Equal((kbps, rate, channels == 1), (br, sr, b[at + 3] >> 6 == 3));
            at += 144000 * br / sr + ((b[at + 2] >> 1) & 1);
            frames++;
        }
        Assert.InRange(frames * 1152.0 / rate, 3.0, 3.12);
    }

    [Theory]
    [InlineData(1, 44100, 0.5, NoiseShape.Uniform, 4096)] [InlineData(2, 44100, 0.5, NoiseShape.Gaussian, 4097)] [InlineData(1, 11025, 1, NoiseShape.Uniform, 9000)]
    [InlineData(2, 96000, 0.01, NoiseShape.Uniform, 8191)] [InlineData(1, 8000, 0.00001, NoiseShape.Uniform, 5000)] [InlineData(2, 48000, 1, NoiseShape.Gaussian, 1)]
    [InlineData(1, 88200, 0.5, NoiseShape.Uniform, 600_000)]
    public void Flac_decodes_to_exactly_the_wav_samples(int channels, int rate, double volume, NoiseShape shape, int frames)
    {
        var s = new NoiseSettings(TimeSpan.FromTicks((long)Math.Ceiling(frames * 1e7 / rate)), rate, channels, volume, shape);
        Assert.Equal(frames, s.Frames);
        WhiteNoise.Write(new SeededSource(6), s, At("n.wav"));
        WhiteNoise.Write(new SeededSource(6), s with { Format = NoiseFormat.Flac }, At("n.flac"));
        byte[] wav = File.ReadAllBytes(At("n.wav"));
        Assert.Equal(wav[44..], FlacReader.Decode(File.ReadAllBytes(At("n.flac")), rate, channels, frames));
        Assert.True(new FileInfo(At("n.flac")).Length < wav.Length + 100 + (frames / 4096 + 1) * 24);
    }

    [Fact]
    public void Cancelled_noise_leaves_no_file_and_keeps_an_existing_one()
    {
        File.WriteAllText(At("n.wav"), "old");
        using var c = new CancellationTokenSource();
        var progress = new Sync(p => { if (p > 0.2) c.Cancel(); });
        Assert.Throws<OperationCanceledException>(() => WhiteNoise.Write(new SeededSource(1), new(TimeSpan.FromSeconds(5)), At("n.wav"), progress, c.Token));
        Assert.Equal([At("n.wav")], Directory.GetFiles(_dir));
        Assert.Equal("old", File.ReadAllText(At("n.wav")));
    }

    private sealed class Sync(Action<double> a) : IProgress<double> { public void Report(double v) => a(v); }

    [Fact]
    public void Noise_settings_are_checked_and_estimated()
    {
        var minute = new NoiseSettings(TimeSpan.FromMinutes(1));
        Assert.InRange(WhiteNoise.Estimate(minute, 0).TotalSeconds, 211, 212);
        Assert.InRange(WhiteNoise.Estimate(minute with { Channels = 2 }, 0).TotalSeconds, 423, 424);
        foreach (var bad in new[] { minute with { Length = TimeSpan.Zero }, minute with { Volume = 0 }, minute with { Channels = 3 },
            minute with { SampleRate = 96000, Format = NoiseFormat.Mp3 }, minute with { Length = TimeSpan.FromHours(24), SampleRate = 96000, Channels = 2 } })
            Assert.Throws<SettingException>(bad.Validate);
        (minute with { Length = TimeSpan.FromHours(24), SampleRate = 96000, Channels = 2, Format = NoiseFormat.Flac }).Validate();
    }

    [Theory]
    [InlineData(PadCharset.Letters)] [InlineData(PadCharset.Digits)] [InlineData(PadCharset.Hex)]
    public void Pad_copies_match_and_pages_never_repeat(PadCharset charset)
    {
        var s = new PadSettings(40, charset, ReplyPair: true, Reference: false, WorkRows: false);
        var files = PadFiles.Write(new SeededSource(4), s, At("pad.txt"));
        Assert.Equal(["pad-1-OUT.txt", "pad-1-IN.txt", "pad-2-OUT.txt", "pad-2-IN.txt"], files.Select(Path.GetFileName));
        string[][] keys = [.. files.Select(f => File.ReadAllText(f).Split('\f').Skip(1)
            .Select(p => string.Concat(Regex.Matches(p, @"^[ \d]\d  (.+?)\r?$", RegexOptions.Multiline).Select(m => m.Groups[1].Value.Replace(" ", "")))).ToArray())];
        Assert.All(keys, k => Assert.Equal(40, k.Length));
        Assert.All(keys.SelectMany(k => k), p => Assert.Equal(250, p.Length));
        Assert.Equal(keys[0], keys[1]);
        Assert.Equal(keys[2], keys[3]);
        Assert.Equal(80, keys[0].Concat(keys[2]).Distinct().Count());
        var counts = string.Concat(keys[0]).GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(s.Alphabet.Order(), counts.Keys.Order());
        double e = 10_000.0 / counts.Count, chi = counts.Values.Sum(c => (c - e) * (c - e) / e), df = counts.Count - 1;
        Assert.InRange((chi - df) / Math.Sqrt(2 * df), -5, 5);
    }

    [Fact]
    public void Pad_refuses_stretched_output_and_overwriting()
    {
        Assert.Contains("true entropy", Assert.Throws<SettingException>(() => Pad.Create(new SeededSource(1, isTrue: false), new())).Message);
        PadFiles.Write(new SeededSource(1), new(4), At("p.pdf"));
        Assert.Contains("already exists", Assert.Throws<SettingException>(() => PadFiles.Write(new SeededSource(1), new(4), At("p.pdf"))).Message);
        Assert.Throws<SettingException>(() => PadFiles.Write(new SeededSource(1), new(4), At("p.doc")));
        Assert.Throws<SettingException>(() => new PadSettings(GroupsPerLine: 12, Lines: 60).Validate());
    }

    [Fact]
    public void Booklet_pages_fold_into_order()
    {
        Assert.Equal([(7, 0), (1, 6), (5, 2), (3, 4)], PadPrinter.Impose(8));
        for (int n = 4; n <= 400; n += 4)
            Assert.Equal(Enumerable.Range(0, n), PadPrinter.Impose(n).SelectMany(p => new[] { p.Left, p.Right }).Order());
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Every_demo_page_is_watermarked(bool booklet)
    {
        using var pad = Pad.Create(new SeededSource(1, demo: true), new(9, Booklet: booklet));
        string pdf = Encoding.Latin1.GetString(PadPrinter.Pdf(pad, true, 1));
        Assert.Equal(12, Regex.Count(pdf, "DEMO - NOT SECURE"));   // cover, instructions, table, 9 pads
        using var real = Pad.Create(new SeededSource(1), new(9, Booklet: booklet));
        Assert.DoesNotContain("DEMO", Encoding.Latin1.GetString(PadPrinter.Pdf(real, true, 1)));
        Assert.StartsWith("DEMO-", Path.GetFileName(PadFiles.Write(new SeededSource(1, demo: true), new(2), At("p.pdf"))[0]));
    }
}
