using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using static Tooliko.Core.Texts;

namespace Tooliko.Core;

/// <summary>A tool as the list describes it, for showing it before it is on this PC.</summary>
public sealed record ListedTool(string Title, string Description, string Icon, string Group);

/// <param name="Load">Where it is on GitHub, compressed. The name contains the checksum, so a file that stays the same isn't downloaded again.</param>
/// <param name="Version">Several tools can bring the same library, and then the newest one is used for all of them. Until 0.4.0 no tools shared one, so it isn't there.</param>
public sealed record ListedFile(string Name, long Size, string Sha256, string Load, long LoadSize, string? Version = null)
{
    [JsonIgnore] public Version Number { get; } = System.Version.TryParse(Version, out var number) ? number : new();
}

/// <summary>One version of a package with one or more tools.</summary>
/// <param name="Id">Its name in file names, such as "Albums".</param>
/// <param name="Api">What it needs from the app, see <see cref="ToolApi"/>.</param>
/// <param name="Vietnamese">The texts of this entry by their English text.</param>
/// <param name="Notes">What's new, with a second part in Vietnamese.</param>
/// <param name="Replaces">The older package whose tools it took over, see <see cref="ToolModule.Replaces"/>.</param>
public sealed record ToolPackage(string Id, string Version, int Api, string Title, IReadOnlyList<ListedTool> Tools, IReadOnlyDictionary<string, string> Vietnamese,
    IReadOnlyList<ListedFile> Files, string Notes, DateTime Published, string? Replaces = null)
{
    [JsonIgnore] public Version Number { get; } = System.Version.TryParse(Version, out var number) ? number : new();
    /// <summary>The DLL with the tools.</summary>
    [JsonIgnore] public string MainFile => $"Tooliko.{Id}.dll";
    [JsonIgnore] public long Size => Files.Sum(f => f.Size);
    /// <summary>The release on GitHub that has its files.</summary>
    [JsonIgnore] public string Tag => $"{Id}-v{Version}";
    /// <summary>It fits this version of the app.</summary>
    [JsonIgnore] public bool Works => Api is >= ToolApi.Oldest and <= ToolApi.Newest;

    /// <summary>The names become parts of paths and addresses, so nothing else is allowed in them.</summary>
    [JsonIgnore] internal bool IsUsable => Id is not null && IdPattern().IsMatch(Id) && VersionPattern().IsMatch(Version ?? "") && Tools is { Count: > 0 } && Files is { Count: > 0 }
        && Files.All(f => FilePattern().IsMatch(f.Name ?? "") && FilePattern().IsMatch(f.Load ?? "") && f.Sha256 is { Length: 64 } && f.Size is > 0 and < 1L << 30) && Files.Any(f => f.Name == MainFile)
        && (Replaces is null || Replaces != Id && IdPattern().IsMatch(Replaces));

    private static Regex IdPattern() => new(@"^[A-Za-z][A-Za-z0-9]{0,39}\z");
    private static Regex VersionPattern() => new(@"^\d{1,5}\.\d{1,5}\.\d{1,5}\z");
    private static Regex FilePattern() => new(@"^[A-Za-z0-9][A-Za-z0-9_-]*(\.[A-Za-z0-9_-]+)+\z");
}

/// <summary>All versions of all packages that are offered, signed by the developer. The app takes nothing from a list with a wrong signature.</summary>
public sealed record ToolList(DateTime Made, IReadOnlyList<ToolPackage> Packages)
{
    private const int MostBytes = 4 << 20;
    /// <summary>What is signed begins with this, so the signature of something else can't be used here.</summary>
    private static ReadOnlySpan<byte> Purpose => "Tooliko tools\n"u8;

    /// <summary>The first line is the signature and the rest is the list.</summary>
    /// <exception cref="InvalidDataException">It isn't a list of the developer.</exception>
    public static ToolList Read(byte[] file) => Read(file, UpdateSignature.Keys);

    internal static ToolList Read(byte[] file, IEnumerable<string> keys)
    {
        var end = Array.IndexOf(file, (byte)'\n');
        if (end < 0 || file.Length > MostBytes || !UpdateSignature.IsSigned([.. Purpose, .. file.AsSpan(end + 1)], Encoding.ASCII.GetString(file, 0, end), keys))
            throw new InvalidDataException(F($"The list of tools isn't used, because its signature is wrong. It may not come from {AppInfo.Author}."));
        return Parse(file.AsSpan(end + 1));
    }

    /// <summary>Reads the list without its signature.</summary>
    public static ToolList Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            var list = JsonSerializer.Deserialize<ToolList>(json);
            if (list?.Packages is null) throw new JsonException();
            // An entry that this version can't use doesn't hide the others.
            return list with { Packages = [.. list.Packages.Where(p => p.IsUsable)] };
        }
        catch (JsonException) { throw new InvalidDataException(T("The list of tools can't be read.")); }
    }

    /// <summary>The list as it gets signed.</summary>
    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Readable);
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
