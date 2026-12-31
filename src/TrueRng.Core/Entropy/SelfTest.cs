using System.Diagnostics;
using System.Numerics;
using System.Text;

namespace TrueRng.Core.Entropy;

public sealed record SelfTestResult(bool Passed, string Report);

public static class SelfTest
{
    private const int RawBytes = 1 << 18, OutputBytes = 1 << 16;
    /// <summary>The vendor states over 400,000 bits/s. Well below that suggests an older model or a poor connection.</summary>
    private const double SlowBitsPerSecond = 300_000;

    public static SelfTestResult Run(NoiseSession s, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var report = new StringBuilder();
        bool passed = true;
        void Line(string text) => report.AppendLine(text);
        void Judge(bool ok, string text) { passed &= ok; Line($"[{(ok ? "PASS" : "FAIL")}] {text}"); }
        void Statistics(ReadOnlySpan<byte> data)
        {
            double z = ChiSquareZ(data);
            Judge(Math.Abs(z) < 5, $"Byte frequencies: z = {z:F2} (should be within ±5)");
            long ones = 0;
            foreach (byte b in data) ones += BitOperations.PopCount(b);
            double n = data.Length * 8.0, bitZ = (ones - n / 2) / Math.Sqrt(n / 4);
            Judge(Math.Abs(bitZ) < 5, $"Bit balance: {ones / n:P3} ones, z = {bitZ:F2}");
        }

        Line("TrueRNG Numbers self-test");
        Line($"Source: {s.Name}");
        Line($"OS: {Environment.OSVersion.VersionString}");
        if (s.IsDemo) Line("DEMO MODE: this says nothing about real hardware.");
        Line("");

        progress?.Report("Reading from the stick…");
        Line($"Data as received ({RawBytes / 1024} KB):");
        var raw = new byte[RawBytes];
        var watch = Stopwatch.StartNew();
        // A fault here ends the test with its own message instead of a report.
        for (int i = 0; i < raw.Length; i += NoiseSession.BlockBytes) s.NextRaw(raw.AsSpan(i, NoiseSession.BlockBytes), ct);
        double speed = raw.Length * 8 / watch.Elapsed.TotalSeconds;
        Judge(s.Health.Fault is null, "Health check: not stuck, repeating or biased");
        Statistics(raw);
        if (!s.IsDemo)
        {
            Line($"       Speed: {speed:N0} bits/s received");
            Line($"       Output: {speed * NoiseSession.TrueBytesPerBlock / NoiseSession.BlockBytes:N0} bits/s");
            if (speed < SlowBitsPerSecond)
            {
                Line("       Note: a TrueRNG3 should exceed 400,000 bits/s.");
                Line("       Try another USB port. Older models are slower.");
            }
        }
        Array.Clear(raw);
        Line("");

        progress?.Report("Checking the final output…");
        Line($"Final output ({OutputBytes / 1024} KB):");
        var data = new byte[OutputBytes];
        s.True.Fill(data, ct);
        Statistics(data);
        Line("");
        Line("These tests find faults but can't prove randomness.");
        Line("The stick whitens its data internally, so its");
        Line("entropy can't be measured from outside.");
        Line("");
        Line(passed ? "RESULT: PASS" : "RESULT: FAIL");
        return new SelfTestResult(passed, report.ToString());
    }

    /// <summary>Chi-square statistic of byte counts, as an approximate z-score.</summary>
    public static double ChiSquareZ(ReadOnlySpan<byte> data)
    {
        var counts = new long[256];
        foreach (byte b in data) counts[b]++;
        double expected = data.Length / 256.0;
        return (counts.Sum(c => (c - expected) * (c - expected) / expected) - 255) / Math.Sqrt(510);
    }
}
