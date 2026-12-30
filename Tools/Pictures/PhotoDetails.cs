using Tooliko.Core;

namespace Tooliko.Tools.Pictures;

/// <summary>Light and look of a photo that the user chooses once, and that go into every prompt.</summary>
internal static class PhotoDetails
{
    /// <param name="Name">What the button shows, in the language of the app.</param>
    /// <param name="Words">What the picture model reads.</param>
    /// <param name="IsLight">Only one of these is used at a time.</param>
    public sealed record Detail(string Name, string Words, bool IsLight = false);

    public static readonly IReadOnlyList<Detail> All =
    [
        new("Direct flash", "direct flash lighting", true), new("Window light", "soft window light", true), new("Golden hour", "warm golden hour light", true), new("Neon light", "colorful neon light", true),
        new("Dim place", "dim surroundings"), new("Skin texture", "natural skin texture with visible pores"), new("Phone camera", "authentic smartphone camera grain"), new("Motion blur", "slight motion blur"),
        new("Candid", "candid unposed moment"), new("Blurred background", "shallow depth of field with a blurred background"), new("Film grain", "35mm film grain"),
    ];

    /// <summary>"Everyday photo" was trained with this word, and works best when the prompt has it.</summary>
    private const string SnapshotWord = "candid_snap";

    /// <summary>What the user chose, and then the user's own words.</summary>
    public static IEnumerable<string> Words =>
        All.Where(detail => PictureSettings.Current.PictureDetails.Contains(detail.Name)).Select(detail => detail.Words).Append(PictureSettings.Current.PictureAlways.Trim().Trim(',', '.', ' ')).Where(words => words.Length > 0);

    /// <summary>What the prompt doesn't say yet, for its beginning and its end. The prompt of an older picture has it already.</summary>
    /// <param name="snapshot">"Everyday photo" is on.</param>
    public static (string Before, string After) MissingIn(string prompt, bool snapshot) =>
        (snapshot && !prompt.Contains(SnapshotWord, StringComparison.OrdinalIgnoreCase) ? $"{SnapshotWord} photo" : "",
            string.Join(", ", Words.Where(words => !prompt.Contains(words, StringComparison.OrdinalIgnoreCase))));

    public static string AddTo(string prompt, bool snapshot)
    {
        var (before, after) = MissingIn(prompt, snapshot);
        if (after.Length > 0) prompt = $"{prompt.TrimEnd(' ', ',', '.', '\r', '\n')}, {after}";
        return before.Length > 0 ? $"{before}, {prompt}" : prompt;
    }
}
