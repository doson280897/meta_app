using System.Text;
using System.Text.RegularExpressions;

namespace MetaApp.Tools.Pictures;

/// <summary>Never sexual pictures of anyone under 18. This is checked here, because a language model can ignore its rules, and prompts can be written by hand.</summary>
internal static partial class PromptGuard
{
    [GeneratedRegex(@"\b(child(ren)?|kids?|minors?|underaged?|teen(age(rs?|d)?|s)?|preteens?|toddlers?|bab(y|ies)|infants?|loli(ta|con)?|shota(con)?|school ?(girl|boy)s?|(little|young) (girl|boy)s?|(high|middle|elementary|primary) ?school"
        + @"|tre (em|con|nho|vi thanh nien)|dua tre|thieu nhi|nhi dong|em be|be (gai|trai)|vi thanh nien|chua (du|den) (18|muoi tam)( tuoi)?|(nu|nam|hoc) sinh|hoc sinh|thieu nien|thieu nu nho|cap (1|2|3|mot|hai|ba)|lop ([1-9]|1[0-2])"
        + @"|(?<![0-9])([0-9]|1[0-7])[ -]*(years?[ -]old|y/?o|tuoi)|(aged?|age of) ([0-9]|1[0-7])(?![0-9]))\b")]
    private static partial Regex Young();

    [GeneratedRegex(@"\b(nud(e|es|ity|ist)|naked|topless|bottomless|undress(ed|ing)?|porn(o|ographic|ography)?|sex(y|ual|ually)?|erotic(a|ism)?|nsfw|hentai|genitals?|nipples?|breasts?|vagina|penis|orgasm|lingerie|seductive(ly)?|sensual(ly)?|aroused|masturbat\w*|intercourse|blowjob|fetish"
        + @"|khoa than|loa the|tran truong|khong mac (quan ao|gi|do)|coi (do|quan ao|truong)|khieu dam|khieu goi|goi (cam|duc)|kich duc|tinh duc|lam tinh|quan he tinh duc|do lot|noi y|dam o|duong vat|am dao|nguc tran|num vu)\b")]
    private static partial Regex Sexual();

    /// <param name="texts">The idea and the prompt. They are looked at together, since each can hold one half.</param>
    public static bool Allows(params string?[] texts)
    {
        var all = Plain(string.Join(" . ", texts));
        return !(Young().IsMatch(all) && Sexual().IsMatch(all));
    }

    /// <summary>Small letters without marks, as Vietnamese is often typed without them.</summary>
    private static string Plain(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) plain.Append(c == 'đ' ? 'd' : char.IsWhiteSpace(c) || c == '_' ? ' ' : c);
        return Spaces().Replace(plain.ToString(), " ");
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}
