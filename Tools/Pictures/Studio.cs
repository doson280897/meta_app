using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Threading;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Pictures;

/// <summary>What is on the disk of this PC.</summary>
internal sealed class Installed
{
    /// <summary>File name of the version in use.</summary>
    public string Version { get; set; } = "";
    public string Text { get; set; } = "";
    public string Decoder { get; set; } = "";
    /// <summary>The graphics card is too small, so the processor works.</summary>
    public bool OnProcessor { get; set; }
    /// <summary>Measured seconds for one step of one megapixel, for each version.</summary>
    public Dictionary<string, double> Speed { get; set; } = [];
    /// <summary>Model files of the user.</summary>
    public List<OwnModel> Own { get; set; } = [];
    /// <summary>Path of the own model in use. Empty when the app's own model is used.</summary>
    public string OwnInUse { get; set; } = "";
    /// <summary>Path of the language model that the user chose to write prompts. Empty uses the usual one.</summary>
    public string Writer { get; set; } = "";
    /// <summary>How the app's own model makes pictures. Null uses what it was made for. Models of the user have their own.</summary>
    public Sampling? Usual { get; set; }
    /// <summary>Models in the folder that the user removed from the list.</summary>
    public List<string> Hidden { get; set; } = [];
}

/// <param name="Shape">Width to height.</param>
internal sealed record Order(string Idea, string? Prompt, int Width, int Height, long Seed, int Count, string Negative = "");

internal enum StudioState { Idle, Downloading, Writing, Starting, Drawing }

/// <summary>Gets the engine and the model, and makes the pictures. There is one for the whole app. Use from the UI thread.</summary>
internal static class Studio
{
    private const int UsualSteps = 8;
    private const long LargeModel = 8L << 30, LargeText = 12L << 30;
    /// <summary>Of this PC and of its graphics card. Asked for often, and it doesn't change.</summary>
    private static readonly Lazy<(long Pc, long Card)> Memory = new(() => ((long)PcHardware.ReadMemory().Total, PcHardware.ReadCards().FirstOrDefault()?.Memory ?? 0));
    // The engines are fixed to the versions this app was tested with, because their options change often.
    private static readonly WebFile Engine = new("engine.zip", new("https://github.com/leejet/stable-diffusion.cpp/releases/download/master-1307-0a45f1e/sd-master-0a45f1e-bin-win-vulkan-x64.zip"),
        32977078, "c5243240d92027d2b59e835e8e863d83bfad5494b2ba551707189767ef56b8f8");
    private static readonly WebFile Writer = new("writer.zip", new("https://github.com/ggml-org/llama.cpp/releases/download/b13721/llama-b13721-bin-win-vulkan-x64.zip"),
        31191694, "3f70ff3e095674ff18579206c09eaf1a19f662b59fdea535fca6d7a589bdc2f5");
    /// <summary>The fixed 8 steps that Qwen-Image 2.1 Turbo was made for.</summary>
    private static readonly double[] QwenTurboSigmas = [1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0.0];
    private static readonly HttpClient Web = CreateClient();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static CancellationTokenSource? work;
    private static LocalServer? drawer, writer;
    private static string drawerModel = "";

    public static string Folder => StudioFolders.Root;
    private static string EngineFolder => Path.Combine(StudioFolders.Programs, "engine " + Engine.Sha256[..8]);
    private static string WriterFolder => Path.Combine(StudioFolders.Programs, "writer " + Writer.Sha256[..8]);

    public static Installed Installed { get; } = LoadInstalled();
    public static StudioState State { get; private set; }
    /// <summary>What it does now, in words.</summary>
    public static string Line { get; private set; } = "";
    /// <summary>From 0 to 1.</summary>
    public static double Progress { get; private set; }
    /// <summary>The unfinished picture as PNG.</summary>
    public static byte[]? Preview { get; private set; }

    /// <summary>State, line, progress or preview changed.</summary>
    public static event Action? Changed;
    public static event Action<Picture>? Made;
    public static event Action<string>? Written;

    public static bool IsBusy => State != StudioState.Idle;
    public static IEnumerable<int> Processes => new[] { drawer, writer }.OfType<LocalServer>().Where(s => s.Running).Select(s => s.ProcessId);

    /// <summary>The user's model in use. Null when the app's own model is used.</summary>
    public static OwnModel? Own => Installed.OwnInUse.Length == 0 ? null : Installed.Own.FirstOrDefault(m => m.Path == Installed.OwnInUse);
    public static string ModelTitle => Own?.Name ?? $"{ModelCatalog.ModelName} {ShortVersion}";
    private static string ModelKey => Own?.Path ?? Installed.Version;
    public static bool IsQwen => Own is { Kind: ModelKind.QwenImage };
    public static bool IsPony => Own is { IsPony: true };
    private static bool UsesSnapshot => IsQwen && Sampling.Snapshot;
    private static bool IsFlux => Own is { Kind: ModelKind.Flux };

    /// <summary>How the model in use makes pictures.</summary>
    public static Sampling Sampling => Own?.Sampling ?? Installed.Usual ?? new(UsualSteps, 1);

    /// <summary>A negative prompt needs a second pass for each step, which only happens with guidance.</summary>
    public static bool UsesNegative(Sampling sampling) => !IsFlux && sampling.Guidance > 1;

    public static void Keep(Sampling sampling)
    {
        if (sampling == Sampling) return;
        if (Own is { } own)
        {
            Keep(own.With(sampling));
            return;
        }
        Installed.Usual = sampling;
        SaveInstalled();
        Changed?.Invoke();
    }

    /// <summary>Goes back to what the model was made for.</summary>
    /// <exception cref="EngineException">The file of the model can't be read.</exception>
    public static void ResetSampling() => Keep(Own is { } own ? ModelFile.Open(own.Path).Sampling : new(UsualSteps, 1));

    private static bool HasEngine => File.Exists(Path.Combine(EngineFolder, "sd-server.exe"));
    private static bool HasWriter => File.Exists(Path.Combine(WriterFolder, "llama-server.exe"));
    private static bool HasWriterModel => Installed.Writer.Length > 0 ? File.Exists(Installed.Writer) : Has(Installed.Text);
    /// <summary>The language model for prompts is here. The tool needs it, so it comes with the first picture model.</summary>
    public static bool CanWrite => HasWriter && HasWriterModel;
    /// <summary>Where the app puts the language model that doesn't refuse ideas.</summary>
    public static string FreeWriterPath => Path.Combine(StudioFolders.Writers, ModelCatalog.FreeWriter.Name);

    public static bool IsReady => CanWrite && HasModel;
    private static bool HasModel => Own is { } own ? HasEngine && own.Exists && own.Parts.All(p => File.Exists(PartPath(own, p)))
        : Installed.Version.Length > 0 && Has(Installed.Version) && Has(Installed.Decoder) && Has(Installed.Text) && HasEngine;

    /// <summary>Where the text encoder or VAE of an own model is, or will be after the download.</summary>
    private static string PartPath(OwnModel own, PartKind part) => own.PartOf(part) ?? Path.Combine(part == PartKind.Decoder ? StudioFolders.Decoders : StudioFolders.Texts, (own.Kind, part) switch
    {
        (_, PartKind.Clip) => ModelCatalog.FluxClip.Name,
        (ModelKind.Flux, PartKind.Text) => ModelCatalog.FluxText.Name,
        (ModelKind.QwenImage, PartKind.Text) => QwenTextOf(own).Name,
        (ModelKind.QwenImage, _) => ModelCatalog.QwenDecoder.Name,
        (ModelKind.StableDiffusionXL, _) => ModelCatalog.SdxlDecoder.Name,
        (_, PartKind.Text) => Installed.Text,
        _ => Installed.Decoder,
    });

    /// <summary>The text encoder that suits the graphics card this model is made for.</summary>
    public static WebFile QwenTextOf(OwnModel own, PcHardware? pc = null)
    {
        var (memory, card) = pc is null ? Memory.Value : (pc.Memory, pc.Card?.Memory ?? 0);
        var suggested = ModelCatalog.SuggestedAt(own.Path);
        var text = suggested?.Text ?? ModelCatalog.QwenText;
        if (text.Size > LargeText && !Suggestion.CardHoldsText(card, text.Size) && !Suggestion.MemoryHoldsText(memory, text.Size))
            text = suggested!.Card < 8 ? ModelCatalog.QwenTextSmall : ModelCatalog.QwenText;
        // The usual one is more exact than the smaller one. Who has it already, or most of it, needs no other.
        return text.Size < ModelCatalog.QwenText.Size && Missing([InModels(ModelCatalog.QwenText)]) <= Missing([InModels(text)]) ? ModelCatalog.QwenText : text;
    }

    private static bool Has(string file) => file.Length > 0 && File.Exists(InFolder(file));
    /// <summary>The full path of a file that the app downloads.</summary>
    private static string InFolder(string file) => Path.Combine(StudioFolders.PlaceOf(file), file);
    public static bool Has(ModelVersion version) => Has(FileName(version.File));
    private static string FileName(WebFile file) => Path.GetFileName(file.Name);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MetaApp");
        return client;
    }

    public static async Task<ModelCatalog.Offer> FindModelsAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await ModelCatalog.FindAsync(Web, limit.Token);
    }

    private static List<(WebFile File, string Path)> Parts(ModelCatalog.Offer offer, ModelVersion version)
    {
        var parts = new List<(WebFile, string)>();
        if (!HasEngine) parts.Add((Engine, Path.Combine(StudioFolders.Programs, Engine.Name)));
        AddWriter(parts);
        parts.AddRange(new[] { offer.Decoder, offer.Text, version.File }.Select(InModels));
        return parts;
    }

    private static void AddWriter(List<(WebFile, string)> parts)
    {
        if (!HasWriter) parts.Add((Writer, Path.Combine(StudioFolders.Programs, Writer.Name)));
        if (!HasWriterModel) parts.Add(InModels(ModelCatalog.FreeWriter));
    }

    /// <summary>After a download that brought the prompt writer along.</summary>
    private static void UseNewWriter()
    {
        if (!HasWriterModel && File.Exists(FreeWriterPath)) Installed.Writer = FreeWriterPath;
    }

    private static (WebFile File, string Path) InModels(WebFile file) => (file, InFolder(FileName(file)));

    /// <summary>What an own model still needs from the internet.</summary>
    /// <param name="offer">Only needed for the text encoder of Z-Image, and its VAE that FLUX.1 uses too.</param>
    private static List<(WebFile File, string Path)> Parts(OwnModel own, ModelCatalog.Offer? offer)
    {
        var parts = new List<(WebFile, string)>();
        if (!HasEngine) parts.Add((Engine, Path.Combine(StudioFolders.Programs, Engine.Name)));
        AddWriter(parts);
        foreach (var part in own.Parts)
        {
            if (own.PartOf(part) is not null || File.Exists(PartPath(own, part))) continue;
            parts.Add(InModels(FileOf(own, part, offer) ?? throw new EngineException(T("The list of models can't be reached. Check the internet connection and press Detect again."))));
        }
        return parts;
    }

    /// <summary>What the app downloads for this part. Null when that isn't known without the internet.</summary>
    private static WebFile? FileOf(OwnModel own, PartKind part, ModelCatalog.Offer? offer) => (own.Kind, part) switch
    {
        (_, PartKind.Clip) => ModelCatalog.FluxClip,
        (ModelKind.Flux, PartKind.Text) => ModelCatalog.FluxText,
        (ModelKind.QwenImage, PartKind.Text) => QwenTextOf(own),
        (ModelKind.QwenImage, _) => ModelCatalog.QwenDecoder,
        (ModelKind.StableDiffusionXL, _) => ModelCatalog.SdxlDecoder,
        (_, PartKind.Text) => offer?.Text,
        _ => offer?.Decoder,
    };

    /// <summary>One of the files that a model needs. The model itself has no part.</summary>
    public sealed record Piece(PartKind? Part, long Size, bool Here);

    /// <summary>All files that a model needs, the model itself first. What isn't known without the internet is left out.</summary>
    public static IReadOnlyList<Piece> Pieces(OwnModel own, ModelCatalog.Offer? offer)
    {
        static Piece Look(PartKind? part, string path, long expected) => new FileInfo(path) is { Exists: true } file ? new(part, file.Length, true) : new(part, expected, false);
        return [Look(null, own.Path, own.Size), .. own.Parts.Select(p => Look(p, PartPath(own, p), FileOf(own, p, offer)?.Size ?? 0)).Where(p => p.Size > 0)];
    }

    public static IReadOnlyList<Piece> Pieces(ModelVersion version, ModelCatalog.Offer? offer)
    {
        static Piece Look(PartKind? part, WebFile file) => new(part, file.Size, Has(FileName(file)));
        return offer is null ? [Look(null, version.File)] : [Look(null, version.File), Look(PartKind.Text, offer.Text), Look(PartKind.Decoder, offer.Decoder)];
    }

    private static long Missing(IEnumerable<(WebFile File, string Path)> parts) => parts.Sum(p => p.File.Size - FileDownload.Have(p.File, p.Path));

    /// <summary>How many bytes are still missing for a version.</summary>
    public static long Missing(ModelCatalog.Offer offer, ModelVersion version) => Missing(Parts(offer, version));

    /// <summary>The same for an own model. Null when that isn't known without the internet.</summary>
    public static long? Missing(OwnModel own, ModelCatalog.Offer? offer)
    {
        try { return Missing(Parts(own, offer)); }
        catch (EngineException) { return null; }
    }

    /// <summary>The same for a suggested model, with its own file.</summary>
    public static long? Missing(SuggestedModel model, ModelCatalog.Offer? offer) => Missing(model.Model, offer) + (File.Exists(model.Path) ? 0 : Missing([(model.File, model.Path)]));

    private static List<(WebFile File, string Path)> WriterParts(WebFile? model)
    {
        var parts = new List<(WebFile, string)>();
        if (model is not null) parts.Add(InModels(model));
        if (!HasWriter) parts.Add((Writer, Path.Combine(StudioFolders.Programs, Writer.Name)));
        return parts;
    }

    public static void Stop() => work?.Cancel();

    /// <summary>Downloads what is missing and uses that version from now on.</summary>
    public static Task InstallAsync(ModelCatalog.Offer offer, Choice choice) => RunAsync(StudioState.Downloading, async stop =>
    {
        await FetchAsync(Parts(offer, choice.Version), stop);
        UseNewWriter();
        StopDrawer();
        (Installed.Version, Installed.Text, Installed.Decoder) = (FileName(choice.Version.File), FileName(offer.Text), FileName(offer.Decoder));
        (Installed.OnProcessor, Installed.OwnInUse) = (choice.Fit == Fit.Processor, "");
        SaveInstalled();
    });

    /// <summary>Downloads a suggested model with all that it needs, and uses it from now on.</summary>
    public static Task InstallAsync(SuggestedModel model, ModelCatalog.Offer? offer, bool onProcessor) => InstallAsync(
        Installed.Own.FirstOrDefault(m => m.Path.Equals(model.Path, StringComparison.OrdinalIgnoreCase)) ?? model.Model, offer, onProcessor, model.File);

    /// <summary>Downloads what an own model needs beside its file, and uses it from now on.</summary>
    /// <param name="file">The model itself, when it may have to be downloaded too.</param>
    public static Task InstallAsync(OwnModel own, ModelCatalog.Offer? offer, bool onProcessor, WebFile? file = null) => RunAsync(StudioState.Downloading, async stop =>
    {
        foreach (var part in own.Parts)
            if (own.PartOf(part) is { } path && !File.Exists(path)) throw new EngineException(F($"{path} isn't there any more. Choose the file again."));
        var parts = Parts(own, offer);
        if (file is not null && !own.Exists) parts.Add((file, own.Path));
        if (parts.Count > 0) await FetchAsync(parts, stop);
        UseNewWriter();
        StopDrawer();
        if (file is not null && Installed.Own.All(m => !m.Path.Equals(own.Path, StringComparison.OrdinalIgnoreCase))) Keep(own = ModelFile.Open(own.Path));
        if (own.Kind is ModelKind.ZImage or ModelKind.Flux && offer is not null)
        {
            if (own.Kind == ModelKind.ZImage && own.Text is null) Installed.Text = FileName(offer.Text);
            if (own.Decoder is null) Installed.Decoder = FileName(offer.Decoder);
        }
        (Installed.OnProcessor, Installed.OwnInUse) = (onProcessor, own.Path);
        SaveInstalled();
    });

    /// <summary>Downloads the usual language model that writes prompts, and uses it.</summary>
    public static Task InstallWriterAsync(ModelCatalog.Offer offer) => RunAsync(StudioState.Downloading, async stop =>
    {
        await FetchAsync(WriterParts(offer.Text), stop);
        (Installed.Text, Installed.Writer) = (FileName(offer.Text), "");
        SaveInstalled();
    });

    /// <summary>Uses a language model of the user, or the one that doesn't refuse ideas, and downloads what is missing.</summary>
    /// <param name="path">Null for the one that the app downloads.</param>
    public static Task UseWriterAsync(string? path) => RunAsync(StudioState.Downloading, async stop =>
    {
        var parts = WriterParts(path is null ? ModelCatalog.FreeWriter : null);
        if (parts.Count > 0) await FetchAsync(parts, stop);
        Installed.Writer = path ?? FreeWriterPath;
        SaveInstalled();
    });

    /// <summary>Remembers an own model, or changes what is remembered about it.</summary>
    public static void Keep(OwnModel own)
    {
        var index = Installed.Own.FindIndex(m => m.Path.Equals(own.Path, StringComparison.OrdinalIgnoreCase));
        Installed.Hidden.RemoveAll(p => p.Equals(own.Path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) Installed.Own.Add(own);
        else
        {
            // Other files are only read when the engine starts.
            if (Own is { } used && used == Installed.Own[index] && (used.Text, used.Decoder, used.Clip) != (own.Text, own.Decoder, own.Clip)) StopDrawer();
            Installed.Own[index] = own;
        }
        SaveInstalled();
        Changed?.Invoke();
    }

    /// <summary>Adds the models that were put into the folder. Files that aren't usable are left out silently.</summary>
    public static async Task FindOwnAsync()
    {
        var known = Installed.Own.Select(m => m.Path).Concat(Installed.Hidden).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = await Task.Run(() => StudioFolders.FindModels().Where(f => !known.Contains(f)).Select(f =>
        {
            try { return ModelFile.Open(f); }
            catch (EngineException) { return null; }
        }).OfType<OwnModel>().ToList());
        foreach (var own in found) Keep(own);
    }

    /// <summary>Forgets an own model. Its file stays.</summary>
    public static void Forget(OwnModel own)
    {
        if (IsBusy) return;
        if (Installed.OwnInUse == own.Path)
        {
            StopDrawer();
            Installed.OwnInUse = "";
        }
        Installed.Own.RemoveAll(m => m.Path == own.Path);
        if (own.Path.StartsWith(StudioFolders.Models, StringComparison.OrdinalIgnoreCase)) Installed.Hidden.Add(own.Path);
        Installed.Speed.Remove(own.Path);
        SaveInstalled();
        Changed?.Invoke();
    }

    /// <summary>Downloads side by side, and unpacks the programs.</summary>
    private static async Task FetchAsync(List<(WebFile File, string Path)> parts, CancellationToken stop)
    {
        StudioFolders.Create();
        var all = parts.Sum(p => p.File.Size);
        long done = parts.Sum(p => FileDownload.Have(p.File, p.Path));
        var free = new DriveInfo(Path.GetFullPath(Folder)).AvailableFreeSpace;
        if (free < all - done + (1L << 30)) throw new EngineException(F($"Not enough space on the disk: {Format.Bytes(all - done)} are needed and {Format.Bytes(free)} are free."));
        var rate = new Rate(done);
        var ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        ticker.Tick += (_, _) =>
        {
            var now = Interlocked.Read(ref done);
            var speed = rate.Measure(now);
            Say(now >= all ? T("Checking the files…") : F($"{Format.Bytes(now)} of {Format.Bytes(all)}, {Format.Rate(speed)}") + (speed > 1000 ? ", " + Left((all - now) / speed) : ""), (double)now / all);
        };
        ticker.Start();
        try
        {
            // The small ones side by side with the large ones, as the server gives each connection its own speed.
            using var other = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var tasks = parts.Select(p => Task.Run(() => FileDownload.RunAsync(Web, p.File, p.Path, count => Interlocked.Add(ref done, count), other.Token), CancellationToken.None)).ToList();
            foreach (var task in tasks.ToList()) _ = task.ContinueWith(_ => other.Cancel(), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested && tasks.FirstOrDefault(t => t.IsFaulted) is { } failed) { await failed; }
        }
        finally { ticker.Stop(); }
        Say(T("Unpacking…"), 1);
        await Task.Run(() =>
        {
            Unpack(Engine, EngineFolder);
            Unpack(Writer, WriterFolder);
        }, stop);
    }

    private static void Unpack(WebFile zip, string folder)
    {
        var path = Path.Combine(StudioFolders.Programs, zip.Name);
        if (!File.Exists(path)) return;
        // Under another name first, so half a folder is never used.
        var temp = folder + ".new";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        ZipFile.ExtractToDirectory(path, temp);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.Move(temp, folder);
        File.Delete(path);
    }

    /// <summary>Uses a version that is already here.</summary>
    public static void Use(Choice choice)
    {
        if (IsBusy) return;
        StopDrawer();
        (Installed.Version, Installed.OnProcessor, Installed.OwnInUse) = (FileName(choice.Version.File), choice.Fit == Fit.Processor, "");
        SaveInstalled();
        Changed?.Invoke();
    }

    /// <summary>Deletes a version that isn't in use. It can be downloaded again at any time.</summary>
    public static void Delete(ModelVersion version)
    {
        var name = FileName(version.File);
        if (IsBusy || (Own is null && name == Installed.Version)) return;
        File.Delete(InFolder(name));
        Changed?.Invoke();
    }

    /// <summary>Only writes the prompt, to look at it or change it before the picture is made.</summary>
    public static Task WriteAsync(string idea) => RunAsync(StudioState.Writing, stop => WriteCoreAsync(idea, stop));

    private static async Task<string> WriteCoreAsync(string idea, CancellationToken stop)
    {
        Set(StudioState.Writing, T("Writing the prompt…"), 0);
        var details = string.Join(", ", PhotoDetails.Words);
        Check(idea, details);
        StopDrawer(); // Both together need too much memory.
        await CheckPeopleAsync(idea, details, stop);
        var prompt = await PromptWriter.WriteAsync(idea, WriterProgram, WriterModel, !Installed.OnProcessor,
            brief: Own is { Kind: ModelKind.StableDiffusion or ModelKind.StableDiffusionXL }, s => writer = s, stop, IsPony);
        nobodyReal.Add((PonyPrompt.Split(idea).Positive, PonyPrompt.Split(PhotoDetails.AddTo(prompt, UsesSnapshot, IsPony)).Positive)); // The idea was checked, and the prompt comes from it.
        Written?.Invoke(prompt);
        return prompt;
    }

    private static string WriterProgram => Path.Combine(WriterFolder, "llama-server.exe");
    private static string WriterModel => Installed.Writer.Length > 0 ? Installed.Writer : InFolder(Installed.Text);

    /// <summary>What was checked already, so that more pictures of it don't wait for the check again.</summary>
    private static readonly HashSet<(string Idea, string Prompt)> nobodyReal = [];

    /// <exception cref="EngineException">It is a sexual picture of a real person. The 18+ switch doesn't change that.</exception>
    private static async Task CheckPeopleAsync(string idea, string prompt, CancellationToken stop)
    {
        if (!PromptGuard.IsForAdults(idea, prompt) || nobodyReal.Contains((idea, prompt))) return;
        var real = PromptGuard.SaysRealPerson(idea, prompt);
        if (!real && CanWrite)
        {
            StopDrawer();
            real = await PromptWriter.IsRealPersonAsync($"{idea}\n{prompt}".Trim(), WriterProgram, WriterModel, !Installed.OnProcessor, s => writer = s, stop);
        }
        if (real) throw new EngineException(T("Sexual pictures of real people can't be made. Describe a made-up adult instead, without a name."));
        nobodyReal.Add((idea, prompt));
    }

    /// <exception cref="EngineException">No picture may be made of it. No setting changes that for anyone under 18 in the picture.</exception>
    private static void Check(params string?[] texts)
    {
        if (!PromptGuard.Allows(texts)) throw new EngineException(T("Sexual content with anyone under 18 is always blocked, also with the 18+ switch on."));
        if (!AppSettings.Current.IsAdult && PromptGuard.IsForAdults(texts)) throw new EngineException(T("Sexual content is off. If you are 18 or older, you can turn it on with the switch above the Create button."));
    }

    public static Task DrawAsync(Order order) => RunAsync(StudioState.Starting, async stop =>
    {
        order = order with { Prompt = PhotoDetails.AddTo(order.Prompt ?? await WriteCoreAsync(order.Idea, stop), UsesSnapshot, IsPony) };
        // What follows after "NEGATIVE:" is kept out of the picture, so it isn't what the picture is about.
        var (idea, prompt) = (PonyPrompt.Split(order.Idea).Positive, PonyPrompt.Split(order.Prompt).Positive);
        Check(idea, prompt);
        await CheckPeopleAsync(idea, prompt, stop);
        var negative = UsesNegative(Sampling) ? order.Negative.Trim() : "";
        if (!PromptGuard.AllowsNegative(negative, idea, prompt)) throw new EngineException(T("The negative prompt can't leave out adults here. Remove words such as \"adult\" or \"old\"."));
        order = order with { Negative = negative };
        if (UsesSnapshot && !Has(ModelCatalog.Snapshot.Name))
        {
            await FetchAsync([InModels(ModelCatalog.Snapshot)], stop);
            StopDrawer(); // It looks for the folder when it starts.
        }
        for (var i = 0; i < order.Count; i++) await DrawOneAsync(order, prompt, order.Seed + i, i, stop);
    });

    /// <summary>What the user doesn't want, and what the model itself must be kept from. Many models of others were made with sexual pictures, and show them without being asked.</summary>
    private static string NegativeFor(Order order, string prompt)
    {
        if (!UsesNegative(Sampling)) return "";
        var sexual = PromptGuard.IsForAdults(PonyPrompt.Split(order.Idea).Positive, prompt);
        var written = PonyPrompt.Split(order.Prompt ?? "").Negative;
        return string.Join(", ", new[]
        {
            order.Negative,
            sexual ? PromptGuard.WithoutAdults(written) : written,
            IsPony && written.Length == 0 ? PonyPrompt.UsualNegative : "",
            PromptGuard.MustBeDecent(order.Idea, prompt) && Own is { Kind: ModelKind.StableDiffusion or ModelKind.StableDiffusionXL } ? "nsfw, nude" + (IsPony ? ", rating_explicit, rating_questionable" : "") : "",
            sexual ? "child, teenager, underage, loli, shota" : "",
        }.Where(text => text.Length > 0));
    }

    private static async Task DrawOneAsync(Order order, string prompt, long seed, int index, CancellationToken stop)
    {
        var which = order.Count > 1 ? F($"Picture {index + 1} of {order.Count}: ") : "";
        double Part(double part) => (index + part) / order.Count;
        var (sampling, key) = (Sampling, ModelKey);
        var steps = sampling.Steps;
        if (drawer is not { Running: true } || drawerModel != key)
        {
            Set(StudioState.Starting, which + T("Loading the model…"), Part(0));
            StopDrawer();
            drawer = await LocalServer.StartAsync(Path.Combine(EngineFolder, "sd-server.exe"), DrawerOptions, "sdcpp/v1/capabilities", stop);
            drawerModel = key;
        }
        var server = drawer;
        Set(StudioState.Drawing, which + T("Loading the model…"), Part(0));
        string? job = null;
        try
        {
            using (var answer = await server.Client.PostAsJsonAsync("sdcpp/v1/img_gen", new
            {
                // The engine would load any file that a prompt names between < and >.
                prompt = prompt.Replace('<', ' '), negative_prompt = NegativeFor(order, prompt).Replace('<', ' '), lora = UsesSnapshot ? new[] { new { path = ModelCatalog.Snapshot.Name, multiplier = 1 } } : [],
                width = order.Width, height = order.Height, seed, batch_count = 1, output_format = "png", preview = "proj", preview_interval = 1, embed_image_metadata = true,
                // This VAE needs so much memory for a whole picture that the graphics card stopped. Tiles take about 3 seconds.
                vae_tiling_params = new { enabled = Own is { Kind: ModelKind.QwenImage or ModelKind.Flux } },
                sample_params = sampling.ForEngine(IsFlux, Own is { Kind: ModelKind.QwenImage } && sampling is { Steps: 8, Guidance: 1, Scheduler: "" } ? QwenTurboSigmas : []),
            }, stop))
            {
                answer.EnsureSuccessStatusCode();
                using var started = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(stop));
                job = started.RootElement.GetProperty("id").GetString();
            }
            var pace = new Pace(steps, Installed.Speed.GetValueOrDefault(key) * order.Width * order.Height / 1e6);
            var clock = Stopwatch.StartNew();
            while (true)
            {
                await Task.Delay(400, stop);
                using var json = JsonDocument.Parse(await server.Client.GetStringAsync("sdcpp/v1/jobs/" + job, stop));
                var now = Job.Read(json.RootElement);
                if (now.Status == "failed")
                {
                    // After trouble with the graphics card the engine can't go on, so the next picture gets a new one.
                    var log = server.Log;
                    ErrorLog.Write(new InvalidOperationException(now.Error + "\n" + log), "in the picture engine");
                    StopDrawer();
                    throw new EngineException(log.Contains("device lost", StringComparison.OrdinalIgnoreCase)
                        ? T("The graphics card stopped for a moment, so the picture wasn't finished. Try again. If it happens often, close other programs that use the graphics card, or choose a smaller picture or model.")
                        : F($"The picture wasn't made: {now.Error}"));
                }
                if (now.Status == "cancelled") throw new OperationCanceledException();
                if (now.Status == "completed")
                {
                    var picture = await PictureLibrary.AddAsync(now.Image!, new("", order.Idea, order.Prompt ?? prompt, order.Width, order.Height, seed, now.Seconds, ModelTitle, DateTime.Now, order.Negative, sampling));
                    if (pace.Measured)
                    {
                        Installed.Speed[key] = pace.Step / (order.Width * order.Height / 1e6);
                        SaveInstalled();
                    }
                    Preview = null;
                    Made?.Invoke(picture);
                    return;
                }
                if (now.Preview is not null) Preview = now.Preview;
                var time = clock.Elapsed.TotalSeconds;
                if (now.Stage == "sampling") pace.Tell(now.Done, time);
                var line = now.Stage switch
                {
                    "sampling" => F($"Step {Math.Min(now.Done + 1, steps)} of {steps}") + (pace.Step > 0 ? ", " + Left(pace.Left(time) + pace.Step * 0.4) : ""),
                    "vae_decode" or "encoding" => T("Finishing the picture…"),
                    "conditioning" => T("Reading the prompt…"),
                    _ => T("Loading the model…"),
                };
                Set(StudioState.Drawing, which + line, Part(now.Stage switch
                {
                    "sampling" => 0.05 + 0.88 * pace.Part(time),
                    "vae_decode" => 0.94, "encoding" => 0.99, _ => 0.02,
                }));
            }
        }
        catch (HttpRequestException) when (!server.Running) { throw server.Problem(); }
        catch (OperationCanceledException) when (job is not null)
        {
            // The engine only looks at a request to stop between two steps, which can take long. Ending it is immediate.
            StopDrawer();
            throw;
        }
    }

    private static IEnumerable<string> DrawerOptions(int port, string password)
    {
        List<string> options =
        [
            .. Own switch
            {
                null => new[] { "--diffusion-model", InFolder(Installed.Version), "--llm", InFolder(Installed.Text), "--vae", InFolder(Installed.Decoder) },
                { Kind: ModelKind.Flux, Complete: false } own => ["--diffusion-model", own.Path, "--clip_l", PartPath(own, PartKind.Clip), "--t5xxl", PartPath(own, PartKind.Text), "--vae", PartPath(own, PartKind.Decoder)],
                { Kind: ModelKind.ZImage or ModelKind.QwenImage } own => ["--diffusion-model", own.Path, "--llm", PartPath(own, PartKind.Text), "--vae", PartPath(own, PartKind.Decoder)],
                { IsPony: true } own => ["-m", own.Path, "--vae", PartPath(own, PartKind.Decoder)],
                { } own => ["-m", own.Path],
            },
            "--listen-ip", "127.0.0.1", "--listen-port", $"{port}", "--api-key", password, "--no-media-view",
            // Gives the memory back when no picture follows.
            "--weight-residency-ttl", "45",
        ];
        // On a graphics card the engine itself brings in the model piece by piece and finishes the picture in tiles when the memory is too small.
        if (Installed.OnProcessor) options.AddRange(["--backend", "cpu"]);
        // When the graphics card is full, work on it can take so long that Windows restarts its driver. Measured with Qwen-Image 2.1 (13 GB) on a 16 GB card:
        // the steps failed each time without this, and never with 2.5 GB left free. The model is brought in piece by piece then.
        // Smaller Qwen-Image and FLUX files need it too: their text encoder is large, and the card stopped when the picture was finished.
        else if (Own is { Size: > LargeModel } or { Kind: ModelKind.QwenImage or ModelKind.Flux }) options.AddRange(["--max-vram", "-2.5"]);
        // The processor reads a prompt in 15 seconds with the exact text encoder. The smaller ones would take 90 there, and 5 on the card, also in pieces on a small one.
        if (!Installed.OnProcessor && Own is { Kind: ModelKind.QwenImage } used && new FileInfo(PartPath(used, PartKind.Text)) is { Exists: true, Length: > LargeText } text
            && !Suggestion.CardHoldsText(Memory.Value.Card, text.Length)) options.AddRange(["--backend", "te=cpu"]);
        if (IsQwen && Has(ModelCatalog.Snapshot.Name)) options.AddRange(["--lora-model-dir", StudioFolders.Additions]);
        return options;
    }

    public static string ShortVersion => ModelCatalog.VersionName().Match(Installed.Version).Value.ToUpperInvariant();

    /// <summary>Seconds that a picture of this size takes, from the last one, with loading the model. Null before the first one.</summary>
    public static double? Estimate(int width, int height) =>
        Installed.Speed.TryGetValue(ModelKey, out var speed) ? speed * width * height / 1e6 * (Sampling.Steps + 0.4) + 12 : null;

    public static void StopDrawer()
    {
        drawer?.Dispose();
        drawer = null;
    }

    /// <summary>One thing at a time. Tells about trouble with an <see cref="EngineException"/>, and says nothing when the user stopped it.</summary>
    private static async Task RunAsync(StudioState state, Func<CancellationToken, Task> action)
    {
        if (IsBusy) return;
        using var stop = work = new CancellationTokenSource();
        Set(state, "", 0);
        try { await action(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            throw new EngineException(state == StudioState.Downloading ? F($"The download stopped: {e.Message} It goes on from here next time.") : e.Message);
        }
        finally
        {
            work = null;
            Preview = null;
            Set(StudioState.Idle, "", 0);
        }
    }

    private static void Set(StudioState state, string line, double progress)
    {
        State = state;
        Say(line, progress);
    }

    private static void Say(string line, double progress)
    {
        (Line, Progress) = (line, Math.Clamp(progress, 0, 1));
        Changed?.Invoke();
    }

    internal static string Left(double seconds) => seconds < 90 ? F($"{Math.Ceiling(seconds):0} s left") : F($"{Math.Ceiling(seconds / 60):0} min left");

    private static Installed LoadInstalled()
    {
        StudioFolders.Prepare();
        try
        {
            var all = JsonSerializer.Deserialize<Installed>(File.ReadAllText(StudioFolders.Settings)) ?? new();
            static string? Find(string? path) => path is null ? null : StudioFolders.Locate(path);
            all.Own = [.. all.Own.Select(m => m with { Path = Find(m.Path)!, Text = Find(m.Text), Decoder = Find(m.Decoder), Clip = Find(m.Clip) }).DistinctBy(m => m.Path, StringComparer.OrdinalIgnoreCase)];
            (all.OwnInUse, all.Writer) = (Find(all.OwnInUse)!, Find(all.Writer)!);
            return all;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    private static void SaveInstalled()
    {
        Directory.CreateDirectory(Folder);
        var temp = StudioFolders.Settings + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Installed, Json));
        File.Move(temp, StudioFolders.Settings, overwrite: true);
    }

    /// <summary>The speed of the last seconds.</summary>
    private sealed class Rate(long start)
    {
        private readonly Queue<(long Time, long Done)> points = new([(Environment.TickCount64, start)]);

        public double Measure(long done)
        {
            var now = Environment.TickCount64;
            points.Enqueue((now, done));
            while (points.Count > 2 && now - points.Peek().Time > 6000) points.Dequeue();
            var (time, before) = points.Peek();
            return now > time ? Math.Max(0, (done - before) * 1000.0 / (now - time)) : 0;
        }
    }
}
