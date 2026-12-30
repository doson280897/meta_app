using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Tooliko.Core;
using Microsoft.Win32;
using static Tooliko.Core.Texts;

namespace Tooliko;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        var settings = AppSettings.Current;

        foreach (var theme in Appearance.Themes)
        {
            var option = new RadioButton
            {
                GroupName = "Theme", Style = (Style)Resources["LookOption"], Content = Preview(theme), DataContext = theme, IsChecked = theme == Appearance.Current,
            };
            Set(option, AutomationProperties.NameProperty, () => T(theme.Name));
            option.Checked += (_, _) =>
            {
                settings.Accent = theme.Name;
                ApplyAndSave();
            };
            Themes.Children.Add(option);
        }
        foreach (RadioButton option in Modes.Children)
        {
            var mode = (AppTheme)option.Tag;
            option.IsChecked = mode == settings.Theme;
            option.Checked += (_, _) =>
            {
                settings.Theme = mode;
                ApplyAndSave();
            };
        }
        ShowPicture();
        EffectsSwitch.IsChecked = settings.LiveEffects;
        MatchSwitch.IsChecked = settings.MatchScreen;
        MatchSwitch.Checked += (_, _) => UseMatch(true);
        MatchSwitch.Unchecked += (_, _) => UseMatch(false);
        ToolModules.Changed += ShowToolCards;
        ShowToolCards();
        EffectsSwitch.Checked += (_, _) => Effects.Set(true);
        EffectsSwitch.Unchecked += (_, _) => Effects.Set(false);
        if (!SystemParameters.ClientAreaAnimation)
            Set(EffectsNote, TextBlock.TextProperty, () => T("Animation effects are turned off in Windows, so nothing moves here either. You can change that in Windows Settings, under Accessibility."));
        AppSettings.Replaced += ShowLook;
    }

    private readonly Dictionary<ToolModule, UserControl?> toolCards = [];

    /// <summary>What the tools on this PC add to this page.</summary>
    private void ShowToolCards()
    {
        ToolCards.Children.Clear();
        foreach (var module in ToolModules.All)
        {
            if (!toolCards.TryGetValue(module, out var card))
            {
                try { card = module.CreateSettings(); }
                catch (Exception e) { ErrorLog.Write(e, $"{module.Title} has no settings now"); } // The other options still have to work.
                toolCards[module] = card;
            }
            // Tools that share their data also share the card for it.
            if (card is not null && ToolCards.Children.OfType<UserControl>().All(c => c.GetType() != card.GetType())) ToolCards.Children.Add(card);
        }
    }

    private static void UseMatch(bool on)
    {
        AppSettings.Current.MatchScreen = on;
        AppSettings.Current.SaveSoon();
    }

    /// <summary>Selects what came from a backup.</summary>
    private void ShowLook()
    {
        foreach (RadioButton option in Themes.Children) option.IsChecked = Equals(option.DataContext, Appearance.Current);
        foreach (RadioButton option in Modes.Children) option.IsChecked = (AppTheme)option.Tag == AppSettings.Current.Theme;
        EffectsSwitch.IsChecked = AppSettings.Current.LiveEffects;
        MatchSwitch.IsChecked = AppSettings.Current.MatchScreen;
        ShowPicture();
    }

    /// <summary>The picture of the theme above a bar with its colors, like the window itself.</summary>
    private static Border Preview(ColorTheme theme)
    {
        var picture = new ImageBrush { Stretch = Stretch.UniformToFill };
        _ = Fill();
        return new()
        {
            Height = 148, CornerRadius = new(7), Background = picture,
            Child = new Border
            {
                Height = 16, CornerRadius = new(0, 0, 7, 7), VerticalAlignment = VerticalAlignment.Bottom,
                Background = new LinearGradientBrush(Appearance.Parse(theme.Deep), Appearance.Parse(theme.Vivid), 0),
            },
        };

        async Task Fill() => picture.ImageSource = await SidePicture.PreviewAsync(theme, 480);
    }

    private void ShowPicture(Func<string>? problem = null)
    {
        (RemovePictureButton.IsEnabled, DefaultPictureButton.IsEnabled) = (SidePicture.Exists, !SidePicture.IsDefault);
        Set(PictureNote, TextBlock.TextProperty, () => problem?.Invoke() ?? (SidePicture.IsOwn ? T("Your own picture is shown with every theme.") : T("Portraits fit best. A small copy is kept in the data folder of this app.")));
    }

    private async void ChoosePicture(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = T("Choose a picture"), Filter = T("Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.heic;*.tif;*.tiff|All files|*.*"),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        PictureButton.IsEnabled = false;
        Func<string>? problem = null;
        try { await SidePicture.ChooseAsync(dialog.FileName); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problem = () => F($"The picture couldn't be saved. {error.Message}"); }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            problem = () => T("Windows can't read this file as a picture. Try a JPG or PNG.");
        }
        PictureButton.IsEnabled = true;
        ShowPicture(problem);
    }

    private void RemovePicture(object sender, RoutedEventArgs e) => ChangePicture(SidePicture.Remove);

    private void UseDefaultPicture(object sender, RoutedEventArgs e) => ChangePicture(SidePicture.UseDefault);

    private void ChangePicture(Action change)
    {
        Func<string>? problem = null;
        try { change(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problem = () => F($"The picture couldn't be removed. {error.Message}"); }
        ShowPicture(problem);
    }

    private async void SaveBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = T("Save backup"), Filter = T("Tooliko backup|*.zip"), FileName = $"Tooliko backup {DateTime.Now:yyyy-MM-dd}.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunBackup(() => T("Saving the backup…"), () => T("The backup wasn't saved"), async () =>
        {
            await Backup.SaveAsync(dialog.FileName);
            return () => F($"Saved {dialog.FileName}");
        });
    }

    private async void RestoreBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = T("Choose a backup"), Filter = T("Tooliko backup|*.zip") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunBackup(() => T("Reading the backup…"), () => T("Nothing was restored"), async () =>
        {
            var backup = await Backup.OpenAsync(dialog.FileName);
            string pages() => F($"{backup.Info.Pages} saved page{(backup.Info.Pages == 1 ? "" : "s")}");
            var answer = MessageBox.Show(Window.GetWindow(this)!, F($"Restore the backup from {backup.Info.Created:g} ({backup.Info.Pc}, {pages()})?\n\n")
                + T("Your settings are replaced by those in the backup. Its saved pages are added to the ones you have. Nothing else is removed."),
                T("Restore backup"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return () => T("Nothing was changed.");
            await backup.RestoreAsync();
            var missing = backup.Info.Tools is { } tools ? ToolStore.Main.Missing(tools) : [];
            return () => F($"Restored the backup from {backup.Info.Created:g}, with {pages()}.") + (missing.Count == 0 ? ""
                : " " + F($"Download these tools to get what the backup has for them: {string.Join(", ", missing.Select(i => T(i.About.Title)))}"));
        });
    }

    private async Task RunBackup(Func<string> busy, Func<string> problem, Func<Task<Func<string>>> work)
    {
        BackupButtons.IsEnabled = false;
        Set(BackupText, TextBlock.TextProperty, busy);
        try { Set(BackupText, TextBlock.TextProperty, await work()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            Set(BackupText, TextBlock.TextProperty, () => $"{problem()}: {e.Message}");
        }
        BackupButtons.IsEnabled = true;
    }

    private void ApplyAndSave()
    {
        Appearance.Apply();
        try
        {
            AppSettings.Current.Save();
            Set(Status, TextBlock.TextProperty, () => "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Set(Status, TextBlock.TextProperty, () => F($"Your changes weren't saved: {e.Message}"));
        }
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            AppInfo.Open(AppInfo.DataFolder);
        }
        catch (Win32Exception ex)
        {
            Set(Status, TextBlock.TextProperty, () => F($"Couldn't open the folder: {ex.Message}"));
        }
    }
}
