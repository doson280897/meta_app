namespace MetaApp.Tools.Albums;

/// <summary>Reads pages from their site into the database.</summary>
public static class AlbumUpdater
{
    private const int MostPages = 50;
    /// <summary>Goes up when pages are understood better, so saved ones are looked at again.</summary>
    public const int ReaderVersion = 2;

    private static readonly Dictionary<Uri, Task<SavedPage>> Reading = [];

    /// <summary>Reads an album before it is opened, with its first previews. Problems are shown only if it is opened.</summary>
    public static async Task PrepareAsync(Uri album, string title)
    {
        if (Reading.Count >= 2 || Reading.ContainsKey(album) || AlbumLibrary.Load(album) is not null) return;
        try
        {
            var page = await ReadAsync(album, title, true, CancellationToken.None);
            await Task.WhenAll(page.Images.Take(8).Select(i => WebGallery.ThumbnailAsync(i.Thumbnail, page.Address, CancellationToken.None)));
        }
        catch (GalleryException) { }
    }

    /// <summary>Reads a page that isn't in the database yet. Use from the UI thread.</summary>
    public static Task<SavedPage> ReadAsync(Uri address, string? title, bool insideAlbum, CancellationToken token)
    {
        if (!Reading.TryGetValue(address, out var reading)) Reading[address] = reading = Read();
        return reading.WaitAsync(token);

        async Task<SavedPage> Read()
        {
            await Task.Yield(); // Let the caller store the task first.
            try { return await ReadFromSiteAsync(address, title, insideAlbum, CancellationToken.None); }
            finally { Reading.Remove(address); }
        }
    }

    private static async Task<SavedPage> ReadFromSiteAsync(Uri address, string? title, bool insideAlbum, CancellationToken token)
    {
        var fresh = await WebGallery.OpenAsync(address, insideAlbum, token);
        var page = new SavedPage
        {
            Requested = address, Address = fresh.Address, Title = title ?? fresh.Title, InsideAlbum = insideAlbum,
            Albums = fresh.Albums, Images = fresh.Images, Videos = fresh.Videos, OtherVideos = [.. fresh.OtherVideos], Version = ReaderVersion, Extras = fresh.Extras, Next = fresh.Next, Checked = DateTime.UtcNow,
        };
        if (page.Albums.Count + page.Images.Count + page.Videos.Count + page.OtherVideos.Count > 0) AlbumLibrary.Save(page);
        return page;
    }

    /// <summary>Looks for additions. New albums go first, and new images go last so their numbers stay the same.</summary>
    /// <returns>How many albums, and how many images and videos, were added.</returns>
    /// <param name="full">Read every page to the end, instead of stopping at the first one without anything new.</param>
    public static async Task<(int Albums, int Images)> RefreshAsync(SavedPage page, CancellationToken token, bool full = false)
    {
        await page.Reading.WaitAsync(token);
        try { return await RefreshOneAsync(page, token, full); }
        finally { page.Reading.Release(); }
    }

    private static async Task<(int Albums, int Images)> RefreshOneAsync(SavedPage page, CancellationToken token, bool full)
    {
        var known = page.Albums.Select(a => a.Address).ToHashSet();
        var knownImages = page.Images.Select(AlbumLibrary.ImageKey).ToHashSet();
        var albums = new List<AlbumLink>();
        var images = new List<WebImage>();
        var read = new HashSet<Uri>();
        // Items on pages that weren't loaded before belong to the list, but aren't new.
        var later = new List<AlbumLink>();
        var (videos, rest, laterFiles) = (0, false, 0);
        Uri? next = page.Requested;
        // New albums can fill more than one page, so continue until a page has nothing new.
        for (var i = 0; i < (full ? 2000 : MostPages) && next is not null && read.Add(next); i++)
        {
            var fresh = full ? await PatientlyAsync(() => WebGallery.OpenAsync(next, page.InsideAlbum, token), token)
                : await WebGallery.OpenAsync(next, page.InsideAlbum, token);
            var before = albums.Count + images.Count + videos;
            page.Extras.UnionWith(fresh.Extras);
            var files = images.Count + videos;
            rest |= next == page.Next;
            videos += AddVideos(page, fresh);
            (rest ? later : albums).AddRange(fresh.Albums.Where(a => known.Add(a.Address)));
            images.AddRange(fresh.Images.Where(m => knownImages.Add(AlbumLibrary.ImageKey(m))));
            if (rest) laterFiles += images.Count + videos - files;
            if (albums.Count + images.Count + videos == before && !full) break;
            next = fresh.Next;
        }
        if (full && (next is null || read.Contains(next))) page.Next = null; // Everything was read.
        page.Albums.InsertRange(0, albums);
        page.Albums.AddRange(later);
        page.Images.AddRange(images);
        page.Images.RemoveAll(m => page.Extras.Contains(AlbumLibrary.ImageKey(m)));
        page.Version = ReaderVersion;
        if (!page.InsideAlbum) page.New.UnionWith(albums.Select(a => a.Address));
        page.Checked = DateTime.UtcNow;
        AlbumLibrary.Save(page);
        return (albums.Count, images.Count + videos - laterFiles);
    }

    /// <summary>What a check found so far.</summary>
    public sealed class CheckResult
    {
        public int NewAlbums, Albums, Done, FirstRead, Failed;
        /// <summary>Known albums with more images than before.</summary>
        public List<(string Title, int Images)> Updated { get; } = [];
        public string Problem = "";
        public int NewImages => Updated.Sum(u => u.Images);
    }

    /// <summary>Reads a whole list and every album in it, to find new albums and new images. Use from the UI thread.</summary>
    public static async Task CheckAsync(SavedPage page, CheckResult result, Action progress, CancellationToken token)
    {
        progress();
        var (albums, images) = await RefreshAsync(page, token, full: true);
        result.NewAlbums = albums;
        if (page.Albums.Count == 0)
        {
            if (images > 0) result.Updated.Add((page.Name, images));
            if (!AlbumDownloader.IsWaiting(page.Requested)) AlbumLibrary.NoteAdditions(page);
            return;
        }
        // Downloaded albums first, because they matter most if the check is stopped.
        var waiting = new Queue<AlbumLink>(page.Albums.OrderByDescending(a => AlbumLibrary.FindDownload(a.Address) is not null));
        result.Albums = waiting.Count;
        progress();
        var changed = false;
        async Task Worker()
        {
            while (!page.Removed && waiting.TryDequeue(out var album))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (AlbumLibrary.Load(album.Address) is { } known)
                    {
                        var (_, added) = await RefreshAsync(known, token, full: true);
                        if (added > 0)
                        {
                            result.Updated.Add((ShortName.Show(album.Title, album.Address), added));
                            page.NewImages[album.Address.AbsoluteUri] = page.NewImages.GetValueOrDefault(album.Address.AbsoluteUri) + added;
                            changed = true;
                        }
                        // A running download counts them itself.
                        if (!AlbumDownloader.IsWaiting(album.Address)) AlbumLibrary.NoteAdditions(known);
                    }
                    else
                    {
                        await PatientlyAsync(() => ReadAsync(album.Address, album.Title, true, token), token);
                        result.FirstRead++;
                    }
                }
                catch (GalleryException e)
                {
                    result.Failed++;
                    result.Problem = $"{ShortName.Show(album.Title, album.Address)}: {e.Message}";
                }
                result.Done++;
                progress();
            }
        }
        try { await Task.WhenAll(Enumerable.Range(0, Math.Clamp(Core.AppSettings.Current.DownloadsAtOnce / 2, 1, 6)).Select(_ => Worker())); }
        finally { if (changed) AlbumLibrary.Save(page); }
    }

    /// <summary>Tries a few times when the site is busy.</summary>
    public static async Task<T> PatientlyAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        for (var tries = 1; ; tries++)
        {
            try { return await action(); }
            catch (GalleryException e) when (e.Temporary && tries < 4)
            {
                await Task.Delay(AlbumDownloader.Pause(e, tries), token);
            }
        }
    }

    /// <returns>How many videos were added.</returns>
    private static int AddVideos(SavedPage page, GalleryPage fresh)
    {
        page.OtherVideos.UnionWith(fresh.OtherVideos);
        var known = page.Videos.Select(AlbumLibrary.VideoKey).ToHashSet();
        var added = fresh.Videos.Where(v => known.Add(AlbumLibrary.VideoKey(v))).ToList();
        page.Videos.AddRange(added);
        return added.Count;
    }

    /// <summary>Reads the following page of a list or album.</summary>
    /// <returns>False when there was nothing more.</returns>
    public static async Task<bool> ReadNextAsync(SavedPage page, bool forAlbums, CancellationToken token)
    {
        await page.Reading.WaitAsync(token);
        try { return await ReadNextOneAsync(page, forAlbums, token); }
        finally { page.Reading.Release(); }
    }

    private static async Task<bool> ReadNextOneAsync(SavedPage page, bool forAlbums, CancellationToken token)
    {
        var known = page.Albums.Select(a => a.Address).ToHashSet();
        var knownImages = page.Images.Select(AlbumLibrary.ImageKey).ToHashSet();
        var read = new HashSet<Uri> { page.Address, page.Requested };
        // When a site adds albums, its pages shift and can repeat what we have. Skip over a few of those.
        for (var repeats = 0; page.Next is { } next && repeats < 5; repeats++)
        {
            if (!read.Add(next))
            {
                page.Next = null;
                break;
            }
            var more = await WebGallery.OpenAsync(next, !forAlbums, token);
            if (more.Albums.Count + more.Images.Count + more.Videos.Count == 0)
            {
                // Busy sites sometimes send an empty page. Look again before taking it as the end.
                await Task.Delay(1500, token);
                more = await WebGallery.OpenAsync(next, !forAlbums, token);
            }
            page.Next = more.Next;
            page.Extras.UnionWith(more.Extras);
            var albums = more.Albums.Where(a => known.Add(a.Address)).ToList();
            var images = more.Images.Where(m => knownImages.Add(AlbumLibrary.ImageKey(m))).ToList();
            page.Albums.AddRange(albums);
            page.Images.AddRange(images);
            var videos = AddVideos(page, more);
            if ((forAlbums ? albums.Count : images.Count + videos) == 0) continue;
            if (page.Next is null) AlbumLibrary.Save(page);
            else AlbumLibrary.SaveSoon(page);
            return true;
        }
        page.Next = null;
        AlbumLibrary.Save(page);
        return false;
    }
}
