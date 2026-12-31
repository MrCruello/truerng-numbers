using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using TrueRng.Core;
using TrueRng.Core.Audio;
using TrueRng.Core.Commands;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;
using TrueRng.Core.Otp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TrueRng.Web;

/// <summary>
/// The web page and its API. Listens on this PC only and has no sign-in: the reverse proxy in front must provide one.
/// Nothing that was generated is logged, put in an address, or allowed to be cached.
/// </summary>
public sealed class WebServer : IAsyncDisposable
{
    public const string RequestHeader = "X-TrueRng";
    private const int MaxCount = 10_000, MaxBytes = 4 << 20;
    private static readonly string Version = typeof(WebServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private readonly WebApplication _app;
    private readonly WebSettings _settings;
    private readonly ISessionHost _host;
    private readonly JobQueue _jobs;
    private readonly string _folder;
    private bool _started;

    private WebServer(WebSettings settings, ISessionHost host, JobTimes times)
    {
        (_settings, _host) = (settings, host);
        _folder = Path.Combine(Path.GetTempPath(), $"truerng-web-{settings.Port}");

        // The empty builder reads no configuration files or environment variables that could change what is exposed.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddRoutingCore();
        builder.Services.AddWindowsService(o => o.ServiceName = "TrueRngWeb");   // does nothing unless run as a service
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 6 << 20;
            k.ListenLocalhost(settings.Port, l => l.Protocols = HttpProtocols.Http1);
        });
        _app = builder.Build();
        _jobs = new JobQueue(host, times);
        _app.Use(Guard);
        if (settings.BasePath.Length > 0) _app.UsePathBase(settings.BasePath);
        _app.UseRouting();
        Map(_app);
#pragma warning disable ASP0014 // routing must come after the base path is removed
        _app.UseEndpoints(_ => { });
#pragma warning restore ASP0014
    }

    public static async Task<WebServer> Start(WebSettings settings, ISessionHost host, JobTimes? times = null)
    {
        var server = new WebServer(settings, host, times ?? JobTimes.Default);
        try
        {
            await server._app.StartAsync();
            server._started = true;
            // The port is ours now, so anything left in its folder is from a run that was cut short.
            if (Directory.Exists(server._folder)) Directory.Delete(server._folder, true);
            return server;
        }
        catch (Exception e)
        {
            await server.DisposeAsync();
            if (e is IOException or System.Net.Sockets.SocketException) throw new IOException($"Port {settings.Port} is already in use or not allowed. Choose another one.", e);
            throw;
        }
    }

    /// <summary>Completes when Ctrl+C, the service manager or <paramref name="ct"/> asks the server to stop.</summary>
    public Task WaitForStop(CancellationToken ct = default) => _app.WaitForShutdownAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await _jobs.DisposeAsync();
        using (var soon = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            try { await _app.StopAsync(soon.Token); } catch (OperationCanceledException) { }
        await _app.DisposeAsync();
        // If the port was taken, the folder belongs to the server that has it.
        try { if (_started && Directory.Exists(_folder)) Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private async Task Guard(HttpContext c, RequestDelegate next)
    {
        var h = c.Response.Headers;
        h.CacheControl = "no-store, private";
        h.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h["Cross-Origin-Opener-Policy"] = "same-origin";

        string origin = c.Request.Headers.Origin.ToString(), site = c.Request.Headers["Sec-Fetch-Site"].ToString();
        bool changes = !HttpMethods.IsGet(c.Request.Method);
        string? refusal = null;
        if (!_settings.KnowsHost(c.Request.Host.Host))
            refusal = "This address is not allowed. If it is yours, set it as the public address (--public-url).";
        else if (origin.Length > 0 && !_settings.KnowsOrigin(origin))
            refusal = "The request came from another site. If you use a reverse proxy, set the public address (--public-url) to exactly what the browser shows.";
        else if (changes && !c.Request.Headers.ContainsKey(RequestHeader))
            refusal = $"The {RequestHeader} header is missing.";
        else if (c.Request.Path.Value!.Contains("/api/") && site is "cross-site" or "same-site")
            refusal = "The request came from another site.";
        if (refusal is not null) { await Problem(c, StatusCodes.Status403Forbidden, refusal); return; }

        try { await next(c); }
        catch (Exception e) when (!c.Response.HasStarted && !c.RequestAborted.IsCancellationRequested)
        {
            var (code, message) = e switch
            {
                SettingException => (StatusCodes.Status400BadRequest, e.Message),
                BusyException => (StatusCodes.Status503ServiceUnavailable, e.Message),
                Microsoft.AspNetCore.Http.BadHttpRequestException b => (b.StatusCode, "The request was not understood."),
                JsonException => (StatusCodes.Status400BadRequest, "The request was not understood."),
                _ => (StatusCodes.Status500InternalServerError, $"Something went wrong ({e.GetType().Name})."),
            };
            await Problem(c, code, message);
        }
        catch (OperationCanceledException) { }   // the browser went away
    }

    private static Task Problem(HttpContext c, int code, string message)
    {
        c.Response.StatusCode = code;
        return c.Response.WriteAsJsonAsync(new { error = message });
    }

    private sealed record Ask(string Command, Dictionary<string, string>? Options);

    private void Map(IEndpointRouteBuilder app)
    {
        foreach (var (path, file, type) in new[] { ("/", "index.html", "text/html"), ("/app.js", "app.js", "text/javascript"), ("/app.css", "app.css", "text/css"), ("/icon.svg", "icon.svg", "image/svg+xml") })
        {
            using var stream = typeof(WebServer).Assembly.GetManifestResourceStream("web." + file)!;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            app.MapGet(path, async (HttpContext c) =>
            {
                // Without the final slash, the page's relative links would point outside its folder.
                if (path == "/" && c.Request.PathBase.HasValue && !c.Request.Path.HasValue) { c.Response.Redirect(c.Request.PathBase + "/"); return; }
                c.Response.ContentType = type + "; charset=utf-8";
                c.Response.ContentLength = bytes.Length;
                await c.Response.Body.WriteAsync(bytes, c.RequestAborted);
            });
        }

        app.MapGet("/api/status", c =>
        {
            var (running, waiting) = _jobs.Load();
            var s = _host.Session;
            string source = s is null ? _host.Demo ? "Demo source" : "The stick connects when needed"
                : $"{s.Name} | Health: {(s.Health.Fault is null ? "OK" : "fault")}";
            return c.Response.WriteAsJsonAsync(new { version = Version, demo = _host.Demo, source, running = running?.Title, progress = running?.Progress ?? 0, waiting });
        });
        app.MapGet("/api/choices", c => c.Response.WriteAsJsonAsync(new
        {
            languages = WordList.Languages.Select(l => new[] { l.Code, l.Name }),
            lotteries = Lottery.Presets.Select(l => new[] { l.Id, l.Name }),
            rates = NoiseSettings.SampleRates, mp3Rates = NoiseSettings.Mp3SampleRates, bitrates = NoiseSettings.Mp3Bitrates,
        }));
        app.MapPost("/api/check", async c =>
        {
            var (command, options) = await Read(c);
            await c.Response.WriteAsJsonAsync(new { text = Describe(command, options) });
        });
        app.MapPost("/api/jobs", async c =>
        {
            var (command, options) = await Read(c);
            var job = _jobs.Add(Prepare(command, options));
            c.Response.StatusCode = StatusCodes.Status202Accepted;
            await c.Response.WriteAsJsonAsync(new { id = job.Id });
        });
        app.MapGet("/api/jobs/{id}", async (HttpContext c, string id) =>
        {
            if (_jobs.Find(id) is not { } job) { await Gone(c); return; }
            await Task.WhenAny(job.Finished.Task, Task.Delay(1000, c.RequestAborted));
            await c.Response.WriteAsJsonAsync(new { state = job.State.ToString().ToLowerInvariant(), progress = job.Progress, error = job.Error, file = job.Result?.FileName });
        });
        app.MapDelete("/api/jobs/{id}", c =>
        {
            if (_jobs.Find((string)c.Request.RouteValues["id"]!) is { } job) _jobs.Remove(job);
            c.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        app.MapGet("/api/jobs/{id}/result", async (HttpContext c, string id) =>
        {
            if (_jobs.Find(id) is not { } job || _jobs.Take(job) is not { } result) { await Gone(c); return; }
            bool sent = false;
            try
            {
                c.Response.ContentType = result.ContentType;
                if (result.FileName is not null) c.Response.Headers.ContentDisposition = $"attachment; filename=\"{result.FileName}\"";
                if (result.Bytes is not null)
                {
                    c.Response.ContentLength = result.Bytes.Length;
                    await c.Response.Body.WriteAsync(result.Bytes, c.RequestAborted);
                }
                else
                {
                    await using var file = File.OpenRead(result.Path!);
                    c.Response.ContentLength = file.Length;
                    await file.CopyToAsync(c.Response.Body, c.RequestAborted);
                }
                await c.Response.CompleteAsync();
                sent = !c.RequestAborted.IsCancellationRequested;
            }
            finally { if (sent) _jobs.Remove(job); else _jobs.GiveBack(job); }
        });
        app.MapPost("/api/stop", c =>
        {
            _jobs.StopRunning();
            c.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        app.MapFallback(c => Problem(c, StatusCodes.Status404NotFound, "Not found."));
    }

    private static Task Gone(HttpContext c) => Problem(c, StatusCodes.Status404NotFound, "This result is no longer available. Results can be fetched once, and are then deleted.");

    private static async Task<(string, Options)> Read(HttpContext c)
    {
        if (!c.Request.HasJsonContentType()) throw new SettingException("Send the request as JSON.");
        var ask = await c.Request.ReadFromJsonAsync<Ask>(c.RequestAborted);
        if (ask?.Command is null || ask.Options is { Count: > 40 } || ask.Options?.Values.Any(v => v is null) == true) throw new SettingException("The request was not understood.");
        return (ask.Command, new Options(ask.Options ?? []));
    }

    /// <summary>Loads a word list sent by the browser. Never reads a file on this PC, whatever the visitor sends.</summary>
    private static WordList OwnList(string text) =>
        text.Length <= WordList.MaxFileBytes ? WordList.Parse(text) : throw new SettingException("That file is too large to be a word list (over 4 MB).");

    private Job Prepare(string command, Options o)
    {
        switch (command)
        {
            case "selftest":
                o.RejectUnused();
                return new Job("Self-test", false, (s, _, ct) => Json([SelfTest.Run(s, null, ct).Report], s.IsDemo));

            case "noise":
            {
                var format = o.Choice("format", NoiseFormat.Wav);
                var (settings, fast) = Command.Noise(o, format);
                o.RejectUnused();
                string extension = format.ToString().ToLowerInvariant();
                Directory.CreateDirectory(_folder);
                if (new DriveInfo(Path.GetFullPath(_folder)).AvailableFreeSpace - FileSize(settings) < 1L << 30)
                    throw new SettingException("The PC with the stick doesn't have enough free disk space for that file.");
                return new Job("White noise", true, (s, progress, ct) =>
                {
                    string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + "." + extension);
                    WhiteNoise.Write(fast ? s.Fast : s.True, settings, path, progress, ct);
                    return new JobResult(format switch { NoiseFormat.Mp3 => "audio/mpeg", NoiseFormat.Flac => "audio/flac", _ => "audio/wav" },
                        (s.IsDemo ? "DEMO-" : "") + "white-noise." + extension, Path: path);
                });
            }

            case "otp":
            {
                bool text = o.Flag("text");
                var settings = Command.Pad(o);
                o.RejectUnused();
                return new Job("One-time pad", false, (s, progress, ct) =>
                {
                    string name = (s.IsDemo ? "DEMO-" : "") + "one-time-pad";
                    using var zip = new MemoryStream();
                    using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
                        foreach (var (suffix, content) in PadFiles.Create(s.True, settings, text ? ".txt" : ".pdf", progress, ct))
                        {
                            using (var entry = archive.CreateEntry(name + suffix).Open()) entry.Write(content);
                            Array.Clear(content);
                        }
                    byte[] bytes = zip.ToArray();
                    Array.Clear(zip.GetBuffer());
                    return new JobResult("application/zip", name + ".zip", bytes);
                });
            }

            default:
            {
                int count = o.Int("count", 1);
                if (count > MaxCount) throw new SettingException($"The web page makes up to {MaxCount:N0} results at a time. Use the window or command line for more.");
                if (command == "bytes" && (long)count * o.Int("length", 32) > MaxBytes) throw new SettingException("The web page makes up to 4 MB of bytes at a time. Use the window or command line for more.");
                var generate = Command.List(command, o, count, OwnList);
                o.RejectUnused();
                return new Job("Numbers or keys", false, (s, _, ct) => Json(generate(new RandomReader(s.True, ct)), s.IsDemo));
            }
        }
    }

    private static JobResult Json(IReadOnlyList<string> values, bool demo) => new("application/json", null, JsonSerializer.SerializeToUtf8Bytes(new { demo, values }));

    private static long FileSize(NoiseSettings s) => s.Format == NoiseFormat.Mp3 ? (long)(s.Length.TotalSeconds * s.Mp3Kbps * 125) : s.WavBytes;

    /// <summary>One line about what the settings will give, shown while the visitor is choosing.</summary>
    private string Describe(string command, Options o)
    {
        var culture = CultureInfo.InvariantCulture;
        switch (command)
        {
            case "password": return string.Create(culture, $"Strength: {Command.Password(o).EntropyBits():F0} bits of entropy");
            case "diceware":
                var (list, rules) = Command.Passphrase(o, OwnList);
                list.Check(rules);
                return string.Create(culture, $"Strength: {list.EntropyBits(rules):F1} bits of entropy ({list.Words.Count:N0} words in the list)");
            case "noise":
                var (noise, fast) = Command.Noise(o, o.Choice("format", NoiseFormat.Wav));
                double speed = _host is { Demo: false, Session: { } s } ? s.EntropyBitsPerSecond : 0;
                return (fast ? "Takes a small fraction of the playing time" : $"Takes about {Friendly(WhiteNoise.Estimate(noise, speed))} to generate")
                    + string.Create(culture, $". The file is {(noise.Format == NoiseFormat.Flac ? "up to about" : "about")} {Math.Max(0.1, FileSize(noise) / 1e6):N1} MB.");
            case "otp":
                var pad = Command.Pad(o);
                return string.Create(culture, $"{pad.Pages:N0} pages of {pad.CharactersPerPage:N0} characters, {(pad.ReplyPair ? 4 : 2)} files in one zip");
            default: return "";
        }
    }

    private static string Friendly(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Ceiling(t.TotalSeconds)} s"
        : t.TotalHours < 1 ? $"{t.Minutes} min {t.Seconds} s" : $"{(int)t.TotalHours} h {t.Minutes} min";
}
