using System.Windows;
using MetaApp.Core;

namespace MetaApp;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ErrorLog.Start(this);
        AppSettings.Load();
        Texts.Use(AppSettings.Current.Language);
        Appearance.Start();
        new MainWindow().Show();
        _ = AppUpdate.CleanUpAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppSettings.Current.FlushSave();
        Tools.Albums.AlbumLibrary.FlushSaves();
        base.OnExit(e);
    }
}
