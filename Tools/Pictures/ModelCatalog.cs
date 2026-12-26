using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using MetaApp.Core;

namespace MetaApp.Tools.Pictures;

/// <summary>A file on the internet with its known content.</summary>
internal sealed record WebFile(string Name, Uri Address, long Size, string Sha256);

/// <summary>The same picture model, saved with more or less exact numbers. More exact is larger and nearer to the original.</summary>
internal sealed record ModelVersion(WebFile File)
{
    /// <summary>Such as "Q4_K".</summary>
    public string Name { get; } = ModelCatalog.VersionName().Match(File.Name) is { Success: true } match ? match.Value.ToUpperInvariant() : File.Name;
}

internal enum Fit
{
    /// <summary>The whole model works on the graphics card.</summary>
    Whole,
    /// <summary>The graphics card gets the model piece by piece.</summary>
    Pieces,
    /// <summary>The processor does the work.</summary>
    Processor,
    No,
}

/// <summary>What there is to download, read from the place where the models are published, so new versions need no new app.</summary>
internal static partial class ModelCatalog
{
    private const string Host = "https://huggingface.co/";
    /// <summary>Z-Image Turbo: realistic, needs only 8 steps, and free for any use (Apache 2.0).</summary>
    private const string PictureModel = "leejet/Z-Image-Turbo-GGUF", TextModel = "unsloth/Qwen3-4B-Instruct-2507-GGUF", Decoder = "Comfy-Org/z_image_turbo";
    public const string ModelName = "Z-Image Turbo";
    public const string Page = Host + "Tongyi-MAI/Z-Image-Turbo";

    [GeneratedRegex(@"(?<=[-_.])Q\d(_[0-9A-Z]+)*(?=\.gguf$)", RegexOptions.IgnoreCase)]
    public static partial Regex VersionName();

    /// <param name="Versions">The smallest first.</param>
    public sealed record Offer(IReadOnlyList<ModelVersion> Versions, WebFile Text, WebFile Decoder);

    public static async Task<Offer> FindAsync(HttpClient web, CancellationToken stop)
    {
        async Task<List<WebFile>> Files(string model) => Read(await web.GetStringAsync($"{Host}api/models/{model}?blobs=true", stop), model);
        var (pictures, texts, decoders) = (Files(PictureModel), Files(TextModel), Files(Decoder));
        await Task.WhenAll(pictures, texts, decoders);
        return new([.. (await pictures).Where(f => VersionName().IsMatch(f.Name)).OrderBy(f => f.Size).Select(f => new ModelVersion(f))],
            (await texts).First(f => f.Name.EndsWith("-Q4_K_M.gguf", StringComparison.OrdinalIgnoreCase)),
            (await decoders).First(f => f.Name.EndsWith("vae/ae.safetensors", StringComparison.Ordinal)));
    }

    /// <summary>Reads the list of files. Each address names the exact state of the page, so the file can't change later.</summary>
    public static List<WebFile> Read(string json, string model)
    {
        using var document = JsonDocument.Parse(json);
        var state = document.RootElement.GetProperty("sha").GetString();
        var files = new List<WebFile>();
        foreach (var file in document.RootElement.GetProperty("siblings").EnumerateArray())
        {
            if (!file.TryGetProperty("lfs", out var lfs) || lfs.ValueKind != JsonValueKind.Object) continue;
            var name = file.GetProperty("rfilename").GetString()!;
            files.Add(new(name, new Uri($"{Host}{model}/resolve/{state}/{name}"), file.GetProperty("size").GetInt64(), lfs.GetProperty("sha256").GetString()!));
        }
        return files;
    }
}
