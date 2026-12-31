using System.Diagnostics;

namespace TrueRng.Core.Device;

/// <summary>Any failure to get trustworthy random data. The message is written for the user.</summary>
public sealed class NoiseException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Delivers bytes as the hardware sends them, before any checks.</summary>
public interface INoiseDevice : IDisposable
{
    string Name { get; }
    bool IsDemo { get; }
    /// <summary>Fills the whole block or throws <see cref="NoiseException"/>.</summary>
    void Read(byte[] block);
    /// <summary>Drops bytes that have been waiting in the PC's buffers.</summary>
    void Discard();
}

/// <summary>The real USB stick, which appears in Windows as a COM port.</summary>
public sealed class TrueRngStick : INoiseDevice
{
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5);
    private readonly string _port;
    private ISerialLink? _link;

    public string Name => $"TrueRNG ({_port})";
    public bool IsDemo => false;

    private TrueRngStick(string port, ISerialLink link) => (_port, _link) = (port, link);

    /// <summary>Port names of the connected sticks.</summary>
    public static IReadOnlyList<string> List(ISerialDriver driver)
    {
        try { return driver.List(); }
        catch (Exception e) when (IsPortFailure(e)) { throw new NoiseException($"Windows could not list USB devices: {e.Message}", e); }
    }

    /// <param name="driver">Serial port binding.</param>
    /// <param name="port">Port name such as COM5; null picks the first stick that is free.</param>
    public static TrueRngStick Open(ISerialDriver driver, string? port = null)
    {
        var ports = List(driver);
        if (!string.IsNullOrWhiteSpace(port))
        {
            // Only real sticks are accepted: any other serial device would send data that isn't random.
            string match = ports.FirstOrDefault(p => p.Equals(port.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new NoiseException($"No TrueRNG3 stick was found on \"{port}\".");
            return OpenPort(driver, match);
        }
        if (ports.Count == 0) throw new NoiseException("No TrueRNG3 stick was found. Plug it in and try again.");
        for (int i = 0; ; i++)
            try { return OpenPort(driver, ports[i]); }
            catch (NoiseException) when (i < ports.Count - 1) { }
    }

    private static TrueRngStick OpenPort(ISerialDriver driver, string port)
    {
        ISerialLink link;
        try { link = driver.Open(port); }
        catch (UnauthorizedAccessException e) { throw new NoiseException($"The stick on {port} is in use by another program. Close that program and try again.", e); }
        catch (Exception e) when (IsPortFailure(e)) { throw new NoiseException($"Could not open the stick on {port}: {e.Message}", e); }
        try
        {
            link.Dtr = true;
            link.Discard();
            return new TrueRngStick(port, link);
        }
        catch (Exception e)
        {
            Close(link);
            if (IsPortFailure(e)) throw new NoiseException($"Could not start the stick on {port}: {e.Message}", e);
            throw;
        }
    }

    public void Read(byte[] block)
    {
        ObjectDisposedException.ThrowIf(_link is null, this);
        long start = Stopwatch.GetTimestamp();
        for (int have = 0; have < block.Length;)
        {
            int n;
            try { n = _link.Read(block, have, block.Length - have); }
            catch (TimeoutException e) { throw Silent(have, e); }
            catch (Exception e) when (IsPortFailure(e)) { throw new NoiseException($"Reading from the stick failed ({e.Message.TrimEnd('.')}). Was it unplugged?", e); }
            have += n;
            if (have < block.Length && (n <= 0 || Stopwatch.GetElapsedTime(start) > ReadLimit)) throw Silent(have, null);
        }

        NoiseException Silent(int have, Exception? e) =>
            new($"The stick stopped sending data ({have} of {block.Length} bytes arrived). Unplug it, plug it in again and retry.", e);
    }

    public void Discard()
    {
        ObjectDisposedException.ThrowIf(_link is null, this);
        try { _link.Discard(); }
        catch (Exception e) when (IsPortFailure(e)) { throw new NoiseException($"The stick stopped responding ({e.Message.TrimEnd('.')}). Was it unplugged?", e); }
    }

    // What SerialPort and the registry throw when a device is missing, busy, or pulled out in mid-read.
    private static bool IsPortFailure(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or OperationCanceledException
            or System.Security.SecurityException;

    private static void Close(ISerialLink link)
    {
        // An unplugged port can refuse even this.
        try { link.Dtr = false; } catch (Exception e) when (IsPortFailure(e)) { }
        try { link.Dispose(); } catch (Exception e) when (IsPortFailure(e)) { }
    }

    public void Dispose()
    {
        if (_link is not { } link) return;
        _link = null;
        Close(link);
    }
}

/// <summary>Pseudo-random bytes for demo mode. NOT a source of real randomness.</summary>
public sealed class SimulatedDevice(int? seed = null) : INoiseDevice
{
    private readonly Random _noise = seed is int s ? new Random(s) : new Random();

    public string Name => "DEMO (software simulation)";
    public bool IsDemo => true;
    public void Read(byte[] block) => _noise.NextBytes(block);
    public void Discard() { }
    public void Dispose() { }
}
