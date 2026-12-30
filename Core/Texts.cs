using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace Tooliko.Core;

/// <summary>
/// The language of the texts on screen. The English text is the key, so a text without a translation is shown in English.
/// Only what is shown is translated: settings, file names, saved data and comparisons keep using the English texts.
/// </summary>
public static partial class Texts
{
    public const string English = "en", Vietnamese = "vi";

    public static bool IsVietnamese { get; private set; }
    /// <summary>For names of days and months. English keeps the format of Windows.</summary>
    public static CultureInfo Culture => IsVietnamese ? VietnameseCulture : CultureInfo.CurrentCulture;
    private static readonly CultureInfo VietnameseCulture = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Raised after the language changed. Texts from <see cref="Set"/> and from pages are already up to date.</summary>
    public static event Action? Changed;

    /// <summary>Adds the Vietnamese texts of a tool. The first text for a key stays.</summary>
    public static void Add(IReadOnlyDictionary<string, string> vietnamese)
    {
        foreach (var (english, text) in vietnamese) Translations.TryAdd(english, text);
    }

    public static void Use(string? language)
    {
        var vietnamese = language == Vietnamese;
        if (vietnamese == IsVietnamese) return;
        IsVietnamese = vietnamese;
        Source.Instance.Refresh();
        foreach (var (target, texts) in kept.ToList())
            foreach (var (property, text) in texts) target.SetValue(property, text());
        Changed?.Invoke();
    }

    /// <summary>A fixed text.</summary>
    public static string T(string english) => IsVietnamese ? Translations.GetValueOrDefault(english, english) : english;

    /// <summary>A text with values in it. A translation may use them in another order.</summary>
    public static string F(FormattableString english) =>
        IsVietnamese && Translations.TryGetValue(english.Format, out var text) ? string.Format(CultureInfo.CurrentCulture, text, english.GetArguments()) : english.ToString();

    /// <summary>A text that was made in English and kept, such as the problem of a file.</summary>
    public static string Show(string english)
    {
        if (!IsVietnamese || english.Length == 0) return english;
        if (Translations.TryGetValue(english, out var text)) return text;
        // Several remarks are kept as sentences.
        if (english.IndexOf(". ", StringComparison.Ordinal) is > 0 and var end && Show(english[..end]) is var first && first != english[..end]) return $"{first}. {Show(english[(end + 2)..])}";
        foreach (var (pattern, key) in Kept)
            if (pattern.Match(english) is { Success: true } match && Translations.TryGetValue(key, out var form))
                return string.Format(CultureInfo.CurrentCulture, form, [.. match.Groups.Values.Skip(1).Select(g => (object)Show(g.Value))]);
        return english;
    }

    private static readonly Dictionary<Regex, string> Kept = new[]
    {
        "Read from a picture, please check: {0}", "Can't be opened: {0}", "Same as {0}", "Already renamed on {0}", "Details from {0}", "Date and symbol are from different years ({0} and {1})",
        "Number could also be {0}", "Date could also be {0}", "Could also be {0}",
    }.ToDictionary(k => new Regex("^" + Regex.Replace(Regex.Escape(k), @"\\\{\d}", "(.+)") + "$", RegexOptions.Singleline));

    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, Func<string>>> kept = [];

    /// <summary>Shows a text and shows it again when the language changes.</summary>
    public static void Set(DependencyObject target, DependencyProperty property, Func<string> text)
    {
        kept.GetOrCreateValue(target)[property] = text;
        target.SetValue(property, text());
    }

    /// <summary>Tells the texts in pages that the language changed.</summary>
    internal sealed class Source : INotifyPropertyChanged, IValueConverter
    {
        public static readonly Source Instance = new();
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool Language => IsVietnamese;
        public void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Language)));
        public object Convert(object value, Type target, object parameter, CultureInfo culture) => T((string)parameter);
        public object ConvertBack(object value, Type target, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}

/// <summary>A text in a page: {c:Tr 'All tools'}.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension(string text) : MarkupExtension
{
    [ConstructorArgument("text")] public string Text { get; } = text;

    public override object ProvideValue(IServiceProvider services) =>
        new Binding(nameof(Texts.Source.Language)) { Source = Texts.Source.Instance, Converter = Texts.Source.Instance, ConverterParameter = Text, Mode = BindingMode.OneWay }.ProvideValue(services);
}
