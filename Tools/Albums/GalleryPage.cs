namespace MetaApp.Tools.Albums;

public sealed record AlbumLink(string Title, Uri Address, Uri? Cover);

/// <param name="Sources">Addresses to try for the full image, best first.</param>
/// <param name="ViewPage">Set when the full image is on a page of its own, which is read when needed.</param>
public sealed record WebImage(string Title, IReadOnlyList<Uri> Sources, Uri Thumbnail, Uri? ViewPage = null);

/// <param name="Sources">Addresses of the same video, best first.</param>
public sealed record WebVideo(string Title, IReadOnlyList<Uri> Sources, Uri? Poster);

/// <summary>What was found on one web page.</summary>
public sealed record GalleryPage(Uri Address, string Title)
{
    public List<AlbumLink> Albums { get; init; } = [];
    public List<WebImage> Images { get; init; } = [];
    public List<WebVideo> Videos { get; init; } = [];
    /// <summary>Videos that aren't plain files: streamed in pieces, or in another site's player.</summary>
    public List<Uri> OtherVideos { get; init; } = [];
    /// <summary>The page's most important image.</summary>
    public WebImage? Main { get; init; }
    /// <summary>Pictures that belong to the page and not to the album, such as visitor counters and profile pictures.</summary>
    public HashSet<string> Extras { get; init; } = [];
    public Uri? Next { get; init; }
}
