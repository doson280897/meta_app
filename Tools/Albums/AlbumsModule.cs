using MetaApp.Core;

namespace MetaApp.Tools.Albums;

public sealed class AlbumsModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new("Albums", "View and download image albums from web pages", "\uE8B9", () => new AlbumsView(), ToolGroup.Media, FillsWindow: true, Keywords: "pictures photos gallery video",
            Status: () => Task.FromResult(AlbumLibrary.Summary()), Work: () => Task.FromResult(Work())),
    ];

    private static RunningWork? Work() => !AlbumDownloader.Running ? null
        : new(Texts.T("Album downloads"), AlbumDownloader.Status, AlbumDownloader.Progress / 100, AlbumDownloader.Cancel, pause =>
        {
            AlbumDownloader.SetPaused(pause);
            return Task.CompletedTask;
        }, AlbumDownloader.Paused);

    public override IReadOnlyDictionary<string, string> Vietnamese => Albums.Vietnamese.Texts;

    public override string? Busy => AlbumDownloader.Running ? Texts.T("Album downloads are running. Stop them first, or wait until they are done.") : null;

    public override void Save() => AlbumLibrary.FlushSaves();

    public override int BackupCount => AlbumLibrary.Recent.Count;

    public override void AddToBackup(IDictionary<string, byte[]> files)
    {
        foreach (var (name, bytes) in AlbumLibrary.BackupFiles()) files[name] = bytes;
    }

    public override Task<int> RestoreAsync(Dictionary<string, byte[]> files) => AlbumLibrary.MergeAsync(files, CancellationToken.None);
}
