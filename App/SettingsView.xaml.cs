using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MetaApp.Core;
using MetaApp.Tools.Invoices;
using Microsoft.Win32;
using static MetaApp.Core.Texts;

namespace MetaApp;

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
        InvoiceMemory.Changed += ShowMemory;
        ShowMemory();
        EffectsSwitch.Checked += (_, _) => Effects.Set(true);
        EffectsSwitch.Unchecked += (_, _) => Effects.Set(false);
        if (!SystemParameters.ClientAreaAnimation)
            Set(EffectsNote, TextBlock.TextProperty, () => T("Animation effects are turned off in Windows, so nothing moves here either. You can change that in Windows Settings, under Accessibility."));
        AppSettings.Replaced += ShowLook;
    }

    private void ShowMemory()
    {
        var count = InvoiceMemory.Count;
        Set(MemoryText, TextBlock.TextProperty, () => count == 1 ? T("1 invoice") : F($"{count:N0} invoices"));
        ForgetButton.IsEnabled = count > 0;
    }

    private static void UseMatch(bool on)
    {
        AppSettings.Current.MatchScreen = on;
        AppSettings.Current.SaveSoon();
    }

    private async void ForgetInvoices(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this)!, T("Forget which invoices were renamed and saved to Excel? The files themselves stay. You won't be told anymore when one of these invoices comes back."),
            T("Remembered invoices"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) await InvoiceMemory.ForgetAsync();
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
            Title = T("Save backup"), Filter = T("Meta App backup|*.zip"), FileName = $"MetaApp backup {DateTime.Now:yyyy-MM-dd}.zip",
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
        var dialog = new OpenFileDialog { Title = T("Choose a backup"), Filter = T("Meta App backup|*.zip") };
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
            return () => F($"Restored the backup from {backup.Info.Created:g}, with {pages()}.");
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
