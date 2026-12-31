using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;
using TrueRng.Web;

namespace TrueRng.Tests;

/// <summary>Runs the real web server on this PC and talks to it over HTTP.</summary>
public sealed class WebTests : IAsyncLifetime
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { DefaultRequestHeaders = { { WebServer.RequestHeader, "1" } } };
    private readonly List<IAsyncDisposable> _servers = [];
    private readonly List<StickHost> _hosts = [];
    private int _port;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _http.Dispose();
        foreach (var s in _servers) await s.DisposeAsync();
        foreach (var h in _hosts) h.Dispose();
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private async Task<StickHost> Serve(string? publicUrl = null, JobTimes? times = null, Func<CancellationToken, NoiseSession>? open = null, int idleMs = 30_000)
    {
        var host = new StickHost(open is null, open ?? (_ => NoiseSession.OpenDemo(1)), TimeSpan.FromMilliseconds(idleMs));
        _hosts.Add(host);
        _port = FreePort();
        _servers.Add(await WebServer.Start(new WebSettings(_port, publicUrl), host, times));
        _http.BaseAddress ??= new Uri($"http://127.0.0.1:{_port}/");
        return host;
    }

    private static object Ask(string command, params (string, string)[] options) => new { command, options = options.ToDictionary(o => o.Item1, o => o.Item2) };

    private async Task<string> Add(string command, params (string, string)[] options)
    {
        var r = await _http.PostAsJsonAsync("api/jobs", Ask(command, options));
        Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task<string> Error(string command, params (string, string)[] options)
    {
        var r = await _http.PostAsJsonAsync("api/jobs", Ask(command, options));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    }

    private async Task<JsonElement> Finish(string id)
    {
        while (true)
        {
            var job = await _http.GetFromJsonAsync<JsonElement>("api/jobs/" + id);
            if (job.GetProperty("state").GetString() is not ("waiting" or "running")) return job;
        }
    }

    private async Task<string[]> Values(string command, params (string, string)[] options)
    {
        string id = await Add(command, options);
        var job = await Finish(id);
        Assert.True(job.GetProperty("state").GetString() == "done", job.ToString());
        var result = await _http.GetFromJsonAsync<JsonElement>($"api/jobs/{id}/result");
        Assert.True(result.GetProperty("demo").GetBoolean());
        return [.. result.GetProperty("values").EnumerateArray().Select(v => v.GetString()!)];
    }

    [Fact]
    public async Task Every_generator_works()
    {
        await Serve();
        Assert.All(await Values("int", ("min", "5"), ("max", "9"), ("count", "50")), v => Assert.InRange(int.Parse(v), 5, 9));
        Assert.Matches(@"^0\.\d{3}$", Assert.Single(await Values("decimal", ("shape", "uniform"), ("min", "0"), ("max", "0.9"), ("places", "3"))));
        Assert.Equal(3, (await Values("dice", ("roll", "3d6"), ("count", "3"))).Length);
        await Values("coin");
        await Values("cards", ("deal", "5"), ("jokers", ""));
        await Values("lottery", ("game", "euromillions"));
        await Values("lottery", ("pick", "3"), ("pool", "9"), ("bonus", "1"), ("bonus-pool", "5"));
        Assert.Matches("^[a-z]{12}$", Assert.Single(await Values("password", ("length", "12"), ("no-upper", ""), ("no-digits", ""), ("no-symbols", ""))));
        Assert.Matches("^([a-z]+ ){5}[a-z]+$", Assert.Single(await Values("diceware", ("lang", "de"))));
        Assert.Matches("^\\d{6}$", Assert.Single(await Values("pin", ("length", "6"))));
        Assert.Matches("^[0-9a-f]{64}$", Assert.Single(await Values("bytes", ("encoding", "hex"))));
        await Values("uuid");
        await Values("prime", ("bits", "128"), ("hex", ""));
        Assert.Contains("RESULT: PASS", Assert.Single(await Values("selftest")));
    }

    [Fact]
    public async Task Bad_settings_are_explained()
    {
        await Serve();
        Assert.Equal("\"min\" must be a whole number.", await Error("int", ("min", "x")));
        Assert.Equal("\"zzz\" is not an option of this command.", await Error("int", ("zzz", "1")));
        Assert.Contains("up to 10,000", await Error("int", ("count", "10001")));
        Assert.Contains("up to 4 MB", await Error("bytes", ("count", "10000"), ("length", "1000")));
        Assert.Contains("Unknown command", await Error("serve"));
        Assert.Contains("44100", await Error("noise", ("length", "0:0:1"), ("format", "mp3"), ("rate", "8000")));
        foreach (string body in new[] { "", "{", "[]", "null", "{\"command\":null}", "{\"command\":\"int\",\"options\":{\"min\":null}}", "{\"command\":\"int\",\"options\":{\"min\":5}}" })
            Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsync("api/jobs", new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsync("api/jobs", new StringContent("{\"command\":\"int\"}", Encoding.UTF8, "text/plain"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("api/jobs/abc")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("nothing")).StatusCode);
        // A failure inside the job reaches the page too.
        Assert.Contains("greater than maximum", (await Finish(await Add("int", ("min", "9"), ("max", "1")))).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Own_word_list_is_text_and_never_a_file_name()
    {
        await Serve();
        string words = string.Join('\n', Enumerable.Range(1000, 1000).Select(i => "w" + i));
        Assert.Matches("^w1[0-9]{3} w1[0-9]{3}$", Assert.Single(await Values("diceware", ("words", "2"), ("wordlist", words))));
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, words);
            Assert.Contains("has 1 words", await Error("diceware", ("wordlist", file)));
        }
        finally { File.Delete(file); }
        var huge = await _http.PostAsJsonAsync("api/jobs", Ask("diceware", ("wordlist", new string('a', 7 << 20))));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
    }

    [Fact]
    public async Task Settings_are_described()
    {
        await Serve();
        async Task<string> Text(string command, params (string, string)[] options)
        {
            var r = await _http.PostAsJsonAsync("api/check", Ask(command, options));
            var e = await r.Content.ReadFromJsonAsync<JsonElement>();
            return r.IsSuccessStatusCode ? e.GetProperty("text").GetString()! : "ERROR " + e.GetProperty("error").GetString();
        }
        Assert.Equal("Strength: 77.5 bits of entropy (7,776 words in the list)", await Text("diceware", ("lang", "en")));
        Assert.StartsWith("Strength: 13", await Text("password"));
        Assert.StartsWith("ERROR Some words", await Text("diceware", ("lang", "fr"), ("separator", "none")));
        Assert.Equal("Takes about 3 min 31 s to generate. The file is about 5.3 MB.", await Text("noise", ("length", "0:1:0")));
        Assert.Equal("50 pages of 250 characters, 2 files in one zip", await Text("otp"));
    }

    [Fact]
    public async Task Results_are_sent_once_and_never_cached()
    {
        await Serve();
        string id = await Add("uuid");
        await Finish(id);
        var first = await _http.GetAsync($"api/jobs/{id}/result");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl!.NoStore);
        await first.Content.ReadAsByteArrayAsync();
        for (int i = 0; i < 100 && (await _http.GetAsync($"api/jobs/{id}/result")).StatusCode != HttpStatusCode.NotFound; i++) Assert.Fail("sent twice");
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"api/jobs/{id}")).StatusCode);
    }

    [Fact]
    public async Task Audio_is_made_downloaded_and_deleted()
    {
        await Serve();
        string folder = Path.Combine(Path.GetTempPath(), $"truerng-web-{_port}");
        foreach (var (format, magic) in new[] { ("wav", "RIFF"), ("flac", "fLaC") })
        {
            string id = await Add("noise", ("length", "0:0:2"), ("format", format));
            Assert.Equal($"DEMO-white-noise.{format}", (await Finish(id)).GetProperty("file").GetString());
            Assert.Single(Directory.GetFiles(folder));
            var r = await _http.GetAsync($"api/jobs/{id}/result");
            Assert.Equal($"DEMO-white-noise.{format}", r.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
            byte[] data = await r.Content.ReadAsByteArrayAsync();
            Assert.Equal(magic, Encoding.ASCII.GetString(data, 0, 4));
            Assert.Equal(r.Content.Headers.ContentLength, data.Length);
            for (int i = 0; i < 100 && Directory.GetFiles(folder).Length > 0; i++) await Task.Delay(20);
            Assert.Empty(Directory.GetFiles(folder));
        }
        await Finish(await Add("noise", ("length", "0:0:1")));
        await _servers[0].DisposeAsync();
        _servers.Clear();
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Pads_come_as_matching_files_and_never_touch_the_disk()
    {
        await Serve();
        string folder = Path.Combine(Path.GetTempPath(), $"truerng-web-{_port}");
        string id = await Add("otp", ("pages", "8"), ("text", ""), ("reply-pair", ""));
        await Finish(id);
        Assert.False(Directory.Exists(folder));
        using var zip = new ZipArchive(await _http.GetStreamAsync($"api/jobs/{id}/result"));
        Assert.Equal(["DEMO-one-time-pad-1-OUT.txt", "DEMO-one-time-pad-1-IN.txt", "DEMO-one-time-pad-2-OUT.txt", "DEMO-one-time-pad-2-IN.txt"], zip.Entries.Select(e => e.FullName));
        id = await Add("otp", ("pages", "8"));
        await Finish(id);
        using var pdfs = new ZipArchive(await _http.GetStreamAsync($"api/jobs/{id}/result"));
        Assert.All(pdfs.Entries, e => { using var s = e.Open(); var b = new byte[5]; s.ReadExactly(b); Assert.Equal("%PDF-", Encoding.ASCII.GetString(b)); });
    }

    [Fact]
    public async Task Requests_from_other_sites_are_refused()
    {
        await Serve("https://rng.example.com/tools/");
        async Task<HttpStatusCode> Send(HttpMethod method, string path, string? host = null, string? origin = null, string? site = null, bool header = true)
        {
            var m = new HttpRequestMessage(method, $"http://127.0.0.1:{_port}{path}");
            if (method != HttpMethod.Get) m.Content = JsonContent.Create(Ask("uuid"));
            if (host is not null) m.Headers.Host = host;
            if (origin is not null) m.Headers.Add("Origin", origin);
            if (site is not null) m.Headers.Add("Sec-Fetch-Site", site);
            using var plain = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
            if (header) m.Headers.Add(WebServer.RequestHeader, "1");
            return (await plain.SendAsync(m)).StatusCode;
        }
        var (get, post, no) = (HttpMethod.Get, HttpMethod.Post, HttpStatusCode.Forbidden);
        // A name pointed at 127.0.0.1 by an attacker.
        Assert.Equal(no, await Send(get, "/", host: "evil.example"));
        Assert.Equal(no, await Send(get, "/api/status", host: $"evil.example:{_port}"));
        Assert.Equal(no, await Send(post, "/api/jobs", host: "rng.example.com.evil.example"));
        Assert.Equal(no, await Send(post, "/api/jobs", origin: "https://evil.example"));
        Assert.Equal(no, await Send(post, "/api/jobs", origin: "null"));
        Assert.Equal(no, await Send(post, "/api/jobs", origin: "http://rng.example.com"));
        Assert.Equal(no, await Send(post, "/api/jobs", origin: "http://localhost:3000"));
        Assert.Equal(no, await Send(post, "/api/jobs", header: false));
        Assert.Equal(no, await Send(post, "/api/stop", header: false));
        Assert.Equal(no, await Send(HttpMethod.Delete, "/api/jobs/x", header: false));
        Assert.Equal(no, await Send(HttpMethod.Options, "/api/jobs", origin: "https://evil.example"));
        Assert.Equal(no, await Send(get, "/api/status", site: "cross-site"));
        Assert.Equal(no, await Send(get, "/api/jobs/x/result", site: "same-site"));
        // The page itself, through the proxy with either host header, and directly on this PC.
        Assert.Equal(HttpStatusCode.Accepted, await Send(post, "/tools/api/jobs", host: "rng.example.com", origin: "https://rng.example.com", site: "same-origin"));
        Assert.Equal(HttpStatusCode.Accepted, await Send(post, "/api/jobs", origin: "https://rng.example.com"));
        Assert.Equal(HttpStatusCode.Accepted, await Send(post, "/api/jobs", host: $"localhost:{_port}", origin: $"http://localhost:{_port}"));
        // A folder, whether or not the proxy removes it, and the missing final slash.
        Assert.Equal(HttpStatusCode.OK, await Send(get, "/tools/"));
        Assert.Equal(HttpStatusCode.OK, await Send(get, "/tools/app.js"));
        Assert.Equal(HttpStatusCode.OK, await Send(get, "/app.js"));
        Assert.Equal(HttpStatusCode.Found, await Send(get, "/tools"));
    }

    [Fact]
    public async Task Only_this_pc_can_connect()
    {
        await Serve();
        Assert.DoesNotContain(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(), e => e.Port == _port && !IPAddress.IsLoopback(e.Address));
        foreach (var address in NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)))
        {
            using var client = new TcpClient();
            await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(address, _port, new CancellationTokenSource(1500).Token).AsTask());
        }
    }

    [Theory]
    [InlineData("example.com")] [InlineData("ftp://example.com")] [InlineData("https://a@example.com")] [InlineData("https://example.com/?x")] [InlineData("https://example.com/\"a")] [InlineData("https://example.com/a b")]
    public void Bad_public_addresses_are_refused(string url) => Assert.Throws<SettingException>(() => new WebSettings(8080, url));

    [Fact]
    public async Task A_used_port_is_explained_and_its_owner_left_alone()
    {
        await Serve();
        string audio = await Add("noise", ("length", "0:0:1"));
        await Finish(audio);
        using var host = new StickHost(true, _ => NoiseSession.OpenDemo(), TimeSpan.FromSeconds(1));
        Assert.Contains("already in use", (await Assert.ThrowsAsync<IOException>(() => WebServer.Start(new WebSettings(_port, null), host))).Message);
        Assert.Throws<SettingException>(() => new WebSettings(0, null));
        Assert.Equal(44 + 44100 * 2, (await _http.GetByteArrayAsync($"api/jobs/{audio}/result")).Length);
    }

    [Fact]
    public async Task Jobs_take_turns_and_can_be_cancelled()
    {
        await Serve();
        string longJob = await Add("noise", ("length", "5:0:0"));
        string[] waiting = await Task.WhenAll(Enumerable.Range(0, JobQueue.MaxWaiting - 1).Select(_ => Add("uuid")));
        while ((await _http.GetFromJsonAsync<JsonElement>("api/status")).GetProperty("running").ValueKind == JsonValueKind.Null) await Task.Delay(10);
        string last = await Add("uuid");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _http.PostAsJsonAsync("api/jobs", Ask("uuid"))).StatusCode);
        Assert.Equal("White noise", (await _http.GetFromJsonAsync<JsonElement>("api/status")).GetProperty("running").GetString());
        await _http.DeleteAsync("api/jobs/" + waiting[0]);
        await _http.DeleteAsync("api/jobs/" + longJob);
        foreach (string id in waiting.Skip(1).Append(last)) Assert.Equal("done", (await Finish(id)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("api/jobs/" + waiting[0])).StatusCode);
        Assert.Empty(Directory.GetFiles(Path.Combine(Path.GetTempPath(), $"truerng-web-{_port}")));

        string stopped = await Add("noise", ("length", "5:0:0"));
        while ((await _http.GetFromJsonAsync<JsonElement>("api/status")).GetProperty("running").ValueKind == JsonValueKind.Null) await Task.Delay(10);
        await _http.PostAsync("api/stop", null);
        Assert.Equal("cancelled", (await Finish(stopped)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Forgotten_jobs_and_results_are_cleared()
    {
        await Serve(times: new(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(1500)));
        string audio = await Add("noise", ("length", "0:0:1"));
        string result = await Add("uuid");
        string folder = Path.Combine(Path.GetTempPath(), $"truerng-web-{_port}");
        await Task.Delay(1000);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("api/jobs/" + result)).StatusCode);
        Assert.Single(Directory.GetFiles(folder));
        await Task.Delay(1500);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("api/jobs/" + audio)).StatusCode);
        Assert.Empty(Directory.GetFiles(folder));
        // Nobody is watching this one, so it must not hold the stick.
        await Add("int", ("max", "1" + new string('0', 1200)), ("count", "10000"));
        await Task.Delay(1500);
        Assert.Equal(JsonValueKind.Null, (await _http.GetFromJsonAsync<JsonElement>("api/status")).GetProperty("running").ValueKind);
    }

    [Fact]
    public async Task The_stick_is_released_when_idle_and_reopened_after_a_fault()
    {
        var driver = new FakeSerial();
        await Serve(open: ct => NoiseSession.OpenStick(null, driver, ct), idleMs: 200);
        Assert.False(driver.IsOpen);
        Assert.Equal("done", (await Finish(await Add("uuid"))).GetProperty("state").GetString());
        for (int i = 0; i < 100 && driver.IsOpen; i++) await Task.Delay(20);
        Assert.False(driver.IsOpen);
        driver.Unplugged = true;
        Assert.Equal("failed", (await Finish(await Add("uuid"))).GetProperty("state").GetString());
        driver.Unplugged = false;
        Assert.Equal("done", (await Finish(await Add("uuid"))).GetProperty("state").GetString());
        driver.Ports = [];
        for (int i = 0; i < 100 && driver.IsOpen; i++) await Task.Delay(20);
        Assert.Contains("No TrueRNG3 stick", (await Finish(await Add("uuid"))).GetProperty("error").GetString());
    }
}
