using System.Diagnostics;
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
}

/// <param name="Shape">Width to height.</param>
internal sealed record Order(string Idea, string? Prompt, int Width, int Height, long Seed, int Count);

internal enum StudioState { Idle, Downloading, Writing, Starting, Drawing }

/// <summary>Gets the engine and the model, and makes the pictures. There is one for the whole app. Use from the UI thread.</summary>
internal static class Studio
{
    public const int Steps = 8;
    // The engines are fixed to the versions this app was tested with, because their options change often.
    private static readonly WebFile Engine = new("engine.zip", new("https://github.com/leejet/stable-diffusion.cpp/releases/download/master-1307-0a45f1e/sd-master-0a45f1e-bin-win-vulkan-x64.zip"),
        32977078, "c5243240d92027d2b59e835e8e863d83bfad5494b2ba551707189767ef56b8f8");
    private static readonly WebFile Writer = new("writer.zip", new("https://github.com/ggml-org/llama.cpp/releases/download/b13721/llama-b13721-bin-win-vulkan-x64.zip"),
        31191694, "3f70ff3e095674ff18579206c09eaf1a19f662b59fdea535fca6d7a589bdc2f5");
    private static readonly HttpClient Web = CreateClient();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static CancellationTokenSource? work;
    private static LocalServer? drawer, writer;
    private static string drawerModel = "";

    public static string Folder { get; } = Path.Combine(AppInfo.DataFolder, "ai");
    private static string ModelFolder => Path.Combine(Folder, "models");
    private static string EngineFolder => Path.Combine(Folder, "engine " + Engine.Sha256[..8]);
    private static string WriterFolder => Path.Combine(Folder, "writer " + Writer.Sha256[..8]);
    private static string InstalledPath => Path.Combine(Folder, "installed.json");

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

    public static bool IsReady => Installed.Version.Length > 0 && Has(Installed.Version) && Has(Installed.Text) && Has(Installed.Decoder)
        && File.Exists(Path.Combine(EngineFolder, "sd-server.exe")) && File.Exists(Path.Combine(WriterFolder, "llama-server.exe"));

    private static bool Has(string file) => file.Length > 0 && File.Exists(Path.Combine(ModelFolder, file));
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
        if (!File.Exists(Path.Combine(EngineFolder, "sd-server.exe"))) parts.Add((Engine, Path.Combine(Folder, Engine.Name)));
        if (!File.Exists(Path.Combine(WriterFolder, "llama-server.exe"))) parts.Add((Writer, Path.Combine(Folder, Writer.Name)));
        parts.AddRange(new[] { offer.Decoder, offer.Text, version.File }.Select(f => (f, Path.Combine(ModelFolder, FileName(f)))));
        return parts;
    }

    /// <summary>How many bytes are still missing for a version.</summary>
    public static long Missing(ModelCatalog.Offer offer, ModelVersion version) => Parts(offer, version).Sum(p => p.File.Size - FileDownload.Have(p.File, p.Path));

    public static void Stop() => work?.Cancel();

    /// <summary>Downloads what is missing and uses that version from now on.</summary>
    public static Task InstallAsync(ModelCatalog.Offer offer, Choice choice) => RunAsync(StudioState.Downloading, async stop =>
    {
        var parts = Parts(offer, choice.Version);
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
        (Installed.Version, Installed.Text, Installed.Decoder) = (FileName(choice.Version.File), FileName(offer.Text), FileName(offer.Decoder));
        Installed.OnProcessor = choice.Fit == Fit.Processor;
        SaveInstalled();
    });

    private static void Unpack(WebFile zip, string folder)
    {
        var path = Path.Combine(Folder, zip.Name);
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
        (Installed.Version, Installed.OnProcessor) = (FileName(choice.Version.File), choice.Fit == Fit.Processor);
        SaveInstalled();
        Changed?.Invoke();
    }

    /// <summary>Deletes a version that isn't in use. It can be downloaded again at any time.</summary>
    public static void Delete(ModelVersion version)
    {
        var name = FileName(version.File);
        if (IsBusy || name == Installed.Version) return;
        File.Delete(Path.Combine(ModelFolder, name));
        Changed?.Invoke();
    }

    /// <summary>Only writes the prompt, to look at it or change it before the picture is made.</summary>
    public static Task WriteAsync(string idea) => RunAsync(StudioState.Writing, stop => WriteCoreAsync(idea, stop));

    private static async Task<string> WriteCoreAsync(string idea, CancellationToken stop)
    {
        Set(StudioState.Writing, T("Writing the prompt…"), 0);
        StopDrawer(); // Both together need too much memory.
        var prompt = await PromptWriter.WriteAsync(idea, Path.Combine(WriterFolder, "llama-server.exe"), Path.Combine(ModelFolder, Installed.Text), !Installed.OnProcessor, s => writer = s, stop);
        Written?.Invoke(prompt);
        return prompt;
    }

    public static Task DrawAsync(Order order) => RunAsync(StudioState.Starting, async stop =>
    {
        var prompt = order.Prompt ?? await WriteCoreAsync(order.Idea, stop);
        for (var i = 0; i < order.Count; i++) await DrawOneAsync(order, prompt, order.Seed + i, i, stop);
    });

    private static async Task DrawOneAsync(Order order, string prompt, long seed, int index, CancellationToken stop)
    {
        var which = order.Count > 1 ? F($"Picture {index + 1} of {order.Count}: ") : "";
        double Part(double part) => (index + part) / order.Count;
        if (drawer is not { Running: true } || drawerModel != Installed.Version)
        {
            Set(StudioState.Starting, which + T("Loading the model…"), Part(0));
            StopDrawer();
            drawer = await LocalServer.StartAsync(Path.Combine(EngineFolder, "sd-server.exe"), DrawerOptions, "sdcpp/v1/capabilities", stop);
            drawerModel = Installed.Version;
        }
        var server = drawer;
        Set(StudioState.Drawing, which + T("Loading the model…"), Part(0));
        string? job = null;
        try
        {
            using (var answer = await server.Client.PostAsJsonAsync("sdcpp/v1/img_gen", new
            {
                prompt, width = order.Width, height = order.Height, seed, batch_count = 1, output_format = "png", preview = "proj", preview_interval = 1, embed_image_metadata = true,
                sample_params = new { sample_steps = Steps, guidance = new { txt_cfg = 1.0 } },
            }, stop))
            {
                answer.EnsureSuccessStatusCode();
                using var started = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(stop));
                job = started.RootElement.GetProperty("id").GetString();
            }
            var pace = new Pace(Steps, Installed.Speed.GetValueOrDefault(Installed.Version) * order.Width * order.Height / 1e6);
            var clock = Stopwatch.StartNew();
            while (true)
            {
                await Task.Delay(400, stop);
                using var json = JsonDocument.Parse(await server.Client.GetStringAsync("sdcpp/v1/jobs/" + job, stop));
                var now = Job.Read(json.RootElement);
                if (now.Status == "failed") throw new EngineException(F($"The picture wasn't made: {now.Error}"));
                if (now.Status == "cancelled") throw new OperationCanceledException();
                if (now.Status == "completed")
                {
                    var picture = await PictureLibrary.AddAsync(now.Image!, new("", order.Idea, prompt, order.Width, order.Height, seed, now.Seconds, ModelCatalog.ModelName + " " + ShortVersion, DateTime.Now));
                    if (pace.Measured)
                    {
                        Installed.Speed[Installed.Version] = pace.Step / (order.Width * order.Height / 1e6);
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
                    "sampling" => F($"Step {Math.Min(now.Done + 1, Steps)} of {Steps}") + (pace.Step > 0 ? ", " + Left(pace.Left(time) + pace.Step * 0.4) : ""),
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
        string Model(string file) => Path.Combine(ModelFolder, file);
        List<string> options =
        [
            "--diffusion-model", Model(Installed.Version), "--llm", Model(Installed.Text), "--vae", Model(Installed.Decoder),
            "--listen-ip", "127.0.0.1", "--listen-port", $"{port}", "--api-key", password, "--no-media-view", "--cfg-scale", "1.0", "--steps", $"{Steps}",
            // Gives the memory back when no picture follows.
            "--weight-residency-ttl", "45",
        ];
        // On a graphics card the engine itself brings in the model piece by piece and finishes the picture in tiles when the memory is too small.
        if (Installed.OnProcessor) options.AddRange(["--backend", "cpu"]);
        return options;
    }

    public static string ShortVersion => ModelCatalog.VersionName().Match(Installed.Version).Value.ToUpperInvariant();

    /// <summary>Seconds that a picture of this size takes, from the last one, with loading the model. Null before the first one.</summary>
    public static double? Estimate(int width, int height) =>
        Installed.Speed.TryGetValue(Installed.Version, out var speed) ? speed * width * height / 1e6 * (Steps + 0.4) + 12 : null;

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
        try { return JsonSerializer.Deserialize<Installed>(File.ReadAllText(InstalledPath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    private static void SaveInstalled()
    {
        Directory.CreateDirectory(Folder);
        var temp = InstalledPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Installed, Json));
        File.Move(temp, InstalledPath, overwrite: true);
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
