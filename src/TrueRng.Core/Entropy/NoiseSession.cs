using System.Diagnostics;
using System.Security.Cryptography;
using TrueRng.Core.Device;

namespace TrueRng.Core.Entropy;

public interface IRandomSource
{
    bool IsDemo { get; }
    /// <summary>True only if no more bits come out than the entropy credited to the stick's data.</summary>
    bool IsTrueEntropy { get; }
    void Fill(Span<byte> buffer, CancellationToken ct = default);
}

/// <summary>
/// Turns the stick's data into random bytes: health check, then Keccak.
/// Use from one thread at a time.
/// </summary>
public sealed class NoiseSession : IDisposable
{
    public const int BlockBytes = 64;
    /// <summary>Checked before anything is generated. Goes into the Keccak state but is not counted as entropy.</summary>
    public const int StartupBytes = 4096;
    /// <summary>Bytes released per block: exactly the entropy credited to it.</summary>
    public const int TrueBytesPerBlock = BlockBytes * HealthCheck.AssumedBitsPerByte / 8;
    private const int FastChunks = 16, FastChunkBytes = 128;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMilliseconds(250);

    private readonly INoiseDevice _device;
    private readonly Keccak1600 _keccak = new();
    private readonly byte[] _raw = new byte[BlockBytes];
    private readonly Stopwatch _active = new();
    private long _lastRead, _creditedBits;
    private bool _failed;

    public NoiseSession(INoiseDevice device, CancellationToken ct = default)
    {
        _device = device;
        True = new Source(this, fast: false);
        Fast = new Source(this, fast: true);
        try
        {
            for (int i = 0; i < StartupBytes; i += BlockBytes)
            {
                NextBlock(ct);
                _keccak.Absorb(_raw);
            }
        }
        catch { Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(_raw); }
    }

    public static NoiseSession OpenStick(string? port = null, ISerialDriver? driver = null, CancellationToken ct = default) =>
        new(TrueRngStick.Open(driver ?? new WindowsSerialDriver(), port), ct);

    public static NoiseSession OpenDemo(int? seed = null) => new(new SimulatedDevice(seed));

    /// <summary>Emits no more bits than the entropy credited to the stick's data.</summary>
    public IRandomSource True { get; }
    /// <summary>Hardware-seeded: stretches each block with Keccak. Faster, but not true random.</summary>
    public IRandomSource Fast { get; }

    public string Name => _device.Name;
    public bool IsDemo => _device.IsDemo;
    public HealthCheck Health { get; } = new();
    /// <summary>Speed of the credited entropy, which is also the speed of <see cref="True"/>.</summary>
    public double EntropyBitsPerSecond => _active.Elapsed.TotalSeconds < 0.02 ? 0 : _creditedBits / _active.Elapsed.TotalSeconds;

    /// <summary>Gets one checked block into <see cref="_raw"/>.</summary>
    private void NextBlock(CancellationToken ct)
    {
        if (_failed) throw new NoiseException("The random source stopped after an earlier failure. Reconnect it.");
        ct.ThrowIfCancellationRequested();
        try
        {
            // The stick keeps sending between jobs. Don't use data that has sat in the PC's buffers.
            if (_lastRead != 0 && Stopwatch.GetElapsedTime(_lastRead) > StaleAfter) _device.Discard();
            _device.Read(_raw);
        }
        catch (NoiseException) { _failed = true; throw; }
        _lastRead = Stopwatch.GetTimestamp();
        if (Health.Add(_raw)) return;
        _failed = true;
        throw new NoiseException($"Health check failed: {Health.Fault}. Generation was stopped. The stick may be faulty.");
    }

    /// <summary>Health-checked bytes as the stick sent them. For the self-test only.</summary>
    internal void NextRaw(Span<byte> block, CancellationToken ct)
    {
        _active.Start();
        try
        {
            NextBlock(ct);
            _creditedBits += TrueBytesPerBlock * 8;
            _raw.CopyTo(block);
        }
        finally { _active.Stop(); }
    }

    private byte[] Squeeze(bool fast, CancellationToken ct)
    {
        _active.Start();
        try
        {
            NextBlock(ct);
            _creditedBits += TrueBytesPerBlock * 8;
            _keccak.Absorb(_raw);
            if (!fast)
            {
                var exact = new byte[TrueBytesPerBlock];
                _keccak.Extract(exact);
                return exact;
            }
            var many = new byte[FastChunks * FastChunkBytes];
            for (int i = 0; i < FastChunks; i++)
            {
                _keccak.Extract(many.AsSpan(i * FastChunkBytes, FastChunkBytes));
                _keccak.Permute();
            }
            return many;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(_raw);
            _active.Stop();
        }
    }

    public void Dispose()
    {
        _failed = true;
        _keccak.Clear();
        ((Source)True).Clear();
        ((Source)Fast).Clear();
        _device.Dispose();
    }

    private sealed class Source(NoiseSession session, bool fast) : IRandomSource
    {
        private byte[] _buffer = [];
        private int _used;

        public bool IsDemo => session.IsDemo;
        public bool IsTrueEntropy => !fast;

        public void Fill(Span<byte> buffer, CancellationToken ct = default)
        {
            while (buffer.Length > 0)
            {
                if (_used == _buffer.Length) { _buffer = session.Squeeze(fast, ct); _used = 0; }
                int n = Math.Min(buffer.Length, _buffer.Length - _used);
                var chunk = _buffer.AsSpan(_used, n);
                chunk.CopyTo(buffer);
                CryptographicOperations.ZeroMemory(chunk);   // never hand out, or keep, the same byte twice
                _used += n;
                buffer = buffer[n..];
            }
        }

        public void Clear()
        {
            CryptographicOperations.ZeroMemory(_buffer);
            _buffer = [];
            _used = 0;
        }
    }
}
