using System.Text;
using System.Text.Json;

namespace TrueRng.Core;

public enum TextFormat { Text, Csv, Json }

public static class ResultWriter
{
    public const string DemoNote = "DEMO - simulated data, not from a TrueRNG3 stick";

    public static string Format(IReadOnlyList<string> values, TextFormat format, bool demo)
    {
        if (format == TextFormat.Json)
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions
                { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                json.WriteStartObject();
                json.WriteBoolean("demo", demo);
                json.WriteStartArray("values");
                foreach (string v in values) json.WriteStringValue(v);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray()) + Environment.NewLine;
        }
        var text = new StringBuilder();
        if (demo) text.AppendLine("# " + DemoNote);
        if (format == TextFormat.Csv) text.AppendLine("index,value");
        for (int i = 0; i < values.Count; i++)
            text.AppendLine(format == TextFormat.Csv ? $"{i + 1},{Quote(values[i])}" : values[i]);
        return text.ToString();
    }

    private static string Quote(string v) => v.AsSpan().IndexOfAny(",\"\r\n ") < 0 ? v : $"\"{v.Replace("\"", "\"\"")}\"";

    /// <summary>Marks a file name as demo output.</summary>
    public static string OutputPath(string path, bool demo)
    {
        string full = Path.GetFullPath(path), name = Path.GetFileName(full);
        return demo && !name.StartsWith("DEMO", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetDirectoryName(full)!, "DEMO-" + name) : full;
    }
}
