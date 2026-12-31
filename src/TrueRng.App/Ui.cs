using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TrueRng.Core.Generators;

namespace TrueRng.App;

/// <summary>Small helpers that keep the pages short and consistent.</summary>
internal static class Ui
{
    public static readonly FontFamily Mono = new("Consolas, Cascadia Mono, DejaVu Sans Mono, monospace");

    public static StackPanel Column(double spacing, params Control[] items) => Fill(new StackPanel { Spacing = spacing }, items);

    public static WrapPanel Row(params Control[] items)
    {
        foreach (var i in items) i.Margin = new Thickness(0, 0, 8, 8);
        return Fill(new WrapPanel(), items);
    }

    private static T Fill<T>(T panel, Control[] items) where T : Panel
    {
        panel.Children.AddRange(items);
        return panel;
    }

    public static Control Field(string label, Control input) =>
        Column(4, new TextBlock { Text = label, FontSize = 12, Opacity = 0.75 }, input);

    public static TextBlock Note(string text, string? name = null) =>
        new() { Text = text, Name = name, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 };

    public static TextBox Text(string name, string value, double width = 130) => new() { Name = name, Text = value, Width = width };

    public static NumericUpDown Number(string name, int value, int min, int max, double width = 130) => new()
    {
        Name = name, Value = value, Minimum = min, Maximum = max, Increment = 1, FormatString = "0", Width = width,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    public static ComboBox Choice(string name, IEnumerable<string> items, int selected = 0, double width = 230) =>
        new() { Name = name, ItemsSource = items.ToList(), SelectedIndex = selected, Width = width };

    public static CheckBox Check(string name, string label, bool on = false) => new() { Name = name, Content = label, IsChecked = on };

    public static Button Button(string name, string label, Action click, bool primary = false)
    {
        var b = new Button { Name = name, Content = label };
        if (primary) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Shows a group of settings only while a choice is selected.</summary>
    public static void ShowWhen(this Control target, ComboBox choice, params int[] indexes)
    {
        void Update() => target.IsVisible = indexes.Contains(choice.SelectedIndex);
        choice.SelectionChanged += (_, _) => Update();
        Update();
    }

    public static bool On(this CheckBox c) => c.IsChecked == true;

    public static int Int(this NumericUpDown n, string label) => n.Value is decimal v ? (int)v : throw new SettingException($"Enter a number for {label}.");

    public static BigInteger Big(this TextBox t, string label) =>
        BigInteger.TryParse(t.Text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : throw new SettingException($"{label} must be a whole number.");

    // A single comma is accepted as a decimal separator, as typed in many countries.
    private static string Decimals(TextBox t) => (t.Text ?? "").Trim().Replace(',', '.');

    public static decimal Decimal(this TextBox t, string label) =>
        decimal.TryParse(Decimals(t), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new SettingException($"{label} must be a number.");

    public static double Double(this TextBox t, string label) =>
        double.TryParse(Decimals(t), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new SettingException($"{label} must be a number.");
}
