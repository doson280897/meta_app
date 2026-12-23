using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MetaApp.Core;
using MetaApp.Tools.Albums;
using MetaApp.Tools.Invoices;
using static Samples;

// Run with test.bat. All files are made in a new folder in the temporary folder, and the app data is beside this exe.
Console.OutputEncoding = System.Text.Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new("vi-VN"); // Has a comma in numbers.
int passed = 0, failed = 0;
var box = Directory.CreateTempSubdirectory("MetaAppTests").FullName;
var memoryFile = Path.Combine(AppInfo.DataFolder, "invoices.json");
File.Delete(memoryFile);

void Check(string what, bool right, object? got = null)
{
    if (right) passed++;
    else failed++;
    if (!right) Console.WriteLine($"FAILED  {what}{(got is null ? "" : $"  (got: {got})")}");
}
void Same<T>(string what, T got, T wanted) => Check($"{what} is {wanted}", Equals(got, wanted), got);

string Folder(string name, params (string Name, string Text)[] files)
{
    var folder = Directory.CreateDirectory(Path.Combine(box, name)).FullName;
    foreach (var (file, text) in files) File.WriteAllText(Path.Combine(folder, file), text);
    return folder;
}
async Task<List<RenameRow>> Open(string folder)
{
    InvoiceSession.Clear();
    await InvoiceSession.AddAsync([folder]);
    var rows = InvoiceSession.Files.Select(f => new RenameRow(f) { Earlier = InvoiceMemory.WasRenamed(f)?.Time }).ToList();
    InvoiceRenamer.Name(rows, "{date}_{number}");
    return rows;
}
InvoiceReport Report(bool leaveOut = false) => InvoiceReport.Create(InvoiceSession.Files, Own, InvoiceMemory.InExcel, leaveOut);
string[] Names(string folder) => [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order()];

try
{
    // ---- Numbers and dates
    foreach (var (text, wanted) in new (string, decimal?)[] { ("1234.5", 1234.5m), ("1.234.567", 1234567), ("1,234,567.50", 1234567.5m), ("1.234,5", 1234.5m), ("-50000", -50000), ("", null), ("abc", null) })
        Same($"Amount {text}", Numbers.Parse(text), wanted);
    Same("Day first", Numbers.Date("08/09/2025"), new DateTime(2025, 9, 8));
    Same("Rate 8.0%", Numbers.RateName("8.0%"), "8%");
    Check("Tax codes are checked", Numbers.IsTaxCode(Own) && !Numbers.IsTaxCode(Own[..9] + (char)('0' + (Own[9] - '0' + 1) % 10)));

    // ---- Renaming
    var first = Folder("first", ("a.xml", Invoice(1, "2025-08-01")), ("a copy.xml", Invoice(1, "2025-08-01")), ("b.xml", Invoice(2, "2025-08-02")), ("c.xml", "<config />"));
    var rows = await Open(first);
    Same("Name from date and number", rows.First(r => r.Name == "b.xml").NewName, "250802_2.xml");
    Same("Files switched on", rows.Count(r => r.Include), 2);
    Check("Nothing was renamed before", rows.All(r => r.Earlier is null));
    var before = Names(first);
    var target = InvoiceRenamer.NewFolder(first);
    var copied = InvoiceRenamer.Copy(rows, target, new Progress<int>(), default);
    Same("Copies", copied.Done, 2);
    Check("Files that can't be read are kept apart", Names(Path.Combine(target, "Not recognized")).SequenceEqual(["c.xml"]));
    Check("The originals stay", Names(first).SequenceEqual(before));
    await InvoiceMemory.RenamedAsync(rows.Where(r => r.SavedAs is not null).Select(r => (r.File, r.SavedAs!)));
    rows = await Open(first);
    Same("Known files after copying", rows.Count(r => r.Earlier is not null && r.File.CopyOf is null), 2);
    Check("The remark says so", rows.First(r => r.Name == "b.xml").State.StartsWith("Already renamed on "), rows.First(r => r.Name == "b.xml").State);
    rows = await Open(target);
    Check("The renamed files themselves aren't reported", rows.All(r => r.Earlier is null));

    var second = Folder("second", ("x.xml", Invoice(11, "2025-08-11")), ("y.xml", Invoice(12, "2025-08-12")));
    rows = await Open(second);
    var moved = InvoiceRenamer.Rename(rows, new Progress<int>(), default).Moved;
    await InvoiceMemory.RenamedAsync(rows.Where(r => r.SavedAs is not null).Select(r => (r.File, r.SavedAs!)));
    Check("Renamed in place", Names(second).SequenceEqual(["250811_11.xml", "250812_12.xml"]), string.Join(", ", Names(second)));
    Same("Files that couldn't be undone", InvoiceRenamer.Undo(moved).Count, 0);
    Check("Undo gives the old names back", Names(second).SequenceEqual(["x.xml", "y.xml"]));
    await InvoiceMemory.NotRenamedAsync(rows.Select(r => r.File));
    rows = await Open(second);
    Check("Undo also forgets them", rows.All(r => r.Earlier is null));

    // ---- Report and memory
    var month = Folder("month", ("1.xml", Invoice(21, "2025-09-01")), ("2.xml", Invoice(22, "2025-09-02")), ("3.xml", Invoice(23, "2025-09-03", total: "999000")));
    await Open(month);
    var report = Report();
    Same("Invoices", report.Rows.Count, 3);
    Same("Own company", report.Own?.TaxCode, Own);
    Check("A wrong total is found", report.Issues.Any(i => i.Level == Level.Error && i.File?.Name == "3.xml"));
    Same("Invoices from before", report.Earlier, 0);
    var excel = Path.Combine(box, "T9.xlsx");
    ExcelFile.Save(excel, InvoiceSheets.Create(report, InvoiceReport.DefaultColumns, true));
    using (var zip = ZipFile.OpenRead(excel)) Check("The Excel file has sheets", zip.Entries.Count(e => e.FullName.StartsWith("xl/worksheets/")) >= 3);
    await InvoiceMemory.SavedToExcelAsync(report.Rows.Select(r => r.Invoice), excel);

    Folder("month", ("4.xml", Invoice(24, "2025-10-01")), ("5.xml", Invoice(25, "2025-10-02", replaces: 22)));
    await Open(month);
    report = Report();
    Same("All invoices stay by default", report.Rows.Count, 5);
    Same("Invoices from before", report.Earlier, 3);
    Same("Notes about them", report.Issues.Count(i => i.Text.StartsWith("Already saved in T9.xlsx on ")), 3);
    report = Report(leaveOut: true);
    Check("Left out on request", report.Rows.Select(r => r.Invoice.Number).SequenceEqual(["24", "25"]), string.Join(", ", report.Rows.Select(r => r.Invoice.Number)));
    Check("A replaced invoice that was booked before is reported", report.Issues.Any(i => i.Level == Level.Warning && i.Text.Contains("invoice 22, which is already in T9.xlsx")));

    // ---- Memory: backup and damaged files
    var backup = new Dictionary<string, byte[]>();
    InvoiceMemory.AddTo(backup);
    var count = InvoiceMemory.Count;
    Same("Remembered", count, 5);
    await InvoiceMemory.ForgetAsync();
    Same("After forgetting", InvoiceMemory.Count, 0);
    await InvoiceMemory.MergeAsync(backup);
    Same("After restoring a backup", InvoiceMemory.Count, count);
    await InvoiceMemory.MergeAsync(new Dictionary<string, byte[]> { ["invoices.json"] = [1, 2, 3] });
    Same("After a damaged backup", InvoiceMemory.Count, count);

    // ---- Error log
    var log = new FileInfo(ErrorLog.FilePath) is { Exists: true } old ? old.Length : 0;
    ErrorLog.Write(new InvalidOperationException("test"), "in a test");
    Check("Errors are written", new FileInfo(ErrorLog.FilePath).Length > log);

    // ---- Albums
    Same("Forbidden letters", AlbumLibrary.SafeName("a/b: c?."), "a b c");
    Same("Reserved name", AlbumLibrary.SafeName("con"), "_con");
    var page = GalleryReader.Read("<html><body><h1>List</h1>" + string.Concat(Enumerable.Range(1, 6).Select(i => $"<div><a href='/album/{i}.html'><img src='/t/{i}.jpg' alt='Album {i}'></a></div>")) + "</body></html>", new("http://example.com/"), false);
    Same("Albums in a list", page.Albums.Count, 6);

    // ---- Languages: every text on screen has a Vietnamese one with the same values
    var root = Path.GetFullPath(Path.Combine(Here(), ".."));
    var sources = Directory.GetFiles(root, "*.*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".cs" or ".xaml" && !Regex.IsMatch(f, @"\\(bin|obj|dist|tests)\\") && !f.EndsWith("Texts.Vietnamese.cs")).ToList();
    var known = Regex.Matches(File.ReadAllText(Path.Combine(root, "Core", "Texts.Vietnamese.cs")), @"^\s*\[""((?:[^""\\]|\\.)*)""\]\s*=\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Multiline)
        .ToDictionary(m => Regex.Unescape(m.Groups[1].Value), m => Regex.Unescape(m.Groups[2].Value));
    var texts = sources.SelectMany(f =>
    {
        var text = File.ReadAllText(f);
        return f.EndsWith(".xaml") ? Regex.Matches(text, @"\{c:Tr '((?:[^'\\]|\\.)*)'\}").Select(m => Regex.Unescape(m.Groups[1].Value).Replace("&amp;", "&"))
            : Regex.Matches(text, @"(?<![\w])T\(""((?:[^""\\]|\\.)*)""\)").Select(m => Regex.Unescape(m.Groups[1].Value));
    }).Distinct().ToList();
    var missing = texts.Where(t => !known.ContainsKey(t)).ToList();
    Check($"All {texts.Count} fixed texts are translated", texts.Count > 200 && missing.Count == 0, string.Join(" | ", missing));
    static string Values(string text) => string.Join(",", Regex.Matches(text, @"\{(\d)").Select(m => m.Groups[1].Value).Distinct().Order());
    // A plural ending has no Vietnamese form, so a value may be missing there, but never be new.
    var wrong = known.Where(k => Values(k.Value).Split(',', StringSplitOptions.RemoveEmptyEntries).Except(Values(k.Key).Split(',')).Any()).Select(k => k.Key).ToList();
    Check("Translations use only values they get", wrong.Count == 0, string.Join(" | ", wrong));

    // ---- Recycle Bin, only on request because it leaves a small folder there
    if (args.Contains("bin"))
    {
        var album = Folder("album to delete", [.. Enumerable.Range(1, 1500).Select(i => ($"{i}.jpg", new string('x', 20000)))]);
        var parts = new List<double>();
        var time = Stopwatch.StartNew();
        Check("The folder is moved", await RecycleBin.MoveAsync(album, parts.Add) && !Directory.Exists(album));
        Check("Progress never goes back", parts.SequenceEqual(parts.Order()), string.Join(" ", parts.Select(p => p.ToString("0.00"))));
        Console.WriteLine($"1,500 files in {time.ElapsedMilliseconds} ms");
        Check("A folder that isn't there is no crash", await RecycleBin.MoveAsync(album, _ => { }));
        var open = Folder("in use", ("a.jpg", "x"));
        using (File.Open(Path.Combine(open, "a.jpg"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check("A folder in use is reported", !await RecycleBin.MoveAsync(open, _ => { }));
    }
}
finally { Directory.Delete(box, recursive: true); }

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

/// <summary>Invented invoices. Real ones must never be added to this folder.</summary>
static class Samples
{
    public static readonly string Own = TaxCode(10123456), Seller = TaxCode(10700000);

    private static string TaxCode(int start)
    {
        for (; ; start++)
        {
            var nine = start.ToString("D9");
            var digit = 10 - nine.Zip([31, 29, 23, 19, 17, 13, 7, 5, 3], (c, weight) => (c - '0') * weight).Sum() % 11;
            if (digit < 10) return nine + digit;
        }
    }

    public static string Invoice(int number, string date, string total = "540000", int replaces = 0) => $"""
        <?xml version="1.0" encoding="UTF-8"?><HDon><DLHDon Id="d"><TTChung><PBan>2.0.1</PBan><THDon>Hóa đơn GTGT</THDon><KHMSHDon>1</KHMSHDon><KHHDon>C25TAA</KHHDon><SHDon>{number}</SHDon><NLap>{date}</NLap><DVTTe>VND</DVTTe><TGia>1</TGia>
        {(replaces == 0 ? "" : $"<TTHDLQuan><TCHDon>1</TCHDon><LHDCLQuan>1</LHDCLQuan><KHMSHDCLQuan>1</KHMSHDCLQuan><KHHDCLQuan>C25TAA</KHHDCLQuan><SHDCLQuan>{replaces}</SHDCLQuan></TTHDLQuan>")}</TTChung>
        <NDHDon><NBan><Ten>CÔNG TY TNHH VÍ DỤ</Ten><MST>{Seller}</MST><DChi>1 Lê Lợi</DChi></NBan><NMua><Ten>CÔNG TY CỔ PHẦN MẪU</Ten><MST>{Own}</MST><DChi>2 Huế</DChi></NMua>
        <DSHHDVu><HHDVu><TChat>1</TChat><STT>1</STT><THHDVu>Giấy A4</THHDVu><DVTinh>Ram</DVTinh><SLuong>10</SLuong><DGia>50000</DGia><ThTien>500000</ThTien><TSuat>8%</TSuat></HHDVu></DSHHDVu>
        <TToan><THTTLTSuat><LTSuat><TSuat>8%</TSuat><ThTien>500000</ThTien><TThue>40000</TThue></LTSuat></THTTLTSuat><TgTCThue>500000</TgTCThue><TgTThue>40000</TgTThue><TgTTTBSo>{total}</TgTTTBSo></TToan></NDHDon></DLHDon>
        <MCCQT>00AB12</MCCQT><DSCKS><NBan><Signature xmlns="http://www.w3.org/2000/09/xmldsig#"><SignatureValue>zz</SignatureValue></Signature></NBan></DSCKS></HDon>
        """;
}
