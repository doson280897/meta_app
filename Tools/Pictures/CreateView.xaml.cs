using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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

    private PcHardware? pc;
    private ModelCatalog.Offer? offer;
    private IReadOnlyList<Choice> choices = [];
    private Choice? best;
    private bool setupOpen, updating;
    private string promptFor = "";
    private Picture? shown;
    private byte[]? previewShown;

    public CreateView()
    {
        InitializeComponent();
        AddOptions(Shapes, "Shape", ShapeList.Select(s => s.Name), AppSettings.Current.PictureShape);
        AddOptions(Sizes, "Size", SizeList.Select(s => s.Name), AppSettings.Current.PictureSize);
        AddOptions(Counts, "Count", ["1", "2", "4"], "1");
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
            SuggestionText.Text = T("Getting the list of models…");
            offer = await Studio.FindModelsAsync();
            choices = [.. offer.Versions.Select(v => Suggestion.Check(pc, v, offer.Text.Size))];
            best = Suggestion.Best(choices);
            ShowVersions();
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

    /// <summary>One line in the list of versions.</summary>
    public sealed record VersionRow(string Name, string Size, string How, string Mark, bool Possible, int Index);

    private void ShowVersions()
    {
        if (offer is null) return;
        updating = true;
        var selected = (Versions.SelectedItem as VersionRow)?.Index;
        Versions.ItemsSource = choices.Select((c, i) => new VersionRow(c.Version.Name, Format.Bytes(c.Version.File.Size), How(c),
            IsUsed(c) ? T("In use") : c == best ? T("Suggested") : Studio.Has(c.Version) ? T("Downloaded") : "", c.Fit != Fit.No, i)).ToList();
        var wanted = selected ?? (best is null ? -1 : choices.ToList().IndexOf(best));
        Versions.SelectedIndex = wanted;
        updating = false;
        SuggestionText.Text = best is null ? T("This PC has too little memory for this model.") : best.Fit switch
        {
            Fit.Whole => F($"{best.Version.Name} is the most exact version that fits completely into the memory of your graphics card, so it runs at full speed."),
            Fit.Pieces => F($"No version fits completely into the memory of your graphics card. {best.Version.Name} is brought in piece by piece: the same picture, but slower."),
            _ => F($"There is no suitable graphics card, so the processor makes the pictures. {best.Version.Name} needs the least work, but a picture can take many minutes."),
        };
        if (pc is not null && Suggestion.IsCardBusy(pc) && !Studio.Processes.Any())
            SuggestionText.Text += " " + F($"Other programs use {Format.Bytes(pc.CardMemoryUsed)} of its memory now. Close them before you make pictures.");
        ShowVersionButtons();
    }

    private static string How(Choice choice) => choice.Fit switch
    {
        Fit.Whole => T("Full speed"),
        Fit.Pieces => F($"In pieces, about {Math.Max(1.5, Math.Round(choice.Slower * 2) / 2):0.#} times slower"),
        Fit.Processor => T("With the processor, slow"),
        _ => T("Too large for this PC"),
    };

    private static bool IsUsed(Choice choice) => Studio.IsReady && choice.Version.File.Name.EndsWith(Studio.Installed.Version, StringComparison.Ordinal);

    private Choice? Selected => Versions.SelectedItem is VersionRow row ? choices[row.Index] : null;

    private void ShowVersionButtons()
    {
        var choice = Selected;
        GetButton.IsEnabled = choice is not null && !Studio.IsBusy && !IsUsed(choice);
        DeleteButton.Visibility = choice is not null && Studio.Has(choice.Version) && !IsUsed(choice) ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.IsEnabled = !Studio.IsBusy;
        var missing = choice is null || offer is null ? 0 : Studio.Missing(offer, choice.Version);
        GetButton.Content = choice is null ? T("Download") : IsUsed(choice) ? T("In use") : missing == 0 ? T("Use this version") : F($"Download {Format.Bytes(missing)}");
        GetButton.Tag = missing == 0 ? "\uE73E" : "\uE896";
    }

    private void VersionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) ShowVersionButtons();
    }

    private async void DetectAgain(object sender, RoutedEventArgs e)
    {
        Versions.SelectedIndex = -1;
        await DetectAsync();
    }

    private async void GetModel(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } choice || offer is null) return;
        if (Studio.IsReady && Studio.Has(choice.Version)) Studio.Use(choice);
        else await Try(() => Studio.InstallAsync(offer, choice));
        if (IsUsed(choice)) setupOpen = false;
        ShowVersions();
        ShowState();
    }

    private void DeleteVersion(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } choice) return;
        if (MessageBox.Show(Window.GetWindow(this)!, F($"Delete {choice.Version.Name} from this PC? It can be downloaded again later."), T("Create Images"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { Studio.Delete(choice.Version); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowProblem(error.Message); }
        ShowVersions();
    }

    private void ToggleSetup(object sender, RoutedEventArgs e)
    {
        setupOpen = !setupOpen || !Studio.IsReady;
        ShowState();
        if (setupOpen && offer is null) _ = DetectAsync();
        else if (setupOpen) ShowVersions();
    }

    private void OpenModelPage(object sender, RoutedEventArgs e) => AppInfo.Open(ModelCatalog.Page);

    // ---- Making pictures

    private (int Width, int Height) PictureSize()
    {
        var ratio = ShapeList.First(s => s.Name == Chosen(Shapes)).Ratio;
        return SizeFor(ratio, SizeList.First(s => s.Name == Chosen(Sizes)).Pixels);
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
        var improve = Improve.IsChecked == true;
        // A prompt that was written for this idea, or changed by hand since then, is used as it is.
        var prompt = !improve ? idea : promptFor == idea && Prompt.Text.Trim() is { Length: > 0 } ready ? ready : null;
        var (width, height) = PictureSize();
        var seed = KeepSeed.IsChecked == true && shown is not null ? shown.Seed : Random.Shared.Next(1, int.MaxValue - 10);
        await Try(() => Studio.DrawAsync(new(idea, prompt, width, height, seed, int.Parse(Chosen(Counts)))));
    }

    private async void WritePrompt(object sender, RoutedEventArgs e)
    {
        var idea = Idea.Text.Trim();
        if (idea.Length > 0 && !Studio.IsBusy && Studio.IsReady) await Try(() => Studio.WriteAsync(idea));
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
        PromptArea.Visibility = Improve.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (AppSettings.Current.WritePrompts == (Improve.IsChecked == true)) return;
        AppSettings.Current.WritePrompts = Improve.IsChecked == true;
        AppSettings.Current.SaveSoon();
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
    }

    private void HideProblem(object sender, RoutedEventArgs e) => Problem.Visibility = Visibility.Collapsed;

    private void GetRuntime(object sender, RoutedEventArgs e) => AppInfo.Open("https://aka.ms/vs/17/release/vc_redist.x64.exe");

    // ---- What is shown

    private void ShowState()
    {
        var (ready, busy) = (Studio.IsReady, Studio.IsBusy);
        Desk.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        Setup.Visibility = setupOpen || !ready ? Visibility.Visible : Visibility.Collapsed;
        ModelButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (ready) ModelButton.Content = $"{ModelCatalog.ModelName} {Studio.ShortVersion}";
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyText.Text = Studio.Line;
        BusyMeter.Value = Studio.Progress * 100;
        CreateButton.IsEnabled = WriteButton.IsEnabled = !busy;
        ShowVersionButtons();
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
        ModelTitle.Text = F($"Model: {ModelCatalog.ModelName}");
        ShowFacts();
        ShowVersions();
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
        Facts.Columns = width < 620 ? 2 : 4;
    }

    private void AddOptions(Panel panel, string group, IEnumerable<string> names, string chosen)
    {
        foreach (var name in names)
        {
            var option = new RadioButton { Style = (Style)FindResource("Option"), GroupName = group, Tag = name };
            if (char.IsDigit(name[0])) option.Content = name;
            else Set(option, ContentControl.ContentProperty, () => T(name));
            option.IsChecked = name == chosen;
            option.Checked += (_, _) =>
            {
                (AppSettings.Current.PictureShape, AppSettings.Current.PictureSize) = (Chosen(Shapes), Chosen(Sizes));
                AppSettings.Current.SaveSoon();
                ShowTime();
            };
            panel.Children.Add(option);
        }
        if (Chosen(panel).Length == 0) ((RadioButton)panel.Children[0]).IsChecked = true;
    }

    private static string Chosen(Panel panel) => panel.Children.OfType<RadioButton>().FirstOrDefault(o => o.IsChecked == true)?.Tag as string ?? "";

    /// <summary>Choosing a picture moves only the row of pictures, not the whole page.</summary>
    private void KeepPage(object sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    /// <summary>The lists don't scroll up and down themselves, so the page does.</summary>
    private void PassWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }
}
