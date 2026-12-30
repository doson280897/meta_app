using Tooliko.Core;

namespace Tooliko.Tools.Pictures;

/// <summary>The options of Create Images.</summary>
public sealed class PictureSettings
{
    public static PictureSettings Current => AppSettings.Current.Of<PictureSettings>("Pictures");

    /// <summary>Turn a short idea into a detailed prompt before a picture is made.</summary>
    public bool WritePrompts { get; set; } = true;
    /// <summary>The user's own system prompt for turning an idea into an English prompt. Empty uses the one of the app.</summary>
    public string PromptRules { get; set; } = "";
    /// <summary>The user says to be 18 or older, so Create Images may make sexual pictures of adults. Pictures of anyone under 18 stay blocked.
    /// A backup doesn't bring this along, because someone else can be using the other PC.</summary>
    public bool IsAdult { get; set; }
    /// <summary>What shouldn't be in a picture.</summary>
    public string PictureNegative { get; set; } = "";
    /// <summary>Names of the photo details that go into every prompt.</summary>
    public List<string> PictureDetails { get; set; } = [];
    /// <summary>The user's own words for every prompt.</summary>
    public string PictureAlways { get; set; } = "";
    public string PictureShape { get; set; } = "Portrait";
    public string PictureSize { get; set; } = "Standard";

    /// <summary>Takes the options from a backup, except what belongs to one PC.</summary>
    public void Take(PictureSettings other)
    {
        // Not IsAdult: someone else can be using this PC.
        (WritePrompts, PictureShape, PictureSize, PictureNegative) = (other.WritePrompts, other.PictureShape, other.PictureSize, other.PictureNegative);
        (PromptRules, PictureDetails, PictureAlways) = (other.PromptRules ?? "", other.PictureDetails ?? [], other.PictureAlways ?? "");
    }
}
