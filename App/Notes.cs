using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Tooliko.Core;

namespace Tooliko;

/// <summary>What's new in a version of the app or a tool.</summary>
internal static class Notes
{
    /// <summary>Shows notes from GitHub as plain text. They may have a second part in Vietnamese.</summary>
    public static void Show(Panel to, string text)
    {
        to.Children.Clear();
        var parts = Regex.Split(text.Replace("\r", ""), @"^#+\s*Tiếng Việt\s*$", RegexOptions.Multiline);
        var notes = parts.Length > 1 && Texts.IsVietnamese ? parts[1] : parts[0];
        foreach (var line in notes.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("**Full Changelog")).Take(60))
        {
            var point = Regex.Match(line, @"^[-*•]\s+");
            var heading = Regex.Match(line, @"^#+\s*");
            var words = Regex.Replace(line[(point.Success ? point.Length : heading.Length)..], @"\[([^\]]*)\]\([^)]*\)", "$1").Replace("`", "");
            var block = new TextBlock { Style = (Style)Application.Current.FindResource("Body"), FontSize = 13, Margin = new Thickness(0, heading.Success ? 6 : 2, 0, 2), LineHeight = 19 };
            if (heading.Success) block.FontWeight = FontWeights.SemiBold;
            // **bold** is the only other mark in use.
            var bold = false;
            foreach (var piece in words.Split("**"))
            {
                block.Inlines.Add(new Run(piece) { FontWeight = bold || heading.Success ? FontWeights.SemiBold : FontWeights.Normal });
                bold = !bold;
            }
            if (!point.Success) to.Children.Add(block);
            else
            {
                var dot = new TextBlock { Text = "•", FontSize = 13, LineHeight = 19, Width = 16, Margin = new Thickness(0, 2, 0, 2) };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                var row = new DockPanel();
                row.Children.Add(dot);
                row.Children.Add(block);
                to.Children.Add(row);
            }
        }
    }
}

/// <summary>Closes the app and starts it again, for a new version of the app or its tools.</summary>
internal static class Restarting
{
    /// <summary>Why it can't be done now, or null.</summary>
    public static string? Problem => ToolStore.Main.IsDownloading ? Texts.T("Tools are being downloaded. Wait until they are done.") : ToolModules.Busy;

    /// <param name="start">Starts the other one. When it throws, this one stays open.</param>
    public static void Run(Action start)
    {
        (Application.Current.MainWindow as MainWindow)?.RememberPlace();
        AppSettings.Current.FlushSave();
        ToolModules.Save();
        start();
        Application.Current.Shutdown();
    }
}
