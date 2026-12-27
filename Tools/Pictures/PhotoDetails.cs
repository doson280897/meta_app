using MetaApp.Core;

namespace MetaApp.Tools.Pictures;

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

    /// <summary>Pony models learned how good a picture is with these words, and without them make worse ones.</summary>
    private const string PonyWords = "score_9, score_8_up, score_7_up";

    /// <summary>What the user chose, and then the user's own words.</summary>
    public static IEnumerable<string> Words =>
        All.Where(detail => AppSettings.Current.PictureDetails.Contains(detail.Name)).Select(detail => detail.Words).Append(AppSettings.Current.PictureAlways.Trim().Trim(',', '.', ' ')).Where(words => words.Length > 0);

    /// <summary>What the prompt doesn't say yet, for its beginning and its end. The prompt of an older picture has it already.</summary>
    /// <param name="snapshot">"Everyday photo" is on.</param>
    /// <param name="pony">The model is made from Pony Diffusion. It knows what is decent, and shows only that when it is told to.</param>
    public static (string Before, string After) MissingIn(string prompt, bool snapshot, bool pony = false) =>
        (string.Join(", ", new[] { (snapshot, SnapshotWord, $"{SnapshotWord} photo"), (pony, "score_9", PonyWords), (pony && PromptGuard.MustBeDecent(prompt), "rating_safe", "rating_safe") }
                .Where(word => word.Item1 && !prompt.Contains(word.Item2, StringComparison.OrdinalIgnoreCase)).Select(word => word.Item3)),
            string.Join(", ", Words.Where(words => !prompt.Contains(words, StringComparison.OrdinalIgnoreCase))));

    public static string AddTo(string prompt, bool snapshot, bool pony = false)
    {
        if (PonyPrompt.Split(prompt) is { Negative.Length: > 0 } both) return PonyPrompt.Join(AddTo(both.Positive, snapshot, pony), both.Negative);
        var (before, after) = MissingIn(prompt, snapshot, pony);
        if (after.Length > 0) prompt = $"{prompt.TrimEnd(' ', ',', '.', '\r', '\n')}, {after}";
        return before.Length > 0 ? $"{before}, {prompt}" : prompt;
    }
}
