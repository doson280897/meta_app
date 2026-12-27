using System.Windows;
using System.Windows.Controls;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Pictures;

/// <summary>
/// The switch for sexual content with adults. It is in the setup of the tool and above the Create button, and both do the same.
/// Pictures with anyone under 18 stay blocked whatever it says, see <see cref="PromptGuard"/>.
/// </summary>
internal static class AdultSwitch
{
    public static void Connect(CheckBox box)
    {
        void Show() => box.IsChecked = AppSettings.Current.IsAdult;
        Show();
        // The other one may have been used in the meantime.
        box.IsVisibleChanged += (_, _) => Show();
        box.Checked += (_, _) => Change(box, true);
        box.Unchecked += (_, _) => Change(box, false);
    }

    private static void Change(CheckBox box, bool on)
    {
        if (AppSettings.Current.IsAdult == on) return;
        if (on && MessageBox.Show(Window.GetWindow(box)!, T("Are you 18 or older? Create Images can then make sexual pictures of adults. Such pictures with anyone under 18 stay blocked."),
            T("Create Images"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            box.IsChecked = false;
            return;
        }
        AppSettings.Current.IsAdult = on;
        AppSettings.Current.SaveSoon();
    }
}
