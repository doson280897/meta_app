using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig.Exceptions;

namespace MetaApp.Tools.Invoices;

/// <summary>Reads Vietnamese electronic invoices from XML, HTML and PDF.</summary>
public static partial class InvoiceReader
{
    /// <summary>Fills in the file's invoice, or its problem.</summary>
    public static void Read(InvoiceFile file, byte[] bytes)
    {
        file.Hash = Convert.ToHexString(SHA256.HashData(bytes));
        try
        {
            file.Invoice = file.Kind switch
            {
                FileKind.Xml => FromXml(bytes),
                FileKind.Html => FromHtml(file, Decode(bytes)),
                _ => FromPdf(file, bytes),
            };
            if (file.Invoice.Number.Length == 0 && file.Invoice.Date is null) file.Problem = "No invoice number or date found";
            else if (file.Invoice.Number.Length == 0) file.Problem = "No invoice number found";
            else if (file.Invoice.Date is null) file.Problem = "No invoice date found";
        }
        catch (UnreadableException e) { file.Problem = e.Message; }
        catch (XmlException) { file.Problem = "Damaged XML file"; }
        // Files come from many programs. One with a surprise must not stop the others.
        catch (Exception e) when (e is not (OutOfMemoryException or IOException)) { file.Problem = "Can't be read"; }
    }

    private sealed class UnreadableException(string message) : Exception(message);

    // ---- XML

    private static Invoice FromXml(byte[] bytes)
    {
        // Without a document type, a file can't make the reader load other files or expand endlessly.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
            return FromXml(XDocument.Load(reader));
        }
        catch (XmlException)
        {
            // Some programs leave control characters in the text, or name the wrong encoding.
            var text = BadCharacters().Replace(Decode(bytes), "");
            using var reader = XmlReader.Create(new StringReader(XmlHeader().Replace(text, "").TrimStart()), settings);
            return FromXml(XDocument.Load(reader));
        }
    }

    private static Invoice FromXml(XDocument document)
    {
        var root = All(document.Root!, "HDon").FirstOrDefault() ?? document.Root!;
        if (All(root, "SHDon").FirstOrDefault() is null && All(root, "TTChung").FirstOrDefault() is null)
            throw new UnreadableException("Not an invoice");
        var general = All(root, "TTChung").FirstOrDefault() ?? root;
        var content = All(root, "NDHDon").FirstOrDefault() ?? root;
        var totals = All(content, "TToan").FirstOrDefault();
        var related = All(general, "TTHDLQuan").FirstOrDefault();
        var signatures = All(root, "DSCKS").FirstOrDefault();

        UseStandardNumbers(content, Text(general, "DVTTe"));
        var fields = new Dictionary<string, string>();
        Collect(root, fields, "DSHHDVu", "HHDVu", "DSCKS", "Signature");
        var items = All(content, "HHDVu").Select(ReadItem).ToList();
        var currency = Text(general, "DVTTe").ToUpperInvariant();
        return new Invoice
        {
            Number = Numbers.InvoiceNumber(Text(general, "SHDon")),
            Date = Numbers.Date(Text(general, "NLap")),
            Symbol = Text(general, "KHMSHDon") + Text(general, "KHHDon"),
            Seller = ReadParty(All(content, "NBan").FirstOrDefault()),
            Buyer = ReadParty(All(content, "NMua").FirstOrDefault()),
            Currency = currency.Length == 0 ? "VND" : currency,
            Rate = Numbers.Parse(Text(general, "TGia")),
            Net = Numbers.Parse(Text(totals, "TgTCThue")),
            Tax = Numbers.Parse(Text(totals, "TgTThue")),
            Total = Numbers.Parse(Text(totals, "TgTTTBSo")),
            Fees = totals is null ? 0 : All(totals, "TPhi").Sum(fee => Numbers.Parse(fee.Value) ?? 0),
            TaxLines = totals is null ? [] : [.. All(totals, "LTSuat").Select(line => new TaxLine(Numbers.RateName(Text(line, "TSuat")),
                Numbers.Parse(Text(line, "ThTien")) ?? 0, Numbers.Parse(Text(line, "TThue")) ?? 0))],
            TaxOfficeCode = All(root, "MCCQT").FirstOrDefault()?.Value.Trim() ?? "",
            IsSigned = signatures is not null && All(signatures, "NBan").Any(s => All(s, "SignatureValue").Any(v => v.Value.Trim().Length > 0)),
            Relation = Text(related, "TCHDon") switch { "1" => 1, "2" => 2, _ => 0 },
            RelatedSymbol = Text(related, "KHMSHDCLQuan") + Text(related, "KHHDCLQuan"),
            RelatedNumber = Numbers.InvoiceNumber(Text(related, "SHDCLQuan")),
            Items = items,
            Fields = fields,
            IsFull = true,
        };
    }

    private static readonly HashSet<string> Amounts = ["SLuong", "DGia", "ThTien", "TThue", "STCKhau", "TTCKTMai", "TgTCThue", "TgTThue", "TgTTTBSo", "TPhi"];

    /// <summary>
    /// 540.000 alone can be 540 or 540,000. An invoice writes all its amounts in one way, so the others decide:
    /// 1.234.567 is only possible with dots between thousands, and dong amounts have no three decimals.
    /// </summary>
    private static void UseStandardNumbers(XElement content, string currency)
    {
        var amounts = content.Descendants().Where(e => !e.HasElements && Amounts.Contains(e.Name.LocalName) && e.Value.Trim().Length > 0).ToList();
        var totals = amounts.Where(e => e.Name.LocalName is "TgTCThue" or "TgTTTBSo" && Numbers.Parse(e.Value) != 0).ToList();
        var dots = amounts.Any(e => Numbers.HasManyDots(e.Value)) || currency.ToUpperInvariant() is "VND" or "" && totals.Count > 0 && totals.All(e => Numbers.HasOneDotGroup(e.Value));
        foreach (var element in amounts)
            if (Numbers.Parse(dots ? element.Value.Replace(".", "").Replace(',', '.') : element.Value) is { } value)
                element.Value = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Item ReadItem(XElement element)
    {
        var fields = new Dictionary<string, string>();
        Collect(element, fields);
        var kind = Text(element, "TChat");
        return new Item(Text(element, "THHDVu"), Numbers.Parse(Text(element, "ThTien")), Text(element, "TSuat"), kind == "3", kind == "4", fields);
    }

    private static Party ReadParty(XElement? element) =>
        new(Text(element, "Ten") is { Length: > 0 } name ? name : Text(element, "HVTNMHang"), Text(element, "MST").Replace(" ", ""), Text(element, "DChi"));

    private static IEnumerable<XElement> All(XElement parent, string name) => parent.DescendantsAndSelf().Where(e => e.Name.LocalName == name);

    /// <summary>The text of a direct child.</summary>
    private static string Text(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";

    /// <summary>Keeps the first value of every field. Extra fields of the invoice program get the name it gave them.</summary>
    private static void Collect(XElement element, Dictionary<string, string> fields, params string[] skip)
    {
        foreach (var child in element.Elements())
        {
            var name = child.Name.LocalName;
            if (skip.Contains(name)) continue;
            if (name == "TTin")
            {
                if (Text(child, "TTruong") is { Length: > 0 } label && Text(child, "DLieu") is { Length: > 0 } data) fields.TryAdd($"TTKhac > {label}", data);
            }
            else if (child.HasElements) Collect(child, fields, skip);
            else if (child.Value.Trim() is { Length: > 0 } value) fields.TryAdd($"{element.Name.LocalName} > {name}", value);
        }
    }

    // ---- HTML and PDF

    private static Invoice FromHtml(InvoiceFile file, string html)
    {
        // Some pages carry the original invoice, which is more reliable than the visible text.
        if (EmbeddedXml().Match(html) is { Success: true } xml)
        {
            try { return FromXml(Encoding.UTF8.GetBytes(xml.Value)); }
            catch (Exception e) when (e is XmlException or UnreadableException) { }
        }
        PageText[] page = [HtmlPage.Read(Hidden().Replace(html, " "))];
        return AddProducts(file, FromPages(file, page), page);
    }

    /// <summary>Text recognition uses several processor cores by itself.</summary>
    private static readonly SemaphoreSlim recognizing = new(2);

    private static Invoice FromPdf(InvoiceFile file, byte[] bytes)
    {
        List<PageText> pages;
        try
        {
            (pages, var attached) = PageText.FromPdf(bytes);
            foreach (var xml in attached)
            {
                try { return FromXml(xml); }
                catch (Exception e) when (e is XmlException or UnreadableException) { }
            }
        }
        catch (PdfDocumentEncryptedException) { throw new UnreadableException("Protected by a password"); }
        catch (Exception e) when (e is not UnreadableException) { throw new UnreadableException("Damaged PDF file"); }

        var hasText = pages.Any(p => p.Lines.Sum(l => l.Sum(t => t.Text.Length)) > 40);
        Invoice? read = null;
        if (hasText)
        {
            read = AddProducts(file, FromPages(file, pages), pages);
            if (read is { Number.Length: > 0, Date: not null } || read.Items.Count > 0) return read;
        }
        // A scan, or a font whose letters have no meaning. Then the page is read as a picture.
        var remark = file.Note;
        var looks = new List<PageText>();
        // Another size often shows what was unreadable the first time.
        foreach (var size in new[] { 2600, 3400, 2000 })
        {
            if (Recognize(bytes, size, 0, pages) is not { } seen) break;
            looks.Add(seen);
            var other = FromPages(file, looks);
            if (Values(other) < 2 && size != 2000) continue;
            if (read is not null && Values(other) <= Values(read)) break;
            file.IsFromPicture = true;
            AddProducts(file, other, Pages(looks[0]));
            file.Note = "Read from a picture, please check" + (file.Note.Length > 0 ? $": {file.Note}" : "");
            return other;
        }
        file.Note = remark;
        return read ?? throw new UnreadableException("Scanned picture without text");

        // More pages are only recognized while the list of products goes on.
        IEnumerable<PageText> Pages(PageText first)
        {
            yield return first;
            for (var i = 1; i < Math.Min(pages.Count, 40); i++) if (Recognize(bytes, 2600, i, pages) is { } next) yield return next;
        }

        static int Values(Invoice i) => (i.Number.Length > 0 ? 1 : 0) + (i.Date is null ? 0 : 1);
    }

    private static Invoice AddProducts(InvoiceFile file, Invoice invoice, IEnumerable<PageText> pages)
    {
        (invoice.Items, var currency, file.ItemNote) = ProductTable.Read(pages, invoice.Currency);
        if (currency.Length > 0) invoice.Currency = currency;
        return invoice;
    }

    private static PageText? Recognize(byte[] bytes, int size, int page, List<PageText> drawn)
    {
        recognizing.Wait();
        try { return Task.Run(() => PageText.RecognizeAsync(bytes, size, page, page < drawn.Count ? drawn[page] : null)).GetAwaiter().GetResult(); }
        catch (Exception) { return null; } // Not every Windows has it. The file is then reported as a scan.
        finally { recognizing.Release(); }
    }

    private static Invoice FromPages(InvoiceFile file, IReadOnlyList<PageText> pages)
    {
        (var invoice, file.Note) = PrintedInvoice.Read([.. pages.Take(3)]);
        var isVietnamese = invoice.Symbol.Length > 0;
        if (pages.Count > 0 && !pages[0].IsRecognized)
        {
            var note = file.Note;
            invoice = ForeignInvoice.Complete(invoice, pages[0], ref note);
            file.Note = note;
        }
        invoice.Currency = ForeignInvoice.CurrencyOf(pages.Take(3), isVietnamese);
        var text = string.Join('\n', pages.SelectMany(p => p.Lines).Select(l => string.Join(' ', l.Select(p => p.Text))));
        (invoice.Order, invoice.OnlyRate) = (ProductColumns.OrderIn(text), ProductColumns.RateIn(text));
        return invoice;
    }

    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]")] private static partial Regex BadCharacters();
    [GeneratedRegex(@"^\s*<\?xml[^>]*\?>")] private static partial Regex XmlHeader();
    [GeneratedRegex(@"<HDon\b.*</HDon>", RegexOptions.Singleline)] private static partial Regex EmbeddedXml();
    // Turned text is a watermark.
    [GeneratedRegex(@"<(script|style|head)\b.*?</\1>|<!--.*?-->|<(\w+)[^>]*(?:rotate\(|display:\s*none)[^>]*>[^<]*</\2>", Any | RegexOptions.Singleline)] private static partial Regex Hidden();
}
