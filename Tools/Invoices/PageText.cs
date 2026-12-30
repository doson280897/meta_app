using System.IO;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Exceptions;

namespace Tooliko.Tools.Invoices;

/// <summary>A piece of text with its place on the page. Top grows downwards.</summary>
public sealed class Piece(string text, double left, double right, double top, double bottom)
{
    public string Text => text;
    public double Left => left;
    public double Right => right;
    public double Top => top;
    public double Bottom => bottom;
    public double Height => Bottom - Top;
    public double Middle => (Top + Bottom) / 2;
    /// <summary>The same text in small letters without accents, character by character, so positions match.</summary>
    public string Plain => field ??= Fold(text);

    public static string Fold(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            var c = source[i];
            if (c > 127) c = Known[c] is not '\0' and var known ? known : Known[c] = WithoutAccent(c);
            span[i] = char.ToLowerInvariant(c);
        }
    });

    /// <summary>Letters without their accent, once they were needed. Asking Windows for each letter of a page takes long.</summary>
    private static readonly char[] Known = new char[char.MaxValue + 1];

    private static char WithoutAccent(char c)
    {
        c = c is 'đ' or 'Đ' or 'ð' or 'Ð' ? 'd' : char.IsWhiteSpace(c) ? ' ' : c;
        return c > 127 && c.ToString().Normalize(NormalizationForm.FormD) is [var plain, ..] ? plain : c;
    }
}

/// <summary>A line drawn on the page, such as the border of a table. A flat one is at a height, an upright one at a distance from the left.</summary>
public readonly record struct Rule(bool IsFlat, double At, double From, double To);

/// <summary>The text of one page: lines from top to bottom, each split where there is a wide gap.</summary>
public sealed class PageText(IReadOnlyList<IReadOnlyList<Piece>> lines, double width, double height)
{
    public IReadOnlyList<IReadOnlyList<Piece>> Lines { get; } = lines;
    public double Width { get; } = width;
    public double Height { get; } = height;
    /// <summary>Recognized from a picture, so characters can be wrong.</summary>
    public bool IsRecognized { get; init; }
    /// <summary>Every word on its own, for tables whose columns are close together.</summary>
    public IReadOnlyList<Piece> Words { get; init; } = [.. lines.SelectMany(line => line)];
    public IReadOnlyList<Rule> Rules { get; init; } = [];

    /// <summary>Joins words into lines and pieces.</summary>
    public static PageText FromWords(IReadOnlyList<Piece> words, double width, double height, bool recognized = false, IReadOnlyList<Rule>? rules = null)
    {
        var lines = new List<List<Piece>>();
        double middles = 0, heights = 0; // The sums of the last line.
        foreach (var word in words.Where(w => w.Text.Trim().Length > 0).OrderBy(w => w.Middle))
        {
            // Bold labels and values next to them often sit a little higher or lower.
            if (lines.LastOrDefault() is { } line && Math.Abs(middles / line.Count - word.Middle) < 0.5 * Math.Min(word.Height, heights / line.Count)) line.Add(word);
            else
            {
                lines.Add([word]);
                middles = heights = 0;
            }
            (middles, heights) = (middles + word.Middle, heights + word.Height);
        }
        return new([.. lines.Select(Join)], width, height) { IsRecognized = recognized, Words = words, Rules = rules ?? [] };

        static List<Piece> Join(List<Piece> line)
        {
            var pieces = new List<Piece>();
            foreach (var word in line.OrderBy(w => w.Left))
            {
                var last = pieces.LastOrDefault();
                var size = Math.Max(4, last is null ? 0 : Math.Min(last.Height, word.Height));
                if (last is null || word.Left - last.Right > size * 0.9) pieces.Add(word);
                else pieces[^1] = new(last.Text + (word.Left - last.Right > size * 0.08 ? " " : "") + word.Text, last.Left, Math.Max(last.Right, word.Right), Math.Min(last.Top, word.Top), Math.Max(last.Bottom, word.Bottom));
            }
            return pieces;
        }
    }

    // ---- PDF

    /// <summary>Reads the pages. An invoice program can also put the original XML into the PDF.</summary>
    public static (List<PageText> Pages, List<byte[]> Attached) FromPdf(byte[] bytes, int most = 300)
    {
        using var pdf = PdfDocument.Open(bytes);
        var attached = new List<byte[]>();
        try
        {
            if (pdf.Advanced.TryGetEmbeddedFiles(out var files))
                attached.AddRange(files.Where(f => f.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Select(f => f.Memory.ToArray()));
        }
        catch (Exception e) when (e is not PdfDocumentEncryptedException) { } // Only an extra.
        List<PageText> pages = [];
        foreach (var page in pdf.GetPages().Take(most))
        {
            // Turned and very large text is a watermark.
            var letters = page.Letters.Where(l => l.TextOrientation == TextOrientation.Horizontal && l.PointSize < page.Height / 8);
            pages.Add(FromWords(ToWords(letters, page.Height), page.Width, page.Height, rules: Drawn(page)));
        }
        return (pages, attached);
    }

    /// <summary>
    /// Joins letters into words. The place of a letter is where writing starts and how far it moves on, not the box of
    /// its shape: when the font isn't in the file, that box is the largest one of the whole font.
    /// </summary>
    private static List<Piece> ToWords(IEnumerable<Letter> letters, double height)
    {
        var rows = new List<List<Letter>>();
        foreach (var letter in letters.OrderByDescending(l => l.StartBaseLine.Y))
        {
            if (rows.LastOrDefault() is { } row && row[0].StartBaseLine.Y - letter.StartBaseLine.Y < 0.15 * Size(letter)) row.Add(letter);
            else rows.Add([letter]);
        }
        var words = new List<Piece>();
        foreach (var row in rows)
        {
            var word = new List<Letter>();
            var shown = new List<Letter>();
            var right = double.MinValue; // Where the word ends so far.
            foreach (var letter in row.OrderBy(l => l.StartBaseLine.X))
            {
                if (string.IsNullOrWhiteSpace(letter.Value)) { End(); continue; }
                if (IsShown(letter)) continue;
                shown.Add(letter);
                if (word.Count > 0 && letter.StartBaseLine.X - right > 0.18 * Size(letter)) End();
                word.Add(letter);
                right = Math.Max(right, EndOf(letter));
            }
            End();

            // Some programs draw bold text twice, a hair's breadth apart.
            bool IsShown(Letter letter)
            {
                for (var i = shown.Count - 1; i >= 0 && letter.StartBaseLine.X - shown[i].StartBaseLine.X < 0.35 * Wide(letter); i--)
                    if (shown[i].Value == letter.Value) return true;
                return false;
            }

            void End()
            {
                if (word.Count == 0) return;
                // The size of the font instead of the drawn shape: a colon is as high as its line.
                var (size, bottom) = (word.Max(Size), height - word[0].StartBaseLine.Y);
                words.Add(new(string.Concat(word.Select(l => l.Value)).Normalize(NormalizationForm.FormC), word[0].StartBaseLine.X, right, bottom - size * 0.75, bottom + size * 0.2));
                word.Clear();
                right = double.MinValue;
            }
        }
        return words;

        static double Size(Letter l) => Math.Max(l.PointSize, 4);
        static double Wide(Letter l) => l.Width > 0 ? l.Width : 0.4 * Size(l);
        static double EndOf(Letter l) => l.StartBaseLine.X + Wide(l);
    }

    private static List<Rule> Drawn(Page page)
    {
        var rules = new List<Rule>();
        foreach (var path in page.Paths.Where(p => !p.IsClipping || p.IsStroked || p.IsFilled))
            foreach (var part in path)
            {
                if (part.GetBoundingRectangle() is not { } box) continue;
                var (left, right, top, bottom) = (Math.Min(box.Left, box.Right), Math.Max(box.Left, box.Right), page.Height - Math.Max(box.Top, box.Bottom), page.Height - Math.Min(box.Top, box.Bottom));
                if (bottom - top < 2.5 && right - left > 8) rules.Add(new(true, (top + bottom) / 2, left, right));
                else if (right - left < 2.5 && bottom - top > 4) rules.Add(new(false, (left + right) / 2, top, bottom));
                else if (part.IsDrawnAsRectangle && right - left > 8 && bottom - top > 4)
                    rules.AddRange([new(true, top, left, right), new(true, bottom, left, right), new(false, left, top, bottom), new(false, right, top, bottom)]);
            }
        return rules;
    }

    /// <summary>Recognizes the text of a scanned page with what is part of Windows. Null if Windows has no language for it.</summary>
    /// <param name="drawn">The same page as read from the file. It can have lines, even when its letters are only shapes.</param>
    public static async Task<PageText?> RecognizeAsync(byte[] bytes, int size = 2600, int number = 0, PageText? drawn = null)
    {
        var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("vi")) ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
            ?? Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null) return null;
        using var source = new MemoryStream(bytes);
        var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(source.AsRandomAccessStream());
        if (pdf.PageCount <= number) return null;
        using var page = pdf.GetPage((uint)number);
        // 2600 is about 220 dots per inch on A4: enough for small print.
        var scale = Math.Min(size / Math.Max(page.Size.Width, page.Size.Height), 6);
        using var picture = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(picture, new() { DestinationWidth = (uint)(page.Size.Width * scale), DestinationHeight = (uint)(page.Size.Height * scale) });
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(picture);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        List<Piece> words = [.. result.Lines.SelectMany(line =>
        {
            // One height for the whole line, because "a" is lower than "h".
            var (top, bottom) = (line.Words.Min(w => w.BoundingRect.Top), line.Words.Max(w => w.BoundingRect.Bottom));
            return line.Words.Select(w => new Piece(w.Text.Normalize(NormalizationForm.FormC), w.BoundingRect.Left, w.BoundingRect.Right, top, bottom));
        })];
        return FromWords(words, bitmap.PixelWidth, bitmap.PixelHeight, recognized: true, rules: Rules(bitmap.PixelWidth, bitmap.PixelHeight));

        List<Rule>? Rules(double width, double height) => drawn?.Rules.Select(r => r.IsFlat ? new Rule(true, r.At * height / drawn.Height, r.From * width / drawn.Width, r.To * width / drawn.Width)
            : new Rule(false, r.At * width / drawn.Width, r.From * height / drawn.Height, r.To * height / drawn.Height)).ToList();
    }

    public override string ToString() => string.Join('\n', Lines.Select(line => string.Join(" | ", line.Select(p => p.Text))));
}
