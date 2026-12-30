using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace MetaApp.Core;

[JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
public enum AppTheme { System, Light, Dark }

/// <summary>Options for the floating system monitor.</summary>
public sealed class MonitorSettings
{
    private double opacity = 0.9;
    private int intervalSeconds = 1;

    public bool AlwaysOnTop { get; set; } = true;
    public double Opacity { get => opacity; set => opacity = Math.Clamp(value, 0.2, 1); }
    public int IntervalSeconds { get => intervalSeconds; set => intervalSeconds = Math.Clamp(value, 1, 60); }
    public double? Left { get; set; }
    public double? Top { get; set; }
}

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(AppInfo.DataFolder, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public AppTheme Theme { get; set; }
    /// <summary>The name of the color theme.</summary>
    public string Accent { get; set; } = "Jade";
    /// <summary>The language of the texts on screen, "en" or "vi". Null means English.</summary>
    public string? Language { get; set; }
    /// <summary>Moving waves, charts and cards.</summary>
    public bool LiveEffects { get; set; } = true;
    /// <summary>Let the screen refresh in step with videos that fill it.</summary>
    public bool MatchScreen { get; set; } = true;
    /// <summary>Show no picture on the left side, not even the one of the theme.</summary>
    public bool HideSidePicture { get; set; }
    /// <summary>Look for a newer version of the app every few hours.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public MonitorSettings Monitor { get; init; } = new();
    /// <summary>Titles of the tools at the top of the main page.</summary>
    public List<string> PinnedTools { get; set; } = [];
    /// <summary>Titles of the tools opened last, the newest first.</summary>
    public List<string> RecentTools { get; set; } = [];
    /// <summary>Titles of the tool groups that are closed on the main page.</summary>
    public HashSet<string> ClosedGroups { get; set; } = [];
    /// <summary>Where albums are downloaded. Empty means the "downloads" folder in the data folder.</summary>
    public string AlbumFolder { get; set; } = "";
    /// <summary>Keep saved album pages up to date while the app is open.</summary>
    public bool CheckAlbumsOnOpen { get; set; } = true;
    /// <summary>Minutes between two automatic checks of a saved page.</summary>
    public int AlbumUpdateMinutes { get => albumUpdateMinutes; set => albumUpdateMinutes = Math.Clamp(value, 1, 1440); }
    private int albumUpdateMinutes = 15;
    /// <summary>Load the rest of an open album list without scrolling.</summary>
    public bool KeepLoadingAlbums { get; set; } = true;
    /// <summary>Save an album's videos as well as its images.</summary>
    public bool DownloadVideos { get; set; } = true;
    /// <summary>Show long album titles in a short form.</summary>
    public bool ShortAlbumNames { get; set; } = true;
    /// <summary>How albums and images are shown.</summary>
    public AlbumLayout AlbumLayout { get; set; }
    /// <summary>How many albums one page of a list shows.</summary>
    public int AlbumsPerPage { get => albumsPerPage; set => albumsPerPage = Math.Clamp(value, 5, 100); }
    private int albumsPerPage = 10;
    /// <summary>The most images to download at the same time from one site.</summary>
    public int DownloadsAtOnce { get => downloadsAtOnce; set => downloadsAtOnce = Math.Clamp(value, 1, 16); }
    private int downloadsAtOnce = 8;
    /// <summary>How renamed invoices are called, such as {date}_{number}.</summary>
    public string InvoiceNamePattern { get; set; } = "{date}_{number}";
    /// <summary>Rename invoices in their folder instead of saving copies.</summary>
    public bool RenameInvoicesHere { get; set; }
    /// <summary>The user's own default columns. Null means the original ones.</summary>
    public List<string>? InvoiceDefaultColumns { get; set; }
    /// <summary>Columns of the item list in Excel. Null means the default ones.</summary>
    public List<string>? InvoiceColumns { get; set; }
    public bool SheetPerInvoice { get; set; }
    /// <summary>Columns of the list of products. Null: the original ones.</summary>
    public List<string>? ProductColumns { get; set; }
    /// <summary>All products in one list instead of below their invoices.</summary>
    public bool ProductsInOneList { get; set; }
    /// <summary>Show only the invoices until one is clicked.</summary>
    public bool ProductsFolded { get; set; }
    /// <summary>Turn a short idea into a detailed prompt before a picture is made.</summary>
    public bool WritePrompts { get; set; } = true;
    /// <summary>The user's own system prompt for turning an idea into an English prompt. Empty uses the one of the app.</summary>
    public string PromptRules { get; set; } = "";
    /// <summary>The user says to be 18 or older, so Create Images may make sexual pictures of adults. Pictures of anyone under 18 stay blocked.
    /// A backup doesn't bring this along, because someone else can be using the other PC.</summary>
    public bool IsAdult { get; set; }
    /// <summary>What shouldn't be in a picture.</summary>
    public string PictureNegative { get; set; } = "";
    /// <summary>Names of the photo details that go into every prompt.</summary>
    public List<string> PictureDetails { get; set; } = [];
    /// <summary>The user's own words for every prompt.</summary>
    public string PictureAlways { get; set; } = "";
    public string PictureShape { get; set; } = "Portrait";
    public string PictureSize { get; set; } = "Standard";
    /// <summary>The browser of the YouTube tool has an account. The account itself is only in the browser's own storage.</summary>
    public bool YouTubeSignedIn { get; set; }
    /// <summary>The same for the NhacCuaTui tool.</summary>
    public bool NhacCuaTuiSignedIn { get; set; }
    /// <summary>The tax code of the user's company, for telling purchases from sales. Empty finds it by itself.</summary>
    public string OwnTaxCode { get; set; } = "";
    /// <summary>Where the main window was. It belongs to this PC, so a backup doesn't change it.</summary>
    public WindowPlace? MainWindow { get; set; }

    private DispatcherTimer? saveTimer;

    /// <summary>Raised when the options were replaced by a backup.</summary>
    public static event Action? Replaced;

    /// <summary>Takes the options from another PC, except places that only make sense there.</summary>
    public void Use(AppSettings other)
    {
        (Theme, Accent, LiveEffects, HideSidePicture) = (other.Theme, other.Accent, other.LiveEffects, other.HideSidePicture);
        CheckForUpdates = other.CheckForUpdates;
        MatchScreen = other.MatchScreen;
        Language = other.Language ?? Language; // Older backups have none.
        (CheckAlbumsOnOpen, KeepLoadingAlbums, DownloadVideos) = (other.CheckAlbumsOnOpen, other.KeepLoadingAlbums, other.DownloadVideos);
        AlbumUpdateMinutes = other.AlbumUpdateMinutes;
        ClosedGroups = other.ClosedGroups ?? [];
        PinnedTools = other.PinnedTools ?? [];
        InvoiceDefaultColumns = other.InvoiceDefaultColumns;
        AlbumsPerPage = other.AlbumsPerPage;
        AlbumLayout = other.AlbumLayout;
        ShortAlbumNames = other.ShortAlbumNames;
        DownloadsAtOnce = other.DownloadsAtOnce;
        (InvoiceNamePattern, RenameInvoicesHere, InvoiceColumns) = (other.InvoiceNamePattern, other.RenameInvoicesHere, other.InvoiceColumns);
        (WritePrompts, PictureShape, PictureSize, PictureNegative) = (other.WritePrompts, other.PictureShape, other.PictureSize, other.PictureNegative);
        (PromptRules, PictureDetails, PictureAlways) = (other.PromptRules ?? "", other.PictureDetails ?? [], other.PictureAlways ?? "");
        (SheetPerInvoice, OwnTaxCode) = (other.SheetPerInvoice, other.OwnTaxCode);
        (ProductColumns, ProductsInOneList, ProductsFolded) = (other.ProductColumns, other.ProductsInOneList, other.ProductsFolded);
        (Monitor.AlwaysOnTop, Monitor.Opacity, Monitor.IntervalSeconds) = (other.Monitor.AlwaysOnTop, other.Monitor.Opacity, other.Monitor.IntervalSeconds);
        if (AlbumFolder.Length == 0 && Directory.Exists(other.AlbumFolder)) AlbumFolder = other.AlbumFolder;
        Save();
        Appearance.Apply();
        Texts.Use(Language);
        Replaced?.Invoke();
    }

    public static void Load()
    {
        try
        {
            Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Current = new(); // First run or unreadable file: use the defaults.
        }
    }

    /// <summary>Saves shortly after the last call, so dragging a slider doesn't write repeatedly.</summary>
    public void SaveSoon()
    {
        if (saveTimer is null)
        {
            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            saveTimer.Tick += (_, _) => FlushSave();
        }
        saveTimer.Stop();
        saveTimer.Start();
    }

    /// <summary>Writes a save that is still waiting. A failure is ignored; the options still apply.</summary>
    public void FlushSave()
    {
        if (saveTimer is not { IsEnabled: true }) return;
        saveTimer.Stop();
        try { Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Writes to a temporary file first so a crash can't leave half a file.</summary>
    public void Save()
    {
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, FilePath, overwrite: true);
    }
}

public enum AlbumLayout { Cards, Grid, Details }
