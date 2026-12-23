using System.IO;
using System.Windows;
using static MetaApp.Core.Texts;

namespace MetaApp.Core;

/// <summary>Writes unexpected errors to a file and keeps the app open where that is possible.</summary>
public static class ErrorLog
{
    private const long MostBytes = 1 << 20;
    private const int MostInARow = 5;
    private static readonly Lock writing = new();
    private static readonly Queue<long> recent = new();
    private static bool asking;

    public static string FilePath => Path.Combine(AppInfo.DataFolder, "errors.log");

    public static void Start(Application app)
    {
        app.DispatcherUnhandledException += (_, e) => e.Handled = KeepOpen(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception, "the app closed");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write(e.Exception, "in the background");
            e.SetObserved();
        };
    }

    /// <returns>False when the same trouble comes back again and again, so the app has to close.</returns>
    private static bool KeepOpen(Exception error)
    {
        Write(error, "the app stayed open");
        var now = Environment.TickCount64;
        recent.Enqueue(now);
        while (recent.Peek() < now - 10_000) recent.Dequeue();
        var closing = recent.Count > MostInARow;
        // More errors can arrive while the message is on screen.
        if (asking && !closing) return true;
        asking = true;
        try
        {
            if (closing)
            {
                try
                {
                    AppSettings.Current.FlushSave();
                    Tools.Albums.AlbumLibrary.FlushSaves();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            var text = closing ? T("The same problem keeps coming back, so Meta App has to close. Your settings are saved.") : T("Something went wrong. You can keep working, but the last action may not be complete.");
            MessageBox.Show($"{text}\n\n{error.Message}\n\n{F($"Details are in {FilePath}")}", "Meta App", MessageBoxButton.OK, closing ? MessageBoxImage.Error : MessageBoxImage.Warning);
        }
        finally { asking = false; }
        return !closing;
    }

    public static void Write(Exception? error, string where)
    {
        try
        {
            lock (writing)
            {
                if (new FileInfo(FilePath) is { Exists: true, Length: > MostBytes }) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  Meta App {AppInfo.Version}, {Environment.OSVersion.VersionString}, {where}\r\n{error}\r\n\r\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Nothing more can be done.
    }
}
