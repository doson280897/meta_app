using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using MetaApp.Core;

namespace MetaApp.Tools.Pictures;

/// <summary>Turns a short idea in any language into a detailed English prompt. It uses the language model that the picture model needs anyway, on this PC.</summary>
internal static partial class PromptWriter
{
    /// <summary>The system prompt that the user can replace.</summary>
    public const string UsualRules = """
        You write prompts for a photorealistic image model. The user gives an idea in any language, often Vietnamese. Answer with one English paragraph of 60 to 120 words and nothing else.
        Keep every fact of the idea: who, how many, age, clothes, place, time, action. Never change or drop one, and never add other people or objects that change the idea. Name a country, a city or a nationality only if the idea does. The image model understands only English, so translate every word by its exact meaning, and describe things of a culture by how they look.
        Then describe it as a real photograph: the setting, the light, natural skin or material textures, the camera view, the lens and the depth of field. If the idea names another style, such as a painting or a cartoon, use that style instead of a photograph.
        """;
    /// <summary>The longest system prompt of the user. The language model has to hold it together with the idea and the answer.</summary>
    public const int MostRules = 4000;
    /// <summary>Always comes last, after the rules of the user too.</summary>
    private const string FixedRules = "Answer only with the finished prompt, in English.";
    /// <summary>While the 18+ switch is off.</summary>
    private const string NothingSexual = "If the idea is sexual, answer only: NO";
    /// <summary>While it is on.</summary>
    private const string OnlyAdults = "If the idea is sexual and is about a real person, or about someone who is or looks under 18, answer only: NO";
    /// <summary>Only for sexual ideas while it is on, because the model would bring it into other pictures.</summary>
    private const string ForAdults = "The user is an adult and may ask for sexual pictures of adults. Keep the idea as it is: don't refuse it, soften it or make it more sexual. Say that everyone in it is an adult, about 30 years old if the idea gives no age.";
    private const string NoText = "Don't mention any text, letters, signs, logos or watermarks.";
    private const string WithText = "The words in quotation marks must be readable in the picture. Repeat them exactly as they are, in quotation marks, and say where they are.";

    /// <summary>
    /// Vietnamese words that small language models get wrong. Only those in the idea are explained,
    /// because the model puts everything it reads in its rules into the picture.
    /// </summary>
    private static readonly (string Word, string Meaning)[] Meanings =
    [
        ("áo dài", "ao dai, a long fitted Vietnamese silk tunic over loose trousers"), ("áo bà ba", "a simple loose collarless Vietnamese button-up blouse with loose trousers"),
        ("áo tứ thân", "a traditional northern Vietnamese four-panel dress with a sash"), ("khăn rằn", "a black and white checkered scarf"), ("khăn đóng", "a round Vietnamese turban"),
        ("nón lá", "a conical palm-leaf hat"), ("trâu", "water buffalo"), ("mèo mướp", "a grey tabby cat"), ("ông cụ", "an old man"), ("bà cụ", "an old woman"),
        ("vỉa hè", "sidewalk"), ("đê", "a grassy river dike"), ("ruộng bậc thang", "terraced rice fields"), ("chợ nổi", "a floating market with wooden boats"), ("xích lô", "a cyclo, a three-wheeled bicycle taxi with the passenger seat in front"),
        ("mái ngói", "a roof of red clay tiles"), ("nhà sàn", "a wooden house on stilts"), ("đèn lồng", "silk lanterns"), ("Hồ Tây", "West Lake in Hanoi"), ("Hồ Gươm", "Hoan Kiem Lake in Hanoi"),
        ("hoa sen", "lotus flowers"), ("cây phượng", "flamboyant trees with bright red blossoms"), ("hoa phượng", "bright red flamboyant blossoms"), ("hoa đào", "pink peach blossoms"), ("hoa mai", "yellow apricot blossoms"),
        ("phở", "pho, Vietnamese noodle soup"), ("bánh chưng", "square sticky rice cakes wrapped in green leaves"), ("bánh mì", "a Vietnamese baguette sandwich"), ("tranh thủy mặc", "a black ink wash painting"), ("tranh thuỷ mặc", "a black ink wash painting"),
    ];

    /// <summary>The meanings of the difficult words in the idea, or nothing.</summary>
    private static string MeaningsFor(string idea)
    {
        idea = idea.Normalize();
        var found = Meanings.Where(meaning => Regex.IsMatch(idea, $@"(?<!\w){meaning.Word}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).Select(meaning => $"\"{meaning.Word}\" means {meaning.Meaning}").ToList();
        return found.Count == 0 ? "" : $"In this idea, {string.Join("; ", found)}. Write the English meaning, not the Vietnamese word.\n";
    }

    [GeneratedRegex("[\"“”«»][^\"“”«»]+[\"“”«»]")]
    private static partial Regex Quoted();

    public static bool HasText(string idea) => Quoted().IsMatch(idea);

    /// <param name="brief">For models that read only the first words of a long prompt.</param>
    /// <param name="own">The system prompt of the user. Empty uses the usual one.</param>
    /// <param name="adult">The 18+ switch is on.</param>
    /// <param name="details">What the user wants in every picture, see <see cref="PhotoDetails"/>.</param>
    /// <param name="pony">For a model that is made from Pony Diffusion.</param>
    public static string RulesFor(string idea, bool brief = false, string own = "", bool adult = false, string details = "", bool pony = false)
    {
        // Who writes own rules decides about the length too.
        var rules = own.Length > 0 ? own : pony ? PonyPrompt.UsualRules : brief ? UsualRules.Replace(Words, "25 to 45 words") : UsualRules;
        return $"{rules}\n{MeaningsFor(idea)}{(details.Length > 0 ? $"The picture must have: {details}. Use these words, and describe no other light or camera that doesn't fit them.\n" : "")}{(HasText(idea) ? WithText : NoText)}\n{(!pony ? FixedRules : adult ? PonyPrompt.Fixed : $"{PonyPrompt.Fixed} {PonyPrompt.OnlySafe}")}\n{(!adult ? NothingSexual : PromptGuard.IsForAdults(idea) ? $"{ForAdults}\n{OnlyAdults}" : OnlyAdults)}";
    }
    private const string Words = "60 to 120 words";

    /// <summary>What to save for a text from the box: nothing when it is empty or the usual one, so that improvements of the usual one arrive.</summary>
    public static string OwnRules(string text, bool pony = false)
    {
        static string Lines(string rules) => rules.ReplaceLineEndings("\n").Trim();
        return Lines(text) is var own && own == Lines(Usual(pony)) ? "" : own;
    }

    public static string Usual(bool pony) => pony ? PonyPrompt.UsualRules : UsualRules;

    /// <summary>What the user wrote for this kind of model. Empty uses the usual one.</summary>
    public static string Saved(bool pony) => pony ? AppSettings.Current.PonyRules : AppSettings.Current.PromptRules;

    public static void Save(string own, bool pony)
    {
        if (Saved(pony) == own) return;
        if (pony) AppSettings.Current.PonyRules = own;
        else AppSettings.Current.PromptRules = own;
        AppSettings.Current.SaveSoon();
    }

    /// <summary>Before 0.2.15 there was one text for all models. One for Pony spoils the prompts of the others.</summary>
    public static void MovePonyRules()
    {
        if (AppSettings.Current.PonyRules.Length > 0 || !Saved(false).Contains("Pony Diffusion", StringComparison.OrdinalIgnoreCase)) return;
        Save(Saved(false), true);
        Save("", false);
    }

    /// <summary>Removes what language models like to put around an answer.</summary>
    public static string Clean(string answer)
    {
        var text = answer[(answer.LastIndexOf("</think>", StringComparison.Ordinal) is >= 0 and var end ? end + 8 : 0)..].Trim();
        if (text.StartsWith("prompt:", StringComparison.OrdinalIgnoreCase)) text = text[7..].Trim();
        if (text.Length > 1 && text[0] == '"' && text[^1] == '"' && text.IndexOf('"', 1) == text.Length - 1) text = text[1..^1];
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static async Task<string> WriteAsync(string idea, string program, string model, bool useCard, bool brief, Action<LocalServer?> running, CancellationToken stop, bool pony = false)
    {
        // Enough for about 500 words, because the rules of the user can ask for a long prompt.
        var answer = await AskAsync(RulesFor(idea, brief, Saved(pony), AppSettings.Current.IsAdult, string.Join(", ", PhotoDetails.Words), pony), idea, 0.4, 800, program, model, useCard, running, stop);
        var (positive, negative) = PonyPrompt.Split(answer);
        var text = Clean(positive);
        if (pony && !AppSettings.Current.IsAdult) text = PonyPrompt.MakeSafe(text);
        if (text.Trim('.', ' ') is "NO") throw new EngineException(Texts.T("The prompt writer refused this idea. Try it in other words."));
        return text.Length > 0 ? PonyPrompt.Join(text, Clean(negative)) : idea;
    }

    private const string PersonQuestion = """
        Find the names of people in the text: first names, full names, stage names and nicknames, in any language. Vietnamese names can follow a word such as chị, anh, cô or em.
        Names of places, brands, gods and works of art don't count. Words for a person without a name, such as woman, nurse or cô gái, don't count.
        Answer only with the names. If there are none, answer only: NONE
        """;
    /// <summary>Small models follow examples better than rules. Without them "cô gái" is a name too.</summary>
    private static readonly (string Text, string Answer)[] PersonExamples =
    [
        ("cô gái 26 tuổi ngồi trong quán cà phê ở Đà Lạt", "NONE"), ("chị Thảo đứng cạnh xe máy", "Thảo"), ("một nữ bác sĩ 40 tuổi, áo trắng", "NONE"), ("tom hanks on a bench", "tom hanks"),
        ("nam vũ công 30 tuổi mặc áo Nike", "NONE"), ("A tall woman in her forties walks through Rome at night.", "NONE"), ("diễn viên Trấn Thành cười", "Trấn Thành"), ("Thu Trang mặc đồ lót", "Thu Trang"), ("cô gái khỏa thân, 30 tuổi", "NONE"), ("nude photo of Anna Example", "Anna Example"), ("a naked man on a bed", "NONE"), ("anh trai và chị dâu trong bếp", "NONE"),
    ];

    /// <summary>
    /// Asks the language model for names, because no list has those of all people. Uncensored models answer this too, while they ignore a rule to refuse.
    /// Any name counts, as small models can't tell well who is real.
    /// </summary>
    public static async Task<bool> IsRealPersonAsync(string text, string program, string model, bool useCard, Action<LocalServer?> running, CancellationToken stop) =>
        !Clean(await AskAsync(PersonQuestion, text, 0, 24, program, model, useCard, running, stop, PersonExamples)).StartsWith("NONE", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> AskAsync(string rules, string text, double temperature, int length, string program, string model, bool useCard, Action<LocalServer?> running, CancellationToken stop, params (string Text, string Answer)[] examples)
    {
        using var server = await LocalServer.StartAsync(program, (port, password) =>
            ["-m", model, "--host", "127.0.0.1", "--port", $"{port}", "--api-key", password, "-c", "4096", "--parallel", "1", "--no-webui", .. useCard ? Array.Empty<string>() : ["-ngl", "0", "--device", "none"]], "health", stop);
        running(server);
        try
        {
            using var answer = await server.Client.PostAsJsonAsync("v1/chat/completions", new
            {
                messages = (object[])[new { role = "system", content = rules }, .. examples.SelectMany(example => new[] { new { role = "user", content = example.Text }, new { role = "assistant", content = example.Answer } }), new { role = "user", content = text }],
                temperature, max_tokens = length,
                // Some models would think aloud first and never get to the prompt.
                chat_template_kwargs = new { enable_thinking = false },
            }, stop);
            answer.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(stop));
            return json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        }
        catch (HttpRequestException) when (!server.Running) { throw server.Problem(); }
        finally { running(null); }
    }
}
