using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Tooliko.Core;
using Tooliko.InvoiceFiles;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.RenameInvoices;

/// <summary>Gives invoice files names that say what is in them.</summary>
public partial class RenameView : UserControl
{
    private readonly DispatcherTimer typing = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private List<RenameRow> rows = [];
    private List<(string Old, string New)> moved = [];
    private CancellationTokenSource? working;
    private string result = "";

    public RenameView()
    {
        InitializeComponent();
        InvoiceSource.AcceptDrops(this);
        var settings = InvoiceSettings.Current;
        Set(Pattern, ToolTipProperty, () => F($"Parts you can use:\n{InvoiceNames.Parts.Replace(' ', '\n')}"));
        foreach (var example in InvoiceNames.Examples) Pattern.Items.Add(example);
        Pattern.Text = settings.InvoiceNamePattern;
        Mode.SelectedIndex = settings.RenameInvoicesHere ? 1 : 0;
        Mode.SelectionChanged += (_, _) =>
        {
            settings.RenameInvoicesHere = Mode.SelectedIndex == 1;
            AppSettings.Current.SaveSoon();
        };
        Pattern.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            typing.Stop();
            typing.Start();
        }));
        typing.Tick += (_, _) =>
        {
            typing.Stop();
            UsePattern();
        };
        SizeChanged += (_, _) => Heading.Visibility = ActualHeight < 430 ? Visibility.Collapsed : Visibility.Visible;
        InvoiceSession.Changed += ShowFiles;
        Changed += () =>
        {
            foreach (var row in rows) row.LanguageChanged();
            ShowStartButton(rows.Count(r => r.Include));
            Say(message);
        };
        ShowFiles();
    }

    private void UsePattern()
    {
        var pattern = Pattern.Text.Trim();
        if (pattern.Length == 0 || pattern == InvoiceSettings.Current.InvoiceNamePattern) return;
        InvoiceSettings.Current.InvoiceNamePattern = pattern;
        AppSettings.Current.SaveSoon();
        InvoiceRenamer.Name(rows, pattern);
        ShowCount();
    }

    private void ShowFiles()
    {
        if (InvoiceSession.IsLoading)
        {
            StartButton.IsEnabled = false;
            return;
        }
        // Names the user typed stay when more files are added.
        var typed = rows.Where(r => r.IsTyped).ToDictionary(r => r.File, r => r.NewName);
        foreach (var row in rows) row.PropertyChanged -= RowChanged;
        // Files that need a look come first.
        rows = [.. InvoiceSession.Files.Select(f => new RenameRow(f)).OrderBy(r => r.File.Problem.Length > 0 ? 0 : r.File.IsDoubtful ? 1 : 2)];
        foreach (var row in rows)
        {
            row.Earlier = InvoiceMemory.WasRenamed(row.File)?.Time;
            if (typed.TryGetValue(row.File, out var name)) (row.IsTyped, row.NewName) = (true, name);
        }
        InvoiceRenamer.Name(rows, InvoiceSettings.Current.InvoiceNamePattern);
        foreach (var row in rows) row.PropertyChanged += RowChanged;
        List.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowCount();
    }

    private void RowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RenameRow.Include) && working is null) ShowCount();
    }

    private void ShowCount()
    {
        int chosen = rows.Count(r => r.Include), problems = rows.Count(r => r.NewName.Length == 0), copies = rows.Count(r => r.File.CopyOf is not null), doubtful = rows.Count(r => r.IsDoubtful);
        ShowStartButton(chosen);
        StartButton.IsEnabled = chosen > 0 && working is null;
        var earlier = rows.Count(r => r.Earlier is not null && r.File.CopyOf is null);
        Say(() => Join(doubtful, problems, copies, earlier));
    }

    private Func<string> message = () => "";

    /// <summary>Shows a line at the bottom, also after the language changed.</summary>
    private void Say(Func<string> text) => Message.Text = (message = text)();

    private void ShowStartButton(int chosen) => StartButton.Content = chosen == 0 ? T("Rename") : F($"Rename {chosen:N0} file{(chosen == 1 ? "" : "s")}");

    private static string Join(int doubtful, int problems, int copies, int earlier) =>
        string.Join("  ·  ", new[]
        {
            doubtful == 0 ? "" : F($"{doubtful:N0} to check, in yellow"),
            problems == 0 ? "" : F($"{problems:N0} without a name: type one, or they stay as they are"),
            copies == 0 ? "" : F($"{copies:N0} exact cop{(copies == 1 ? "y" : "ies")} switched off"),
            earlier == 0 ? "" : F($"{earlier:N0} already renamed before"),
        }.Where(t => t.Length > 0));

    private void NameEdited(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not RenameRow row) return;
        var made = row.File.Problem.Length > 0 || row.File.Invoice is null ? "" : InvoiceNames.Create(InvoiceSettings.Current.InvoiceNamePattern, row.File.Invoice, row.File.Kind);
        if (row.NewName != made && !row.NewName.StartsWith(Path.GetFileNameWithoutExtension(made) + "_", StringComparison.OrdinalIgnoreCase)
            || made.Length == 0 && row.NewName.Length > 0) row.IsTyped = row.NewName.Length > 0;
        ShowCount();
    }

    private void NameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        e.Handled = true;
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        typing.Stop();
        UsePattern();
        var here = Mode.SelectedIndex == 1;
        var count = rows.Count(r => r.Include);
        if (count == 0) return;
        if (here && MessageBox.Show(Window.GetWindow(this)!, F($"Rename {count:N0} files where they are? You can undo it until you rename again or close the app."), T("Rename files"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        SetWorking(true);
        var stop = working!.Token;
        var progress = new Progress<int>(done => { if (working is not null) Say(() => F($"{done:N0} of {(here ? count : rows.Count):N0}")); });
        var work = rows.ToList();
        foreach (var row in work) row.SavedAs = null;
        var first = work[0].File.Path;
        Func<string> message;
        try
        {
            List<(RenameRow Row, string Error)> failed;
            if (here)
            {
                (moved, failed) = await Task.Run(() => InvoiceRenamer.Rename(work, progress, stop));
                result = Path.GetDirectoryName(first)!;
                var renamed = moved.Count;
                message = () => F($"{renamed:N0} file{(renamed == 1 ? "" : "s")} renamed");
            }
            else
            {
                var folder = InvoiceRenamer.NewFolder(CommonFolder(work));
                result = folder;
                (var done, failed) = await Task.Run(() => InvoiceRenamer.Copy(work, folder, progress, stop));
                moved = [];
                var nameless = work.Any(r => r.NewName.Length == 0 && r.File.CopyOf is null);
                message = () => F($"{done:N0} file{(done == 1 ? "" : "s")} saved in {folder}") + (!nameless ? "" : T(". Files without a name are in \"Not recognized\" there."));
            }
            foreach (var (row, error) in failed) (row.State, row.IsProblem) = (error, true);
            if (failed.Count > 0 && message is var main) message = () => main() + F($"  ·  {failed.Count:N0} failed: {failed[0].Row.Name}: {Show(failed[0].Error)}");
        }
        catch (OperationCanceledException) { var place = result; message = () => F($"Stopped. The files so far are in {place}"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { (message, result) = (() => F($"Nothing was saved. {error.Message}"), ""); }
        await InvoiceMemory.RenamedAsync(work.Where(r => r.SavedAs is not null).Select(r => (r.File, r.SavedAs!)));
        SetWorking(false);
        if (moved.Count > 0) await Reload(moved);
        ShowResult(message);
    }

    /// <summary>Opens the files again under their present names.</summary>
    private static async Task Reload(IReadOnlyList<(string From, string To)> changes)
    {
        var names = changes.ToDictionary(m => m.From, m => m.To, StringComparer.OrdinalIgnoreCase);
        var paths = InvoiceSession.Files.Select(f => names.GetValueOrDefault(f.Path, f.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        InvoiceSession.Clear();
        await InvoiceSession.AddAsync(paths);
    }

    private void ShowResult(Func<string> text)
    {
        Say(text);
        OpenButton.Visibility = Directory.Exists(result) ? Visibility.Visible : Visibility.Collapsed;
        UndoButton.Visibility = moved.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The folder that all files are in, so one folder with results is enough.</summary>
    private static string CommonFolder(IReadOnlyList<RenameRow> files)
    {
        var folder = Path.GetDirectoryName(files[0].File.Path)!;
        while (files.Any(f => !f.File.Path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            // Files on different drives have none.
            if (Path.GetDirectoryName(folder) is not { } parent) return Path.GetDirectoryName(files[0].File.Path)!;
            folder = parent;
        }
        return folder;
    }

    private void SetWorking(bool on)
    {
        working?.Dispose();
        working = on ? new() : null;
        StopButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.Visibility = UndoButton.Visibility = Visibility.Collapsed;
        List.IsEnabled = Options.IsEnabled = !on;
        StartButton.IsEnabled = !on && rows.Any(r => r.Include);
    }

    private async void UndoRename(object sender, RoutedEventArgs e)
    {
        var changes = moved;
        UndoButton.IsEnabled = false;
        var left = await Task.Run(() => InvoiceRenamer.Undo(changes));
        moved = left;
        var back = changes.Except(left).Select(m => m.New).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await InvoiceMemory.NotRenamedAsync(InvoiceSession.Files.Where(f => back.Contains(f.Path)));
        await Reload([.. changes.Except(left).Select(m => (m.New, m.Old))]);
        UndoButton.IsEnabled = true;
        ShowResult(() => left.Count == 0 ? T("The old names are back") : F($"{left.Count:N0} files couldn't get their old name back, such as {Path.GetFileName(left[0].New)}"));
    }

    private void StopWork(object sender, RoutedEventArgs e) => working?.Cancel();

    private void OpenResult(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(result)) AppInfo.Open(result);
    }
}
