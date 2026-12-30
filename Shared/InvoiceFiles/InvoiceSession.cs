using System.IO;
using Tooliko.Core;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Tooliko.InvoiceFiles;

/// <summary>The files all invoice tools work with, so they only have to be opened once. Use from the UI thread.</summary>
public static partial class InvoiceSession
{
    private const long MostBytes = 60L << 20;
    private static CancellationTokenSource? loading;

    public static IReadOnlyList<InvoiceFile> Files { get; private set; } = [];
    public static bool IsLoading => loading is not null;
    private static (int Done, int All) read;
    /// <summary>What can't be seen in the list of files, such as folders that were left out.</summary>
    public static string Remark => remark();
    private static Func<string> remark = () => "";

    /// <summary>Raised when the files changed, or loading started or ended.</summary>
    public static event Action? Changed;
    public static event Action<int, int>? Progress;

    public static void Stop() => loading?.Cancel();

    private static IEnumerable<string> Titles => ToolModules.All.OfType<InvoiceModule>().SelectMany(m => m.Tools).Select(t => t.Title);

    /// <summary>For the main page. All tools use the same files, so only the one that was opened last shows it.</summary>
    public static RunningWork? Work(string tool)
    {
        if (!IsLoading || AppSettings.Current.RecentTools.FirstOrDefault(Titles.Contains) != tool) return null;
        return new()
        {
            Title = Texts.T(tool), Line = read.All == 0 ? Texts.T("Looking for invoices…") : Texts.F($"Reading {read.Done:N0} of {read.All:N0} files"),
            Progress = read.All == 0 ? 0 : (double)read.Done / read.All, Close = Stop,
        };
    }

    public static void Clear()
    {
        if (IsLoading) return;
        (Files, remark) = ([], () => "");
        Changed?.Invoke();
    }

    /// <summary>Adds files, folders with everything in them, and what is inside ZIP files.</summary>
    public static async Task AddAsync(IReadOnlyList<string> paths)
    {
        if (IsLoading) return;
        using var stop = loading = new CancellationTokenSource();
        read = default;
        Changed?.Invoke();
        var known = Files;
        var progress = new Progress<(int, int)>(p =>
        {
            if (!IsLoading) return;
            read = p;
            Progress?.Invoke(p.Item1, p.Item2);
        });
        try
        {
            (Files, remark) = await Task.Run(() => Load(paths, known, progress, stop.Token));
        }
        catch (OperationCanceledException) { remark = () => Texts.T("Stopped. No files were added."); }
        finally
        {
            loading = null;
            Changed?.Invoke();
        }
    }

    private static (IReadOnlyList<InvoiceFile>, Func<string>) Load(IReadOnlyList<string> paths, IReadOnlyList<InvoiceFile> known, IProgress<(int, int)> progress, CancellationToken stop)
    {
        int results = 0, unreadable = 0;
        var found = new List<InvoiceFile>();
        foreach (var path in paths.SelectMany(p => Directory.Exists(p) ? InFolder(p) : [p]))
        {
            stop.ThrowIfCancellationRequested();
            if (KindOf(path) is { } kind) found.Add(new(path, null, kind));
            else if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var zip = ZipFile.OpenRead(path);
                    found.AddRange(InZip(zip, "", 0).Select(e => new InvoiceFile(path, e, KindOf(e)!.Value)));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { unreadable++; }
            }
        }
        var ids = known.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        found.RemoveAll(f => !ids.Add(f.Id));

        var done = 0;
        Parallel.ForEach(found, new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, () => new FileReader(), (file, _, reader) =>
        {
            try { InvoiceReader.Read(file, reader.Bytes(file)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { file.Problem = $"Can't be opened: {e.Message}"; }
            progress.Report((Interlocked.Increment(ref done), found.Count));
            return reader;
        }, reader => reader.Dispose());
        List<InvoiceFile> all = [.. known, .. found];
        Connect(all, known);
        return (all, () =>
        {
            string[] remarks = [results > 0 ? Texts.F($"{results} folder{(results == 1 ? "" : "s")} with earlier results left out") : "", unreadable > 0 ? Texts.F($"{unreadable} ZIP file{(unreadable == 1 ? "" : "s")} can't be opened") : ""];
            return string.Join(" · ", remarks.Where(r => r.Length > 0));
        });

        // Names of everything in a ZIP file, also in ZIP files inside it: "inner.zip|invoice.pdf".
        List<string> InZip(ZipArchive zip, string before, int depth)
        {
            var names = new List<string>();
            foreach (var entry in zip.Entries)
            {
                stop.ThrowIfCancellationRequested();
                if (KindOf(entry.Name) is not null) names.Add(before + entry.FullName);
                else if (depth < 3 && Path.GetExtension(entry.Name).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var inner = new ZipArchive(new MemoryStream(Content(entry)));
                        names.AddRange(InZip(inner, $"{before}{entry.FullName}|", depth + 1));
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException) { unreadable++; }
                }
            }
            return names;
        }

        IEnumerable<string> InFolder(string folder)
        {
            string[] files = [], folders = [];
            try { (files, folders) = (Directory.GetFiles(folder), Directory.GetDirectories(folder)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            foreach (var file in files.Order(StringComparer.CurrentCultureIgnoreCase)) yield return file;
            foreach (var inner in folders.Order(StringComparer.CurrentCultureIgnoreCase))
            {
                // Otherwise every invoice would be there twice after the files were renamed.
                if (ResultFolder().IsMatch(Path.GetFileName(inner))) results++;
                else foreach (var file in InFolder(inner)) yield return file;
            }
        }
    }

    public static byte[] Bytes(InvoiceFile file)
    {
        using var reader = new FileReader();
        return reader.Bytes(file);
    }

    /// <summary>
    /// Reads files one after the other. Their ZIP file stays open: opening it means reading the names of everything in it, and doing
    /// that again for every file takes much longer the more there are. Each thread needs its own.
    /// </summary>
    public sealed class FileReader : IDisposable
    {
        /// <summary>A ZIP file, the one inside it that is used now, and so on.</summary>
        private readonly List<(string Name, ZipArchive Zip)> open = [];

        public byte[] Bytes(InvoiceFile file)
        {
            if (file.Entry is null)
                return new FileInfo(file.Path).Length > MostBytes ? throw new IOException("the file is too large") : File.ReadAllBytes(file.Path);
            string[] names = [file.Path, .. file.Entry.Split('|')];
            var zips = names.Length - 1;
            var same = 0;
            while (same < Math.Min(open.Count, zips) && open[same].Name == names[same]) same++;
            Close(same);
            for (var i = same; i < zips; i++) open.Add((names[i], i == 0 ? ZipFile.OpenRead(file.Path) : new(new MemoryStream(Inside(names[i])))));
            return Inside(names[^1]);
        }

        private byte[] Inside(string name) => Content(open[^1].Zip.GetEntry(name) ?? throw new IOException("it is no longer in the ZIP file"));

        /// <summary>Closes all but the outer ones.</summary>
        private void Close(int keep)
        {
            for (; open.Count > keep; open.RemoveAt(open.Count - 1)) open[^1].Zip.Dispose();
        }

        public void Dispose() => Close(0);
    }

    private static byte[] Content(ZipArchiveEntry entry)
    {
        if (entry.Length > MostBytes) throw new IOException("the file is too large");
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>Puts a file from a ZIP file where other programs can open it, and returns its path.</summary>
    public static string Unpack(InvoiceFile file)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Tooliko invoices", file.Hash.Length > 16 ? file.Hash[..16] : Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, string.Join('_', file.Name.Split(Path.GetInvalidFileNameChars())));
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(path, Bytes(file));
        return path;
    }

    private static FileKind? KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".xml" => FileKind.Xml,
        ".html" or ".htm" => FileKind.Html,
        ".pdf" => FileKind.Pdf,
        _ => null,
    };

    /// <summary>Finds identical files, and gives PDF and HTML files the full details from the XML of the same invoice.</summary>
    private static void Connect(List<InvoiceFile> files, IReadOnlyList<InvoiceFile> known)
    {
        var before = known.ToHashSet();
        foreach (var same in files.Where(f => f.Hash.Length > 0).GroupBy(f => f.Hash))
        {
            // "invoice.xml" is the original of "invoice (1).xml".
            var original = same.FirstOrDefault(f => before.Contains(f) && f.CopyOf is null) ?? same.OrderBy(f => f.Name.Length).First();
            foreach (var copy in same.Where(f => f != original)) copy.CopyOf = original;
        }

        var full = files.Where(f => f.Kind == FileKind.Xml && f.Invoice is not null && f.Problem.Length == 0).ToList();
        var byNumber = full.ToLookup(f => (f.Invoice!.Number, f.Invoice.Date));
        var byStem = full.ToLookup(f => f.Stem, StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(f => f.Kind != FileKind.Xml && f.Invoice is not { IsFull: true }))
        {
            var own = file.Invoice;
            if (own is { Number.Length: > 0, Date: not null })
            {
                var matches = byNumber[(own.Number, own.Date)].Where(x => Agrees(own.Symbol, x.Invoice!.Symbol) && Agrees(own.Seller.TaxCode, x.Invoice.Seller.TaxCode))
                    .DistinctBy(x => x.Invoice!.Key).ToList();
                if (matches.Count == 1) Take(file, matches[0]);
            }
            // Only for files that can't be read: a name alone must not overrule what the file says.
            else if (byStem[file.Stem].FirstOrDefault() is { } twin && (own is null || own.Number.Length == 0 || own.Number == twin.Invoice!.Number)) Take(file, twin);
        }

        // The other files know how a company is spelled, when a printed one has no name or an unreadable one.
        var names = files.Where(f => f is { IsFromPicture: false, Invoice: not null }).OrderByDescending(f => f.Invoice!.IsFull).SelectMany(f => new[] { f.Invoice!.Seller, f.Invoice.Buyer })
            .Where(p => p.TaxCode.Length > 0 && p.Name.Length > 0).GroupBy(p => p.TaxCode).ToDictionary(g => g.Key, g => g.First().Name);
        foreach (var file in files.Where(f => f.Invoice is { IsFull: false }))
        {
            file.Invoice!.Seller = Named(file, file.Invoice.Seller);
            file.Invoice.Buyer = Named(file, file.Invoice.Buyer);
        }

        Party Named(InvoiceFile file, Party party) => (file.IsFromPicture || party.Name.Length == 0) && names.TryGetValue(party.TaxCode, out var name) ? party with { Name = name } : party;
        static bool Agrees(string found, string sure) => found.Length == 0 || sure.Length == 0 || sure.EndsWith(found, StringComparison.OrdinalIgnoreCase) || found == sure;
        static void Take(InvoiceFile file, InvoiceFile from) => (file.Invoice, file.Problem, file.Note, file.IsFromXml) = (from.Invoice, "", $"Details from {from.Name}", true);
    }

    [GeneratedRegex(@"^Renamed( \d+|_failed)?$", RegexOptions.IgnoreCase)] private static partial Regex ResultFolder();
}
