using System.IO;
using System.Windows;
using Tooliko.Core;

namespace Tooliko;

/// <summary>The license of the app and those of the parts that others made. They are inside the exe, because it is often passed on alone.</summary>
public partial class LicensesWindow : Window
{
    public LicensesWindow()
    {
        InitializeComponent();
        Centered.Keep(this);
        All.Text = $"{Read("license.txt")}\n\n{Read("notices.txt")}";
    }

    private static string Read(string name)
    {
        using var reader = new StreamReader(Application.GetResourceStream(new Uri(name, UriKind.Relative)).Stream);
        return reader.ReadToEnd().Trim();
    }
}
