using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using TrueRng.Core.Device;

namespace TrueRng.App;

public sealed class MainWindow : Window
{
    private readonly Engine _engine;
    private readonly TextBlock _status = new() { Name = "Status", FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly Border _banner = new()
    {
        Name = "DemoBanner", IsVisible = false, Background = new SolidColorBrush(Color.Parse("#F2B84B")), Padding = new Thickness(20, 8),
        Child = new TextBlock { Text = "DEMO MODE: numbers are simulated and not secure. Turn it off in the Device tab.", Foreground = Brushes.Black, FontWeight = FontWeight.SemiBold },
    };
    private bool _closing;

    public MainWindow() : this(new Engine()) { }

    public MainWindow(Engine engine)
    {
        _engine = engine;
        Title = "TrueRNG Numbers";
        (Width, Height, MinWidth, MinHeight) = (1060, 760, 860, 520);
        using (var icon = typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico")) if (icon is not null) Icon = new WindowIcon(icon);

        var device = new DevicePage(engine);
        Tabs = new TabControl { Name = "Tabs", TabStripPlacement = Dock.Left, Padding = new Thickness(0) };
        foreach (var (name, page) in new (string, Page)[]
        {
            ("Integers", new IntegersPage(engine)), ("Decimals", new DecimalsPage(engine)), ("Games", new GamesPage(engine)), ("Keys", new KeysPage(engine)),
            ("Primes", new PrimesPage(engine)), ("White noise", new NoisePage(engine)), ("One-time pad", new PadPage(engine)), ("Device", device),
        })
            Tabs.Items.Add(new TabItem { Header = name, Content = page, FontSize = 16 });

        var root = new DockPanel();
        DockPanel.SetDock(_banner, Dock.Top);
        root.Children.Add(_banner);
        var bar = new Border { Child = _status, Padding = new Thickness(20, 8), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = new SolidColorBrush(Colors.Gray, 0.35) };
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(Tabs);
        Content = root;

        engine.Changed += UpdateStatus;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => UpdateStatus());
        timer.Start();
        Opened += (_, _) => device.Refresh();
        Closing += async (_, e) =>
        {
            if (!engine.Busy && !device.Serving) return;
            // Let the job stop and tidy up its partial file, and the web page close, before the window goes.
            e.Cancel = true;
            if (_closing) return;
            _closing = true;
            engine.Cancel();
            await device.StopServing();
            while (engine.Busy) await Task.Delay(20);
            Close();
        };
        Closed += (_, _) => { timer.Stop(); engine.Dispose(); };
        UpdateStatus();
    }

    public TabControl Tabs { get; }

    private void UpdateStatus()
    {
        _banner.IsVisible = _engine.Demo;
        var s = _engine.Session;
        if (s is null)
        {
            _status.Text = _engine.Busy ? "Connecting and warming up…" : _engine.Demo ? "Demo source, starts on first use" : "Stick not connected yet. It connects on first use.";
            return;
        }
        double speed = s.EntropyBitsPerSecond;
        _status.Text = $"{s.Name}   |   Health: {(s.Health.Fault is null ? "OK" : "fault")}"
            + (speed > 0 && !s.IsDemo ? $"   |   {speed / 1000:N0} kbit/s" : "")
            + (_engine.Busy ? "   |   Working…" : "");
    }
}
