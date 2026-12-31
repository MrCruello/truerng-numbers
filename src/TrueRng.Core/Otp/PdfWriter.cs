using System.Globalization;
using System.Text;

namespace TrueRng.Core.Otp;

public enum PdfFont { Mono, MonoBold, Sans, SansBold }

/// <summary>A minimal PDF writer: text and lines, using the fonts built into every PDF reader.</summary>
public sealed class PdfWriter(double width, double height)
{
    private static readonly string[] FontNames = ["Courier", "Courier-Bold", "Helvetica", "Helvetica-Bold"];
    private readonly List<StringBuilder> _pages = [];

    public int PageCount => _pages.Count;

    public void NewPage() => _pages.Add(new StringBuilder());

    /// <summary>Draws text with (x, y) as the left end of the baseline, y measured from the bottom.</summary>
    public void Text(double x, double y, double size, string text, PdfFont font = PdfFont.Sans, double gray = 0, double angle = 0)
    {
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        _pages[^1].Append($"BT {N(gray)} g /F{(int)font} {N(size)} Tf {N(cos)} {N(sin)} {N(-sin)} {N(cos)} {N(x)} {N(y)} Tm (")
            .Append(Escape(text)).Append(") Tj ET\n");
    }

    public void Line(double x1, double y1, double x2, double y2, double thickness = 0.5, double gray = 0) =>
        _pages[^1].Append($"{N(gray)} G {N(thickness)} w {N(x1)} {N(y1)} m {N(x2)} {N(y2)} l S\n");

    public byte[] ToBytes()
    {
        using var pdf = new MemoryStream();
        var offsets = new List<long>();
        void Raw(string s) => pdf.Write(Encoding.Latin1.GetBytes(s));
        void Object(string body)
        {
            offsets.Add(pdf.Position);
            Raw($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        const int firstPage = 7;
        Raw("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object($"<< /Type /Pages /Count {_pages.Count} /Kids [{string.Join(" ", _pages.Select((_, i) => $"{firstPage + i * 2} 0 R"))}] >>");
        foreach (string name in FontNames) Object($"<< /Type /Font /Subtype /Type1 /BaseFont /{name} /Encoding /WinAnsiEncoding >>");
        string fonts = string.Join(" ", FontNames.Select((_, i) => $"/F{i} {3 + i} 0 R"));
        for (int i = 0; i < _pages.Count; i++)
        {
            Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(width)} {N(height)}] /Resources << /Font << {fonts} >> >> /Contents {firstPage + i * 2 + 1} 0 R >>");
            string content = _pages[i].ToString();
            Object($"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}endstream");
        }
        long xref = pdf.Position;
        Raw($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long o in offsets) Raw($"{o:D10} 00000 n \n");
        Raw($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
}
