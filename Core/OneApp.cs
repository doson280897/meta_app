using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;

namespace Tooliko.Core;

/// <summary>
/// Two apps with the same data folder would overwrite each other's settings. So a second start only shows the window that is already open.
/// Copies in other folders have data of their own and aren't affected.
/// </summary>
public static class OneApp
{
    /// <summary>Still with the name that the app had until 0.2.18, so that an older version isn't open at the same time.</summary>
    private static readonly string Name = $"Local\\MetaApp-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppInfo.DataFolder.ToUpperInvariant())))[..20]}";
    private static Mutex? mine;

    /// <param name="show">Brings the window to the front. Called on the UI thread when somebody starts the app again.</param>
    /// <returns>False when another one is open. It was asked to show its window.</returns>
    /// <param name="answers">Whether the other one did so. It may be busy or closing.</param>
    public static bool Start(Action show, out bool answers)
    {
        answers = true;
        // Windows closes these when the app ends, however that happens.
        var call = new EventWaitHandle(false, EventResetMode.AutoReset, Name + "-call");
        var answer = new EventWaitHandle(false, EventResetMode.AutoReset, Name + "-answer");
        for (var i = 0; i < 5; i++)
        {
            if (Take())
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                ThreadPool.RegisterWaitForSingleObject(call, (_, _) => dispatcher.BeginInvoke(() =>
                {
                    show();
                    answer.Set();
                }), null, Timeout.Infinite, executeOnlyOnce: false);
                return true;
            }
            // Only the app that was started last may put a window in front, so it passes that on.
            AllowSetForegroundWindow(-1);
            answer.Reset();
            call.Set();
            if (answer.WaitOne(TimeSpan.FromSeconds(1.5))) return false;
        }
        return answers = false;
    }

    private static bool Take()
    {
        mine = new Mutex(false, Name, out var first);
        if (!first) Release();
        return first;
    }

    /// <summary>Lets another one start while this one is still closing, which an update needs.</summary>
    public static void Release()
    {
        mine?.Dispose();
        mine = null;
    }

    /// <summary>After the other one couldn't be started.</summary>
    public static void TakeAgain() => Take();

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
