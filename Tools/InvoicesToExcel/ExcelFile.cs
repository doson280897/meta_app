using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Tooliko.InvoiceFiles;

namespace Tooliko.Tools.InvoicesToExcel;

public enum CellStyle { Normal, Header, Bold, Title, Error, Warning }

/// <param name="Link">A cell in the same file to jump to, such as 'Chi tiết'!A5.</param>
/// <param name="Formula">Excel calculates it again. The value is shown until then.</param>
public readonly record struct Cell(object? Value, CellStyle Style = CellStyle.Normal, string? Link = null, string? Formula = null);

/// <summary>One sheet. The first row is the header when <see cref="HasHeader"/> is set.</summary>
public sealed class Sheet(string name, bool hasHeader = true)
{
    public string Name { get; } = name;
    public bool HasHeader { get; } = hasHeader;
    public List<Cell[]> Rows { get; } = [];
    /// <summary>Rows after this one aren't part of the filter.</summary>
    public int? LastFilterRow { get; set; }

    public void Add(params object?[] values) => Rows.Add([.. values.Select(v => v is Cell cell ? cell : new Cell(v))]);
    public void AddHeader(params string[] titles) => Rows.Add([.. titles.Select(t => new Cell(t, CellStyle.Header))]);
}

/// <summary>Writes a small part of the Excel format: real numbers and dates, filters, links and simple formulas.</summary>
public static partial class ExcelFile
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelations = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const int MostText = 32767;

    /// <summary>Replaces an older file only when the new one is complete.</summary>
    public static void Save(string path, IReadOnlyList<Sheet> sheets)
    {
        var temp = path + ".tmp";
        try
        {
            using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create)) Write(zip, sheets);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    /// <summary>A name Excel accepts, that no other sheet has.</summary>
    public static string SheetName(string name, HashSet<string> used)
    {
        name = BadInName().Replace(name, "-").Trim('\'', ' ');
        if (name.Length == 0) name = "Sheet";
        var result = name.Length > 31 ? name[..31] : name;
        for (var i = 2; !used.Add(result.ToUpperInvariant()); i++)
        {
            var end = $" ({i})";
            result = (name.Length + end.Length > 31 ? name[..(31 - end.Length)] : name) + end;
        }
        return result;
    }

    public static string Column(int index)
    {
        var text = "";
        for (index++; index > 0; index = (index - 1) / 26) text = (char)('A' + (index - 1) % 26) + text;
        return text;
    }

    private static void Write(ZipArchive zip, IReadOnlyList<Sheet> sheets)
    {
        var types = new StringBuilder("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""");
        var book = new StringBuilder($"""<workbook xmlns="{Main}" xmlns:r="{Relations}"><sheets>""");
        var links = new StringBuilder($"""<Relationships xmlns="{PackageRelations}">""");
        for (var i = 1; i <= sheets.Count; i++)
        {
            types.Append($"""<Override PartName="/xl/worksheets/sheet{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""");
            book.Append($"""<sheet name="{System.Security.SecurityElement.Escape(sheets[i - 1].Name)}" sheetId="{i}" r:id="rId{i}"/>""");
            links.Append($"""<Relationship Id="rId{i}" Type="{Relations}/worksheet" Target="worksheets/sheet{i}.xml"/>""");
        }
        Part("[Content_Types].xml", types + "</Types>");
        Part("_rels/.rels", $"""<Relationships xmlns="{PackageRelations}"><Relationship Id="rId1" Type="{Relations}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        Part("xl/workbook.xml", book + """</sheets><calcPr fullCalcOnLoad="1"/></workbook>""");
        Part("xl/_rels/workbook.xml.rels", links + $"""<Relationship Id="rId{sheets.Count + 1}" Type="{Relations}/styles" Target="styles.xml"/></Relationships>""");
        Part("xl/styles.xml", Styles());
        for (var i = 1; i <= sheets.Count; i++)
        {
            using var stream = zip.CreateEntry($"xl/worksheets/sheet{i}.xml", CompressionLevel.Fastest).Open();
            using var xml = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
            WriteSheet(xml, sheets[i - 1]);
        }

        void Part(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" + text);
        }
    }

    // Each cell style comes in four forms: text, whole number, decimal number and date.
    private static string Styles()
    {
        const string line = """<left style="thin"><color rgb="FFD5DBDB"/></left><right style="thin"><color rgb="FFD5DBDB"/></right><top style="thin"><color rgb="FFD5DBDB"/></top><bottom style="thin"><color rgb="FFD5DBDB"/></bottom><diagonal/>""";
        var formats = new StringBuilder();
        // Font, fill and border of the styles, in the order of the enum. The last is for links.
        (int Font, int Fill, int Border)[] looks = [(0, 0, 1), (1, 2, 1), (2, 0, 1), (3, 0, 0), (0, 3, 1), (0, 4, 1), (4, 0, 1)];
        foreach (var (font, fill, border) in looks)
            foreach (var number in new[] { 0, 3, 164, 165 })
                formats.Append($"""<xf numFmtId="{number}" fontId="{font}" fillId="{fill}" borderId="{border}" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1"><alignment vertical="{(font == 1 ? "center" : "top")}"{(font == 1 ? " wrapText=\"1\"" : "")}/></xf>""");
        return $"""<styleSheet xmlns="{Main}"><numFmts count="2"><numFmt numFmtId="164" formatCode="#,##0.00##"/><numFmt numFmtId="165" formatCode="dd/mm/yyyy"/></numFmts><fonts count="5"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="14"/><color rgb="FF0B7A5F"/><name val="Calibri"/></font><font><u/><sz val="11"/><color rgb="FF0B7A5F"/><name val="Calibri"/></font></fonts><fills count="5"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF0B7A5F"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFFBE0DC"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFFFF3D1"/></patternFill></fill></fills><borders count="2"><border><left/><right/><top/><bottom/><diagonal/></border><border>{line}</border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="{looks.Length * 4}">{formats}</cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""";
    }

    private static void WriteSheet(XmlWriter xml, Sheet sheet)
    {
        xml.WriteStartElement("worksheet", Main);
        if (sheet.HasHeader)
            xml.WriteRaw("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
        var width = sheet.Rows.Count == 0 ? 0 : sheet.Rows.Max(r => r.Length);
        if (width > 0)
        {
            xml.WriteStartElement("cols", Main);
            for (var column = 0; column < width; column++)
            {
                // The first rows are enough to judge the width.
                var longest = sheet.Rows.Take(500).Where(r => r.Length > column && r[column].Style != CellStyle.Title).Max(r => (int?)Shown(r[column].Value).Length) ?? 8;
                xml.WriteRaw($"""<col min="{column + 1}" max="{column + 1}" width="{Math.Clamp(longest + 3, 9, 48)}" customWidth="1"/>""");
            }
            xml.WriteEndElement();
        }
        xml.WriteStartElement("sheetData", Main);
        var links = new List<(string Cell, string Target)>();
        string[] columns = [.. Enumerable.Range(0, width).Select(Column)];
        for (var y = 0; y < sheet.Rows.Count; y++)
        {
            var row = (y + 1).ToString(CultureInfo.InvariantCulture);
            xml.WriteStartElement("row", Main);
            xml.WriteAttributeString("r", row);
            for (var x = 0; x < sheet.Rows[y].Length; x++)
            {
                var name = columns[x] + row;
                WriteCell(xml, name, sheet.Rows[y][x]);
                if (sheet.Rows[y][x].Link is { } target) links.Add((name, target));
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        if (sheet.HasHeader && sheet.Rows.Count > 1) xml.WriteRaw($"""<autoFilter ref="A1:{Column(width - 1)}{sheet.LastFilterRow ?? sheet.Rows.Count}"/>""");
        if (links.Count > 0)
        {
            xml.WriteStartElement("hyperlinks", Main);
            foreach (var (cell, target) in links)
            {
                xml.WriteStartElement("hyperlink", Main);
                xml.WriteAttributeString("ref", cell);
                xml.WriteAttributeString("location", target);
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }

    private static string Shown(object? value) => value switch
    {
        null => "",
        DateTime => "00/00/0000",
        IFormattable number => number.ToString("#,##0.##", CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    private static void WriteCell(XmlWriter xml, string name, Cell cell)
    {
        var number = cell.Value switch { decimal d => d, int i => i, long l => l, _ => (decimal?)null };
        var form = number is { } n ? n == Math.Truncate(n) ? 1 : 2 : cell.Value is DateTime ? 3 : 0;
        xml.WriteStartElement("c", Main);
        xml.WriteAttributeString("r", name);
        xml.WriteAttributeString("s", ((cell.Link is null ? (int)cell.Style : 6) * 4 + form).ToString(CultureInfo.InvariantCulture));
        if (cell.Formula is not null) xml.WriteElementString("f", Main, cell.Formula);
        if (number is not null) xml.WriteElementString("v", Main, number.Value.ToString(CultureInfo.InvariantCulture));
        else if (cell.Value is DateTime date) xml.WriteElementString("v", Main, date.ToOADate().ToString(CultureInfo.InvariantCulture));
        else if (cell.Value?.ToString() is { Length: > 0 } text)
        {
            text = NotAllowed().Replace(text, "");
            xml.WriteAttributeString("t", "inlineStr");
            xml.WriteStartElement("is", Main);
            xml.WriteStartElement("t", Main);
            xml.WriteAttributeString("xml", "space", null, "preserve");
            xml.WriteString(text.Length > MostText ? text[..MostText] : text);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }

    [GeneratedRegex(@"[:\\/?*\[\]]")] private static partial Regex BadInName();
    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]")] private static partial Regex NotAllowed();
}
