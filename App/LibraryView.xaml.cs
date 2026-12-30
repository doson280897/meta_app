using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

/// <summary>All tools that are offered: for downloading, updating and removing them.</summary>
public partial class LibraryView : UserControl
{
    private readonly Dictionary<ToolItem, LibraryCard> cards = [];
    private static ToolStore Store => ToolStore.Main;
    private string arrangement = "";
    private bool checking;
    private Func<string>? problem;

    public LibraryView()
    {
        InitializeComponent();
        Store.Changed += Show;
        Texts.Changed += Show;
        Loaded += async (_, _) => // Each time the page opens.
        {
            Show();
            if (Store.Checked is not { } last || DateTime.Now - last > TimeSpan.FromMinutes(10)) await Check();
        };
        Show();
    }

    private async void CheckClicked(object sender, RoutedEventArgs e) => await Check();

    private async Task Check()
    {
        if (checking) return;
        (checking, problem) = (true, null);
        Show();
        try { await Store.CheckAsync(); }
        catch (Exception e) when (UpdateWatch.IsExpected(e)) { problem = () => F($"Couldn't look for tools: {UpdateWatch.Describe(e)}"); }
        checking = false;
        Show();
    }

    private void Show()
    {
        var items = Store.Items;
        List<(string Title, List<ToolItem> Items)> sections =
        [
            ("Updates", [.. items.Where(i => i.CanUpdate || i.CanReplace || i.IsDamaged || i.IsTooOld)]),
            ("On this PC", [.. items.Where(i => i.IsHere)]),
            (items.Any(i => i.IsHere) ? "More tools" : "Available tools", [.. items]),
        ];
        // Each tool is only in the first section that it fits in.
        for (var i = 1; i < sections.Count; i++) foreach (var before in sections.Take(i)) sections[i].Items.RemoveAll(before.Items.Contains);
        // One that is being downloaded stays where it is until it's done.
        var now = string.Join("|", sections.Select(s => $"{s.Title}:{string.Join(",", s.Items.Select(i => i.Id))}")) + Texts.IsVietnamese;
        if (now != arrangement)
        {
            arrangement = now;
            foreach (var old in Sections.Children.OfType<StackPanel>()) old.Children.Clear();
            Sections.Children.Clear();
            foreach (var (title, own) in sections.Where(s => s.Items.Count > 0))
            {
                Sections.Children.Add(new TextBlock { Text = $"{T(title)}  {own.Count}", Style = (Style)FindResource("Muted"), Margin = new(2, 6, 0, 8) });
                var list = new StackPanel { Margin = new(0, 0, 0, 10) };
                foreach (var item in own)
                {
                    if (!cards.TryGetValue(item, out var card)) cards[item] = card = new(item);
                    list.Children.Add(card);
                }
                Sections.Children.Add(list);
            }
        }
        var here = items.Where(i => i.Installed is not null).ToList();
        Summary.Text = checking && items.Count == 0 ? T("Looking for tools…")
            : problem?.Invoke() ?? string.Join("  ·  ", new[]
            {
                here.Count == 0 ? T("Download only the tools you need") : F($"{here.Count} on this PC, {Format.Bytes(here.Sum(i => i.Installed!.Size))}"),
                checking ? T("Checking…") : Store.Checked is { } time ? F($"checked at {time:t}") : "",
            }.Where(t => t.Length > 0));
        CheckButton.IsEnabled = !checking;
        UpdateAllButton.Visibility = Store.Updates.Count(i => i.Progress is null) > 1 ? Visibility.Visible : Visibility.Collapsed;
        RestartCard.Visibility = Store.NeedsRestart ? Visibility.Visible : Visibility.Collapsed;
        if (Restarting.Problem is null) RestartProblem.Visibility = Visibility.Collapsed;
    }

    private void UpdateAll(object sender, RoutedEventArgs e)
    {
        foreach (var item in Store.Updates) _ = Store.DownloadAsync(item);
    }

    private void Restart(object sender, RoutedEventArgs e)
    {
        Func<string>? why = Restarting.Problem is null ? null : () => Restarting.Problem ?? "";
        if (why is null)
        {
            try { Restarting.Run(AppUpdate.Restart); }
            catch (Win32Exception error) { why = () => error.Message; }
        }
        if (why is null) return;
        Set(RestartProblem, TextBlock.TextProperty, why);
        RestartProblem.Visibility = Visibility.Visible;
    }
}
