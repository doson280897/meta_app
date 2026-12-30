using Tooliko.Core;

namespace Tooliko.Tools.Albums;

public sealed class AlbumsModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new()
        {
            Title = "Albums", Description = "View and download image albums from web pages", Icon = "\uE8B9", Group = ToolGroup.Media, FillsWindow = true,
            Keywords = "pictures photos gallery video", Create = () => new AlbumsView(), Status = () => Task.FromResult(AlbumLibrary.Summary()), Work = () => Task.FromResult(Work()),
        },
    ];

    private static RunningWork? Work() => !AlbumDownloader.Running ? null
        : new()
        {
            Title = Texts.T("Album downloads"), Line = AlbumDownloader.Status, Progress = AlbumDownloader.Progress / 100, Paused = AlbumDownloader.Paused, Close = AlbumDownloader.Cancel,
            Pause = pause =>
            {
                AlbumDownloader.SetPaused(pause);
                return Task.CompletedTask;
            },
        };

    public override IReadOnlyDictionary<string, string> Vietnamese => Albums.Vietnamese.Texts;

    public override string? Busy => AlbumDownloader.Running ? Texts.T("Album downloads are running. Stop them first, or wait until they are done.") : null;

    public override void Save() => AlbumLibrary.FlushSaves();

    /// <summary>The user removed the tool, so it looks for no more albums. Opening it again starts that again.</summary>
    internal static bool Stopped;
    public override void Stop() => Stopped = true;

    public override int BackupCount => AlbumLibrary.Recent.Count;

    public override void AddToBackup(IDictionary<string, byte[]> files)
    {
        foreach (var (name, bytes) in AlbumLibrary.BackupFiles()) files[name] = bytes;
    }

    public override Task<int> RestoreAsync(Dictionary<string, byte[]> files) => AlbumLibrary.MergeAsync(files, CancellationToken.None);

    public override void TakeSettings(AppSettings backup) => AlbumSettings.Current.Take(backup.Of<AlbumSettings>("Albums"));
}
