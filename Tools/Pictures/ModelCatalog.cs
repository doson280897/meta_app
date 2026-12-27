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

/// <summary>A picture model that the app offers beside Z-Image Turbo. After the download it is treated like a model of the user.</summary>
/// <param name="About">One line in English, to be translated.</param>
/// <param name="Card">The memory in GB of the graphics cards that this is made for. 0 when there is only one version for all.</param>
/// <param name="Text">The text encoder that suits such a card. Null uses the usual one.</param>
internal sealed record SuggestedModel(string Name, string About, ModelKind Kind, WebFile File, string Page, int Card = 0, WebFile? Text = null)
{
    public string Path => System.IO.Path.Combine(StudioFolders.PlaceOf(File.Name), File.Name);
    /// <summary>The model as it will be, to know what else it needs and whether it fits this PC.</summary>
    public OwnModel Model
    {
        get
        {
            var (steps, guidance) = ModelFile.Defaults(Kind, File.Name);
            return new(Path, Kind, File.Size, steps, guidance);
        }
    }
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

    /// <summary>What a Qwen-Image 2.1 model needs beside its own file. Its license is for research and non-commercial use.</summary>
    private const string QwenParts = Host + "Comfy-Org/Qwen-Image-2.1/resolve/aacf31a6d48e707f352ecba714cee0680da3479b/";
    public static readonly WebFile QwenText = new("qwen3vl_8b_int8_convrot.safetensors", new(QwenParts + "text_encoders/qwen3vl_8b_int8_convrot.safetensors"),
        9350798360, "8bfd0f6e12abf2d2d697ecc888e5e90b0d6741d6708f05799f53afa560452e8f");
    /// <summary>The same text encoder, smaller and exact. The engine can't use the NVFP4 files that others have.</summary>
    public static readonly WebFile QwenTextSmall = new("qwen3vl_8b_w4a8.safetensors", new(QwenParts + "text_encoders/qwen3vl_8b_w4a8.safetensors"),
        6312105364, "7754425e55e7bea2bfde4dde59a4cc236cb44e5ee9c215ea66ef8d47012824eb");
    public static readonly WebFile QwenTextExact = new("qwen3vl_8b_bf16.safetensors", new(QwenParts + "text_encoders/qwen3vl_8b_bf16.safetensors"),
        17534334616, "68bdc82bc1b66851162ae656225e7e2068166b603db19bd5d5a3b90eb12669a9");
    /// <summary>Makes pictures of Qwen-Image 2.1 look like everyday photos (Apache 2.0). It is the only addition to a model that the app loads.</summary>
    public static readonly WebFile Snapshot = new("casual_snapshot_realism_qwen21.safetensors", new(Host + "kstathop/Casual-Snapshot-Realism/resolve/00964a2cc17fa4feb01aa0873188c8b9d0f19a29/casual_snapshot_realism_qwen21.safetensors"),
        159436480, "a7cabf507a906aad71ac2e39c357d47c80caf00509fa51dd9ffc767d9767f485");
    public static readonly WebFile QwenDecoder = new("qwen_image_2.1_vae_bf16.safetensors", new(QwenParts + "vae/qwen_image_2.1_vae_bf16.safetensors"),
        675509688, "bb21f7473051e1ac368515dd3f2e15cd44d7a11748ee8823e1ddca3e4876b7c9");

    /// <summary>The VAE of SDXL, corrected so that it never makes black pictures (MIT).</summary>
    public static readonly WebFile SdxlDecoder = new("sdxl_vae_fp16_fix.safetensors", new(Host + "madebyollin/sdxl-vae-fp16-fix/resolve/207b116dae70ace3637169f1ddd2434b91b3a8cd/sdxl_vae.safetensors"),
        334641162, "235745af8d86bf4a4c1b5b4f529868b37019a10f7c0b2e79ad0abca3a22bc6e1");

    /// <summary>What FLUX.1 needs beside its own file and the VAE, which is the one of Z-Image (all Apache 2.0).</summary>
    public static readonly WebFile FluxClip = new("clip_l.safetensors", new(Host + "comfyanonymous/flux_text_encoders/resolve/6af2a98e3f615bdfa612fbd85da93d1ed5f69ef5/clip_l.safetensors"),
        246144152, "660c6f5b1abae9dc498ac2d21e1347d2abdb0cf6c0c0c8576cd796491d9a6cdd");
    public static readonly WebFile FluxText = new("t5-v1_1-xxl-encoder-Q8_0.gguf", new(Host + "city96/t5-v1_1-xxl-encoder-gguf/resolve/005a6ea51a7d0b84d677b3e633bb52a8c85a83d9/t5-v1_1-xxl-encoder-Q8_0.gguf"),
        5061584064, "9ec60f6028534b7fe5af439fcb535d75a68592a9ca3fcdeb175ef89e3ee99825");

    /// <summary>The usual language model for prompts, changed by others so that it doesn't refuse ideas (Apache 2.0).</summary>
    public static readonly WebFile FreeWriter = new("Huihui-Qwen3-4B-Instruct-2507-abliterated.Q4_K_M.gguf",
        new(Host + "mradermacher/Huihui-Qwen3-4B-Instruct-2507-abliterated-GGUF/resolve/c9e90669eeb205d5af35c28a3e9983fc9293c2ec/Huihui-Qwen3-4B-Instruct-2507-abliterated.Q4_K_M.gguf"),
        2497281312, "b1324e2f1bd2e0610d591f54f93e38d90b187f69d1f215f4cace349eade678d7");

    public static readonly IReadOnlyList<SuggestedModel> Suggested =
    [
        Qwen(4, "For the smallest graphics cards. Slower, with simpler details",
            new("qwen_image_2.1-Q2_K.gguf", new(QwenFiles + "qwen_image_2.1-Q2_K.gguf"), 2561716256, "5f79e41d3424abb230ee1486e1f4adab1b07c8c0fd10601fc402fe9890443fe6"), QwenTextExact),
        Qwen(8, "The best balance of size and quality for most graphics cards",
            new("qwen_image_2.1-Q4_K.gguf", new(QwenFiles + "qwen_image_2.1-Q4_K.gguf"), 4197494816, "29f9c83c249ff0292fb2943fceddfa2319b446601866c82a4f8be062abea72c2"), QwenTextSmall),
        Qwen(12, "Nearly as exact as the original",
            new("qwen_image_2.1-Q8_0.gguf", new(QwenFiles + "qwen_image_2.1-Q8_0.gguf"), 7687155744, "f8b244b00937f0e444a40dbf7866460871b89b30142594973b6012d1b471dc0a"), QwenText),
        // Not the smaller int8_convrot file: the graphics card stopped with it, five times out of five with 25 steps, also with the text encoder on the processor.
        Qwen(24, "The original, with full exactness, for large graphics cards",
            new("qwen_image_2.1_bf16.safetensors", new(QwenParts + "diffusion_models/qwen_image_2.1_bf16.safetensors"), 14230280616, "89f4158d066cc33906a199fca85634f766892dd78f49b6698dabf187ac86c4bc"), QwenTextExact),
        new("FLUX.1 schnell", "Fast, needs only 4 steps. Free for any use", ModelKind.Flux,
            new("flux1-schnell-Q4_K_S.gguf", new(Host + "city96/FLUX.1-schnell-gguf/resolve/f495746ed9c5efcf4661f53ef05401dceadc17d2/flux1-schnell-Q4_K_S.gguf"), 6783943712, "4fd16477b3a5296d0cf722c4b92a9fd7f30d09ac7495826e4465d8de9c9fd973"),
            Host + "black-forest-labs/FLUX.1-schnell"),
        new("Stable Diffusion 1.5", "Small and quick, for older graphics cards. Simpler pictures", ModelKind.StableDiffusion,
            new("v1-5-pruned-emaonly-fp16.safetensors", new(Host + "Comfy-Org/stable-diffusion-v1-5-archive/resolve/9cfd069101959ca3828bf9c04a4419870832b74f/v1-5-pruned-emaonly-fp16.safetensors"), 2132696762, "e9476a13728cd75d8279f6ec8bad753a66a1957ca375a1464dc63b37db6e3916"),
            Host + "Comfy-Org/stable-diffusion-v1-5-archive"),
    ];

    private const string QwenFiles = Host + "leejet/Qwen-Image-2.1-GGUF/resolve/0bca76da6edd8a18211e9717454615c1bbaaf6ed/";
    private static SuggestedModel Qwen(int card, string about, WebFile file, WebFile text) =>
        new($"Qwen-Image 2.1 · {card} GB VRAM", about, ModelKind.QwenImage, file, Host + "leejet/Qwen-Image-2.1-GGUF", card, text);

    public static SuggestedModel? SuggestedAt(string path) => Suggested.FirstOrDefault(m => m.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The version for the graphics card of this PC. Cards tell a little less memory than they are sold with.</summary>
    public static SuggestedModel? SuggestedFor(PcHardware pc) => Suggested.Where(m => m.Card > 0 && pc.HasVulkan && pc.Card?.Memory >= (m.Card - 1L) << 30).MaxBy(m => m.Card);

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
