using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MetaApp.Core;
using Microsoft.Win32;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Pictures;

public partial class CreateView : UserControl
{
    private static readonly (string Name, double Ratio)[] ShapeList = [("Portrait", 2 / 3.0), ("Tall", 9 / 16.0), ("Square", 1), ("Landscape", 3 / 2.0), ("Wide", 16 / 9.0)];
    /// <summary>In megapixels.</summary>
    private static readonly (string Name, double Pixels)[] SizeList = [("Quick", 0.4), ("Standard", 1.0), ("Large", 1.6)];
    /// <summary>Stable Diffusion 1.5 and 2 learned from small pictures, and repeat things in larger ones.</summary>
    private static readonly (string Name, double Pixels)[] SmallSizeList = [("Quick", 0.25), ("Standard", 0.4), ("Large", 0.6)];
    private static readonly string[] StepList = ["4", "8", "15", "20", "25", "40"], GuidanceList = ["1", "1.5", "2", "3.5", "5", "7", "9"];

    private PcHardware? pc;
    private ModelCatalog.Offer? offer;
    private IReadOnlyList<Choice> choices = [];
    private Choice? best;
    private bool setupOpen, partsOpen, updating;
    private string promptFor = "";
    private Picture? shown;
    private byte[]? previewShown;

    public CreateView()
    {
        InitializeComponent();
        StudioFolders.Create();
        AddOptions(Shapes, "Shape", ShapeList.Select(s => s.Name), AppSettings.Current.PictureShape);
        AddOptions(Sizes, "Size", SizeList.Select(s => s.Name), AppSettings.Current.PictureSize);
        AddOptions(Counts, "Count", ["1", "2", "4"], "1");
        AddOptions(StepOptions, "Steps", StepList, "25", KeepOwnOptions);
        AddOptions(GuidanceOptions, "Guidance", GuidanceList, "5", KeepOwnOptions);
        Improve.IsChecked = AppSettings.Current.WritePrompts;
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        Studio.Changed += ShowState;
        Studio.Made += ShowNew;
        Studio.Written += ShowPrompt;
        Changed += ShowTexts;
        ShowTexts();
        ShowStrip(PictureLibrary.All.FirstOrDefault());
        setupOpen = !Studio.IsReady;
        ShowState();
        if (setupOpen) _ = DetectAsync();
        _ = FindOwnAsync();
    }

    // ---- This PC and the models

    private async Task DetectAsync()
    {
        DetectButton.IsEnabled = false;
        SuggestionText.Text = T("Looking at this PC…");
        try
        {
            pc = await PcHardware.DetectAsync();
            ShowFacts();
            ShowModels();
            SuggestionText.Text = T("Getting the list of models…");
            offer = await Studio.FindModelsAsync();
            choices = [.. offer.Versions.Select(v => Suggestion.Check(pc, v, offer.Text.Size))];
            best = Suggestion.Best(choices);
            ShowModels();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IOException)
        {
            SuggestionText.Text = T("The list of models can't be reached. Check the internet connection and press Detect again.");
        }
        finally { DetectButton.IsEnabled = true; }
    }

    private void ShowFacts()
    {
        if (pc is null) return;
        CardFact.Text = pc.Card?.Name ?? T("None");
        CardFact.ToolTip = string.Join("\n", pc.Cards.Select(c => c.Name));
        CardMemoryFact.Text = pc.Card is { Memory: > 0 and var all } ? F($"{Format.Bytes(all)}, {Format.Bytes(Math.Max(0, all - pc.CardMemoryUsed))} free") : "–";
        MemoryFact.Text = F($"{Format.Bytes(pc.Memory)}, {Format.Bytes(pc.MemoryFree)} free");
        DiskFact.Text = Format.Bytes(pc.DiskFree);
    }

    /// <summary>One version of the app's usual model, to choose from.</summary>
    public sealed record VersionRow(string Name, string Size, string How, string Mark, bool Possible, int Index);

    private void ShowVersions()
    {
        if (offer is null) return;
        var selected = (Versions.SelectedItem as VersionRow)?.Index;
        var rows = choices.Select((c, i) => new VersionRow(c.Version.Name, Format.Bytes(c.Version.File.Size), How(c),
            IsUsed(c) ? T("In use") : c == best ? T("Suggested") : Studio.Has(c.Version) ? T("Downloaded") : "", c.Fit != Fit.No, i)).ToList();
        updating = true;
        if (Versions.ItemsSource is not List<VersionRow> old || !old.SequenceEqual(rows)) Versions.ItemsSource = rows;
        Versions.SelectedIndex = selected ?? choices.ToList().FindIndex(IsUsed) switch { >= 0 and var used => used, _ => best is null ? -1 : choices.ToList().IndexOf(best) };
        updating = false;
        SuggestionText.Text = best is null ? T("This PC has too little memory for this model.") : best.Fit switch
        {
            Fit.Whole => F($"{best.Version.Name} is the most exact version that fits completely into the memory of your graphics card, so it runs at full speed."),
            Fit.Pieces => F($"No version fits completely into the memory of your graphics card. {best.Version.Name} is brought in piece by piece: the same picture, but slower."),
            _ => F($"There is no suitable graphics card, so the processor makes the pictures. {best.Version.Name} needs the least work, but a picture can take many minutes."),
        };
        if (pc is not null && Suggestion.IsCardBusy(pc) && !Studio.Processes.Any())
            SuggestionText.Text += " " + F($"Other programs use {Format.Bytes(pc.CardMemoryUsed)} of its memory now. Close them before you make pictures.");
    }

    private static string How(Choice choice) => How(choice.Fit, choice.Slower);

    private static string How(Fit fit, double slower) => fit switch
    {
        Fit.Whole => T("Full speed"),
        Fit.Pieces => F($"In pieces, about {Math.Max(1.5, Math.Round(slower * 2) / 2):0.#} times slower"),
        Fit.Processor => T("With the processor, slow"),
        _ => T("Too large for this PC"),
    };

    private static bool IsUsed(Choice choice) => UsesUsual && choice.Version.File.Name.EndsWith(Studio.Installed.Version, StringComparison.Ordinal);

    private Choice? SelectedVersion => Versions.SelectedItem is VersionRow row ? choices[row.Index] : null;

    private void VersionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) ShowDetail();
    }

    private async void DetectAgain(object sender, RoutedEventArgs e)
    {
        Versions.SelectedIndex = -1;
        await FindOwnAsync();
        await DetectAsync();
    }

    private void DeleteVersion(object sender, RoutedEventArgs e)
    {
        if (SelectedVersion is not { } choice) return;
        if (MessageBox.Show(Window.GetWindow(this)!, F($"Delete {choice.Version.Name} from this PC? It can be downloaded again later."), T("Create Images"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { Studio.Delete(choice.Version); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowProblem(error.Message); }
        ShowModels();
    }

    // ---- The list of all models

    /// <summary>One model in the list: the app's usual one, another that it offers, or a file of the user.</summary>
    /// <param name="Key">The path of its file. Empty for the usual model, which has versions to choose from.</param>
    public sealed record ModelRow(string Name, string Facts, string Mark, string Group, string Key)
    {
        public bool Possible => true; // A lost file can still be removed from the list.
    }

    private static bool UsesUsual => Studio.IsReady && Studio.Own is null;
    private static bool HasUsual => Studio.Installed.Version is { Length: > 0 } version && File.Exists(Path.Combine(StudioFolders.Models, version));
    private static string KeyInUse => Studio.Own?.Path ?? "";
    private string? SelectedKey => (Models.SelectedItem as ModelRow)?.Key;
    private SuggestedModel? SelectedSuggestion => SelectedKey is { } key ? ModelCatalog.Suggested.FirstOrDefault(m => IsSame(m.Path, key)) : null;
    private OwnModel? SelectedOwn => SelectedKey is { Length: > 0 } key ? OwnAt(key) : null;

    private static bool IsSame(string path, string other) => path.Equals(other, StringComparison.OrdinalIgnoreCase);
    private static OwnModel? OwnAt(string path) => Studio.Installed.Own.FirstOrDefault(m => IsSame(m.Path, path));
    private static bool IsUsed(string key) => key.Length == 0 ? UsesUsual : Studio.IsReady && Studio.Own is { } own && IsSame(own.Path, key);
    private static string Join(params string[] facts) => string.Join("  ·  ", facts.Where(f => f.Length > 0));

    /// <summary>Each model is there once, first those that are on this PC. Called often, so the list stays as it is when nothing changed.</summary>
    /// <param name="select">The key of the model to select. The selection stays without it.</param>
    private void ShowModels(string? select = null)
    {
        ShowVersions();
        ModelRow Row(string name, string facts, bool here, string key, string mark = "") => new(name, facts, IsUsed(key) ? T("In use") : mark, here ? T("On this PC") : T("Can be downloaded"), key);
        var here = HasUsual || choices.Any(c => Studio.Has(c.Version));
        var version = choices.FirstOrDefault(IsUsed) ?? best;
        List<ModelRow> rows = [Row(ModelCatalog.ModelName, version is null ? "" : Join(Format.Bytes(version.Version.File.Size), How(version)), here, "", T("Suggested"))];
        rows.AddRange(ModelCatalog.Suggested.Select(m => Row(m.Name, Join(Format.Bytes(m.File.Size), HowOwn(OwnAt(m.Path) ?? m.Model, File.Exists(m.Path))), File.Exists(m.Path), m.Path)));
        rows.AddRange(Studio.Installed.Own.Where(o => !ModelCatalog.Suggested.Any(m => IsSame(m.Path, o.Path))).Select(o => Row(o.Name, Join(o.KindName, Format.Bytes(o.Size), HowOwn(o, true)), true, o.Path)));
        rows = [.. rows.OrderByDescending(r => r.Group == T("On this PC"))];

        var wanted = select ?? SelectedKey ?? KeyInUse;
        updating = true;
        if (Models.ItemsSource is not ListCollectionView { SourceCollection: List<ModelRow> old } || !old.SequenceEqual(rows))
        {
            var view = new ListCollectionView(rows);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ModelRow.Group)));
            Models.ItemsSource = view;
        }
        Models.SelectedItem = rows.FirstOrDefault(r => IsSame(r.Key, wanted)) ?? rows.FirstOrDefault(r => IsSame(r.Key, KeyInUse)) ?? rows[0];
        updating = false;
        if (select is not null) Models.ScrollIntoView(Models.SelectedItem);
        ShowDetail();
    }

    private string HowOwn(OwnModel own, bool expected)
    {
        if (expected && !own.Exists) return T("The file isn't there any more");
        if (pc is null) return "";
        var (fit, slower) = FitOf(own, pc);
        return How(fit, slower);
    }

    private static (Fit Fit, double Slower) FitOf(OwnModel own, PcHardware pc)
    {
        long text = 0;
        try { text = own.Text is { } path ? new FileInfo(path).Length : own.Kind switch { ModelKind.QwenImage => ModelCatalog.QwenText.Size, ModelKind.Flux when !own.Complete => ModelCatalog.FluxText.Size, _ => 0 }; }
        catch (IOException) { }
        return Suggestion.Check(pc, own.Size, text);
    }

    private void ModelSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) ShowDetail();
    }

    /// <summary>Everything about the selected model, and what can be done with it.</summary>
    private void ShowDetail()
    {
        if (Models.SelectedItem is not ModelRow row) return;
        var (usual, suggested, own, version) = (row.Key.Length == 0, SelectedSuggestion, SelectedOwn, SelectedVersion);
        static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

        DetailName.Text = row.Name;
        DetailMark.Text = row.Mark;
        DetailFacts.Text = usual && version is not null ? Join(version.Version.Name, Format.Bytes(version.Version.File.Size), How(version)) : row.Facts;
        DetailFacts.Visibility = If(DetailFacts.Text.Length > 0);
        DetailAbout.Text = usual ? T("Realistic and quick, the best start for most PCs. Free for any use") : suggested is not null ? T(suggested.About) : row.Key;
        PageLink.Visibility = If(usual || suggested is not null);
        VersionArea.Visibility = If(usual);

        var used = usual && version is not null ? IsUsed(version) : IsUsed(row.Key);
        var missing = usual ? version is null || offer is null ? null : Studio.Missing(offer, version.Version)
            : own is { Exists: true } ? Studio.Missing(own, offer) : suggested is not null ? Studio.Missing(suggested, offer) : 0;
        var possible = usual ? version is not null : (suggested is not null || own is { Exists: true }) && (pc is null || FitOf(own ?? suggested!.Model, pc).Fit != Fit.No);
        UseButton.IsEnabled = possible && !used && !Studio.IsBusy;
        UseButton.Content = used ? T("In use") : missing switch { null => T("Download"), 0 => T("Use this model"), { } size when own is { Exists: true } => F($"Download {Format.Bytes(size)} and use this model"), { } size => F($"Download {Format.Bytes(size)}") };
        UseButton.Tag = used || missing == 0 ? "\uE73E" : "\uE896";
        DeleteButton.Visibility = If(usual && version is not null && !used && Studio.Has(version.Version));
        ForgetButton.Visibility = If(own is not null && suggested is null);
        AddButton.IsEnabled = DeleteButton.IsEnabled = ForgetButton.IsEnabled = OwnParts.IsEnabled = StepOptions.IsEnabled = GuidanceOptions.IsEnabled = !Studio.IsBusy;

        OwnOptions.Visibility = If(own is not null);
        if (own is null) return;
        updating = true;
        Choose(StepOptions, own.Steps.ToString(CultureInfo.InvariantCulture));
        Choose(GuidanceOptions, own.Guidance.ToString(CultureInfo.InvariantCulture));
        updating = false;
        PartsButton.Visibility = If(own.Parts.Count > 0);
        PartsButton.Tag = partsOpen ? "\uE70E" : "\uE70D";
        OwnParts.Visibility = If(own.Parts.Count > 0 && partsOpen);
        ClipArea.Visibility = If(own.Parts.Contains(PartKind.Clip));
        ShowPart(own, PartKind.Clip, ClipFile, ClipReset);
        ShowPart(own, PartKind.Text, TextFile, TextReset);
        ShowPart(own, PartKind.Decoder, DecoderFile, DecoderReset);
    }

    private void ToggleParts(object sender, RoutedEventArgs e)
    {
        partsOpen = !partsOpen;
        ShowDetail();
    }

    /// <summary>Downloads what the selected model still needs, and makes pictures with it from now on.</summary>
    private async void UseSelected(object sender, RoutedEventArgs e)
    {
        if (SelectedKey is not { } key || Studio.IsBusy) return;
        if (key.Length == 0)
        {
            if (SelectedVersion is not { } choice || offer is null) return;
            if (Studio.Installed is { Text.Length: > 0, Decoder.Length: > 0 } && Studio.Missing(offer, choice.Version) == 0) Studio.Use(choice);
            else await Try(() => Studio.InstallAsync(offer, choice));
            if (IsUsed(choice)) setupOpen = false;
        }
        else
        {
            var (suggested, own) = (SelectedSuggestion, SelectedOwn);
            pc ??= await PcHardware.DetectAsync();
            var (fit, _) = FitOf(own ?? suggested!.Model, pc);
            if (fit == Fit.No)
            {
                ShowProblem(T("This PC has too little memory for this model."));
                return;
            }
            await Try(() => suggested is not null ? Studio.InstallAsync(suggested, offer, fit == Fit.Processor) : Studio.InstallAsync(own!, offer, fit == Fit.Processor));
            if (IsUsed(key)) setupOpen = false;
        }
        ShowState();
    }

    private void ToggleSetup(object sender, RoutedEventArgs e)
    {
        setupOpen = !setupOpen || !Studio.IsReady;
        if (setupOpen) ShowModels(KeyInUse);
        ShowState();
        if (!setupOpen) return;
        if (offer is null) _ = DetectAsync();
        _ = FindOwnAsync();
    }

    private void OpenModelPage(object sender, RoutedEventArgs e) => AppInfo.Open(SelectedSuggestion?.Page ?? ModelCatalog.Page);

    // ---- Models of the user

    private static void ShowPart(OwnModel own, PartKind part, TextBlock text, Button reset)
    {
        var path = own.PartOf(part);
        text.Text = path is null ? F($"{ModelFile.Wanted(part, own.Kind)}, downloaded by the app") : Path.GetFileName(path);
        text.ToolTip = path;
        reset.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenModelFolder(object sender, RoutedEventArgs e) => AppInfo.Open(Studio.Folder);

    private async Task FindOwnAsync()
    {
        await Studio.FindOwnAsync();
        ShowModels();
    }

    private void AddOwn(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = T("Add a model file…"), Filter = $"{T("Model files")}|{ModelFile.Pattern}" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        TryNow(() =>
        {
            var own = ModelFile.Open(dialog.FileName);
            if (Studio.Installed.Own.FirstOrDefault(m => m.Path.Equals(own.Path, StringComparison.OrdinalIgnoreCase)) is { } known) own = known;
            else Studio.Keep(own);
            ShowModels(own.Path);
        });
    }

    private void ChooseClip(object sender, RoutedEventArgs e) => ChoosePart(PartKind.Clip);
    private void ResetClip(object sender, RoutedEventArgs e) => KeepPart(PartKind.Clip, null);
    private void ChooseText(object sender, RoutedEventArgs e) => ChoosePart(PartKind.Text);
    private void ChooseDecoder(object sender, RoutedEventArgs e) => ChoosePart(PartKind.Decoder);
    private void ResetText(object sender, RoutedEventArgs e) => KeepPart(PartKind.Text, null);
    private void ResetDecoder(object sender, RoutedEventArgs e) => KeepPart(PartKind.Decoder, null);

    private void ChoosePart(PartKind part)
    {
        if (SelectedOwn is not { } own) return;
        var dialog = new OpenFileDialog
        {
            Title = $"{part switch { PartKind.Text => T("Text encoder"), PartKind.Clip => "CLIP", _ => "VAE" }}: {ModelFile.Wanted(part, own.Kind)}", Filter = $"{T("Model files")}|{ModelFile.Pattern}",
            InitialDirectory = Path.GetDirectoryName(own.PartOf(part) ?? own.Path),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        TryNow(() =>
        {
            ModelFile.CheckPart(dialog.FileName, part, own.Kind);
            KeepPart(part, dialog.FileName);
        });
    }

    private void KeepPart(PartKind part, string? path)
    {
        if (SelectedOwn is not { } own || Studio.IsBusy) return;
        Studio.Keep(own.With(part, path));
        ShowModels(own.Path);
    }

    private void KeepOwnOptions()
    {
        if (updating || SelectedOwn is not { } own) return;
        Studio.Keep(own with { Steps = int.Parse(Chosen(StepOptions), CultureInfo.InvariantCulture), Guidance = double.Parse(Chosen(GuidanceOptions), CultureInfo.InvariantCulture) });
    }

    private void ForgetOwn(object sender, RoutedEventArgs e)
    {
        if (SelectedOwn is not { } own) return;
        Studio.Forget(own);
        ShowModels();
        if (!Studio.IsReady && offer is null) _ = DetectAsync();
    }

    private async void GetWriter(object sender, RoutedEventArgs e)
    {
        if (UsesUsualWriter) return;
        await Try(async () =>
        {
            try { offer ??= await Studio.FindModelsAsync(); }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new EngineException(T("The list of models can't be reached. Check the internet connection and press Detect again."));
            }
            await Studio.InstallWriterAsync(offer);
        });
        ShowState();
    }

    private async void UseFreeWriter(object sender, RoutedEventArgs e)
    {
        if (UsesFreeWriter) return;
        await Try(() => Studio.UseWriterAsync(null));
        ShowState();
    }

    private async void ChooseWriter(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = T("Prompt writer"), Filter = "GGUF|*.gguf" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            ShowWriters();
            return;
        }
        await Try(() =>
        {
            ModelFile.CheckWriter(dialog.FileName);
            return Studio.UseWriterAsync(dialog.FileName);
        });
        ShowState();
    }

    /// <summary>Which language model writes the prompts, and the choice of others.</summary>
    private void ShowWriters()
    {
        var (writer, free) = (Studio.Installed.Writer, Studio.FreeWriterPath);
        WriterName.Text = !Studio.CanWrite ? F($"Not on this PC yet. It is downloaded together with the first model ({Format.Bytes(ModelCatalog.FreeWriter.Size)}), or now with one of these buttons.") : Path.GetFileNameWithoutExtension(writer.Length == 0 ? Studio.Installed.Text : writer);
        WriterName.ToolTip = writer.Length > 0 ? writer : null;
        WriterChoices.IsEnabled = !Studio.IsBusy;
        FreeWriterButton.Content = File.Exists(free) ? T("Uncensored") : F($"Uncensored, download {Format.Bytes(ModelCatalog.FreeWriter.Size)}");
        // A click selects a button at once, but what counts is what is really used.
        UsualWriterButton.IsChecked = UsesUsualWriter;
        FreeWriterButton.IsChecked = UsesFreeWriter;
        OwnWriterButton.IsChecked = Studio.CanWrite && !UsesUsualWriter && !UsesFreeWriter;
    }

    private static bool UsesUsualWriter => Studio.CanWrite && Studio.Installed.Writer.Length == 0;
    private static bool UsesFreeWriter => Studio.CanWrite && Studio.Installed.Writer == Studio.FreeWriterPath;

    private void TryNow(Action action)
    {
        HideProblem(this, new RoutedEventArgs());
        try { action(); }
        catch (EngineException e) { ShowProblem(e.Message); }
    }

    // ---- Making pictures

    private (int Width, int Height) PictureSize()
    {
        var ratio = ShapeList.First(s => s.Name == Chosen(Shapes)).Ratio;
        return SizeFor(ratio, (Studio.Own?.Kind == ModelKind.StableDiffusion ? SmallSizeList : SizeList).First(s => s.Name == Chosen(Sizes)).Pixels);
    }

    /// <summary>The engine works with blocks of 16 pixels, and pictures are best when both sides are a multiple of 64.</summary>
    internal static (int Width, int Height) SizeFor(double ratio, double megapixels)
    {
        static int Round(double side) => Math.Max(256, (int)Math.Round(side / 64) * 64);
        var height = Math.Sqrt(megapixels * 1024 * 1024 / ratio);
        return (Round(height * ratio), Round(height));
    }

    private async void Create(object sender, RoutedEventArgs e) => await CreateAsync();

    private async Task CreateAsync()
    {
        var idea = Idea.Text.Trim();
        if (Studio.IsBusy || !Studio.IsReady) return;
        if (idea.Length == 0)
        {
            Idea.Focus();
            return;
        }
        var improve = Improve.IsChecked == true && Studio.CanWrite;
        // A prompt that was written for this idea, or changed by hand since then, is used as it is.
        var prompt = !improve ? idea : promptFor == idea && Prompt.Text.Trim() is { Length: > 0 } ready ? ready : null;
        var (width, height) = PictureSize();
        var seed = KeepSeed.IsChecked == true && shown is not null ? shown.Seed : Random.Shared.Next(1, int.MaxValue - 10);
        await Try(() => Studio.DrawAsync(new(idea, prompt, width, height, seed, int.Parse(Chosen(Counts)))));
    }

    private async void WritePrompt(object sender, RoutedEventArgs e)
    {
        var idea = Idea.Text.Trim();
        if (idea.Length > 0 && !Studio.IsBusy && Studio.IsReady && Studio.CanWrite) await Try(() => Studio.WriteAsync(idea));
    }

    private void ShowPrompt(string prompt)
    {
        Prompt.Text = prompt;
        promptFor = Idea.Text.Trim();
    }

    /// <summary>An empty box would only take room.</summary>
    private void PromptChanged(object sender, TextChangedEventArgs e)
    {
        if (Prompt.Text.Length > 0) Prompt.Visibility = Visibility.Visible;
        else if (!Prompt.IsKeyboardFocused) Prompt.Visibility = Visibility.Collapsed;
    }

    private void IdeaChanged(object sender, TextChangedEventArgs e)
    {
        // An old prompt doesn't belong to a new idea.
        if (promptFor.Length > 0 && Idea.Text.Trim() != promptFor && !Studio.IsBusy) (Prompt.Text, promptFor) = ("", "");
        ShowTime();
    }

    private async void IdeaKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        await CreateAsync();
    }

    private void ImproveChanged(object sender, RoutedEventArgs e)
    {
        if (PromptArea is null) return;
        ShowWriter();
        if (AppSettings.Current.WritePrompts == (Improve.IsChecked == true)) return;
        AppSettings.Current.WritePrompts = Improve.IsChecked == true;
        AppSettings.Current.SaveSoon();
    }

    private void ShowWriter()
    {
        var can = Studio.CanWrite;
        Improve.IsEnabled = can;
        Improve.Opacity = can ? 1 : 0.5;
        PromptArea.Visibility = can && Improve.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StopWork(object sender, RoutedEventArgs e) => Studio.Stop();

    private async Task Try(Func<Task> action)
    {
        HideProblem(this, new RoutedEventArgs());
        try { await action(); }
        catch (EngineException e) { ShowProblem(e.Message, e.NeedsRuntime); }
    }

    private void ShowProblem(string text, bool needsRuntime = false)
    {
        ProblemText.Text = text;
        RuntimeButton.Visibility = needsRuntime ? Visibility.Visible : Visibility.Collapsed;
        Problem.Visibility = Visibility.Visible;
        // It is at the top, and the page may be scrolled down.
        UpdateLayout();
        Problem.BringIntoView();
    }

    private void HideProblem(object sender, RoutedEventArgs e) => Problem.Visibility = Visibility.Collapsed;

    private void GetRuntime(object sender, RoutedEventArgs e) => AppInfo.Open("https://aka.ms/vs/17/release/vc_redist.x64.exe");

    // ---- What is shown

    private void ShowState()
    {
        var (ready, busy) = (Studio.IsReady, Studio.IsBusy);
        Desk.Visibility = ready && !setupOpen ? Visibility.Visible : Visibility.Collapsed;
        Setup.Visibility = setupOpen || !ready ? Visibility.Visible : Visibility.Collapsed;
        ModelButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        ModelButton.Content = setupOpen ? T("Close") : Studio.ModelTitle is { Length: > 34 } name ? name[..33] + "…" : Studio.ModelTitle;
        ModelButton.Tag = setupOpen ? "\uE8BB" : "\uE950";
        ModelButton.ToolTip = setupOpen ? null : Studio.Own?.Path;
        AutomationProperties.SetName(ModelButton, setupOpen ? T("Close") : F($"Model: {Studio.ModelTitle}"));
        ShowModels();
        ShowWriter();
        ShowWriters();
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyText.Text = Studio.Line;
        BusyMeter.Value = Studio.Progress * 100;
        CreateButton.IsEnabled = WriteButton.IsEnabled = !busy;
        ShowTime();
        if (Studio.Preview is { } preview)
        {
            if (preview != previewShown && Decode(preview, 0) is { } image) Shown.Source = image;
            previewShown = preview;
            Empty.Visibility = Visibility.Collapsed;
        }
        else if (previewShown is not null && !busy)
        {
            // Stopped before it was finished.
            previewShown = null;
            Show(shown);
        }
    }

    private void ShowTime()
    {
        if (TimeText is null || Counts.Children.Count == 0 || !Studio.IsReady) return;
        var (width, height) = PictureSize();
        var text = $"{width} × {height}";
        if (Studio.Estimate(width, height) is { } seconds)
        {
            var all = seconds * int.Parse(Chosen(Counts));
            text += all < 90 ? F($", about {Math.Ceiling(all / 5) * 5:0} s") : F($", about {Math.Ceiling(all / 60):0} min");
        }
        TimeText.Text = text;
    }

    private void ShowTexts()
    {
        ShowFacts();
        ShowState();
        Show(shown);
    }

    private void ShowNew(Picture picture)
    {
        previewShown = null;
        ShowStrip(picture);
    }

    /// <summary>A small picture in the row below.</summary>
    public sealed class SmallPicture
    {
        internal SmallPicture(Picture picture) => (Item, path) = (picture, PictureLibrary.PathOf(picture));

        private readonly string path;
        internal Picture Item { get; }
        public string Idea => Item.Idea;
        /// <summary>Read by WPF in the background.</summary>
        public ImageSource? Small => Load(path, 168);
    }

    private void ShowStrip(Picture? selected)
    {
        updating = true;
        var items = PictureLibrary.All.Select(p => new SmallPicture(p)).ToList();
        Strip.ItemsSource = items;
        Strip.SelectedItem = items.FirstOrDefault(i => i.Item == selected);
        if (Strip.SelectedItem is not null) Strip.ScrollIntoView(Strip.SelectedItem);
        updating = false;
        Show(selected);
    }

    private void StripSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && Strip.SelectedItem is SmallPicture small) Show(small.Item);
    }

    private void Show(Picture? picture)
    {
        shown = picture;
        if (picture is null || previewShown is null) Shown.Source = picture is null ? null : Load(PictureLibrary.PathOf(picture), 0);
        Empty.Visibility = Shown.Source is null ? Visibility.Visible : Visibility.Collapsed;
        Tools.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        KeepSeed.IsEnabled = picture is not null;
        if (picture is null) return;
        AutomationProperties.SetName(Shown, picture.Idea);
        ShownIdea.Text = picture.Idea;
        ShownIdea.ToolTip = new TextBlock { Text = picture.Prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
        ShownFacts.Text = $"{picture.Width} × {picture.Height}  ·  {F($"{picture.Seconds:0} s")}  ·  {picture.Model}";
    }

    private static BitmapSource? Load(string path, int height)
    {
        try { return Decode(File.ReadAllBytes(path), height); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static BitmapSource? Decode(byte[] bytes, int height)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            if (height > 0) image.DecodePixelHeight = height;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or COMException or ArgumentException) { return null; }
    }

    // ---- The picture shown

    private void OpenShown(object sender, MouseButtonEventArgs e)
    {
        if (shown is not null && previewShown is null && File.Exists(PictureLibrary.PathOf(shown))) AppInfo.Open(PictureLibrary.PathOf(shown));
    }

    private void CopyShown(object sender, RoutedEventArgs e)
    {
        if (shown is null || Load(PictureLibrary.PathOf(shown), 0) is not { } image) return;
        try { Clipboard.SetImage(image); }
        catch (COMException) { } // Another program is using the clipboard.
    }

    private void SaveShown(object sender, RoutedEventArgs e)
    {
        if (shown is null) return;
        var dialog = new SaveFileDialog { FileName = shown.File, Filter = "PNG|*.png", DefaultExt = ".png" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.Copy(PictureLibrary.PathOf(shown), dialog.FileName, overwrite: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowProblem(error.Message); }
    }

    private void ReuseShown(object sender, RoutedEventArgs e)
    {
        if (shown is null) return;
        promptFor = "";
        Idea.Text = shown.Idea;
        if (shown.Prompt != shown.Idea)
        {
            Improve.IsChecked = true;
            ShowPrompt(shown.Prompt);
        }
        Idea.Focus();
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        if (shown is not null) Process.Start("explorer.exe", $"/select,\"{PictureLibrary.PathOf(shown)}\"")?.Dispose();
    }

    private async void DeleteShown(object sender, RoutedEventArgs e)
    {
        if (shown is not { } picture) return;
        var index = Math.Max(0, PictureLibrary.All.ToList().IndexOf(picture));
        try
        {
            if (!await PictureLibrary.RemoveAsync(picture)) return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowProblem(error.Message); }
        ShowStrip(PictureLibrary.All.ElementAtOrDefault(Math.Min(index, PictureLibrary.All.Count - 1)));
    }

    // ---- Layout

    private void Arrange(double width)
    {
        var narrow = width < 760;
        LeftColumn.Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(Math.Clamp(width * 0.36, 320, 400));
        RightColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(Right, narrow ? 0 : 1);
        Grid.SetRow(Right, narrow ? 1 : 0);
        Right.Margin = narrow ? new Thickness(0, 14, 0, 0) : new Thickness(14, 0, 0, 0);
        // The details stay beside the list as long as possible, so that a click on a model shows them without scrolling.
        var stacked = width < 540;
        ListColumn.Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(Math.Clamp(width * 0.4, 220, 400));
        DetailColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(Detail, stacked ? 0 : 1);
        Grid.SetRow(Detail, stacked ? 1 : 0);
        (Detail.BorderThickness, Detail.Padding, Detail.Margin) = stacked ? (new Thickness(0, 1, 0, 0), new Thickness(0, 16, 0, 0), new Thickness(0, 12, 0, 0)) : (new Thickness(1, 0, 0, 0), new Thickness(20, 8, 0, 0), new Thickness(20, 0, 0, 0));
    }

    private void AddOptions(Panel panel, string group, IEnumerable<string> names, string chosen, Action? changed = null)
    {
        foreach (var name in names)
        {
            var option = new RadioButton { Style = (Style)FindResource("Option"), GroupName = group, Tag = name };
            if (char.IsDigit(name[0])) option.Content = name;
            else Set(option, ContentControl.ContentProperty, () => T(name));
            option.IsChecked = name == chosen;
            option.Checked += (_, _) =>
            {
                if (changed is not null)
                {
                    changed();
                    return;
                }
                (AppSettings.Current.PictureShape, AppSettings.Current.PictureSize) = (Chosen(Shapes), Chosen(Sizes));
                AppSettings.Current.SaveSoon();
                ShowTime();
            };
            panel.Children.Add(option);
        }
        if (Chosen(panel).Length == 0) ((RadioButton)panel.Children[0]).IsChecked = true;
    }

    /// <summary>The value nearest to this one.</summary>
    private static void Choose(Panel panel, string value) => panel.Children.OfType<RadioButton>()
        .MinBy(o => Math.Abs(double.Parse((string)o.Tag, CultureInfo.InvariantCulture) - double.Parse(value, CultureInfo.InvariantCulture)))!.IsChecked = true;

    private static string Chosen(Panel panel) => panel.Children.OfType<RadioButton>().FirstOrDefault(o => o.IsChecked == true)?.Tag as string ?? "";

    /// <summary>Choosing a picture moves only the row of pictures, not the whole page.</summary>
    private void KeepPage(object sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    /// <summary>A long list scrolls itself first, and the page goes on where the list ends.</summary>
    private void PassWheelAtEnd(object sender, MouseWheelEventArgs e)
    {
        var inside = Find((DependencyObject)sender);
        if (inside is null || (e.Delta > 0 ? inside.VerticalOffset <= 0 : inside.VerticalOffset >= inside.ScrollableHeight)) PassWheel(sender, e);

        static ScrollViewer? Find(DependencyObject item) => item as ScrollViewer ?? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(item)).Select(i => Find(VisualTreeHelper.GetChild(item, i))).FirstOrDefault(v => v is not null);
    }

    /// <summary>The lists don't scroll up and down themselves, so the page does.</summary>
    private void PassWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }
}
