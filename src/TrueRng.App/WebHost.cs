using Avalonia.Threading;
using TrueRng.Core.Entropy;
using TrueRng.Web;

namespace TrueRng.App;

/// <summary>Runs the web page's jobs on the window's own connection to the stick, taking turns with the window.</summary>
public sealed class WebHost(Engine engine) : ISessionHost
{
    public bool Demo => engine.Demo;
    public NoiseSession? Session => engine.Session;

    public Task<T> Run<T>(Func<NoiseSession, CancellationToken, T> job, CancellationToken ct) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        while (engine.Busy) await Task.Delay(50, ct);
        return await engine.Run(job, ct);
    });
}
