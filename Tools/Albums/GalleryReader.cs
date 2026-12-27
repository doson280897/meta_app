using System.Text;
using System.Text.RegularExpressions;

namespace MetaApp.Tools.Albums;

/// <summary>Works out which parts of a web page are albums and which are images.</summary>
internal sealed partial class GalleryReader
{
    private const string ImageTypes = "jpe?g|jfif|png|webp|gif|avif|bmp|tiff?";

    [GeneratedRegex(@"\.(" + ImageTypes + @")$", RegexOptions.IgnoreCase)]
    private static partial Regex ImageFile();
    private const string VideoTypes = "mp4|m4v|webm|mov|mkv|avi|wmv|flv|mpe?g|ogv|3gp";

    [GeneratedRegex(@"\.(" + VideoTypes + @")$", RegexOptions.IgnoreCase)]
    private static partial Regex VideoFile();
    [GeneratedRegex(@"\.(m3u8|mpd)$", RegexOptions.IgnoreCase)]
    private static partial Regex StreamFile();
    [GeneratedRegex(@"(^|\.)(youtube(-nocookie)?\.com|youtu\.be|vimeo\.com|dailymotion\.com|streamable\.com|bilibili\.com|facebook\.com|ok\.ru)$", RegexOptions.IgnoreCase)]
    private static partial Regex PlayerSite();
    [GeneratedRegex("""["'`]([^"'`\s<>\\]+\.(?:""" + VideoTypes + """|m3u8|mpd)(?:\?[^"'`\s<>\\]*)?)["'`]""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptVideo();
    [GeneratedRegex(@"[-_.]?(2160|1440|1080|720|540|480|360|240)p?(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Quality();

    [GeneratedRegex(@"(^|[/_.-])(logo|icon|favicon|avatar|sprite|spacer|pixel|blank|loading|loader|placeholder|emoji|button|captcha|badge|flag|gravatar)s?([/_.-]|\d|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Decoration();
    /// <summary>Invisible pictures that count visitors.</summary>
    [GeneratedRegex(@"(^|\.)(mc\.yandex\.(ru|com)|google-analytics\.com|googletagmanager\.com|doubleclick\.net|scorecardresearch\.com|quantserve\.com|statcounter\.com|histats\.com|yadro\.ru|top-fwz1\.mail\.ru|pixel\.wp\.com|stats\.wp\.com|clarity\.ms|hm\.baidu\.com|cnzz\.com|51\.la)$|^(www\.)?facebook\.com/tr", RegexOptions.IgnoreCase)]
    private static partial Regex Counter();
    [GeneratedRegex(@"(^|[\s_-])(avatar|gravatar|emoji|smiley|custom-logo|site-logo|header[-_]logo)", RegexOptions.IgnoreCase)]
    private static partial Regex ExtraClass();
    [GeneratedRegex(@"(left|top|text-indent)\s*:\s*-\d{4,}", RegexOptions.IgnoreCase)]
    private static partial Regex OffScreen();

    [GeneratedRegex("""url\(\s*["']?([^"')]+)["']?\s*\)""", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrl();
    [GeneratedRegex("""(?:["']?([\w-]+)["']?\s*:\s*)?["'`]([^"'`\s<>\\]+\.(?:""" + ImageTypes + """)(?:\?[^"'`\s<>\\]*)?)["'`]""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptImage();
    [GeneratedRegex("thumb|small|preview|icon|poster|avatar|logo|tiny", RegexOptions.IgnoreCase)]
    private static partial Regex SmallName();
    [GeneratedRegex(@"([?&/](page|p|pg|paged|offset|start)[=/-]?\d+)|[-_/]\d+(\.\w+)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex PageNumber();
    [GeneratedRegex(@"-\d{2,4}x\d{2,4}(?=\.\w+(\?|$))")]
    private static partial Regex WordPressSize();
    [GeneratedRegex(@"/thumb/(.+?\.(?:" + ImageTypes + @"))/[^/]+$", RegexOptions.IgnoreCase)]
    private static partial Regex MediaWikiSize();
    [GeneratedRegex(@"/s\d{2,4}(-[a-z]+)*/")]
    private static partial Regex BloggerSize();
    /// <summary>Between the pictures of a srcset. Their addresses can have commas too.</summary>
    [GeneratedRegex(@",\s+|,(?=https?:|/)")]
    private static partial Regex NextSize();
    [GeneratedRegex(@"\.\w{2,5}$")]
    internal static partial Regex Extension();
    [GeneratedRegex(@"[^/]+/?$")]
    private static partial Regex LastPart();
    [GeneratedRegex(@"\d+")]
    private static partial Regex Numbers();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static readonly HashSet<string> NextWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "next", "next page", "›", "»", ">", ">>", "→", "older", "older posts", "older entries", "more", "load more",
        "trang sau", "tiếp", "tiếp theo", "sau", "xem thêm", "下一页", "下一頁", "次へ", "siguiente", "suivant", "weiter",
    };
    private static readonly string[] FullSizeNames =
        ["data-full", "data-fullsize", "data-full-src", "data-zoom-image", "data-zoom-src", "data-large", "data-large-src",
         "data-large_image", "data-hi-res-src", "data-orig-file", "data-original", "data-image"];
    private static readonly string[] LazyNames =
        ["data-src", "data-lazy-src", "data-lazy", "data-original", "data-url", "data-echo", "data-thumb"];

    /// <param name="Kind">The style of the picture, without numbers. Pictures of one gallery share it.</param>
    private sealed record Picture(string Title, List<Uri> Sources, Uri Thumbnail, string Kind = "");

    private sealed class Link
    {
        public required Uri Address;
        public string Title = "";
        public bool Next;
        public readonly StringBuilder Text = new();
        public Picture? Picture;
    }

    private readonly Uri address;
    private readonly string site, ownKey;
    private readonly bool insideAlbum;
    private Uri root;
    private readonly List<Link> links = [];
    private readonly List<WebImage> images = [];
    private readonly HashSet<string> seen = [];
    private readonly List<WebVideo> videos = [];
    private readonly List<Uri> otherVideos = [];
    private string shareVideo = "";
    private readonly List<string> scripts = [];
    private readonly StringBuilder title = new();
    private string shareTitle = "", shareImage = "";
    private Uri? next;
    private WebImage? firstLinkedFile;
    private readonly HashSet<string> extras = [];
    /// <summary>Tiny pictures that don't link to a larger one.</summary>
    private readonly HashSet<string> tiny = [];

    private GalleryReader(Uri address, bool insideAlbum) =>
        (this.address, root, site, ownKey, this.insideAlbum) = (address, address, Site(address), WithoutFragment(address), insideAlbum);

    /// <param name="insideAlbum">True when the page was opened from an album list.</param>
    public static GalleryPage Read(string text, Uri address, bool insideAlbum)
    {
        var reader = new GalleryReader(address, insideAlbum);
        if (text.TrimStart() is ['{' or '[', ..]) reader.scripts.Add(text);
        else reader.ReadHtml(text);
        return reader.Finish();
    }

    public static bool IsImageFile(Uri address) => ImageFile().IsMatch(address.AbsolutePath);

    public static bool IsVideoFile(Uri address) => VideoFile().IsMatch(address.AbsolutePath);

    /// <summary>One video element, which can list the same video in several sizes.</summary>
    private sealed record Player(string Title, Uri? Poster, bool Skip)
    {
        public readonly List<(Uri Address, int Quality)> Sources = [];
    }

    private static int QualityOf(string text) => Quality().Match(text) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;

    private void AddPlayer(Player? player)
    {
        if (player is null || player.Skip || player.Sources.Count == 0) return;
        List<Uri> files = [.. player.Sources.Where(s => !StreamFile().IsMatch(s.Address.AbsolutePath))
            .OrderByDescending(s => s.Quality).Select(s => s.Address).Distinct()];
        if (files.Count > 0) AddVideo(player.Title, files, player.Poster);
        else AddOther(player.Sources[0].Address);
    }

    private void AddVideo(string text, List<Uri> sources, Uri? poster)
    {
        if (!seen.Add(sources[0].AbsoluteUri)) return;
        var name = Clean(text);
        videos.Add(new WebVideo(name.Length > 0 ? name : NameFrom(sources[0]), sources, poster));
    }

    private void AddOther(Uri video)
    {
        if (seen.Add(video.AbsoluteUri)) otherVideos.Add(video);
    }

    private void AddScriptVideos()
    {
        var found = new List<Uri>();
        foreach (var script in scripts)
        {
            var text = script.Replace("\\/", "/").Replace("\\u002F", "/", StringComparison.OrdinalIgnoreCase).Replace("\\u0026", "&");
            foreach (Match match in ScriptVideo().Matches(text))
                if (Resolve(match.Groups[1].Value) is { } video) found.Add(video);
        }
        // The same name with another size is the same video.
        foreach (var same in found.Distinct().Where(v => IsVideoFile(v)).GroupBy(v => Quality().Replace(v.AbsolutePath, "")))
            AddVideo("", [.. same.OrderByDescending(v => QualityOf(v.AbsolutePath))], null);
        if (videos.Count == 0)
            foreach (var stream in found.Where(v => StreamFile().IsMatch(v.AbsolutePath))) AddOther(stream);
    }

    private void ReadHtml(string html)
    {
        Player? player = null;
        Link? link = null;
        var inTitle = false;
        var pictureSizes = "";
        foreach (var part in HtmlScanner.Scan(html))
        {
            switch (part.Tag)
            {
                case "":
                    if (inTitle) title.Append(part.Text);
                    link?.Text.Append(part.Text);
                    break;
                case "title":
                    inTitle = !part.Closing && title.Length == 0;
                    break;
                case "base" when Resolve(part["href"]) is { } newRoot:
                    root = newRoot;
                    break;
                case "meta":
                    var name = part["property"] + part["name"];
                    if (name is "og:image" or "twitter:image" && shareImage.Length == 0) shareImage = part["content"];
                    if (name is "og:video" or "og:video:url" or "og:video:secure_url" && shareVideo.Length == 0) shareVideo = part["content"];
                    if (name == "og:title") shareTitle = part["content"];
                    break;
                case "link" when part["rel"].Contains("next", StringComparison.OrdinalIgnoreCase):
                    TryNext(Resolve(part["href"]));
                    break;
                case "script" when !part.Closing:
                    scripts.Add(part.Text);
                    break;
                case "a":
                    if (link is not null) links.Add(link);
                    link = null;
                    if (!part.Closing && Resolve(part["href"]) is { } target)
                    {
                        link = new Link
                        {
                            Address = target,
                            Title = part["title"].Length > 0 ? part["title"] : part["aria-label"],
                            Next = (part["rel"] + " " + part["class"]).Split(' ', '-', '_').Contains("next"),
                        };
                        link.Picture = FromBackground(part);
                    }
                    break;
                case "picture":
                    pictureSizes = "";
                    break;
                case "video":
                    AddPlayer(player);
                    player = null;
                    if (part.Closing) break;
                    // Inside a link to another page it is only that page's preview.
                    player = new Player(part["title"].Length > 0 ? part["title"] : part["aria-label"], Resolve(part["poster"]),
                        link is not null && !IsVideoFile(link.Address));
                    foreach (var value in new[] { part["src"], part["data-src"] })
                        if (Resolve(value) is { } video) player.Sources.Add((video, QualityOf(value)));
                    break;
                case "iframe" when !part.Closing:
                    if (Resolve(part["src"].Length > 0 ? part["src"] : part["data-src"]) is { } frame && PlayerSite().IsMatch(frame.Host)) AddOther(frame);
                    break;
                case "source" when player is not null:
                    if (Resolve(part["src"].Length > 0 ? part["src"] : part["data-src"]) is { } source)
                        player.Sources.Add((source, new[] { part["size"], part["res"], part["label"], part["title"], source.AbsolutePath }
                            .Select(QualityOf).FirstOrDefault(q => q > 0)));
                    break;
                case "source":
                    pictureSizes = Combine(pictureSizes, part["srcset"], part["data-srcset"]);
                    break;
                case "img" or "amp-img":
                    Add(FromImage(part, pictureSizes), link);
                    pictureSizes = "";
                    break;
                default:
                    if (!part.Closing) Add(FromBackground(part), link);
                    break;
            }
        }
        if (link is not null) links.Add(link);
        AddPlayer(player);
    }

    private void Add(Picture? picture, Link? link)
    {
        if (picture is null) return;
        if (link is null) AddImage(picture.Title, picture.Sources, picture.Thumbnail);
        else link.Picture ??= picture;
    }

    private Picture? FromImage(HtmlPart tag, string pictureSizes)
    {
        if (OffScreen().IsMatch(tag["style"]) || ExtraClass().IsMatch(tag["class"]) || IsCounter(Resolve(tag["src"])))
        {
            foreach (var name in LazyNames.Append("src"))
                if (Resolve(tag[name]) is { } extra) extras.Add(extra.AbsoluteUri);
            return null;
        }
        _ = int.TryParse(tag["width"], out var width);
        _ = int.TryParse(tag["height"], out var height);
        if (int.TryParse(tag["width"], out _) && int.TryParse(tag["height"], out _)
            && width < 80 && height < 80) return null;

        var sources = new List<Uri>();
        foreach (var name in FullSizeNames) AddSource(sources, tag[name]);
        var sizes = Sizes(Combine(tag["data-srcset"], tag["data-lazy-srcset"], tag["srcset"], pictureSizes));
        var shown = LazyNames.Select(n => tag[n]).Append(tag["src"])
            .Select(Resolve).FirstOrDefault(u => u is not null && !IsDecoration(u));
        if (shown is not null)
            foreach (var larger in LargerVersions(shown)) AddSource(sources, larger);
        if (sizes.Count > 0) AddSource(sources, sizes[^1]);
        if (shown is null && sources.Count == 0) return null;
        // A small size from the list is quicker to load for the grid.
        var thumbnail = sizes.Count > 1 ? Resolve(sizes[Math.Min(1, sizes.Count - 1)]) : null;
        thumbnail ??= shown ?? sources[^1];
        if (shown is not null) AddSource(sources, shown.AbsoluteUri);
        if (sources.Count == 1 && width is > 0 and <= 150 && height is > 0 and <= 150) tiny.Add(sources[0].AbsoluteUri);
        return new Picture(tag["alt"].Length > 0 ? tag["alt"] : tag["title"], sources, thumbnail, Numbers().Replace(tag["class"], "#"));
    }

    private Picture? FromBackground(HtmlPart tag)
    {
        var value = Combine(tag["data-bg"], tag["data-background"], tag["data-background-image"]).Trim(',', ' ');
        if (value.Length == 0 && tag["style"].Contains("background", StringComparison.OrdinalIgnoreCase)
            && CssUrl().Match(tag["style"]) is { Success: true } css) value = css.Groups[1].Value;
        if (value.Length == 0) return null;
        if (CssUrl().Match(value) is { Success: true } inner) value = inner.Groups[1].Value;
        return Resolve(value) is { } found && !IsDecoration(found)
            ? new Picture(tag["title"], [.. LargerVersions(found).Select(Resolve).OfType<Uri>(), found], found)
            : null;
    }

    /// <summary>Guesses the original's address from common thumbnail names. Wrong guesses are skipped when loading.</summary>
    private static IEnumerable<string> LargerVersions(Uri thumbnail)
    {
        var text = thumbnail.AbsoluteUri;
        string[] guesses =
        [
            MediaWikiSize().Replace(text, "/$1"),
            WordPressSize().Replace(text, ""),
            BloggerSize().Replace(text, "/s0/"),
        ];
        return guesses.Where(g => g != text).Distinct();
    }

    private static List<string> Sizes(string list) =>
        [.. NextSize().Split(list).Select(entry => entry.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length > 0)
            .Select(p => (Address: p[0].TrimEnd(','), Size: p.Length > 1 && double.TryParse(p[^1].TrimEnd('w', 'x', ','),
                System.Globalization.CultureInfo.InvariantCulture, out var size) ? size : 1))
            .OrderBy(p => p.Size).Select(p => p.Address)];

    private static string Combine(params string[] lists) => string.Join(", ", lists.Where(l => l.Length > 0));

    private void AddSource(List<Uri> sources, string value)
    {
        if (Resolve(value) is { } found && !IsDecoration(found) && !sources.Contains(found)) sources.Add(found);
    }

    private static bool IsCounter(Uri? image) => image is { IsFile: false } && (Counter().IsMatch(image.Host) || Counter().IsMatch(image.Host + image.AbsolutePath));

    private static bool IsDecoration(Uri image) =>
        IsCounter(image) ||
        image.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || Decoration().IsMatch(image.AbsolutePath);

    private Uri? Resolve(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith('#')) return null;
        if (!Uri.TryCreate(root, value.Trim(), out var result)) return null;
        // A page on the web must not reach files on this PC.
        return result.Scheme is "http" or "https" || (result.IsFile && address.IsFile) ? result : null;
    }

    private void TryNext(Uri? target)
    {
        if (next is null && target is not null && SameSite(target) && WithoutFragment(target) != ownKey
            && PageNumber().IsMatch(target.PathAndQuery)) next = target;
    }

    private bool SameSite(Uri other) => string.Equals(Site(other), site, StringComparison.OrdinalIgnoreCase);

    private static string Site(Uri uri)
    {
        var labels = uri.Host.Split('.');
        if (labels.Length < 3 || uri.HostNameType is not UriHostNameType.Dns) return uri.Host;
        return string.Join('.', labels[^(labels[^2].Length <= 3 ? 3 : 2)..]); // example.co.uk needs three.
    }

    private static string WithoutFragment(Uri uri) => uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);

    private static string Clean(string text) => Spaces().Replace(text, " ").Trim();

    private static string NameFrom(Uri uri)
    {
        var last = Uri.UnescapeDataString(uri.Segments.Length > 0 ? uri.Segments[^1].Trim('/') : "");
        var name = Clean(Extension().Replace(last, "").Replace('-', ' ').Replace('_', ' '));
        return name.Length > 0 ? name : uri.Host;
    }

    private WebImage? AddImage(string text, List<Uri> sources, Uri thumbnail, Uri? page = null)
    {
        if (!seen.Add((page ?? sources[0]).AbsoluteUri)) return null;
        var name = Clean(text);
        var image = new WebImage(name.Length > 0 ? name : NameFrom(page ?? sources[0]), sources, thumbnail, page);
        images.Add(image);
        return image;
    }

    private GalleryPage Finish()
    {
        var albums = new Dictionary<string, AlbumLink>();
        var titles = new Dictionary<string, string>();
        var pageLinks = new List<Link>();
        foreach (var link in links)
        {
            var text = Clean(link.Text.ToString());
            if (IsImageFile(link.Address))
            {
                // Some sites link a page whose name ends in .jpg, so the shown image stays as a fallback.
                List<Uri> sources = [link.Address, .. (link.Picture?.Sources ?? []).Where(s => s != link.Address)];
                var added = AddImage(link.Picture?.Title is { Length: > 0 } alt ? alt : text, sources,
                    link.Picture?.Thumbnail ?? link.Address);
                firstLinkedFile ??= added;
                continue;
            }
            if (IsVideoFile(link.Address))
            {
                AddVideo(link.Title.Length > 0 ? link.Title : text, [link.Address], link.Picture?.Thumbnail);
                continue;
            }
            if (link.Next || NextWords.Contains(text.Trim(' ', '»', '›', '→', '>')) || NextWords.Contains(text) || NextWords.Contains(link.Title))
                TryNext(link.Address);
            if (!SameSite(link.Address) || link.Address.AbsolutePath == "/" && link.Address.Query.Length == 0) continue;
            var key = WithoutFragment(link.Address);
            if (key == ownKey) continue;
            pageLinks.Add(link);
            var hint = Clean(link.Title);
            var best = text.Length < 2 || text.EndsWith("...") || text.EndsWith('…') ? (hint.Length > 0 ? hint : text) : text;
            if (best.Length > titles.GetValueOrDefault(key, "").Length) titles[key] = best;
        }
        foreach (var link in pageLinks.Where(l => l.Picture is not null))
        {
            var key = WithoutFragment(link.Address);
            var name = titles.GetValueOrDefault(key) ?? "";
            if (name.Length == 0) name = Clean(link.Picture!.Title);
            albums.TryAdd(key, new AlbumLink(name.Length > 0 ? name : NameFrom(link.Address), link.Address, link.Picture!.Thumbnail));
        }
        var albumPictures = pageLinks.Where(l => l.Picture is not null).ToList();

        // Inside an album, thumbnails that each open a page usually are the album's images.
        if (insideAlbum && images.Count < 3 && albums.Count >= 3)
        {
            var others = OtherAlbums(albumPictures, pageLinks);
            extras.UnionWith(others.Select(l => l.Address.AbsoluteUri));
            foreach (var link in albumPictures.Except(others)) AddImage(link.Picture!.Title, link.Picture.Sources, link.Picture.Thumbnail, link.Address);
            // The cover above the images is often one of them.
            var shown = images.Where(m => m.ViewPage is not null).SelectMany(m => m.Sources).ToHashSet();
            extras.UnionWith(images.Where(m => m.ViewPage is null && m.Sources.Any(shown.Contains)).Select(m => m.Sources[0].AbsoluteUri));
            albums.Clear();
        }
        if (images.Count < 3) AddScriptImages();
        if (videos.Count == 0) AddScriptVideos();
        if (videos.Count == 0 && Resolve(shareVideo) is { } sharedVideo && IsVideoFile(sharedVideo)) AddVideo(shareTitle, [sharedVideo], Resolve(shareImage));
        // Lists without covers, such as folders on a file server.
        if (albums.Count < 2 && images.Count + videos.Count == 0)
        {
            var group = pageLinks.Where(l => titles.ContainsKey(WithoutFragment(l.Address)) && !address.AbsolutePath.StartsWith(l.Address.AbsolutePath))
                .GroupBy(l => LastPart().Replace(l.Address.AbsolutePath, "") + (l.Address.AbsolutePath.EndsWith('/') ? "/" : ""))
                .OrderByDescending(g => g.Count()).FirstOrDefault();
            foreach (var link in group ?? Enumerable.Empty<Link>())
            {
                var key = WithoutFragment(link.Address);
                albums.TryAdd(key, new AlbumLink(titles[key].TrimEnd('/'), link.Address, null));
            }
        }
        if (images.Count + videos.Count == 0 && albums.Count == 0 && Resolve(shareImage) is { } shared) AddImage(shareTitle, [shared], shared);

        // The same profile picture is often shown twice, and only one of them says what it is.
        // Tiny pictures are only left out next to real ones, in case a page has nothing else.
        var small = images.Where(m => m.ViewPage is null && tiny.Contains(m.Sources[0].AbsoluteUri)).ToList();
        if (images.Count - small.Count >= 3) extras.UnionWith(small.Select(m => m.Sources[0].AbsoluteUri));
        images.RemoveAll(m => m.ViewPage is null && extras.Contains(m.Sources[0].AbsoluteUri));

        var main = firstLinkedFile
            ?? (Resolve(shareImage) is { } cover && !IsDecoration(cover) ? new WebImage(shareTitle, [cover], cover) : images.FirstOrDefault());
        var pageTitle = Clean(shareTitle.Length > 0 ? shareTitle : title.ToString());
        return new GalleryPage(address, pageTitle.Length > 0 ? pageTitle : NameFrom(address))
        {
            Albums = [.. albums.Values], Images = images, Videos = videos, OtherVideos = otherVideos, Main = main, Next = next, Extras = extras,
        };
    }

    /// <summary>Finds the covers of other albums, such as "related" ones, between the images of this album.
    /// They look different and have a title, while the images have none.</summary>
    private static List<Link> OtherAlbums(List<Link> pictures, List<Link> all)
    {
        var titled = all.Where(l => Clean(l.Text.ToString()).Length >= 2).Select(l => WithoutFragment(l.Address)).ToHashSet();
        var kinds = pictures.GroupBy(l => l.Picture!.Kind)
            .Select(g => (Links: g.ToList(), Pages: g.Select(l => WithoutFragment(l.Address)).ToHashSet())).ToList();
        var most = kinds.Where(k => !k.Pages.Overlaps(titled)).Select(k => k.Pages.Count).DefaultIfEmpty().Max();
        return most < 3 ? [] : [.. kinds.Where(k => k.Pages.Count <= Math.Max(most, 12) && k.Pages.IsSubsetOf(titled)).SelectMany(k => k.Links)];
    }

    /// <summary>The address of the original when it is certain, because the page shows a size that WordPress made from it.</summary>
    public static Uri? Original(WebImage image) =>
        image.Sources.Skip(1).Append(image.Thumbnail).Any(s => s != image.Sources[0] && WordPressSize().Replace(s.AbsoluteUri, "") == image.Sources[0].AbsoluteUri)
            ? image.Sources[0] : null;

    private void AddScriptImages()
    {
        var found = new List<(string Name, Uri Address)>();
        foreach (var script in scripts)
        {
            var text = script.Replace("\\/", "/").Replace("\\u002F", "/", StringComparison.OrdinalIgnoreCase).Replace("\\u0026", "&");
            foreach (Match match in ScriptImage().Matches(text))
                if (Resolve(match.Groups[2].Value) is { } image && !IsDecoration(image)) found.Add((match.Groups[1].Value, image));
        }
        var full = found.Where(f => !SmallName().IsMatch(f.Name)).ToList();
        foreach (var (_, image) in full.Count > 0 ? full : found) AddImage("", [image], image);
    }
}
