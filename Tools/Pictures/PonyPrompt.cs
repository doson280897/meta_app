using System.Text.RegularExpressions;

namespace MetaApp.Tools.Pictures;

/// <summary>
/// Pony models read tags instead of sentences, and need a negative prompt that suits the picture.
/// The prompt writer answers with both, and the prompt keeps them together: the negative one follows after "NEGATIVE:".
/// </summary>
internal static partial class PonyPrompt
{
    /// <summary>The system prompt for these models. The user can replace it.</summary>
    public const string UsualRules = """
        You write prompts for Pony Diffusion V6 XL, an SDXL model that reads score, source and rating tags first, then a short description and ordinary tags. The user gives an idea in any language, often Vietnamese.

        Turn the idea into TWO outputs: one POSITIVE prompt and one NEGATIVE prompt.

        POSITIVE PROMPT, on one line, in this exact order:
        1. SCORE TAGS (always): score_9, score_8_up, score_7_up, score_6_up, score_5_up, score_4_up
        2. SOURCE TAG (pick one): source_photo for realistic photos, also when the idea names no style; source_anime for anime; source_cartoon for cartoons; source_furry for furry; source_pony for ponies
        3. RATING TAG (pick one): rating_safe by default; rating_questionable if the idea is suggestive; rating_explicit if the idea is sexual
        4. SHORT DESCRIPTION of the idea in a few plain words
        5. TAGS, 15 to 35, the most important first: number of people or things, species, appearance, clothing, expression, pose, action, setting, lighting, framing
        6. For realistic pictures also: realistic, photorealistic, depth of field, natural skin texture, visible pores, film grain, sharp focus

        NEGATIVE PROMPT, on a new line that begins with "NEGATIVE: ":
        score_6, score_5, score_4, score_3, score_1, worst quality, low quality, normal quality, source_furry, source_pony, source_cartoon, source_comic, 3d, plastic skin, airbrushed, artist name, signature
        Leave out the source tag that the positive prompt uses.

        RULES:
        - Separate everything with commas. Use lowercase tags with spaces. Only score, source and rating tags have underscores.
        - Keep every person, animal, number, age, color, piece of clothing and place of the idea. Add only tags that make the picture concrete, and no other people.
        - No artist names, and never "masterpiece", "best quality" or "hd".
        - Write only the two lines, without a title or notes.
        """;
    public const string Fixed = "Answer only with the positive prompt and the line that begins with NEGATIVE, both in English.";
    /// <summary>While the 18+ switch is off.</summary>
    public const string OnlySafe = "The rating tag is always rating_safe.";
    /// <summary>For prompts that bring no negative one.</summary>
    public const string UsualNegative = "score_6, score_5, score_4, worst quality, low quality";

    [GeneratedRegex(@"^[\s*]*negative(?: prompt)?[\s*]*:[\s*]*|\bNEGATIVE(?: PROMPT)?[\s*]*:[\s*]*", RegexOptions.Multiline)]
    private static partial Regex Mark();
    [GeneratedRegex(@"^[\s*]*positive(?: prompt)?[\s*]*:[\s*]*", RegexOptions.IgnoreCase)]
    private static partial Regex Start();
    [GeneratedRegex("rating_(questionable|explicit)", RegexOptions.IgnoreCase)]
    private static partial Regex NotSafe();

    /// <summary>Works for every model, because a system prompt of the user can ask for both too.</summary>
    public static (string Positive, string Negative) Split(string prompt)
    {
        var mark = Mark().Match(prompt);
        return mark.Success ? (Start().Replace(prompt[..mark.Index], "").Trim().Trim('*').Trim(), prompt[(mark.Index + mark.Length)..].Trim().Trim('*').Trim()) : (prompt, "");
    }

    public static string Join(string positive, string negative) => negative.Length > 0 ? $"{positive}\nNEGATIVE: {negative}" : positive;

    /// <summary>Small models choose the wrong rating at times, also for harmless ideas.</summary>
    public static string MakeSafe(string positive) => NotSafe().Replace(positive, "rating_safe");
}
