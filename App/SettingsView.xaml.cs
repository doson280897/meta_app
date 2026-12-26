using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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

        foreach (RadioButton option in Themes.Children)
        {
            var theme = (AppTheme)option.Tag;
            option.IsChecked = theme == settings.Theme;
            option.Checked += (_, _) =>
            {
                settings.Theme = theme;
                ApplyAndSave();
            };
        }

        var current = Appearance.Accents.FirstOrDefault(a => a.Name == settings.Accent) ?? Appearance.Accents[0];
        Set(AccentName, TextBlock.TextProperty, () => T(settings.Accent.Length > 0 && Appearance.Accents.Any(a => a.Name == settings.Accent) ? settings.Accent : current.Name));
        foreach (var accent in Appearance.Accents)
        {
            var swatch = new RadioButton
            {
                Style = (Style)Resources["Swatch"],
                Background = Appearance.Solid(Appearance.Parse(accent.Vivid)),
                IsChecked = accent == current,
                DataContext = accent.Name,
            };
            Set(swatch, ToolTipProperty, () => T(accent.Name));
            Set(swatch, AutomationProperties.NameProperty, () => T(accent.Name));
            swatch.Checked += (_, _) =>
            {
                settings.Accent = accent.Name;
                AccentName.Text = T(accent.Name);
                ApplyAndSave();
            };
            Swatches.Children.Add(swatch);
        }
        ShowPicture();
        EffectsSwitch.IsChecked = settings.LiveEffects;
        MatchSwitch.IsChecked = settings.MatchScreen;
        MatchSwitch.Checked += (_, _) => UseMatch(true);
        MatchSwitch.Unchecked += (_, _) => UseMatch(false);
        StrictSwitch.IsChecked = settings.Strictly;
        StrictSwitch.Checked += (_, _) => UseStrict(true);
        StrictSwitch.Unchecked += (_, _) => UseStrict(false);
        InvoiceMemory.Changed += ShowMemory;
        ShowMemory();
        EffectsSwitch.Checked += (_, _) => Effects.Set(true);
        EffectsSwitch.Unchecked += (_, _) => Effects.Set(false);
        if (!SystemParameters.ClientAreaAnimation)
            Set(EffectsNote, TextBlock.TextProperty, () => T("Animation effects are turned off in Windows, so nothing moves here either. You can change that in Windows Settings, under Accessibility."));
        AppSettings.Replaced += ShowLook;
    }

    /// <summary>Selects the theme and color that came from a backup.</summary>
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

    private static void UseStrict(bool on)
    {
        AppSettings.Current.Strictly = on;
        AppSettings.Current.SaveSoon();
    }

    private async void ForgetInvoices(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this)!, T("Forget which invoices were renamed and saved to Excel? The files themselves stay. You won't be told anymore when one of these invoices comes back."),
            T("Remembered invoices"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) await InvoiceMemory.ForgetAsync();
    }

    private void ShowLook()
    {
        foreach (RadioButton option in Themes.Children)
            if ((AppTheme)option.Tag == AppSettings.Current.Theme) option.IsChecked = true;
        EffectsSwitch.IsChecked = AppSettings.Current.LiveEffects;
        MatchSwitch.IsChecked = AppSettings.Current.MatchScreen;
        StrictSwitch.IsChecked = AppSettings.Current.Strictly;
        foreach (RadioButton swatch in Swatches.Children)
            if ((string)swatch.DataContext == AppSettings.Current.Accent) swatch.IsChecked = true;
    }

    private void ShowPicture(Func<string>? problem = null)
    {
        (RemovePictureButton.IsEnabled, DefaultPictureButton.IsEnabled) = (SidePicture.Exists, !SidePicture.IsDefault);
        Set(PictureNote, TextBlock.TextProperty, () => problem?.Invoke() ?? T("Portraits fit best. A small copy is kept in the data folder of this app."));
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
