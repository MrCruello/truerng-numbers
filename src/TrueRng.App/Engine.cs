using TrueRng.Core.Device;
using TrueRng.Core.Entropy;

namespace TrueRng.App;

/// <summary>Owns the noise source and runs one job at a time off the UI thread.</summary>
public sealed class Engine(ISerialDriver? driver = null) : IDisposable
{
    private readonly ISerialDriver _driver = driver ?? new WindowsSerialDriver();
    private CancellationTokenSource? _cancel;
    private bool _demo;
    private string? _selector;

    public NoiseSession? Session { get; private set; }
    public bool Busy => _cancel is not null;
    public event Action? Changed;

    /// <summary>Uses simulated data. Changing it drops the current source.</summary>
    public bool Demo { get => _demo; set { if (_demo != value) { _demo = value; Disconnect(); } } }

    /// <summary>Port name of the stick to use, such as COM5; null picks the first free one.</summary>
    public string? Selector { get => _selector; set { if (_selector != value) { _selector = value; Disconnect(); } } }

    public IReadOnlyList<string> List() => TrueRngStick.List(_driver);

    /// <summary>Opens the source if needed and runs the job. Must be called on the UI thread.</summary>
    public async Task<T> Run<T>(Func<NoiseSession, CancellationToken, T> job, CancellationToken ct = default)
    {
        if (Busy) throw new InvalidOperationException("Another job is running.");
        using var cancel = _cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Changed?.Invoke();
        try
        {
            var token = cancel.Token;
            Session ??= await Task.Run(() => _demo ? NoiseSession.OpenDemo() : NoiseSession.OpenStick(_selector, _driver, token), token);
            Changed?.Invoke();
            var session = Session;
            return await Task.Run(() => job(session, token), token);
        }
        catch (NoiseException)
        {
            // Never reuse a source after a fault; the next job reconnects and warms up again.
            Session?.Dispose();
            Session = null;
            throw;
        }
        finally
        {
            _cancel = null;
            Changed?.Invoke();
        }
    }

    public void Cancel() => _cancel?.Cancel();

    public void Disconnect()
    {
        if (Busy) throw new InvalidOperationException("A job is running.");
        Session?.Dispose();
        Session = null;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        Session?.Dispose();
        Session = null;
    }
}
