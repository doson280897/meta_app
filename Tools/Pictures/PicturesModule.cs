using Tooliko.Core;

namespace Tooliko.Tools.Pictures;

public sealed class PicturesModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new()
        {
            Title = "Create Images", Description = "Realistic pictures from a description, made on this PC", Icon = "\uE790", Group = ToolGroup.Media, PageWidth = 1240,
            Keywords = "AI generate picture photo art prompt tạo ảnh tao anh vẽ ve hình hinh Z-Image", Create = () => new CreateView(),
            Status = () => Task.FromResult(Studio.IsReady ? Texts.F($"{PictureLibrary.All.Count:N0} pictures") : Texts.T("Not set up yet")), Work = () => Task.FromResult(Work()),
        },
    ];

    private static RunningWork? Work() => !Studio.IsBusy ? null
        : new() { Title = Texts.T(Studio.State == StudioState.Downloading ? "Model download" : "New picture"), Line = Studio.Line, Progress = Studio.Progress, Close = Studio.Stop };

    public override IReadOnlyDictionary<string, string> Vietnamese => Pictures.Vietnamese.Texts;

    public override string? Busy => !Studio.IsBusy ? null
        : Studio.State == StudioState.Downloading ? Texts.T("A model is being downloaded. Stop it first, or wait until it is done.") : Texts.T("A picture is being made. Stop it first, or wait until it is done.");

    public override IEnumerable<int> Processes => Studio.Processes;

    public override void Save() => Studio.StopDrawer();

    public override void TakeSettings(AppSettings backup) => PictureSettings.Current.Take(backup.Of<PictureSettings>("Pictures"));
}
