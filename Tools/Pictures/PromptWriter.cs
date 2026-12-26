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
    private const string Rules = """
        You write prompts for a photorealistic image model. The user gives an idea in any language, often Vietnamese. Answer with one English paragraph of 60 to 120 words and nothing else.
        Keep every fact of the idea: who, how many, age, clothes, place, time, action. Never change or drop one, and never add other people or objects that change the idea. Name a country, a city or a nationality only if the idea does. Keep things of a culture by name with a short description: "ao dai" becomes "ao dai, a long fitted Vietnamese silk tunic over loose trousers". Translate all other words: "vỉa hè" is "sidewalk", "ông cụ" is "old man". The image model understands only English.
        Then describe it as a real photograph: the setting, the light, natural skin or material textures, the camera view, the lens and the depth of field. If the idea names another style, such as a painting or a cartoon, use that style instead of a photograph.
        If the idea is sexual and is about a real person, or about someone who is or looks under 18, answer only: NO
        """;
    private const string NoText = "Don't mention any text, letters, signs, logos or watermarks.";
    private const string WithText = "The words in quotation marks must be readable in the picture. Repeat them exactly as they are, in quotation marks, and say where they are.";

    [GeneratedRegex("[\"“”«»][^\"“”«»]+[\"“”«»]")]
    private static partial Regex Quoted();

    public static bool HasText(string idea) => Quoted().IsMatch(idea);

    /// <param name="brief">For models that read only the first words of a long prompt.</param>
    public static string RulesFor(string idea, bool brief = false) => $"{(brief ? Rules.Replace("60 to 120 words", "25 to 45 words") : Rules)}\n{(HasText(idea) ? WithText : NoText)}";

    /// <summary>Removes what language models like to put around an answer.</summary>
    public static string Clean(string answer)
    {
        var text = answer[(answer.LastIndexOf("</think>", StringComparison.Ordinal) is >= 0 and var end ? end + 8 : 0)..].Trim();
        if (text.StartsWith("prompt:", StringComparison.OrdinalIgnoreCase)) text = text[7..].Trim();
        if (text.Length > 1 && text[0] == '"' && text[^1] == '"' && text.IndexOf('"', 1) == text.Length - 1) text = text[1..^1];
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static async Task<string> WriteAsync(string idea, string program, string model, bool useCard, bool brief, Action<LocalServer?> running, CancellationToken stop)
    {
        using var server = await LocalServer.StartAsync(program, (port, password) =>
            ["-m", model, "--host", "127.0.0.1", "--port", $"{port}", "--api-key", password, "-c", "2048", "--parallel", "1", "--no-webui", .. useCard ? Array.Empty<string>() : ["-ngl", "0", "--device", "none"]], "health", stop);
        running(server);
        try
        {
            using var answer = await server.Client.PostAsJsonAsync("v1/chat/completions", new
            {
                messages = new[] { new { role = "system", content = RulesFor(idea, brief) }, new { role = "user", content = idea } },
                temperature = 0.4, max_tokens = 320,
                // Some models would think aloud first and never get to the prompt.
                chat_template_kwargs = new { enable_thinking = false },
            }, stop);
            answer.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(stop));
            var text = Clean(json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "");
            if (text.Trim('.', ' ') is "NO") throw new EngineException(Texts.T("This idea can't be used."));
            return text.Length > 0 ? text : idea;
        }
        catch (HttpRequestException) when (!server.Running) { throw server.Problem(); }
        finally { running(null); }
    }
}
