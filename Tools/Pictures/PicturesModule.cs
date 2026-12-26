using MetaApp.Core;

namespace MetaApp.Tools.Pictures;

public sealed class PicturesModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new("Create Images", "Realistic pictures from a description, made on this PC", "\uE790", () => new CreateView(), ToolGroup.Media,
            Keywords: "AI generate picture photo art prompt tạo ảnh tao anh vẽ ve hình hinh Z-Image", PageWidth: 1240,
            Status: () => Task.FromResult(Studio.IsReady ? Texts.F($"{PictureLibrary.All.Count:N0} pictures") : Texts.T("Not set up yet")), Work: () => Task.FromResult(Work())),
    ];

    private static RunningWork? Work() => !Studio.IsBusy ? null : new(Texts.T(Studio.State == StudioState.Downloading ? "Model download" : "New picture"), Studio.Line, Studio.Progress, Studio.Stop);

    public override IReadOnlyDictionary<string, string> Vietnamese => Pictures.Vietnamese.Texts;

    public override string? Busy => !Studio.IsBusy ? null
        : Studio.State == StudioState.Downloading ? Texts.T("A model is being downloaded. Stop it first, or wait until it is done.") : Texts.T("A picture is being made. Stop it first, or wait until it is done.");

    public override IEnumerable<int> Processes => Studio.Processes;

    public override void Save() => Studio.StopDrawer();
}
