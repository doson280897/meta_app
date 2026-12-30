using Tooliko.Core;
using System.IO;

namespace Tooliko.Tools.Albums;

/// <summary>The options of the Albums tool.</summary>
public sealed class AlbumSettings
{
    public static AlbumSettings Current => AppSettings.Current.Of<AlbumSettings>("Albums");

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

    /// <summary>Takes the options from a backup, except what belongs to one PC.</summary>
    public void Take(AlbumSettings other)
    {
        (CheckAlbumsOnOpen, KeepLoadingAlbums, DownloadVideos) = (other.CheckAlbumsOnOpen, other.KeepLoadingAlbums, other.DownloadVideos);
        (AlbumUpdateMinutes, AlbumsPerPage, DownloadsAtOnce) = (other.AlbumUpdateMinutes, other.AlbumsPerPage, other.DownloadsAtOnce);
        (AlbumLayout, ShortAlbumNames) = (other.AlbumLayout, other.ShortAlbumNames);
        if (AlbumFolder.Length == 0 && Directory.Exists(other.AlbumFolder)) AlbumFolder = other.AlbumFolder;
    }
}

public enum AlbumLayout { Cards, Grid, Details }
