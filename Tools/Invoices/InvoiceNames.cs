using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MetaApp.Core;

namespace MetaApp.Tools.Invoices;

/// <summary>Makes file names from a pattern such as {date}_{number}.</summary>
public static partial class InvoiceNames
{
    public const string Default = "{date}_{number}";
    public static readonly string[] Examples = [Default, "{date}_{symbol}_{number}", "{date}_{number}_{seller}", "{date}_{number}_{sellertax}", "{symbol}_{number}_{total}"];
    public const string Parts = "{date} {year} {month} {day} {number} {symbol} {seller} {sellertax} {buyer} {buyertax} {total}";

    public static string Create(string pattern, Invoice invoice, FileKind kind)
    {
        var name = Part().Replace(pattern, match => match.Groups[1].Value.ToLowerInvariant() switch
        {
            "date" => invoice.Date?.ToString("yyMMdd") ?? "",
            "year" => invoice.Date?.ToString("yyyy") ?? "",
            "month" => invoice.Date?.ToString("MM") ?? "",
            "day" => invoice.Date?.ToString("dd") ?? "",
            "number" => invoice.Number,
            "symbol" => invoice.Symbol,
            "seller" => Short(invoice.Seller.Name),
            "sellertax" => invoice.Seller.TaxCode,
            "buyer" => Short(invoice.Buyer.Name),
            "buyertax" => invoice.Buyer.TaxCode,
            "total" => invoice.Total?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            _ => match.Value,
        });
        // A part without a value leaves its separators behind.
        name = Clean(Repeated().Replace(name, "$1").Trim('_', '-', ' '));
        return name.Length == 0 ? "" : name + "." + kind.ToString().ToLowerInvariant();
    }

    /// <summary>Leaves out the words that nearly every company name starts with.</summary>
    private static string Short(string name)
    {
        var text = CompanyKind().Replace(name.Trim(), "").Trim(' ', '-', ',');
        if (text.Length == 0) text = name.Trim();
        return text.Length <= 40 ? text : text[..40].TrimEnd();
    }

    private static readonly SearchValues<char> NotAllowed = SearchValues.Create(Path.GetInvalidFileNameChars());

    /// <summary>Removes what Windows doesn't allow in a file name.</summary>
    public static string Clean(string name)
    {
        name = string.Concat(name.Select(c => NotAllowed.Contains(c) ? '-' : c)).Trim().TrimEnd('.');
        if (name.Length > 150) name = name[..150].TrimEnd(' ', '.');
        return Reserved().IsMatch(name) ? "_" + name : name;
    }

    [GeneratedRegex(@"\{(\w+)\}")] private static partial Regex Part();
    [GeneratedRegex(@"([_\- ])(?:[_\-]| (?=[_\- ]))+")] private static partial Regex Repeated();
    [GeneratedRegex(@"^(?:(?:chi\s*nhánh|tổng\s*công\s*ty|công\s*ty|cty|trách\s*nhiệm\s*hữu\s*hạn|tnhh|cổ\s*phần|cp|một\s*thành\s*viên|mtv|thương\s*mại|tm|dịch\s*vụ|dv|doanh\s*nghiệp\s*tư\s*nhân|dntn|hộ\s*kinh\s*doanh|và|&|-)(?:\s+|$))+", RegexOptions.IgnoreCase)] private static partial Regex CompanyKind();
    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)] private static partial Regex Reserved();
}

/// <summary>One line of the rename list.</summary>
public sealed class RenameRow(InvoiceFile file) : System.ComponentModel.INotifyPropertyChanged
{
    private bool include;
    private string newName = "", state = "";

    public InvoiceFile File { get; } = file;
    public string Name => File.Name;
    public string Where => File.Entry is null ? System.IO.Path.GetDirectoryName(File.Path)! : Texts.F($"In {string.Join(" › ", File.Id.Split('|')[..^1].Select(System.IO.Path.GetFileName))}");
    public string Details => File.Problem.Length > 0 || File.Invoice is null ? "" :
        string.Join("  ·  ", new[] { Texts.F($"No. {File.Invoice.Number}"), File.Invoice.Date?.ToString("dd/MM/yyyy") ?? "", File.Invoice.Seller.Name.Length > 0 ? File.Invoice.Seller.Name : File.Invoice.Seller.TaxCode }.Where(p => p.Length > 0));

    public bool Include { get => include; set => Set(ref include, value && NewName.Length > 0); }
    /// <summary>With the extension. The user can change it.</summary>
    public string NewName
    {
        get => newName;
        set
        {
            var extension = System.IO.Path.GetExtension(File.Name);
            var text = value.Trim();
            if (text.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) text = text[..^extension.Length];
            text = InvoiceNames.Clean(text);
            var before = newName;
            Set(ref newName, text.Length == 0 ? "" : text + extension.ToLowerInvariant());
            if (newName.Length == 0) Include = false;
            else if (before.Length == 0) Include = true;
        }
    }
    /// <summary>The name the file has now, once it was renamed or copied.</summary>
    public string? SavedAs { get; set; }
    /// <summary>When a file of this invoice was renamed before.</summary>
    public DateTime? Earlier { get; set; }
    /// <summary>The user typed this name, so a new pattern keeps it.</summary>
    public bool IsTyped { get; set; }
    public string State
    {
        get => state;
        set
        {
            Set(ref state, value);
            PropertyChanged?.Invoke(this, new(nameof(StateText)));
        }
    }
    /// <summary>The state in the language of the screen.</summary>
    public string StateText => Texts.Show(State);
    public void LanguageChanged()
    {
        foreach (var name in new[] { nameof(Where), nameof(Details), nameof(StateText) }) PropertyChanged?.Invoke(this, new(name));
    }
    /// <summary>The name is only a good guess, for a person to check.</summary>
    public bool IsDoubtful => File.IsDoubtful && File.CopyOf is null && !IsTyped;
    public bool IsProblem { get => isProblem; set => Set(ref isProblem, value); }
    private bool isProblem;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

public static class InvoiceRenamer
{
    /// <summary>Gives every file a name that no other file in the list gets.</summary>
    public static void Name(IReadOnlyList<RenameRow> rows, string pattern)
    {
        foreach (var row in rows)
        {
            if (!row.IsTyped) row.NewName = row.File.Problem.Length > 0 || row.File.Invoice is null ? "" : InvoiceNames.Create(pattern, row.File.Invoice, row.File.Kind);
            row.IsProblem = row.File.Problem.Length > 0;
            row.State = row.File.Problem.Length > 0 ? row.File.Problem : row.File.CopyOf is { } original ? $"Same as {original.Name}"
                : string.Join(". ", new[] { row.File.Note, row.Earlier is { } day ? $"Already renamed on {day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}" : "" }.Where(t => t.Length > 0));
            row.Include = row.NewName.Length > 0 && row.File.CopyOf is null;
        }
        // Two sellers can use the same number on the same day. The tax code tells them apart better than (2).
        foreach (var same in rows.Where(r => r.NewName.Length > 0 && !r.IsTyped && r.File.CopyOf is null).GroupBy(r => Path.GetFileNameWithoutExtension(r.NewName), StringComparer.OrdinalIgnoreCase))
        {
            if (same.Select(r => r.File.Invoice!.Seller.TaxCode).Distinct().Count() < 2) continue;
            foreach (var row in same.Where(r => r.File.Invoice!.Seller.TaxCode.Length > 0)) row.NewName = Before(row.NewName, "_" + row.File.Invoice!.Seller.TaxCode);
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Where counting goes on for each name, so thousands of equal names don't all start at (2) again.
        var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Where(r => r.NewName.Length > 0).OrderByDescending(r => r.IsTyped).ThenBy(r => r.File.CopyOf is not null))
        {
            var (name, free, i) = (row.NewName, row.NewName, next.GetValueOrDefault(row.NewName, 2));
            for (; !used.Add(free); i++) free = Before(name, $" ({i})");
            (next[name], row.NewName) = (i, free);
        }
    }

    private static string Before(string name, string text) => Path.GetFileNameWithoutExtension(name) + text + Path.GetExtension(name);

    private static string Free(string name, Func<string, bool> isFree)
    {
        var result = name;
        for (var i = 2; !isFree(result); i++) result = Before(name, $" ({i})");
        return result;
    }

    /// <summary>A folder that doesn't exist yet. Earlier results are never touched.</summary>
    public static string NewFolder(string parent)
    {
        var folder = Path.Combine(parent, "Renamed");
        for (var i = 2; Directory.Exists(folder) || File.Exists(folder); i++) folder = Path.Combine(parent, $"Renamed {i}");
        return folder;
    }

    /// <summary>Copies the files under their new names. Files without a name go to a folder of their own.</summary>
    public static (int Done, List<(RenameRow Row, string Error)> Failed) Copy(IReadOnlyList<RenameRow> rows, string folder, IProgress<int> progress, CancellationToken stop)
    {
        Directory.CreateDirectory(folder);
        var failed = new List<(RenameRow, string)>();
        int done = 0, seen = 0;
        using var reader = new InvoiceSession.FileReader();
        foreach (var row in rows)
        {
            stop.ThrowIfCancellationRequested();
            var named = row.Include;
            // Exact copies and lines the user switched off are left out.
            if (named || row.NewName.Length == 0 && row.File.CopyOf is null)
            {
                try
                {
                    var target = named ? folder : Path.Combine(folder, "Not recognized");
                    Directory.CreateDirectory(target);
                    var path = Path.Combine(target, Free(named ? row.NewName : row.Name, n => !File.Exists(Path.Combine(target, n))));
                    if (row.File.Entry is null) File.Copy(row.File.Path, path);
                    else File.WriteAllBytes(path, reader.Bytes(row.File));
                    if (named) (done, row.SavedAs) = (done + 1, Path.GetFileName(path));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { failed.Add((row, e.Message)); }
            }
            progress.Report(++seen);
        }
        return (done, failed);
    }

    /// <summary>Renames the files where they are.</summary>
    /// <returns>Old and new paths, to undo it.</returns>
    public static (List<(string Old, string New)> Moved, List<(RenameRow Row, string Error)> Failed) Rename(IReadOnlyList<RenameRow> rows, IProgress<int> progress, CancellationToken stop)
    {
        var moved = new List<(string, string)>();
        var failed = new List<(RenameRow, string)>();
        var seen = 0;
        foreach (var row in rows.Where(r => r.Include))
        {
            if (stop.IsCancellationRequested) break;
            if (row.File.Entry is not null) failed.Add((row, "Inside a ZIP file. Use a new folder for it."));
            else if (row.NewName != row.Name)
            {
                try
                {
                    var folder = Path.GetDirectoryName(row.File.Path)!;
                    var path = Path.Combine(folder, Free(row.NewName, n => n.Equals(row.Name, StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.Combine(folder, n))));
                    File.Move(row.File.Path, path);
                    moved.Add((row.File.Path, path));
                    row.SavedAs = Path.GetFileName(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add((row, e.Message)); }
            }
            progress.Report(++seen);
        }
        return (moved, failed);
    }

    /// <returns>How many files couldn't get their old name back.</returns>
    public static List<(string Old, string New)> Undo(IEnumerable<(string Old, string New)> moved)
    {
        var left = new List<(string, string)>();
        foreach (var (old, now) in moved.Reverse())
        {
            try { File.Move(now, old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add((old, now)); }
        }
        return left;
    }
}
