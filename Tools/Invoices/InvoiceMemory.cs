using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using MetaApp.Core;

namespace MetaApp.Tools.Invoices;

/// <param name="Name">The Excel file, or the name the invoice file got.</param>
public sealed record EarlierUse(DateTime Time, string Name);

/// <summary>Remembers which invoices were renamed and saved to Excel, to notice when one comes back.</summary>
public static class InvoiceMemory
{
    private sealed class Store
    {
        public ConcurrentDictionary<string, EarlierUse> Excel { get; init; } = new();
        /// <summary>By the kind of file too: the PDF of an invoice may arrive after its XML.</summary>
        public ConcurrentDictionary<string, EarlierUse> Renamed { get; init; } = new();
    }

    private const string BackupName = "invoices.json";
    private static string FilePath => Path.Combine(AppInfo.DataFolder, BackupName);
    private static readonly Lazy<Store> loaded = new(Load);
    private static Store Known => loaded.Value;
    private static readonly SemaphoreSlim writing = new(1);

    /// <summary>Raised when invoices were remembered or forgotten.</summary>
    public static event Action? Changed;

    public static int Count => Known.Excel.Keys.Concat(Known.Renamed.Keys.Select(k => k[(k.IndexOf('|') + 1)..])).Distinct().Count();

    /// <summary>Only an invoice whose seller, symbol and number are known can be recognized again.</summary>
    private static string? KeyOf(Invoice? invoice) =>
        invoice is { Number.Length: > 0, Symbol.Length: > 0, Seller.TaxCode.Length: > 0 } ? invoice.Key : null;

    private static string? KeyOf(InvoiceFile file) =>
        file.Problem.Length == 0 && !file.IsDoubtful && KeyOf(file.Invoice) is { } key ? $"{file.Kind}|{key}" : null;

    public static EarlierUse? InExcel(Invoice invoice) => KeyOf(invoice) is { } key ? Known.Excel.GetValueOrDefault(key) : null;

    /// <summary>When a file of this invoice was renamed. Null if this is the renamed file itself.</summary>
    public static EarlierUse? WasRenamed(InvoiceFile file) =>
        KeyOf(file) is { } key && Known.Renamed.GetValueOrDefault(key) is { } use && !use.Name.Equals(file.Name, StringComparison.OrdinalIgnoreCase) ? use : null;

    public static Task SavedToExcelAsync(IEnumerable<Invoice> invoices, string path)
    {
        var use = new EarlierUse(DateTime.Now, Path.GetFileName(path));
        foreach (var key in invoices.Select(KeyOf).OfType<string>()) Known.Excel[key] = use;
        return SaveAsync();
    }

    public static Task RenamedAsync(IEnumerable<(InvoiceFile File, string Name)> files)
    {
        foreach (var (file, name) in files)
            if (KeyOf(file) is { } key) Known.Renamed[key] = new(DateTime.Now, name);
        return SaveAsync();
    }

    /// <summary>After renaming was undone.</summary>
    public static Task NotRenamedAsync(IEnumerable<InvoiceFile> files)
    {
        foreach (var key in files.Select(KeyOf).OfType<string>()) Known.Renamed.TryRemove(key, out _);
        return SaveAsync();
    }

    public static Task ForgetAsync()
    {
        Known.Excel.Clear();
        Known.Renamed.Clear();
        return SaveAsync();
    }

    // ---- File

    private static Store Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<Store>(File.ReadAllBytes(FilePath)) ?? new() : new();
        }
        catch (JsonException)
        {
            // Kept, so it isn't lost when the next one is written.
            try { File.Move(FilePath, FilePath + ".damaged", overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
    }

    private static async Task SaveAsync()
    {
        Changed?.Invoke();
        await writing.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                var temp = FilePath + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(Known));
                File.Move(temp, FilePath, overwrite: true);
            });
        }
        // The invoices themselves are saved. Only a later warning may be missing.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorLog.Write(e, "saving the remembered invoices"); }
        finally { writing.Release(); }
    }

    // ---- Backup

    public static void AddTo(IDictionary<string, byte[]> backup) => backup[BackupName] = JsonSerializer.SerializeToUtf8Bytes(Known);

    /// <summary>Adds what a backup knows. The newer use of an invoice stays.</summary>
    public static async Task MergeAsync(IReadOnlyDictionary<string, byte[]> backup)
    {
        if (!backup.TryGetValue(BackupName, out var bytes)) return; // From an older version.
        Store? theirs;
        try { theirs = JsonSerializer.Deserialize<Store>(bytes); }
        catch (JsonException) { return; }
        if (theirs is null) return;
        foreach (var (mine, other) in new[] { (Known.Excel, theirs.Excel), (Known.Renamed, theirs.Renamed) })
            foreach (var (key, use) in other) mine.AddOrUpdate(key, use, (_, own) => own.Time >= use.Time ? own : use);
        await SaveAsync();
    }
}
