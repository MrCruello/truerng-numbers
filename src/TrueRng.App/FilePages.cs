using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using TrueRng.Core;
using TrueRng.Core.Audio;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;
using TrueRng.Core.Otp;
using TrueRng.Web;

namespace TrueRng.App;

public sealed class NoisePage : Page
{
    private readonly NumericUpDown _hours = Ui.Number("Hours", 0, 0, 24, 105), _minutes = Ui.Number("Minutes", 0, 0, 59, 105), _seconds = Ui.Number("Seconds", 30, 0, 59, 105);
    private readonly ComboBox _format = Ui.Choice("Format", ["WAV (exact samples)", "FLAC (exact samples)", "MP3 (smaller, lossy)"]), _rate = Ui.Choice("Rate", [], width: 150),
        _channels = Ui.Choice("Channels", ["Mono", "Stereo"], width: 150), _shape = Ui.Choice("Shape", ["Uniform", "Gaussian"], width: 150),
        _kbps = Ui.Choice("Kbps", NoiseSettings.Mp3Bitrates.Select(b => $"{b} kbps"), 2, 150),
        _mode = Ui.Choice("Mode", ["True random (slower)", "Fast (hardware-seeded)"]);
    private readonly Slider _volume = new() { Name = "Volume", Minimum = 1, Maximum = 100, Value = 50, Width = 230, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
    private readonly TextBlock _estimate = new() { Name = "Estimate", FontSize = 20, TextWrapping = TextWrapping.Wrap }, _details = Ui.Note("", "Details"), _volumeLabel = Ui.Note("50%");

    public NoisePage(Engine engine) : base(engine)
    {
        FillRates();
        _format.SelectionChanged += (_, _) => FillRates();
        Control kbps = Ui.Field("Bitrate", _kbps);
        kbps.ShowWhen(_format, (int)NoiseFormat.Mp3);
        foreach (var n in new[] { _hours, _minutes, _seconds }) n.ValueChanged += (_, _) => Update();
        foreach (var c in new[] { _format, _rate, _channels, _shape, _kbps, _mode }) c.SelectionChanged += (_, _) => Update();
        _volume.ValueChanged += (_, _) => { _volumeLabel.Text = $"{_volume.Value:F0}%"; Update(); };
        engine.Changed += Update;
        Layout("White noise", "Create file…", Ui.Column(12,
            Ui.Row(Ui.Field("Hours", _hours), Ui.Field("Minutes", _minutes), Ui.Field("Seconds", _seconds)),
            Ui.Field("Format", _format), Ui.Row(Ui.Field("Sample rate", _rate), kbps), Ui.Row(Ui.Field("Channels", _channels), Ui.Field("Sample shape", _shape)),
            Ui.Field("Peak volume", Ui.Column(0, _volume, _volumeLabel)), Ui.Field("Randomness", _mode)),
            Ui.Column(10, _estimate, _details));
        Update();
    }

    private NoiseFormat Kind => (NoiseFormat)_format.SelectedIndex;

    private void FillRates()
    {
        int[] rates = Kind == NoiseFormat.Mp3 ? NoiseSettings.Mp3SampleRates : NoiseSettings.SampleRates;
        int keep = Array.IndexOf(rates, SampleRate);
        _rate.ItemsSource = rates.Select(r => $"{r} Hz").ToList();
        _rate.SelectedIndex = keep >= 0 ? keep : Array.IndexOf(rates, 44100);
    }

    private int SampleRate => _rate.SelectedItem is string s ? int.Parse(s.Split(' ')[0]) : 44100;

    private NoiseSettings Settings() => new(
        new TimeSpan((int)(_hours.Value ?? 0), (int)(_minutes.Value ?? 0), (int)(_seconds.Value ?? 0)), SampleRate, _channels.SelectedIndex + 1,
        Math.Round(_volume.Value) / 100, (NoiseShape)_shape.SelectedIndex, Kind, NoiseSettings.Mp3Bitrates[Math.Max(0, _kbps.SelectedIndex)]);

    private void Update()
    {
        var s = Settings();
        try { s.Validate(); }
        catch (SettingException e) { (_estimate.Text, _details.Text) = (e.Message, ""); return; }
        bool fast = _mode.SelectedIndex == 1;
        double speed = Engine is { Demo: false, Session: { } session } ? session.EntropyBitsPerSecond : 0;
        long size = s.Format == NoiseFormat.Mp3 ? (long)(s.Length.TotalSeconds * s.Mp3Kbps * 125) : s.WavBytes;
        _estimate.Text = fast ? "Takes a small fraction of the playing time" : $"Takes about {Friendly(WhiteNoise.Estimate(s, speed))} to generate";
        _details.Text = $"{Friendly(s.Length)} of audio, {(s.Format == NoiseFormat.Flac ? "up to about" : "about")} {size / 1e6:N1} MB.\n\n"
            + (fast ? "Fast mode stretches the stick's entropy with Keccak. It sounds identical, but it is hardware-seeded, not true random."
                : $"No more bits are used than the entropy credited to the stick. {(speed > 0 ? "The time is based on this stick's measured speed." : "The time assumes a typical stick (200,000 bits/s).")}")
            + (Engine.Demo ? "\n\nDemo mode uses simulated data and isn't limited by the stick's speed." : "")
            + s.Format switch
            {
                NoiseFormat.Mp3 => "\n\nMP3 discards detail, so it won't keep the exact random samples. Use WAV or FLAC if that matters.",
                NoiseFormat.Flac => "\n\nFLAC keeps every sample exactly, but random noise hardly compresses, so expect a file nearly as large as WAV.",
                _ => "",
            }
            + "\n\nWhite noise is louder than it looks. Start playback at a low volume.";
    }

    private static string Friendly(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Ceiling(t.TotalSeconds)} s"
        : t.TotalHours < 1 ? $"{t.Minutes} min {t.Seconds} s" : $"{(int)t.TotalHours} h {t.Minutes} min";

    protected override async Task Work()
    {
        var s = Settings();
        s.Validate();
        bool fast = _mode.SelectedIndex == 1, demo = Engine.Demo;
        string extension = s.Format.ToString().ToLowerInvariant();
        if (await AskPath("white-noise." + extension, (s.Format.ToString().ToUpperInvariant() + " audio", extension)) is not string path) return;
        path = ResultWriter.OutputPath(Path.ChangeExtension(path, extension), demo);
        var bar = Progress();
        var clock = Stopwatch.StartNew();
        var progress = new Relay(p =>
        {
            bar.Report(p);
            if (p > 0.01) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Engine.Busy) Say($"{p:P0}, about {Friendly(clock.Elapsed / p * (1 - p))} left"); });
        });
        await Engine.Run((session, ct) => { WhiteNoise.Write(fast ? session.Fast : session.True, s, path, progress, ct); return 0; });
        Say($"Saved {path}");
    }

    private sealed class Relay(Action<double> report) : IProgress<double>
    {
        private long _last;
        public void Report(double p)
        {
            long now = Environment.TickCount64;
            if (now - _last < 200) return;
            _last = now;
            report(p);
        }
    }
}

public sealed class PadPage : Page
{
    private readonly NumericUpDown _pages = Ui.Number("Pages", 50, 1, 1000), _groups = Ui.Number("Groups", 5, 1, 12), _lines = Ui.Number("Lines", 10, 1, 60);
    private readonly ComboBox _charset = Ui.Choice("Charset", ["Letters A–Z", "Digits 0–9", "Hex 0–F"]), _paper = Ui.Choice("Paper", ["A4", "Letter"], width: 130),
        _layout = Ui.Choice("Layout", ["Fold-and-staple booklet", "Full pages"]), _type = Ui.Choice("Type", ["PDF, ready to print", "Plain text"]);
    private readonly CheckBox _work = Ui.Check("WorkRows", "Blank rows for working by hand", true), _reference = Ui.Check("Reference", "Instructions and table", true),
        _oneSided = Ui.Check("OneSided", "Leave the back of each page blank"), _reply = Ui.Check("Reply", "Second pad for replies");
    private readonly TextBlock _summary = new() { Name = "PadSummary", FontSize = 20, TextWrapping = TextWrapping.Wrap };

    public PadPage(Engine engine) : base(engine)
    {
        foreach (var n in new[] { _pages, _groups, _lines }) n.ValueChanged += (_, _) => Update();
        foreach (var c in new[] { _charset, _paper, _layout, _type }) c.SelectionChanged += (_, _) => Update();
        foreach (var c in new[] { _work, _reply }) c.IsCheckedChanged += (_, _) => Update();
        Layout("One-time pad", "Create pad…", Ui.Column(12,
            Ui.Row(Ui.Field("Pages", _pages), Ui.Field("Lines per page", _lines)), Ui.Row(Ui.Field("Groups of 5 per line", _groups), Ui.Field("Paper", _paper)),
            Ui.Field("Characters", _charset), Ui.Field("Layout", _layout), Ui.Field("File type", _type), Ui.Column(2, _work, _reference, _oneSided, _reply)),
            Ui.Column(12, _summary,
                Ui.Note("You get two matching files: OUT for the person sending and IN for the person receiving. With replies on, you get a second pair, so the two of you never use the same page."),
                Ui.Note("Printing a booklet: print double-sided, flip on the short edge, then fold and staple the stack."),
                new TextBlock { Text = "Keep it secret", FontWeight = FontWeight.SemiBold },
                Ui.Note("Anyone who copies these files can read your messages. Save to a drive that isn't synced to the cloud, and use a printer you trust, as printers can keep copies in memory. Deleting a file from an SSD may not erase it; an encrypted or RAM drive is safer."),
                Ui.Note("A one-time pad is only secure if every page is used once and then destroyed. This app makes pads; it doesn't encrypt messages.")));
        Update();
    }

    private PadSettings Settings() => new((int)(_pages.Value ?? 0), (PadCharset)_charset.SelectedIndex, (int)(_groups.Value ?? 0), (int)(_lines.Value ?? 0), (PadPaper)_paper.SelectedIndex,
        _layout.SelectedIndex == 0, _work.On(), _reference.On(), _reply.On(), _oneSided.On());

    private void Update()
    {
        var s = Settings();
        try
        {
            s.Validate();
            _summary.Text = $"{s.Pages} pages of {s.CharactersPerPage} characters, {(s.ReplyPair ? "4 files" : "2 files")}";
        }
        catch (SettingException e) { _summary.Text = e.Message; }
    }

    protected override async Task Work()
    {
        var s = Settings();
        s.Validate();
        string extension = _type.SelectedIndex == 0 ? "pdf" : "txt";
        if (await AskPath("one-time-pad." + extension, (extension == "pdf" ? "PDF" : "Text", extension)) is not string path) return;
        path = Path.ChangeExtension(path, extension);
        var progress = Progress();
        var files = await Engine.Run((session, ct) => PadFiles.Write(session.True, s, path, progress, ct));
        Say($"Saved in {Path.GetDirectoryName(files[0])}:\n" + string.Join("\n", files.Select(Path.GetFileName)));
    }
}

public sealed class DevicePage : Page
{
    private readonly CheckBox _demo = Ui.Check("Demo", "Demo mode: simulated data, no stick needed");
    private readonly ListBox _sticks = new() { Name = "Sticks", MinHeight = 60 };
    private readonly TextBox _report = new() { Name = "Report", IsReadOnly = true, AcceptsReturn = true, FontFamily = Ui.Mono, PlaceholderText = "The self-test report appears here." };

    private readonly CheckBox _serve = Ui.Check("Serve", "Web interface");
    private readonly NumericUpDown _port = Ui.Number("Port", WebSettings.DefaultPort, 1, 65535);
    private readonly TextBox _publicUrl = new() { Name = "PublicUrl", Width = 300, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, PlaceholderText = "https://rng.example.com" };
    private readonly TextBlock _serving = Ui.Note("", "Serving");
    private WebServer? _server;
    private Task _switching = Task.CompletedTask;

    public DevicePage(Engine engine) : base(engine)
    {
        _serve.IsCheckedChanged += (_, _) => _ = Switch();
        _demo.IsCheckedChanged += (_, _) => { if (!engine.Busy) engine.Demo = _demo.On(); else _demo.IsChecked = engine.Demo; };
        _sticks.SelectionChanged += (_, _) =>
        {
            if (_sticks.SelectedItem is string port && !engine.Busy) engine.Selector = port;
        };
        var refresh = Ui.Button("Refresh", "Refresh list", Refresh);
        void Sync()
        {
            refresh.IsEnabled = _demo.IsEnabled = _sticks.IsEnabled = !engine.Busy;
            _demo.IsChecked = engine.Demo;
        }
        engine.Changed += Sync;
        Sync();
        var dock = new DockPanel();
        var copy = Ui.Button("CopyReport", "Copy report", async () =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } c) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, _report.Text);
        });
        copy.Margin = new Avalonia.Thickness(0, 0, 0, 8);
        DockPanel.SetDock(copy, Dock.Top);
        dock.Children.Add(copy);
        dock.Children.Add(_report);
        Layout("Device", "Run self-test", Ui.Column(12, Ui.Field("Connected sticks", _sticks), refresh,
            Ui.Note("The first free stick is used automatically. If you have several, select one. Older TrueRNG models share the same USB ID, so they are listed too."), _demo,
            Ui.Note("The self-test checks for faults in the stick's data and the final output, and takes under a minute.")), dock,
            Ui.Column(12, _serve, Ui.Field("Port", _port), Ui.Field("Public address, if you use a reverse proxy", _publicUrl), _serving));
        ShowServing();
    }

    public bool Serving => _server is not null || !_switching.IsCompleted;

    /// <summary>Completes when the web interface has finished starting or stopping.</summary>
    public Task Switched => _switching;

    private Task Switch()
    {
        var before = _switching;
        return _switching = Run();
        async Task Run()
        {
            await before;
            bool on = _serve.On();
            if (on == (_server is not null)) return;
            Say(null);
            try
            {
                if (on) _server = await WebServer.Start(new WebSettings(_port.Int("Port"), _publicUrl.Text), new WebHost(Engine));
                else
                {
                    var old = _server!;
                    _server = null;
                    await old.DisposeAsync();
                }
            }
            catch (Exception e) when (e is SettingException or IOException or UnauthorizedAccessException)
            {
                Say(e.Message, error: true);
                _serve.IsChecked = false;
            }
            ShowServing();
        }
    }

    private void ShowServing()
    {
        _port.IsEnabled = _publicUrl.IsEnabled = _server is null;
        _serving.Text = _server is null ? "Lets a browser use this app while the window is open. It has no sign-in and accepts connections from this PC only, so your reverse proxy must ask for a login."
            : $"On at http://127.0.0.1:{_port.Int("Port")}. Anyone your reverse proxy lets through can use it.";
    }

    public async Task StopServing()
    {
        _serve.IsChecked = false;
        await Switch();
    }

    /// <summary>Lists sticks. Called when the window opens and by the Refresh button.</summary>
    public void Refresh()
    {
        if (Engine.Busy) return;
        Say(null);
        try
        {
            var found = Engine.List();
            _sticks.ItemsSource = found;
            if (found.Count == 0) Say("No TrueRNG3 stick was found. Plug it in and choose Refresh list.");
        }
        catch (TrueRng.Core.Device.NoiseException e) { _sticks.ItemsSource = null; Say(e.Message, error: true); }
    }

    protected override async Task Work()
    {
        _report.Text = "";
        var status = new Progress<string>(t => { if (Engine.Busy) Say(t); });
        var result = await Engine.Run((s, ct) => SelfTest.Run(s, status, ct));
        _report.Text = result.Report;
        Say(result.Passed ? "Self-test passed." : "Self-test failed. See the report.", error: !result.Passed);
    }
}
