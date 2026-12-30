using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using static Tooliko.Core.Texts;

namespace Tooliko.Core;

/// <summary>Looks for a newer version of the app and its tools by itself and remembers what was found. Use from the UI thread.</summary>
public static class UpdateWatch
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(6), Pause = TimeSpan.FromHours(4), AfterProblem = TimeSpan.FromMinutes(30);
    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Background) { Interval = FirstCheck };

    /// <summary>The newer version, or null when none is known.</summary>
    public static NewVersion? Found { get; private set; }
    /// <summary>The newest version, also when it is the one in use.</summary>
    public static NewVersion? Latest { get; private set; }
    /// <summary>When the last answer came.</summary>
    public static DateTime? Checked { get; private set; }
    /// <summary>Raised after each check that got an answer, and when automatic checks are turned on or off.</summary>
    public static event Action? Changed;

    /// <summary>A version from the development folder can't be replaced, so it only looks when asked.</summary>
    public static void Start()
    {
        Timer.Tick += async (_, _) =>
        {
            Timer.Stop();
            if (AppSettings.Current.CheckForUpdates && AppUpdate.IsPossible)
            {
                try { await CheckAsync(); }
                // Nobody asked for this check, so a problem isn't shown. It is tried again.
                catch (Exception e) when (IsExpected(e)) { Timer.Interval = AfterProblem; }
                try { await ToolStore.Main.CheckAsync(); }
                catch (Exception e) when (IsExpected(e)) { Timer.Interval = AfterProblem; }
            }
            Timer.Start();
        };
        Timer.Start();
    }

    public static void SetAutomatic(bool on)
    {
        AppSettings.Current.CheckForUpdates = on;
        AppSettings.Current.SaveSoon();
        Changed?.Invoke();
    }

    public static async Task<NewVersion?> CheckAsync()
    {
        Latest = await AppUpdate.FindAsync();
        (Found, Checked) = (Latest is { IsNewer: true } ? Latest : null, DateTime.Now);
        Timer.Interval = Pause;
        Changed?.Invoke();
        return Found;
    }

    /// <summary>What went wrong, in words that help. Windows describes a missing connection very technically.</summary>
    public static string Describe(Exception e) =>
        e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError } or TaskCanceledException { InnerException: TimeoutException }
            ? T("GitHub can't be reached. Check the internet connection and try again.") : e.Message;

    /// <summary>Problems of the connection, the site or the disk, which are told to the user.</summary>
    public static bool IsExpected(Exception e) =>
        e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;
}
