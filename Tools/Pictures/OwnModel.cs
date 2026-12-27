using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MetaApp.Core;

namespace MetaApp.Tools.Pictures;

[JsonConverter(typeof(JsonStringEnumConverter<ModelKind>))]
internal enum ModelKind { StableDiffusion, StableDiffusionXL, ZImage, QwenImage, Flux }

/// <summary>The files that some models need beside their own.</summary>
internal enum PartKind { Clip, Text, Decoder }

/// <summary>A model file of the user. It stays where it is; the app only remembers the place.</summary>
/// <param name="Guidance">How strictly the picture follows the prompt. 1 is for models that were made to work without it.</param>
/// <param name="Text">The user's own text encoder. Null uses the one that the app downloads.</param>
/// <param name="Decoder">The user's own VAE. Null uses the one that the app downloads.</param>
/// <param name="Clip">The same for the second, small text encoder of FLUX.</param>
/// <param name="Complete">The file has its text encoders and VAE inside.</param>
/// <param name="Method">The sampler, see <see cref="Pictures.Sampling"/>.</param>
internal sealed record OwnModel(string Path, ModelKind Kind, long Size, int Steps, double Guidance, string? Text = null, string? Decoder = null, string? Clip = null, bool Complete = false, string Method = "", string Scheduler = "", bool Snapshot = false)
{
    public string? PartOf(PartKind part) => part switch { PartKind.Clip => Clip, PartKind.Text => Text, _ => Decoder };
    public OwnModel With(PartKind part, string? path) => part switch { PartKind.Clip => this with { Clip = path }, PartKind.Text => this with { Text = path }, _ => this with { Decoder = path } };
    /// <summary>The files it needs beside its own.</summary>
    [JsonIgnore]
    public IReadOnlyList<PartKind> Parts => Complete ? [] : Kind switch
    {
        ModelKind.Flux => [PartKind.Clip, PartKind.Text, PartKind.Decoder],
        ModelKind.ZImage or ModelKind.QwenImage => [PartKind.Text, PartKind.Decoder],
        // The VAE inside these files is often missing its colors, or makes black pictures.
        ModelKind.StableDiffusionXL when IsPony => [PartKind.Decoder],
        _ => [],
    };

    /// <summary>Made from Pony Diffusion V6 XL. The file looks like any SDXL model, so only the name tells.</summary>
    [JsonIgnore]
    public bool IsPony => Kind == ModelKind.StableDiffusionXL && ModelFile.IsPonyName(Path);

    [JsonIgnore]
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    [JsonIgnore]
    public string KindName => Kind switch { ModelKind.StableDiffusion => "Stable Diffusion", ModelKind.StableDiffusionXL => IsPony ? "Pony (SDXL)" : "SDXL", ModelKind.QwenImage => "Qwen-Image 2.1", ModelKind.Flux => "FLUX.1", _ => "Z-Image" };
    [JsonIgnore]
    public bool Exists => File.Exists(Path);
    [JsonIgnore]
    public Sampling Sampling => new(Steps, Guidance, Method, Scheduler, Snapshot);
    public OwnModel With(Sampling sampling) => this with { Steps = sampling.Steps, Guidance = sampling.Guidance, Method = sampling.Method, Scheduler = sampling.Scheduler, Snapshot = sampling.Snapshot };
}

/// <summary>Finds out what a model file is. Only the list of contents at its start is read, and nothing in the file is run.</summary>
internal static partial class ModelFile
{
    public const string Pattern = "*.safetensors;*.gguf";
    private const int MostHeader = 100 << 20, MostItems = 1_000_000;

    [GeneratedRegex("turbo|lightning|hyper|lcm|dmd|distill|[-_. ][1-8][-_ ]?steps?(?![a-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex Fast();

    [GeneratedRegex("pony|pdxl", RegexOptions.IgnoreCase)]
    private static partial Regex Pony();
    public static bool IsPonyName(string path) => Pony().IsMatch(Path.GetFileName(path));

    /// <exception cref="EngineException">The file can't be used. The message says why.</exception>
    public static OwnModel Open(string path)
    {
        var parts = ReadFile(path);
        var kind = Recognize(parts);
        var (steps, guidance) = Defaults(kind, Path.GetFileName(path));
        // FLUX.1 schnell, under whatever name, has no input for the guidance and is made for 4 steps.
        if (kind == ModelKind.Flux && !parts.Keys.Any(n => n.Contains("guidance_in."))) steps = 4;
        var complete = kind == ModelKind.Flux && parts.Keys.Any(n => n.StartsWith("text_encoders.t5xxl.", StringComparison.Ordinal)) && parts.Keys.Any(n => n.StartsWith("vae.", StringComparison.Ordinal) || n.StartsWith("first_stage_model.", StringComparison.Ordinal));
        var model = new OwnModel(Path.GetFullPath(path), kind, new FileInfo(path).Length, steps, guidance, Complete: complete);
        if (model.IsPony && !Fast().IsMatch(model.Name)) model = model with { Steps = 30, Guidance = 6, Method = "euler_a" };
        // What the app offers has parts that suit it, also when there are others in the folder.
        return ModelCatalog.SuggestedAt(model.Path) is null ? FindParts(model) : model;
    }

    /// <summary>Checks that a file is a language model that can write prompts.</summary>
    /// <exception cref="EngineException">It isn't. The message says why.</exception>
    public static void CheckWriter(string path)
    {
        var parts = ReadFile(path);
        if (!path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || !parts.ContainsKey("token_embd.weight") || !parts.ContainsKey("output_norm.weight"))
            throw new EngineException(Texts.F($"{Path.GetFileName(path)} is not a language model that can write prompts. A .gguf file for chatting is needed, such as Qwen3 4B Instruct."));
    }

    /// <summary>Checks that a text encoder or a VAE belongs to this kind of model.</summary>
    /// <exception cref="EngineException">It doesn't. The message says why.</exception>
    public static void CheckPart(string path, PartKind part, ModelKind kind)
    {
        if (!Fits(ReadFile(path), part, kind)) throw new EngineException(Texts.F($"{Path.GetFileName(path)} doesn't belong to this model. {Wanted(part, kind)} is needed."));
    }

    public static string Wanted(PartKind part, ModelKind kind) => (part, kind) switch
    {
        (PartKind.Clip, _) => "CLIP-L",
        (PartKind.Text, ModelKind.Flux) => "T5-XXL",
        (PartKind.Text, ModelKind.QwenImage) => "Qwen3-VL 8B",
        (PartKind.Text, _) => "Qwen3 4B",
        (_, ModelKind.QwenImage) => "Qwen-Image 2.1 VAE",
        (_, ModelKind.StableDiffusionXL) => "SDXL VAE",
        _ => "FLUX.1 VAE (ae)",
    };

    public static bool Fits(IReadOnlyDictionary<string, long[]> parts, PartKind part, ModelKind kind)
    {
        long[]? Find(string end) => parts.FirstOrDefault(p => p.Key == end || p.Key.EndsWith("." + end, StringComparison.Ordinal)).Value;
        // A complete model has such parts inside, but isn't one.
        if (parts.Keys.Any(n => n.StartsWith("model.diffusion_model.", StringComparison.Ordinal))) return false;
        if (part == PartKind.Clip) return Find("text_model.embeddings.token_embedding.weight") is [_, 768] && Find("vision_model.embeddings.class_embedding") is null;
        if (part == PartKind.Text && kind == ModelKind.Flux) return (Find("encoder.block.0.layer.0.SelfAttention.q.weight") ?? Find("enc.blk.0.attn_q.weight")) is [4096, 4096];
        if (part == PartKind.Text) return (Find("embed_tokens.weight") ?? Find("token_embd.weight")) is [_, var width] && width == (kind == ModelKind.QwenImage ? 4096 : 2560);
        return kind == ModelKind.QwenImage ? Find("decoder.conv1.weight") is not null && Find("conv2.weight") is [64, 64, ..]
            : Find("decoder.conv_in.weight") is [_, var channels, _, _] && channels == (kind == ModelKind.StableDiffusionXL ? 4 : 16);
    }

    /// <summary>Uses a text encoder and a VAE that lie beside the model, or in the neighbour folders that ComfyUI has for them.</summary>
    private static OwnModel FindParts(OwnModel model)
    {
        var folder = Path.GetDirectoryName(model.Path)!;
        foreach (var part in model.Parts)
        {
            string[] neighbours = part == PartKind.Decoder ? ["vae"] : ["text_encoders", "clip"];
            foreach (var place in neighbours.SelectMany(n => new[] { Path.Combine(folder, n), Path.Combine(folder, "..", n) }).Prepend(folder))
            {
                try
                {
                    var found = Directory.EnumerateFiles(place).Where(f => IsModelName(f) && !f.Equals(model.Path, StringComparison.OrdinalIgnoreCase)
                        // The VAE of Stable Diffusion 1.5 looks the same inside, but makes wrong colors.
                        && (model.Kind != ModelKind.StableDiffusionXL || Path.GetFileName(f).Contains("xl", StringComparison.OrdinalIgnoreCase))).Order().Take(60).FirstOrDefault(f =>
                    {
                        try { return Fits(ReadFile(f), part, model.Kind); }
                        catch (EngineException) { return false; }
                    });
                    if (found is null) continue;
                    model = model.With(part, Path.GetFullPath(found));
                    break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Most models have no such folder.
            }
        }
        return model;
    }

    public static bool IsModelName(string path) => Path.GetExtension(path).ToLowerInvariant() is ".safetensors" or ".gguf";

    private static Dictionary<string, long[]> ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            return ReadNames(stream);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or DecoderFallbackException)
        {
            throw new EngineException(Texts.F($"{Path.GetFileName(path)} is damaged, not completely downloaded, or not a model."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new EngineException(e.Message); }
    }

    /// <summary>Good values to begin with. Fast models say so in their name.</summary>
    public static (int Steps, double Guidance) Defaults(ModelKind kind, string name) => kind switch
    {
        ModelKind.ZImage => name.Contains("base", StringComparison.OrdinalIgnoreCase) ? (25, 3.5) : (8, 1),
        ModelKind.Flux => (name.Contains("schnell", StringComparison.OrdinalIgnoreCase) ? 4 : Fast().IsMatch(name) ? 8 : 20, 3.5),
        // With 5 the colors were too strong, and evening scenes nearly black.
        ModelKind.QwenImage => Fast().IsMatch(name) ? (8, 1) : (25, 3),
        _ when Fast().IsMatch(name) => (8, 1.5),
        ModelKind.StableDiffusionXL => (25, 5),
        _ => (25, 7),
    };

    /// <param name="parts">The names in the file with their dimensions, the outermost first.</param>
    public static ModelKind Recognize(IReadOnlyDictionary<string, long[]> parts)
    {
        const string Main = "model.diffusion_model.";
        bool Has(string name) => parts.ContainsKey(name) || parts.ContainsKey(Main + name);
        bool Any(params string[] starts) => parts.Keys.Any(n => starts.Any(s => n.StartsWith(s, StringComparison.Ordinal)));

        if (parts.Keys.Any(n => n.Contains("lora_", StringComparison.OrdinalIgnoreCase) || n.Contains(".lora", StringComparison.OrdinalIgnoreCase)))
            throw new EngineException(Texts.T("This file is a LoRA, an addition to a model. Choose a complete model."));
        if (Has("cap_embedder.0.weight") && Has("x_pad_token") && !Has("local_decoder.out_conv.weight")) return ModelKind.ZImage;
        if (Has("txt_in.text_norm.weight")) return ModelKind.QwenImage;
        if (Has("double_blocks.0.img_attn.qkv.weight") && !Has("double_stream_modulation_img.lin.weight") && !parts.Keys.Any(n => n.Contains("distilled_guidance_layer.")) && (parts.GetValueOrDefault("img_in.weight") ?? parts.GetValueOrDefault(Main + "img_in.weight")) is [_, var inputs])
            return inputs == 64 ? ModelKind.Flux : throw new EngineException(Texts.T("This model only changes existing pictures. Choose one that makes new pictures."));
        if (Fits(parts, PartKind.Text, ModelKind.Flux) || (parts.Count < 400 && Fits(parts, PartKind.Clip, ModelKind.Flux)) || Fits(parts, PartKind.Text, ModelKind.QwenImage) || Fits(parts, PartKind.Text, ModelKind.ZImage) || Has("decoder.conv_in.weight") || Has("decoder.conv1.weight"))
            throw new EngineException(Texts.T("This file is a text encoder or a VAE. Add the picture model first, then choose this file for it."));
        if ((parts.GetValueOrDefault(Main + "input_blocks.0.0.weight") ?? parts.GetValueOrDefault("input_blocks.0.0.weight")) is { Length: 4 } input)
        {
            if (input[1] != 4) throw new EngineException(Texts.T("This model only changes existing pictures. Choose one that makes new pictures."));
            if (!Any(Main) || !Any("cond_stage_model.", "conditioner.embedders.", "te.") || !Any("first_stage_model.", "vae."))
                throw new EngineException(Texts.T("This file has only a part of a model. Choose a complete one, often called a checkpoint."));
            var words = parts.FirstOrDefault(p => p.Key.StartsWith(Main, StringComparison.Ordinal) && p.Key.EndsWith(".attn2.to_k.weight", StringComparison.Ordinal)).Value;
            if (words is [_, 2048]) return ModelKind.StableDiffusionXL;
            if (words is [_, 768 or 1024]) return ModelKind.StableDiffusion;
        }
        throw new EngineException(Texts.T("This kind of model isn't supported. Stable Diffusion 1.5 and 2, SDXL, FLUX.1, Z-Image and Qwen-Image 2.1 work."));
    }

    private static Dictionary<string, long[]> ReadNames(Stream stream)
    {
        var start = new byte[8];
        stream.ReadExactly(start);
        if (start.AsSpan(0, 4).SequenceEqual("GGUF"u8))
        {
            stream.Position = 4;
            return ReadGguf(stream);
        }
        return ReadSafetensors(stream, BinaryPrimitives.ReadUInt64LittleEndian(start));
    }

    private static Dictionary<string, long[]> ReadSafetensors(Stream stream, ulong length)
    {
        if (length is < 2 or > MostHeader || (long)length > stream.Length - 8) throw new InvalidDataException();
        var header = new byte[(int)length];
        stream.ReadExactly(header);
        using var json = JsonDocument.Parse(header);
        var parts = new Dictionary<string, long[]>();
        long end = 0;
        foreach (var part in json.RootElement.EnumerateObject())
        {
            if (part.Name == "__metadata__") continue;
            parts[part.Name] = [.. part.Value.GetProperty("shape").EnumerateArray().Select(n => n.GetInt64())];
            end = Math.Max(end, part.Value.GetProperty("data_offsets")[1].GetInt64());
        }
        if (stream.Length < 8 + (long)length + end) throw new InvalidDataException(); // The download stopped early.
        return parts;
    }

    private static Dictionary<string, long[]> ReadGguf(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() is not (2 or 3)) throw new InvalidDataException();
        int Count() => reader.ReadUInt64() is <= MostItems and var count ? (int)count : throw new InvalidDataException();
        void Skip(ulong bytes)
        {
            if (bytes > (ulong)(stream.Length - stream.Position)) throw new InvalidDataException();
            stream.Position += (long)bytes;
        }
        string Text()
        {
            if (reader.ReadUInt64() is not (<= 4096 and var length)) throw new InvalidDataException();
            var bytes = reader.ReadBytes((int)length);
            return bytes.Length == (int)length ? Encoding.UTF8.GetString(bytes) : throw new EndOfStreamException();
        }
        static ulong SizeOf(uint type) => type switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => throw new InvalidDataException() };
        void SkipValue(uint type)
        {
            if (type == 8) Skip(reader.ReadUInt64());
            else if (type != 9) Skip(SizeOf(type));
            else
            {
                var item = reader.ReadUInt32();
                var count = Count();
                if (item == 8) for (var i = 0; i < count; i++) Skip(reader.ReadUInt64());
                else Skip(SizeOf(item) * (ulong)count);
            }
        }

        var (tensors, facts) = (Count(), Count());
        for (var i = 0; i < facts; i++)
        {
            Text();
            SkipValue(reader.ReadUInt32());
        }
        var parts = new Dictionary<string, long[]>();
        ulong last = 0;
        for (var i = 0; i < tensors; i++)
        {
            var name = Text();
            if (reader.ReadUInt32() is not (<= 8 and var dimensions)) throw new InvalidDataException();
            var shape = new long[dimensions];
            for (var d = shape.Length - 1; d >= 0; d--) shape[d] = reader.ReadInt64(); // Written the other way round.
            reader.ReadUInt32();
            last = Math.Max(last, reader.ReadUInt64());
            parts[name] = shape;
        }
        if (last >= (ulong)(stream.Length - stream.Position)) throw new InvalidDataException(); // The download stopped early.
        return parts;
    }
}
