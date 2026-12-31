using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TrueRng.Core;
using TrueRng.Core.Device;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;

namespace TrueRng.App;

/// <summary>A tab: settings on the left, results on the right, with shared error, progress and cancel handling.</summary>
public abstract class Page : UserControl
{
    protected Engine Engine { get; }
    private readonly TextBlock _message = new() { Name = "Message", TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar _progress = new() { Name = "Progress", Maximum = 1, IsVisible = false };
    private readonly Button _cancel;
    private Button? _go;

    protected Page(Engine engine)
    {
        Engine = engine;
        _cancel = Ui.Button("Cancel", "Cancel", engine.Cancel);
        _cancel.IsVisible = false;
        engine.Changed += () => { if (_go is not null) _go.IsEnabled = !engine.Busy; };
    }

    protected void Layout(string title, string goLabel, Control settings, Control output, Control? below = null)
    {
        _go = Ui.Button("Go", goLabel, () => _ = Start(), primary: true);
        var left = Ui.Column(14, new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeight.SemiBold }, settings,
            Ui.Row(_go, _cancel), _progress, _message);
        if (below is not null) left.Children.Add(below);
        left.Margin = new Thickness(20, 16, 20, 16);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("380,*") };
        grid.Children.Add(new ScrollViewer { Content = left });
        output.Margin = new Thickness(0, 16, 20, 16);
        Grid.SetColumn(output, 1);
        grid.Children.Add(output);
        Content = grid;
    }

    /// <summary>Reads the settings and does the work. Runs on the UI thread; throws SettingException for bad input.</summary>
    protected abstract Task Work();

    public async Task Start()
    {
        if (Engine.Busy) return;
        Say(null);
        _cancel.IsVisible = true;
        try { await Work(); }
        catch (OperationCanceledException) { Say("Cancelled."); }
        catch (SettingException e) { Say(e.Message, error: true); }
        catch (NoiseException e) { Say(e.Message + (Engine.Demo ? "" : " To try the app without a stick, turn on demo mode in the Device tab."), error: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message, error: true); }
        finally
        {
            _cancel.IsVisible = false;
            _progress.IsVisible = false;
        }
    }

    protected void Say(string? text, bool error = false)
    {
        _message.Text = text;
        _message.IsVisible = text is not null;
        if (error) _message.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
        else _message.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>Progress for the bar. Throttled, since jobs can report thousands of times a second.</summary>
    protected IProgress<double> Progress()
    {
        _progress.Value = 0;
        _progress.IsVisible = true;
        return new Throttled(p => _progress.Value = p);
    }

    private sealed class Throttled(Action<double> show) : IProgress<double>
    {
        private long _last;
        public void Report(double value)
        {
            long now = Environment.TickCount64;
            if (value < 1 && now - _last < 50) return;
            _last = now;
            Dispatcher.UIThread.Post(() => show(value));
        }
    }

    /// <summary>Asks where to save. Replaceable so tests don't open a dialog.</summary>
    public Func<string, (string Name, string Extension)[], Task<string?>>? PickFile { get; set; }

    protected async Task<string?> AskPath(string suggested, params (string Name, string Extension)[] types)
    {
        if (Engine.Demo) suggested = "DEMO-" + suggested;
        if (PickFile is not null) return await PickFile(suggested, types);
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggested,
            DefaultExtension = types[0].Extension,
            FileTypeChoices = [.. types.Select(t => new FilePickerFileType(t.Name) { Patterns = ["*." + t.Extension] })],
        });
        return file?.TryGetLocalPath();
    }
}

/// <summary>A tab whose result is a list of values that can be copied or saved.</summary>
public abstract class ListPage : Page
{
    private const int ShownLines = 2000;
    private readonly TextBox _output = new()
    {
        Name = "Output", IsReadOnly = true, AcceptsReturn = true, FontFamily = Ui.Mono, FontSize = 15, TextWrapping = TextWrapping.Wrap,
        PlaceholderText = "Results appear here.",
    };
    private readonly TextBlock _summary = Ui.Note("", "Summary");
    private readonly StackPanel _actions;
    private IReadOnlyList<string> _values = [];
    private bool _fromDemo;
    protected NumericUpDown Count { get; } = Ui.Number("Count", 10, 1, Numbers.MaxCount);

    protected ListPage(Engine engine) : base(engine)
    {
        _actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, IsEnabled = false };
        _actions.Children.Add(Ui.Button("Copy", "Copy", () => _ = Copy()));
        _actions.Children.Add(Ui.Button("Save", "Save…", () => _ = Save()));
        _actions.Children.Add(Ui.Button("Clear", "Clear", () => Show([], false)));
    }

    public IReadOnlyList<string> Values => _values;

    protected void Layout(string title, Control settings)
    {
        var dock = new DockPanel();
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_actions, Dock.Right);
        bar.Children.Add(_actions);
        _summary.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        bar.Children.Add(_summary);
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(_output);
        Layout(title, "Generate", settings, dock);
    }

    /// <summary>Reads the settings now and returns the job to run in the background.</summary>
    protected abstract Func<RandomReader, List<string>> Prepare();

    protected override async Task Work()
    {
        var job = Prepare();
        bool demo = Engine.Demo;
        Show(await Engine.Run((s, ct) => job(new RandomReader(s.True, ct))), demo);
    }

    private void Show(IReadOnlyList<string> values, bool demo)
    {
        (_values, _fromDemo) = (values, demo);
        _output.Text = string.Join(Environment.NewLine, values.Take(ShownLines));
        _summary.Text = values.Count == 0 ? "" : $"{(demo ? "DEMO, simulated: " : "")}{values.Count:N0} result{(values.Count == 1 ? "" : "s")}"
            + (values.Count > ShownLines ? $", first {ShownLines:N0} shown. Copy and Save include all." : "");
        _actions.IsEnabled = values.Count > 0;
    }

    private async Task Copy()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, string.Join(Environment.NewLine, _values));
    }

    public async Task Save()
    {
        if (await AskPath("random.txt", ("Text", "txt"), ("CSV", "csv")) is not string path) return;
        try
        {
            path = ResultWriter.OutputPath(path, _fromDemo);
            bool csv = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);
            // The byte-order mark lets Excel read card suits correctly in CSV.
            await File.WriteAllTextAsync(path, ResultWriter.Format(_values, csv ? TextFormat.Csv : TextFormat.Text, _fromDemo), new System.Text.UTF8Encoding(csv));
            Say($"Saved {path}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message, error: true); }
    }
}
