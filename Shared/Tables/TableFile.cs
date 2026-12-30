using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Tooliko.Tables;

/// <summary>A row of a table. The number is the one that Excel shows beside it. A cell is a text, a decimal, a DateTime or null.</summary>
public sealed record TableRow(int Number, object?[] Cells)
{
    public object? this[int column] => column >= 0 && column < Cells.Length ? Cells[column] : null;
}

/// <summary>A sheet of an Excel file, or all of a CSV file, which has no name.</summary>
public sealed record TableSheet(string Name, List<TableRow> Rows);

/// <summary>Reads the tables of an Excel or CSV file, also while it is open in Excel. Formulas give the result that was saved with them.</summary>
public static partial class TableFile
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const int MostColumns = 16384;

    /// <exception cref="InvalidDataException">The file isn't a table that can be read.</exception>
    public static List<TableSheet> Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> start = stackalloc byte[4];
        var length = file.ReadAtLeast(start, 4, throwOnEndOfStream: false);
        file.Position = 0;
        if (length == 4 && start.SequenceEqual<byte>([0xD0, 0xCF, 0x11, 0xE0])) throw new InvalidDataException("This is an old Excel file (.xls) or it has a password. Save it in Excel as .xlsx without a password.");
        if (length == 4 && start.SequenceEqual<byte>([(byte)'P', (byte)'K', 3, 4]))
        {
            try { return ReadExcel(file); }
            catch (Exception error) when (error is XmlException or FormatException or OverflowException or KeyNotFoundException or ArgumentException) { throw new InvalidDataException("This Excel file is damaged.", error); }
        }
        if (Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".txt") return [new("", ReadText(file))];
        throw new InvalidDataException("This isn't an Excel file (.xlsx) or CSV file.");
    }

    // ---- Excel

    private static List<TableSheet> ReadExcel(Stream file)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var targets = new Dictionary<string, string>();
        Walk(zip, "xl/_rels/workbook.xml.rels", x => { if (x.LocalName == "Relationship") targets[x.GetAttribute("Id")!] = x.GetAttribute("Target")!; });
        var (sheets, starts1904) = (new List<(string Name, string Part)>(), false);
        if (!Walk(zip, "xl/workbook.xml", x =>
        {
            if (x.LocalName == "workbookPr") starts1904 = x.GetAttribute("date1904") is "1" or "true";
            if (x.LocalName == "sheet" && x.GetAttribute("id", Relations) is { } id && targets.TryGetValue(id, out var target)) sheets.Add((x.GetAttribute("name") ?? "", target.StartsWith('/') ? target[1..] : "xl/" + target));
        })) throw new InvalidDataException("This isn't an Excel file (.xlsx) or CSV file.");
        var texts = ReadTexts(zip);
        var dates = ReadDateStyles(zip);
        return [.. sheets.Select(s => new TableSheet(s.Name, ReadSheet(zip, s.Part, texts, dates, starts1904)))];
    }

    private static XmlReader? Open(ZipArchive zip, string name) =>
        zip.GetEntry(name) is { } entry ? XmlReader.Create(entry.Open(), new() { CloseInput = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }) : null;

    private static bool Walk(ZipArchive zip, string name, Action<XmlReader> element)
    {
        using var xml = Open(zip, name);
        if (xml is null) return false;
        while (xml.Read()) if (xml.NodeType == XmlNodeType.Element) element(xml);
        return true;
    }

    private static List<string> ReadTexts(ZipArchive zip)
    {
        var texts = new List<string>();
        using var xml = Open(zip, "xl/sharedStrings.xml");
        while (xml?.Read() == true) if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "si") texts.Add(RichText(xml));
        return texts;
    }

    /// <summary>All parts of a text, without the reading aids that Japanese files have.</summary>
    private static string RichText(XmlReader xml)
    {
        if (xml.IsEmptyElement) return "";
        var (text, depth) = (new StringBuilder(), xml.Depth);
        xml.Read();
        while (xml.Depth > depth)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "rPh") xml.Skip();
            else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "t") text.Append(xml.ReadElementContentAsString());
            else xml.Read();
        }
        return text.ToString();
    }

    /// <summary>Excel keeps a date as a number of days. Only the format of the cell tells that it is one.</summary>
    private static List<bool> ReadDateStyles(ZipArchive zip)
    {
        var (own, styles, inCells) = (new Dictionary<int, string>(), new List<bool>(), false);
        Walk(zip, "xl/styles.xml", x =>
        {
            if (x.LocalName == "numFmt") own[int.Parse(x.GetAttribute("numFmtId")!, CultureInfo.InvariantCulture)] = x.GetAttribute("formatCode") ?? "";
            else if (x.LocalName is "cellXfs" or "cellStyleXfs" or "cellStyles") inCells = x.LocalName == "cellXfs";
            else if (x.LocalName == "xf" && inCells)
            {
                var format = int.TryParse(x.GetAttribute("numFmtId"), CultureInfo.InvariantCulture, out var id) ? id : 0;
                styles.Add(own.TryGetValue(format, out var code) ? DatePart().IsMatch(NotFormat().Replace(code, "")) : format is >= 14 and <= 17 or 22 or >= 27 and <= 31 or 36 or >= 50 and <= 58);
            }
        });
        return styles;
    }

    [GeneratedRegex("[dy]", RegexOptions.IgnoreCase)] private static partial Regex DatePart();
    [GeneratedRegex("\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.")] private static partial Regex NotFormat();

    private static List<TableRow> ReadSheet(ZipArchive zip, string name, List<string> texts, List<bool> dates, bool starts1904)
    {
        var rows = new List<TableRow>();
        using var xml = Open(zip, name);
        if (xml is null) return rows;
        var (number, next, cells) = (0, 0, new List<object?>());
        void Finish()
        {
            if (cells.Any(c => c is not null)) rows.Add(new(number, [.. cells]));
            cells.Clear();
            next = 0;
        }
        while (!xml.EOF)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "row")
            {
                Finish();
                number = int.TryParse(xml.GetAttribute("r"), CultureInfo.InvariantCulture, out var given) ? given : number + 1;
                xml.Read();
            }
            else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "c")
            {
                var column = xml.GetAttribute("r") is { } place ? ColumnOf(place) : next;
                next = column + 1;
                var (type, style) = (xml.GetAttribute("t"), int.TryParse(xml.GetAttribute("s"), CultureInfo.InvariantCulture, out var s) ? s : 0);
                var value = ReadCell(xml, type, style < dates.Count && dates[style], texts, starts1904);
                if (value is null || column is < 0 or >= MostColumns) continue;
                while (cells.Count <= column) cells.Add(null);
                cells[column] = value;
            }
            else xml.Read();
        }
        Finish();
        return rows;
    }

    /// <summary>Leaves the reader behind the cell.</summary>
    private static object? ReadCell(XmlReader xml, string? type, bool isDate, List<string> texts, bool starts1904)
    {
        if (xml.IsEmptyElement) { xml.Read(); return null; }
        var (depth, value, text) = (xml.Depth, (string?)null, (string?)null);
        xml.Read();
        while (xml.Depth > depth)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "v") value = xml.ReadElementContentAsString();
            else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "is") text = RichText(xml);
            else if (xml.NodeType == XmlNodeType.Element) xml.Skip(); // The formula.
            else xml.Read();
        }
        xml.Read();
        if (type == "inlineStr") return Filled(text);
        if (value is null) return null;
        switch (type)
        {
            case "s": return int.TryParse(value, CultureInfo.InvariantCulture, out var at) && at >= 0 && at < texts.Count ? Filled(texts[at]) : null;
            case "str": return Filled(value);
            case "e": return null; // Such as #N/A.
            case "b": return value;
            case "d": return DateTime.TryParse(value, CultureInfo.InvariantCulture, out var day) ? day : Filled(value);
        }
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return Filled(value);
        if (isDate && number is >= 1 and < 2958466) return DateTime.FromOADate(number + (starts1904 ? 1462 : 0));
        // Excel shows 15 digits, so 0.1 + 0.2 is 0.3 there.
        return Math.Abs(number) < 1e20 ? decimal.Parse(number.ToString("G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture) : Filled(value);
    }

    private static string? Filled(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>0 for "A7", 27 for "AB7".</summary>
    private static int ColumnOf(string place)
    {
        var column = 0;
        foreach (var letter in place)
        {
            if (letter is < 'A' or > 'Z' || column > MostColumns) break;
            column = column * 26 + letter - 'A' + 1;
        }
        return column - 1;
    }

    // ---- CSV

    private static List<TableRow> ReadText(Stream file)
    {
        using var copy = new MemoryStream();
        file.CopyTo(copy);
        copy.Position = 0;
        string text;
        try { using var reader = new StreamReader(copy, new UTF8Encoding(false, throwOnInvalidBytes: true), true, 4096, leaveOpen: true); text = reader.ReadToEnd(); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(copy.ToArray()); }
        var firstLine = text.AsSpan(0, text.IndexOf('\n') is >= 0 and var end ? end : text.Length);
        var (separator, most) = (',', 0);
        foreach (var candidate in ",;\t") if (firstLine.Count(candidate) is var count && count > most) (separator, most) = (candidate, count);

        var (rows, cells, cell, quoted, number) = (new List<TableRow>(), new List<object?>(), new StringBuilder(), false, 1);
        void FinishCell() { cells.Add(Filled(cell.ToString())); cell.Clear(); }
        void FinishRow() { FinishCell(); if (cells.Any(c => c is not null)) rows.Add(new(number, [.. cells])); cells.Clear(); number++; }
        for (var i = 0; i < text.Length; i++)
        {
            var letter = text[i];
            if (quoted)
            {
                if (letter != '"') cell.Append(letter);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (letter == '"' && cell.Length == 0) quoted = true;
            else if (letter == separator) FinishCell();
            else if (letter == '\n') FinishRow();
            else if (letter != '\r') cell.Append(letter);
        }
        if (cell.Length > 0 || cells.Count > 0) FinishRow();
        return rows;
    }
}
