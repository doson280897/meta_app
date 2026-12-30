using System.Windows;
using Tooliko.Core;

namespace Tooliko;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Used when a version is published: Tooliko.exe --pieces Tooliko.exe Tooliko.pieces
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
        AppSettings.Load();
#if DEBUG
        DevelopmentTools.Load();
#else
        ToolStore.Main.Load();
#endif
        Texts.Use(AppSettings.Current.Language);
        Appearance.Start();
        new MainWindow().Show();
        _ = AppUpdate.CleanUpAsync();
        UpdateWatch.Start();
        _ = ToolStore.Main.CleanUpAsync();
    }

    private static void Tell()
    {
        AppSettings.Load();
        Texts.Use(AppSettings.Current.Language);
        MessageBox.Show(Texts.T("Tooliko is already open, but it doesn't answer. Wait a moment, or end it in the Task Manager and start it again."), "Tooliko", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppSettings.Current.FlushSave();
        ToolModules.Save();
        ScreenRate.Finish();
        base.OnExit(e);
    }
}
