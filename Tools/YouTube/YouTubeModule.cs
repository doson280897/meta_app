using MetaApp.Core;

namespace MetaApp.Tools.YouTube;

public sealed class YouTubeModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new("YouTube", "Watch videos with your account or as a guest", "\uE714", () => new YouTubeView(), ToolGroup.Social, FillsWindow: true, Keywords: "video music film watch xem phim nhạc nhac",
            Status: () => Task.FromResult(YouTubeView.IsPlaying ? Texts.T("Playing now") : ""), NarrowMargin: true),
    ];

    public override IEnumerable<int> Processes => YouTubeView.Processes;

    public override IReadOnlyDictionary<string, string> Vietnamese => YouTube.Vietnamese.Texts;
}
