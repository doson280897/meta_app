using System.Globalization;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.Util;
using UglyToad.PdfPig.Exceptions;

namespace MetaApp.Tools.Invoices;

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
    public string Plain { get; } = Fold(text);

    public static string Fold(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            var c = source[i];
            if (c > 127)
            {
                c = c is 'đ' or 'Đ' or 'ð' or 'Ð' ? 'd' : char.IsWhiteSpace(c) ? ' ' : c;
                if (c > 127 && c.ToString().Normalize(NormalizationForm.FormD) is [var plain, ..]) c = plain;
            }
            span[i] = char.ToLowerInvariant(c);
        }
    });
}

/// <summary>The text of one page: lines from top to bottom, each split where there is a wide gap.</summary>
public sealed class PageText(IReadOnlyList<IReadOnlyList<Piece>> lines, double width, double height)
{
    public IReadOnlyList<IReadOnlyList<Piece>> Lines { get; } = lines;
    public double Width { get; } = width;
    public double Height { get; } = height;
    /// <summary>Recognized from a picture, so characters can be wrong.</summary>
    public bool IsRecognized { get; init; }

    /// <summary>Joins words into lines and pieces.</summary>
    public static PageText FromWords(IEnumerable<Piece> words, double width, double height, bool recognized = false)
    {
        var lines = new List<List<Piece>>();
        foreach (var word in words.Where(w => w.Text.Trim().Length > 0).OrderBy(w => w.Middle))
        {
            // Bold labels and values next to them often sit a little higher or lower.
            var line = lines.LastOrDefault();
            if (line is not null && Math.Abs(line.Average(w => w.Middle) - word.Middle) < 0.5 * Math.Min(word.Height, line.Average(w => w.Height))) line.Add(word);
            else lines.Add([word]);
        }
        return new([.. lines.Select(Join)], width, height) { IsRecognized = recognized };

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

    /// <summary>Reads the first pages. An invoice program can also put the original XML into the PDF.</summary>
    public static (List<PageText> Pages, List<byte[]> Attached) FromPdf(byte[] bytes, int most = 3)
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
            // Turned and very large watermarks go first, or their letters count as doubles of real ones. Then doubles: some programs draw bold text twice.
            var letters = DuplicateOverlappingTextProcessor.Get(page.Letters.Where(l => l.TextOrientation == TextOrientation.Horizontal && l.BoundingBox.Height < page.Height / 8)).ToList();
            var words = DefaultWordExtractor.Instance.GetWords(letters).Select(w =>
            {
                // The size of the font instead of the drawn shape: a colon is as high as its line.
                var size = Math.Max(w.Letters.Max(l => l.PointSize), 4);
                var bottom = w.Letters[0].StartBaseLine.Y;
                return new Piece(w.Text.Normalize(NormalizationForm.FormC), w.BoundingBox.Left, w.BoundingBox.Right, page.Height - bottom - size * 0.75, page.Height - bottom + size * 0.2);
            });
            pages.Add(FromWords(words, page.Width, page.Height));
        }
        return (pages, attached);
    }

    /// <summary>Recognizes the text of a scanned page with what is part of Windows. Null if Windows has no language for it.</summary>
    public static async Task<PageText?> RecognizeAsync(byte[] bytes, int size = 2600)
    {
        var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("vi")) ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
            ?? Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null) return null;
        using var source = new MemoryStream(bytes);
        var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(source.AsRandomAccessStream());
        if (pdf.PageCount == 0) return null;
        using var page = pdf.GetPage(0);
        // 2600 is about 220 dots per inch on A4: enough for small print.
        var scale = Math.Min(size / Math.Max(page.Size.Width, page.Size.Height), 6);
        using var picture = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(picture, new() { DestinationWidth = (uint)(page.Size.Width * scale), DestinationHeight = (uint)(page.Size.Height * scale) });
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(picture);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        var words = result.Lines.SelectMany(line =>
        {
            // One height for the whole line, because "a" is lower than "h".
            var (top, bottom) = (line.Words.Min(w => w.BoundingRect.Top), line.Words.Max(w => w.BoundingRect.Bottom));
            return line.Words.Select(w => new Piece(w.Text.Normalize(NormalizationForm.FormC), w.BoundingRect.Left, w.BoundingRect.Right, top, bottom));
        });
        return FromWords(words, bitmap.PixelWidth, bitmap.PixelHeight, recognized: true);
    }

    public override string ToString() => string.Join('\n', Lines.Select(line => string.Join(" | ", line.Select(p => p.Text))));
}
