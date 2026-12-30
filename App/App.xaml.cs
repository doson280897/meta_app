using System.Windows;
using MetaApp.Core;

namespace MetaApp;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Used when a version is published: MetaApp.exe --pieces MetaApp.exe MetaApp.pieces
        if (e.Args is ["--pieces", var exe, var list])
        {
            Pieces.SaveList(exe, list);
            Shutdown();
            return;
        }
        ErrorLog.Start(this);
        if (!OneApp.Start(() => (MainWindow as MainWindow)?.ComeForward(), out var answers))
        {
            if (!answers) Tell();
            Shutdown();
            return;
        }
        ToolCatalog.Load();
        AppSettings.Load();
        Texts.Use(AppSettings.Current.Language);
        Appearance.Start();
        new MainWindow().Show();
        _ = AppUpdate.CleanUpAsync();
        UpdateWatch.Start();
    }

    private static void Tell()
    {
        AppSettings.Load();
        Texts.Use(AppSettings.Current.Language);
        MessageBox.Show(Texts.T("Meta App is already open, but it doesn't answer. Wait a moment, or end it in the Task Manager and start it again."), "Meta App", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppSettings.Current.FlushSave();
        ToolModules.Save();
        ScreenRate.Finish();
        base.OnExit(e);
    }
}
