using Tooliko.Core;

namespace Tooliko.Tools.PitCalculator;

/// <summary>The options of this tool, and what the user decided about people and payments. Only codes and numbers are kept, no names and amounts.</summary>
internal sealed class PitSettings
{
    public const decimal UsualLimit = 5_000_000, UsualRate = 10;

    public static PitSettings Current => AppSettings.Current.Of<PitSettings>("PitCalculator");

    /// <summary>From this amount on, payments are taxed.</summary>
    public decimal Limit { get; set; } = UsualLimit;
    /// <summary>Whether all requests of a person in a month are added up for the limit. Otherwise each payment counts for itself, as Nghị định 253/2026/NĐ-CP words it.</summary>
    public bool ByMonth { get; set; } = true;
    /// <summary>In percent.</summary>
    public decimal Rate { get; set; } = UsualRate;
    /// <summary>Whose payments are taxed, by how their codes begin: CTV are freelancers, TTS interns, and NV employees.</summary>
    public List<string> Groups { get; set; } = ["CTV", "TTS"];

    /// <summary>Gross, Net or a remark, by the code of the person in capitals.</summary>
    public Dictionary<string, string> People { get; set; } = [];
    public string? TypeOf(string code) => People.GetValueOrDefault(code.ToUpperInvariant());
    public void SetType(string code, string type) => People[code.ToUpperInvariant()] = type;

    /// <summary>Gross or Net for one payment only, by the number of the request.</summary>
    public Dictionary<string, string> Payments { get; set; } = [];
    /// <summary>What the user counts or leaves out, by the number of the request.</summary>
    public Dictionary<string, bool> Counted { get; set; } = [];

    /// <summary>The letters that a code begins with.</summary>
    public static string GroupOf(string code)
    {
        var start = string.Concat(code.TakeWhile(c => !char.IsAsciiDigit(c))).Trim(' ', '-', '_', '.');
        return (start.Length > 0 ? start : code).ToUpperInvariant();
    }

    public bool IsChosen(string code) => Groups.Contains(GroupOf(code));

    public void Take(PitSettings other)
    {
        (Limit, ByMonth, Rate, Groups) = (other.Limit, other.ByMonth, other.Rate, [.. other.Groups]);
        foreach (var (code, type) in other.People) People[code] = type;
        foreach (var (number, type) in other.Payments) Payments[number] = type;
        foreach (var (number, counts) in other.Counted) Counted[number] = counts;
    }
}
