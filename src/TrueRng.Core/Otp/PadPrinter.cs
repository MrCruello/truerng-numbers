using System.Text;
using TrueRng.Core.Generators;

namespace TrueRng.Core.Otp;

/// <summary>Lays a pad out as PDF or plain text.</summary>
public static class PadPrinter
{
    private const double Margin = 34, Header = 34, Footer = 26, MonoWidth = 0.6;
    private const string Watermark = "DEMO - NOT SECURE";

    private static (double W, double H) Sheet(PadPaper p) => p == PadPaper.A4 ? (595.28, 841.89) : (612, 792);

    /// <summary>Size of one pad page: a full sheet, or half of one for a booklet.</summary>
    internal static (double W, double H) PageSize(PadSettings s)
    {
        var (w, h) = Sheet(s.Paper);
        return s.Booklet ? (h / 2, w) : (w, h);
    }

    // "12  ABCDE FGHIJ": a two-digit line number, two spaces, then six columns per group less the last space.
    private static int Columns(PadSettings s) => 4 + s.GroupsPerLine * 6 - 1;
    private static double RowHeight(PadSettings s) => s.WorkRows ? 3.9 : 1.6;

    internal static double FontSize(PadSettings s)
    {
        var (w, h) = PageSize(s);
        double size = Math.Min((w - 2 * Margin) / (Columns(s) * MonoWidth), (h - 2 * Margin - Header - Footer) / (s.Lines * RowHeight(s)));
        if (size < 6) throw new SettingException("That many groups or lines won't fit legibly on the page. Use fewer, turn off work rows, or use full-page layout.");
        return Math.Min(size, s.Booklet ? 12 : 14);
    }

    public static byte[] Pdf(Pad pad, bool sender, int pair)
    {
        var s = pad.Settings;
        var (pw, ph) = PageSize(s);
        var pages = LogicalPages(pad, sender, pair, pw, ph);
        if (!s.Booklet)
        {
            var single = new PdfWriter(pw, ph);
            foreach (var draw in pages) { single.NewPage(); draw(single, 0); }
            return single.ToBytes();
        }
        while (pages.Count % 4 != 0) pages.Add((_, _) => { });
        var booklet = new PdfWriter(pw * 2, ph);
        foreach (var (left, right) in Impose(pages.Count))
        {
            booklet.NewPage();
            pages[left](booklet, 0);
            pages[right](booklet, pw);
        }
        return booklet.ToBytes();
    }

    /// <summary>Zero-based page pairs per printed side, for duplex printing flipped on the short edge.</summary>
    internal static IEnumerable<(int Left, int Right)> Impose(int count)
    {
        for (int i = 0; i < count / 2; i++)
            yield return i % 2 == 0 ? (count - 1 - i, i) : (i, count - 1 - i);
    }

    private static List<Action<PdfWriter, double>> LogicalPages(Pad pad, bool sender, int pair, double w, double h)
    {
        var s = pad.Settings;
        var pages = new List<Action<PdfWriter, double>>();
        void Add(Action<PdfWriter, double> draw) => pages.Add((pdf, x) =>
        {
            if (pad.IsDemo) pdf.Text(x + w * 0.16, h * 0.24, w / 11, Watermark, PdfFont.SansBold, 0.85, Math.Atan2(h * 0.5, w * 0.68) * 180 / Math.PI);
            draw(pdf, x);
        });
        Action<PdfWriter, double> blank = (_, _) => { };

        Add((pdf, x) => Cover(pdf, x, h, pad, sender, pair));
        if (s.Reference)
        {
            Add((pdf, x) => Instructions(pdf, x, h, s));
            Add((pdf, x) => Table(pdf, x, w, h, s));
        }
        // Pad pages go on the front of a leaf (even index) when the back must stay blank.
        if (s.OneSided && pages.Count % 2 != 0) pages.Add(blank);
        for (int p = 0; p < s.Pages; p++)
        {
            int page = p;
            Add((pdf, x) => PadPage(pdf, x, w, h, pad, sender, page));
            if (s.OneSided) pages.Add(blank);
        }
        return pages;
    }

    private static void Cover(PdfWriter pdf, double x, double h, Pad pad, bool sender, int pair)
    {
        var s = pad.Settings;
        double left = x + Margin, y = h * 0.72;
        pdf.Text(left, y, 24, "One-time pad", PdfFont.SansBold);
        pdf.Text(left, y - 40, 40, sender ? "OUT" : "IN", PdfFont.SansBold);
        pdf.Text(left, y - 62, 11, sender ? "For encrypting messages you send" : "For decrypting messages you receive");
        pdf.Text(left, y - 100, 14, $"Pad {pad.Id}", PdfFont.MonoBold);
        pdf.Text(left, y - 120, 10, $"Pair {pair}. {s.Pages} pages of {s.CharactersPerPage} {CharsetName(s)}.");
        pdf.Text(left, y - 134, 10, $"Its only partner is the {(sender ? "IN" : "OUT")} copy of the same pad.");
        pdf.Text(left, Margin + 28, 9, pad.IsDemo ? "DEMO: simulated data. Never use this pad for real messages." : "Generated from a TrueRNG3 hardware random number generator.");
        pdf.Text(left, Margin + 14, 9, "Keep it secret. Use each page once, then destroy it.");
    }

    private static string CharsetName(PadSettings s) => s.Charset switch { PadCharset.Letters => "letters", PadCharset.Digits => "digits", _ => "hex digits" };

    internal static string[] InstructionLines(PadSettings s)
    {
        string encrypt = s.Charset switch
        {
            PadCharset.Letters => "Add message and pad letters (A=0 ... Z=25), modulo 26.",
            PadCharset.Digits => "Add message and pad digits without carrying (modulo 10).",
            _ => "Combine message and pad digits with XOR.",
        };
        string decrypt = s.Charset switch
        {
            PadCharset.Letters => "Subtract the pad letter from the cipher letter, modulo 26.",
            PadCharset.Digits => "Subtract the pad digit without borrowing (modulo 10).",
            _ => "XOR with the same pad digits again.",
        };
        return
        [
            "TO SEND (OUT copy)",
            "1. Take the next unused page and send its number first.",
            s.Charset == PadCharset.Letters ? "2. Write the message without spaces, one letter per pad letter."
                : "2. Turn the message into " + CharsetName(s) + " with an agreed code.",
            "3. " + encrypt,
            "4. Destroy the page.",
            "",
            "TO RECEIVE (IN copy)",
            "1. Turn to the page number given.",
            "2. " + decrypt,
            "3. Destroy the page.",
            "",
            "RULES",
            "- Never use a page twice, not even part of one.",
            "- A leaf printed on both sides holds two pages:",
            "  destroy it only after both are used.",
            "- Deliver the partner copy in person.",
            "- The pad hides the text, not who sent it, its length,",
            "  or whether someone altered it on the way.",
        ];
    }

    private static void Instructions(PdfWriter pdf, double x, double h, PadSettings s)
    {
        double y = h - Margin - 14;
        pdf.Text(x + Margin, y, 15, "How to use this pad", PdfFont.SansBold);
        y -= 12;
        foreach (string line in InstructionLines(s))
        {
            y -= 15;
            pdf.Text(x + Margin, y, 10, line, line.StartsWith("TO ") || line == "RULES" ? PdfFont.SansBold : PdfFont.Sans);
        }
    }

    private static char Combine(PadSettings s, int a, int b) =>
        s.Alphabet[s.Charset == PadCharset.Hex ? a ^ b : (a + b) % s.Alphabet.Length];

    private static void Table(PdfWriter pdf, double x, double w, double h, PadSettings s)
    {
        string alphabet = s.Alphabet;
        int n = alphabet.Length;
        double cell = Math.Min(22, Math.Min((w - 2 * Margin) / (n + 1), (h - 2 * Margin - 90) / (n + 1))), size = cell * 0.78;
        double top = h - Margin - 14;
        pdf.Text(x + Margin, top, 15, s.Charset == PadCharset.Hex ? "XOR table" : "Addition table", PdfFont.SansBold);
        double y0 = top - 16 - cell;
        void Cell(int row, int col, char c, PdfFont font) => pdf.Text(x + Margin + col * cell, y0 - row * cell, size, c.ToString(), font);
        for (int i = 0; i < n; i++)
        {
            Cell(0, i + 1, alphabet[i], PdfFont.MonoBold);
            Cell(i + 1, 0, alphabet[i], PdfFont.MonoBold);
            for (int j = 0; j < n; j++) Cell(i + 1, j + 1, Combine(s, i, j), PdfFont.Mono);
        }
        pdf.Line(x + Margin, y0 - cell * 0.18, x + Margin + (n + 0.8) * cell, y0 - cell * 0.18);
        pdf.Line(x + Margin + cell * 0.75, y0 + size * 0.8, x + Margin + cell * 0.75, y0 - n * cell - 2);
        double note = y0 - n * cell - 20;
        pdf.Text(x + Margin, note, 9, "Encrypt: message on the left, pad along the top; read the cell.");
        pdf.Text(x + Margin, note - 12, 9, s.Charset == PadCharset.Hex ? "Decrypt: the same, with the cipher digit on the left."
            : "Decrypt: go down the pad column to the cipher character; read the row.");
    }

    private static void PadPage(PdfWriter pdf, double x, double w, double h, Pad pad, bool sender, int page)
    {
        var s = pad.Settings;
        double size = FontSize(s), row = size * RowHeight(s), left = x + Margin, right = x + w - Margin, y = h - Margin - 10;
        pdf.Text(left, y, 9, $"Pad {pad.Id}  {(sender ? "OUT" : "IN")}", PdfFont.Mono);
        string number = $"Page {page + 1:000}";
        pdf.Text(right - number.Length * 12 * MonoWidth, y, 12, number, PdfFont.MonoBold);
        pdf.Line(left, y - 7, right, y - 7);
        y -= Header - 6;
        for (int line = 0; line < s.Lines; line++)
        {
            double baseline = y - line * row - size * 0.4;
            pdf.Text(left, baseline, size, $"{line + 1,2}", PdfFont.Mono, 0.5);
            for (int g = 0; g < s.GroupsPerLine; g++)
            {
                double gx = left + (4 + g * 6) * size * MonoWidth;
                pdf.Text(gx, baseline, size, pad.Group(page, line, g), PdfFont.MonoBold);
                if (!s.WorkRows) continue;
                for (int c = 0; c < PadSettings.GroupSize; c++)
                    for (int blank = 1; blank <= 2; blank++)
                    {
                        double bx = gx + c * size * MonoWidth, by = baseline - blank * size * 1.25;
                        pdf.Line(bx + 0.8, by, bx + size * MonoWidth - 0.8, by, 0.4, 0.55);
                    }
            }
        }
        pdf.Line(left, Margin + 12, right, Margin + 12);
        pdf.Text(left, Margin, 8, "Use once, then destroy.");
    }

    public static string Text(Pad pad, bool sender, int pair)
    {
        var s = pad.Settings;
        var t = new StringBuilder();
        string rule = new('-', Math.Max(40, Columns(s)));
        t.AppendLine($"ONE-TIME PAD {pad.Id}  {(sender ? "OUT (for sending)" : "IN (for receiving)")}  pair {pair}");
        t.AppendLine($"{s.Pages} pages of {s.CharactersPerPage} {CharsetName(s)}");
        if (s.Reference)
        {
            t.AppendLine(rule);
            foreach (string line in InstructionLines(s)) t.AppendLine(line);
        }
        for (int p = 0; p < s.Pages; p++)
        {
            t.Append('\f').AppendLine(rule);
            if (pad.IsDemo) t.AppendLine("*** " + Watermark + " ***");
            t.AppendLine($"Pad {pad.Id}  {(sender ? "OUT" : "IN")}  Page {p + 1:000}").AppendLine();
            for (int line = 0; line < s.Lines; line++)
            {
                int current = line;
                t.Append($"{line + 1,2}  ").AppendJoin(' ', Enumerable.Range(0, s.GroupsPerLine).Select(g => pad.Group(p, current, g))).AppendLine();
                if (s.WorkRows) t.AppendLine().AppendLine();
            }
            t.AppendLine().AppendLine("Use once, then destroy.");
        }
        return t.ToString();
    }
}
