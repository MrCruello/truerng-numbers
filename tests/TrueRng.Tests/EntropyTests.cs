using System.Security.Cryptography;
using TrueRng.Core.Device;
using TrueRng.Core.Entropy;

namespace TrueRng.Tests;

public class EntropyTests
{
    private static string[] Reference(char kind) =>
        [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "upstream.txt")).Where(l => l[0] == kind).Select(l => l[2..])];

    [Fact]
    public void Keccak_matches_upstream_c()
    {
        var k = new Keccak1600();
        string[] expected = Reference('K');
        Assert.Equal(5, expected.Length);
        for (int r = 0; r < 5; r++)
        {
            k.Absorb([.. Enumerable.Range(0, 64).Select(i => (byte)(r * 71 + i * 13))]);
            var o = new byte[136];
            k.Extract(o);
            Assert.Equal(expected[r], Convert.ToHexStringLower(o));
        }
    }

    [Theory]
    [InlineData("", "a7ffc6f8bf1ed76651c14756a061d662f580ff4de43b49fa82d80a4b80f8434a")]
    [InlineData("abc", "3a985da74fe225b2045c172d6bd390bd855f086e3e9d525b46bfe24511431532")]
    public void Keccak_gives_published_sha3_256_values(string message, string digest)
    {
        var block = new byte[136];
        System.Text.Encoding.ASCII.GetBytes(message).CopyTo(block, 0);
        block[message.Length] ^= 0x06;
        block[135] ^= 0x80;
        var k = new Keccak1600();
        k.Absorb(block);
        var o = new byte[32];
        k.Extract(o);
        Assert.Equal(digest, Convert.ToHexStringLower(o));
    }

    private static byte[] Noise(int length, int seed = 1)
    {
        var b = new byte[length];
        new Random(seed).NextBytes(b);
        return b;
    }

    [Fact]
    public void Health_check_accepts_healthy_data()
    {
        var h = new HealthCheck();
        var data = Noise(1 << 24);
        for (int i = 0; i < data.Length; i += 64) Assert.True(h.Add(data.AsSpan(i, 64)), h.Fault);
        Assert.Equal(data.Length, h.TotalBytes);
        Assert.InRange(h.OnesFraction, 0.499, 0.501);
    }

    [Fact]
    public void Health_check_cutoffs_are_the_smallest_that_meet_the_false_alarm_rate()
    {
        Assert.Equal(9, HealthCheck.RepetitionLimit);
        // Exact binomial tail with whole numbers: P(X >= k) for 512 draws of chance 1/16, against 2^-30.
        System.Numerics.BigInteger choose = 1, tail = 0, power = 1, all = System.Numerics.BigInteger.Pow(16, 512);
        var terms = new System.Numerics.BigInteger[513];
        for (int misses = 0; misses <= 512; misses++)
        {
            terms[512 - misses] = choose * power;
            choose = choose * (512 - misses) / (misses + 1);
            power *= 15;
        }
        int k = 513;
        while ((tail + terms[k - 1]) << 30 <= all) tail += terms[--k];
        Assert.Equal(k, HealthCheck.ProportionLimit);
        Assert.Equal(1, HealthCheck.CriticalCount(1, 0.5, 0.5));
        Assert.Equal(2, HealthCheck.CriticalCount(1, 0.5, 0.4));
    }

    [Fact]
    public void Repeated_bytes_are_a_permanent_fault_even_across_blocks()
    {
        var good = Noise(128);
        good[59] = 1; good[68] = 1;
        good.AsSpan(60, 8).Fill(7);
        var h = new HealthCheck();
        Assert.True(h.Add(good.AsSpan(0, 64)) && h.Add(good.AsSpan(64)), "8 in a row is allowed");
        good[68] = 7;
        h = new HealthCheck();
        Assert.True(h.Add(good.AsSpan(0, 64)));
        Assert.False(h.Add(good.AsSpan(64)));
        Assert.Contains("identical bytes", h.Fault);
        Assert.False(h.Add(Noise(64, 5)));
    }

    [Fact]
    public void Biased_and_replayed_data_are_faults()
    {
        var biased = Noise(512);
        for (int i = 0; i < 512; i += 4) biased[i] = 0x41;
        var h = new HealthCheck();
        Assert.False(Enumerable.Range(0, 8).All(i => h.Add(biased.AsSpan(i * 64, 64))));
        Assert.Contains("one byte value", h.Fault);

        h = new HealthCheck();
        Assert.True(h.Add(Noise(64)));
        Assert.False(h.Add(Noise(64)));
        Assert.Contains("same block", h.Fault);
    }

    [Fact]
    public void Demo_session_yields_balanced_bytes()
    {
        using var s = NoiseSession.OpenDemo(1);
        Assert.True(s.IsDemo && s.True.IsDemo && s.True.IsTrueEntropy && !s.Fast.IsTrueEntropy);
        var b = new byte[1 << 18];
        s.True.Fill(b);
        Assert.InRange(SelfTest.ChiSquareZ(b), -5, 5);
        s.Fast.Fill(b);
        Assert.InRange(SelfTest.ChiSquareZ(b), -5, 5);
    }

    [Fact]
    public void Self_test_passes_on_simulation_and_says_demo()
    {
        using var s = NoiseSession.OpenDemo(2);
        var r = SelfTest.Run(s);
        Assert.True(r.Passed, r.Report);
        Assert.Contains("DEMO", r.Report);
    }

    [Fact]
    public void Self_test_fails_on_a_bias_too_small_for_the_health_check()
    {
        using var s = NoiseSession.OpenStick(driver: new FakeSerial { Biased = true });
        var r = SelfTest.Run(s);
        Assert.False(r.Passed);
        Assert.Contains("[FAIL] Bit balance", r.Report);
        Assert.Contains("RESULT: FAIL", r.Report);
    }

    [Fact]
    public void Stick_sends_only_with_DTR_on_and_output_never_exceeds_the_credited_entropy()
    {
        var f = new FakeSerial();
        using (var s = NoiseSession.OpenStick(driver: f))
        {
            Assert.False(s.IsDemo);
            Assert.Equal("TrueRNG (COM5)", s.Name);
            Assert.True(f.DtrOn);
            Assert.True(f.Discards > 0);
            Assert.Equal(NoiseSession.StartupBytes, f.Sent);
            s.True.Fill(new byte[1024]);
            Assert.Equal(NoiseSession.StartupBytes + 2048, f.Sent);
        }
        Assert.False(f.DtrOn);
        Assert.False(f.IsOpen);
    }

    [Fact]
    public void Data_that_waited_during_a_pause_is_dropped()
    {
        var f = new FakeSerial();
        using var s = NoiseSession.OpenStick(driver: f);
        s.True.Fill(new byte[32]);
        int before = f.Discards;
        Thread.Sleep(300);
        s.True.Fill(new byte[32]);
        Assert.Equal(before + 1, f.Discards);
    }

    [Fact]
    public void Self_test_runs_on_stick()
    {
        using var s = NoiseSession.OpenStick(driver: new FakeSerial());
        var r = SelfTest.Run(s);
        Assert.True(r.Passed, r.Report);
        Assert.Contains("bits/s received", r.Report);
    }

    [Fact]
    public void Unplugging_stops_generation_for_good()
    {
        var f = new FakeSerial();
        using var s = NoiseSession.OpenStick(driver: f);
        f.Unplugged = true;
        Assert.Contains("unplugged", Assert.Throws<NoiseException>(() => s.True.Fill(new byte[1000])).Message);
        f.Unplugged = false;
        Assert.Contains("earlier failure", Assert.Throws<NoiseException>(() => s.True.Fill(new byte[1000])).Message);
    }

    [Fact]
    public void Silence_is_an_error()
    {
        var f = new FakeSerial();
        using var s = NoiseSession.OpenStick(driver: f);
        f.StopAfter = f.Sent + 40;
        Assert.Contains("40 of 64", Assert.Throws<NoiseException>(() => s.True.Fill(new byte[32])).Message);
    }

    [Fact]
    public void Stuck_data_fails_the_health_check()
    {
        var f = new FakeSerial();
        using var s = NoiseSession.OpenStick(driver: f);
        f.Stuck = true;
        Assert.Contains("Health check failed", Assert.Throws<NoiseException>(() => s.True.Fill(new byte[1000])).Message);
        Assert.Throws<NoiseException>(() => s.Fast.Fill(new byte[1000]));
        f = new FakeSerial { Stuck = true };
        Assert.Contains("Health check failed", Assert.Throws<NoiseException>(() => NoiseSession.OpenStick(driver: f)).Message);
        Assert.False(f.IsOpen);
    }

    [Fact]
    public void Only_real_free_sticks_are_opened()
    {
        var f = new FakeSerial { Ports = ["COM5", "COM12"], InUse = ["COM5"] };
        using (var stick = TrueRngStick.Open(f)) Assert.Equal("TrueRNG (COM12)", stick.Name);
        using (var stick = TrueRngStick.Open(f, "com12")) Assert.Equal("TrueRNG (COM12)", stick.Name);
        Assert.Contains("in use", Assert.Throws<NoiseException>(() => TrueRngStick.Open(f, "COM5")).Message);
        Assert.Contains("on \"COM3\"", Assert.Throws<NoiseException>(() => TrueRngStick.Open(f, "COM3")).Message);
        f.InUse = ["COM5", "COM12"];
        Assert.Contains("in use", Assert.Throws<NoiseException>(() => TrueRngStick.Open(f)).Message);
        f.Ports = [];
        Assert.Contains("Plug it in", Assert.Throws<NoiseException>(() => TrueRngStick.Open(f)).Message);
    }

    [Theory]
    [InlineData("VID_04D8&PID_F5FE", true)]
    [InlineData("vid_04d8&pid_f5fe", true)]
    [InlineData("VID_04D8&PID_F5FE&MI_00", true)]
    [InlineData("VID_04D8&PID_000A", false)]
    [InlineData("VID_0403&PID_6015", false)]
    public void Sticks_are_recognised_by_usb_id(string id, bool expected) => Assert.Equal(expected, WindowsSerialDriver.IsStick(id));

    [Fact]
    public void Windows_driver_searches_without_a_stick()
    {
        // On Windows this runs the real registry search; elsewhere it explains itself.
        if (OperatingSystem.IsWindows()) Assert.All(TrueRngStick.List(new WindowsSerialDriver()), p => Assert.StartsWith("COM", p));
        else Assert.Contains("only supported on Windows", Assert.Throws<NoiseException>(() => TrueRngStick.List(new WindowsSerialDriver())).Message);
    }

    [Fact]
    public void Cancellation_is_honoured()
    {
        using var s = NoiseSession.OpenDemo(3);
        using var c = new CancellationTokenSource();
        c.Cancel();
        Assert.Throws<OperationCanceledException>(() => s.True.Fill(new byte[1000], c.Token));
        s.True.Fill(new byte[1000]);
    }
}

/// <summary>Plays the part of the serial port with a simulated stick behind it.</summary>
internal sealed class FakeSerial : ISerialDriver, ISerialLink
{
    private readonly Random _random = new(7);
    public IReadOnlyList<string> Ports = ["COM5"], InUse = [];
    public bool Unplugged, Stuck, Biased, IsOpen, DtrOn;
    public int Discards;
    public long Sent, StopAfter = long.MaxValue;

    public IReadOnlyList<string> List() => Ports;

    public ISerialLink Open(string port)
    {
        if (InUse.Contains(port)) throw new UnauthorizedAccessException($"Access to the path '{port}' is denied.");
        if (Unplugged) throw new FileNotFoundException($"Could not find file '{port}'.");
        IsOpen = true;
        return this;
    }

    public bool Dtr { set => DtrOn = value; }
    public void Discard() => Discards++;

    public int Read(byte[] buffer, int offset, int count)
    {
        if (Unplugged) throw new IOException("A device which does not exist was specified.");
        // Real ports hand over whatever has arrived, which is often less than was asked for.
        int n = (int)Math.Min(StopAfter - Sent, _random.Next(1, count + 1));
        if (!DtrOn || n == 0) throw new TimeoutException();
        var part = buffer.AsSpan(offset, n);
        _random.NextBytes(part);
        if (Biased) foreach (ref byte b in part) if (_random.Next(16) == 0) b |= 1;
        if (Stuck) part.Clear();
        Sent += n;
        return n;
    }

    public void Dispose() => IsOpen = false;
}
