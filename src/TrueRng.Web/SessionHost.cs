using TrueRng.Core.Device;
using TrueRng.Core.Entropy;

namespace TrueRng.Web;

/// <summary>Whoever holds the stick. Runs one job at a time; others wait.</summary>
public interface ISessionHost
{
    bool Demo { get; }
    /// <summary>The open source, or null while the stick is released.</summary>
    NoiseSession? Session { get; }
    Task<T> Run<T>(Func<NoiseSession, CancellationToken, T> job, CancellationToken ct);
}

/// <summary>Opens the stick when needed and lets go of it when idle, so other programs can use it.</summary>
public sealed class StickHost(bool demo, Func<CancellationToken, NoiseSession> open, TimeSpan idle) : ISessionHost, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1);
    private Timer? _release;
    private long _uses;

    public bool Demo => demo;
    public NoiseSession? Session { get; private set; }

    public async Task<T> Run<T>(Func<NoiseSession, CancellationToken, T> job, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _uses++;
            return await Task.Run(() => job(Session ??= open(ct), ct), ct);
        }
        catch (NoiseException)
        {
            // Never reuse a source after a fault; the next job reconnects and warms up again.
            Close();
            throw;
        }
        finally
        {
            long use = _uses;
            _release?.Dispose();
            _release = new Timer(_ => ReleaseIfIdle(use), null, idle, Timeout.InfiniteTimeSpan);
            _gate.Release();
        }
    }

    private void ReleaseIfIdle(long use)
    {
        if (!_gate.Wait(0)) return;   // in use again, which sets a new timer
        try { if (use == _uses) Close(); }
        finally { _gate.Release(); }
    }

    private void Close()
    {
        Session?.Dispose();
        Session = null;
    }

    public void Dispose()
    {
        _gate.Wait();
        _release?.Dispose();
        Close();
    }
}
