using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using TrueRng.App;
using Page = TrueRng.App.Page;

namespace TrueRng.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class HeadlessFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
    public void Dispose() => Session.Dispose();
}

/// <summary>Drives the real window without a screen. Set TRUERNG_SCREENSHOTS to a folder to save each tab.</summary>
public sealed class WindowTests(HeadlessFixture fixture) : IClassFixture<HeadlessFixture>, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("truerng-window-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private Task Ui(Func<Task> test) => fixture.Session.Dispatch(async () => { await test(); return 0; }, CancellationToken.None);

    private static T Get<T>(Control root, string name) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

    private static Page Tab(MainWindow w, int index)
    {
        w.Tabs.SelectedIndex = index;
        Dispatcher.UIThread.RunJobs();
        return (Page)((TabItem)w.Tabs.Items[index]!).Content!;
    }

    private static string Message(Page p) => Get<TextBlock>(p, "Message") is { IsVisible: true } t ? t.Text ?? "" : "";

    private static (MainWindow, Engine) Open(bool demo, FakeSerial? driver = null)
    {
        var engine = new Engine(driver ?? new FakeSerial()) { Demo = demo };
        var w = new MainWindow(engine);
        w.Show();
        return (w, engine);
    }

    [Fact]
    public Task Every_list_tab_generates() => Ui(async () =>
    {
        var (w, _) = Open(demo: true);
        Assert.True(Get<Border>(w, "DemoBanner").IsVisible);
        (int Tab, string? Choice, int Options)[] cases = [(0, null, 1), (1, "Shape", 3), (2, "Game", 4), (3, "Kind", 7), (4, "Kind", 2)];
        foreach (var (tab, choice, options) in cases)
            for (int i = 0; i < options; i++)
            {
                var page = (ListPage)Tab(w, tab);
                if (choice is not null) Get<ComboBox>(page, choice).SelectedIndex = i;
                await page.Start();
                Assert.Equal("", Message(page));
                Assert.Equal((int)Get<NumericUpDown>(page, "Count").Value!, page.Values.Count);
                Assert.StartsWith("DEMO", Get<TextBlock>(page, "Summary").Text);
            }
        w.Close();
    });

    [Fact]
    public Task Without_a_stick_generation_is_refused() => Ui(async () =>
    {
        var (w, engine) = Open(demo: false, new FakeSerial { Ports = [] });
        var page = (ListPage)Tab(w, 0);
        await page.Start();
        Assert.Contains("No TrueRNG3 stick", Message(page));
        Assert.Contains("demo mode", Message(page));
        Assert.Empty(page.Values);
        Assert.False(engine.Busy);
        w.Close();
    });

    [Fact]
    public Task A_stick_works_and_can_be_unplugged_and_replugged() => Ui(async () =>
    {
        var driver = new FakeSerial();
        var (w, _) = Open(demo: false, driver);
        Assert.False(Get<Border>(w, "DemoBanner").IsVisible);
        var page = (ListPage)Tab(w, 0);
        Get<NumericUpDown>(page, "Count").Value = 5000;
        await page.Start();
        Assert.Equal(5000, page.Values.Count);
        Assert.Contains("COM5", Get<TextBlock>(w, "Status").Text);
        driver.Unplugged = true;
        await page.Start();
        Assert.Contains("unplugged", Message(page));
        driver.Unplugged = false;
        await page.Start();
        Assert.Equal("", Message(page));
        w.Close();
        Assert.False(driver.IsOpen);
    });

    [Fact]
    public Task Bad_input_is_explained() => Ui(async () =>
    {
        var (w, _) = Open(demo: true);
        var page = Tab(w, 0);
        Get<TextBox>(page, "Min").Text = "abc";
        await page.Start();
        Assert.Equal("Minimum must be a whole number.", Message(page));
        Get<TextBox>(page, "Min").Text = "200";
        await page.Start();
        Assert.Contains("greater than maximum", Message(page));
        var decimals = (ListPage)Tab(w, 1);
        Get<TextBox>(decimals, "Max").Text = "0,5";
        await decimals.Start();
        Assert.All(decimals.Values, v => Assert.StartsWith("0.", v));
        w.Close();
    });

    [Fact]
    public Task Lists_noise_and_pads_are_saved() => Ui(async () =>
    {
        var (w, _) = Open(demo: true);
        var list = (ListPage)Tab(w, 0);
        list.PickFile = (name, _) => { Assert.Equal("DEMO-random.txt", name); return Task.FromResult<string?>(Path.Combine(_dir, "a.csv")); };
        await list.Start();
        await list.Save();
        Assert.Contains("index,value", File.ReadAllText(Path.Combine(_dir, "DEMO-a.csv")));

        var noise = Tab(w, 5);
        Get<NumericUpDown>(noise, "Seconds").Value = 2;
        noise.PickFile = (name, _) => Task.FromResult<string?>(Path.Combine(_dir, name));
        await noise.Start();
        Assert.Equal(44 + 2 * 44100 * 2, new FileInfo(Path.Combine(_dir, "DEMO-white-noise.wav")).Length);
        Get<ComboBox>(noise, "Format").SelectedIndex = 1;
        await noise.Start();
        Assert.Equal("fLaC"u8.ToArray(), File.ReadAllBytes(Path.Combine(_dir, "DEMO-white-noise.flac"))[..4]);
        Get<ComboBox>(noise, "Format").SelectedIndex = 2;
        await noise.Start();
        Assert.True(File.Exists(Path.Combine(_dir, "DEMO-white-noise.mp3")), Message(noise));

        var pad = Tab(w, 6);
        pad.PickFile = (name, _) => Task.FromResult<string?>(Path.Combine(_dir, name));
        await pad.Start();
        Assert.True(File.Exists(Path.Combine(_dir, "DEMO-one-time-pad-1-IN.pdf")), Message(pad));
        await pad.Start();
        Assert.Contains("already exists", Message(pad));
        pad.PickFile = (_, _) => Task.FromResult<string?>(null);
        await pad.Start();
        Assert.Equal("", Message(pad));
        w.Close();
    });

    [Fact]
    public Task Diceware_uses_built_in_and_own_lists() => Ui(async () =>
    {
        var (w, _) = Open(demo: true);
        var keys = (KeysPage)Tab(w, 3);
        Get<ComboBox>(keys, "Kind").SelectedIndex = 1;
        Assert.StartsWith("Strength: 77.5 bits", Get<TextBlock>(keys, "PhraseStrength").Text);
        Get<ComboBox>(keys, "Language").SelectedIndex = 1;
        Get<ComboBox>(keys, "Separator").SelectedIndex = 3;
        await keys.Start();
        Assert.Contains("capitalise each word", Message(keys));
        Get<CheckBox>(keys, "Capitalise").IsChecked = true;
        await keys.Start();
        Assert.Equal("", Message(keys));
        Assert.Matches("^([A-Z][a-z]+){6}$", Assert.Single(keys.Values));

        Get<ComboBox>(keys, "Language").SelectedIndex = 7;
        await keys.Start();
        Assert.Contains("Choose a word list file", Message(keys));
        string file = Path.Combine(_dir, "mine.txt");
        File.WriteAllText(file, "one\ntwo");
        keys.PickList = () => Task.FromResult<string?>(file);
        await keys.ChooseList();
        Assert.Contains("has 2 words", Message(keys));
        File.WriteAllLines(file, Enumerable.Range(1000, 1000).Select(i => $"w{i}"));
        await keys.ChooseList();
        await keys.Start();
        Assert.Matches("^(W1[0-9]{3}){6}$", Assert.Single(keys.Values));
        w.Close();
    });

    [Fact]
    public Task Web_interface_shares_the_windows_stick() => Ui(async () =>
    {
        var driver = new FakeSerial();
        var (w, engine) = Open(demo: false, driver);
        var device = (DevicePage)Tab(w, 7);
        int port;
        using (var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }
        Get<NumericUpDown>(device, "Port").Value = port;
        Get<TextBox>(device, "PublicUrl").Text = "nonsense";
        Get<CheckBox>(device, "Serve").IsChecked = true;
        await device.Switched;
        Assert.Contains("must look like", Message(device));
        Assert.False(Get<CheckBox>(device, "Serve").IsChecked);

        Get<TextBox>(device, "PublicUrl").Text = "https://rng.example.com";
        Get<CheckBox>(device, "Serve").IsChecked = true;
        await device.Switched;
        Assert.Equal("", Message(device));
        Assert.Contains($"127.0.0.1:{port}", Get<TextBlock>(device, "Serving").Text);

        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
        http.DefaultRequestHeaders.Add("X-TrueRng", "1");
        // While the window is busy, the web job waits its turn.
        var list = (ListPage)Tab(w, 0);
        Get<NumericUpDown>(list, "Count").Value = 20000;
        var local = list.Start();
        var web = Task.Run(async () =>
        {
            var r = await http.PostAsync("api/jobs", new StringContent("{\"command\":\"uuid\"}", System.Text.Encoding.UTF8, "application/json"));
            string id = System.Text.Json.JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
            string state;
            do state = await http.GetStringAsync("api/jobs/" + id); while (!state.Contains("done") && !state.Contains("failed"));
            return await http.GetStringAsync($"api/jobs/{id}/result");
        });
        await local;
        Assert.Equal(20000, list.Values.Count);
        Assert.StartsWith("{\"demo\":false", await web);
        Assert.False(engine.Busy);

        bool closed = false;
        w.Closed += (_, _) => closed = true;
        w.Close();
        for (int i = 0; i < 300 && !closed; i++) await Task.Delay(10);
        Assert.True(closed);
        Assert.False(driver.IsOpen);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("api/status"));
    });

    [Fact]
    public Task Cancel_and_closing_stop_a_long_job() => Ui(async () =>
    {
        var (w, engine) = Open(demo: true);
        var noise = Tab(w, 5);
        Get<NumericUpDown>(noise, "Hours").Value = 2;
        noise.PickFile = (name, _) => Task.FromResult<string?>(Path.Combine(_dir, name));
        var job = noise.Start();
        while (Directory.GetFiles(_dir).Length == 0) await Task.Delay(10);
        Assert.False(Get<Button>(Tab(w, 0), "Go").IsEnabled);
        Get<Button>(noise, "Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await job;
        Assert.Equal("Cancelled.", Message(noise));
        Assert.Empty(Directory.GetFiles(_dir));

        bool closed = false;
        w.Closed += (_, _) => closed = true;
        job = noise.Start();
        while (Directory.GetFiles(_dir).Length == 0) await Task.Delay(10);
        w.Close();
        w.Close();
        Assert.False(closed);
        await job;
        for (int i = 0; i < 200 && !closed; i++) await Task.Delay(10);
        Assert.True(closed);
        Assert.False(engine.Busy);
        Assert.Empty(Directory.GetFiles(_dir));
    });

    [Fact]
    public Task Self_test_shows_a_report() => Ui(async () =>
    {
        var (w, _) = Open(demo: false);
        var device = Tab(w, 7);
        Assert.Single(Get<ListBox>(device, "Sticks").Items);
        Get<CheckBox>(device, "Demo").IsChecked = true;
        Assert.True(Get<Border>(w, "DemoBanner").IsVisible);
        Get<CheckBox>(device, "Demo").IsChecked = false;
        Assert.False(Get<Border>(w, "DemoBanner").IsVisible);
        await device.Start();
        Assert.Contains("RESULT: PASS", Get<TextBox>(device, "Report").Text);
        w.Close();
    });

    [Fact]
    public Task Screenshots() => Ui(async () =>
    {
        if (Environment.GetEnvironmentVariable("TRUERNG_SCREENSHOTS") is not string folder) return;
        var (w, engine) = Open(demo: true);
        w.SetRenderScaling(2);
        for (int i = 0; i < 8; i++)
        {
            var page = Tab(w, i);
            if (i == 2) Get<ComboBox>(page, "Game").SelectedIndex = 3;
            if (i == 3) Get<ComboBox>(page, "Kind").SelectedIndex = 1;
            if (i == 5) Get<ComboBox>(page, "Format").SelectedIndex = 1;
            if (i is not (5 or 6)) await page.Start();
            Save($"{i}.png");
        }
        engine.Demo = false;
        Tab(w, 0);
        Save("8-stick.png");
        w.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Tab(w, 6);
        Save("9-dark.png");
        w.Close();

        void Save(string name)
        {
            for (int k = 0; k < 3; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
#pragma warning disable CS0618 // the plain PNG overload is all this needs
            w.CaptureRenderedFrame()!.Save(Path.Combine(folder, name));
#pragma warning restore CS0618
        }
    });
}
