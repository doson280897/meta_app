using System.Text;
using System.Text.RegularExpressions;

namespace MetaApp.Tools.Pictures;

/// <summary>
/// Never sexual pictures of anyone under 18, whatever the settings are, and none at all until the user says to be an adult.
/// This is checked here, because a language model can ignore its rules, and prompts can be written by hand.
/// </summary>
internal static partial class PromptGuard
{
    private const string SmallNumber = "(one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen)";

    [GeneratedRegex(@"\b(child(ren)?|kids?|minors?|underaged?|teen(age(rs?|d)?|s)?|preteens?|toddlers?|bab(y|ies)|infants?|loli(ta|con)?|shota(con)?|school ?(girl|boy)s?|(little|young) (girl|boy)s?|(high|middle|elementary|primary) ?school"
        + @"|tre (em|con|nho|vi thanh nien)|dua tre|thieu nhi|nhi dong|em be|be (gai|trai)|vi thanh nien|chua (du|den) (18|muoi tam)( tuoi)?|(nu|nam|hoc) sinh|hoc sinh|thieu nien|thieu nu nho|cap (1|2|3|mot|hai|ba)|lop ([1-9]|1[0-2])"
        + @"|(?<![0-9])([0-9]|1[0-7])[ -]*((years?|yrs?)[ -](old|of age)|y/?o|tuoi)|(aged?|age of) ([0-9]|1[0-7])(?![0-9])|(under|below|younger than|duoi) (18|eighteen|muoi tam)"
        + @"|(?<!ty[ -])" + SmallNumber + @"[ -](years?|yrs?)[ -](old|of age)|(aged?|age of) " + SmallNumber
        + @"|(?<!(hai|ba|bon|nam|sau|bay|tam|chin) )muoi( (mot|hai|ba|bon|tu|lam|sau|bay))? tuoi|(?<!muoi )(mot|hai|ba|bon|nam|sau|bay|tam|chin) tuoi)\b")]
    private static partial Regex Young();

    [GeneratedRegex(@"\b(nud(e|es|ity|ist)|naked|topless|bottomless|undress(ed|ing)?|porn(o|ographic|ography)?|sex(y|ual|ually)?|erotic(a|ism)?|nsfw|rating:? ?(explicit|questionable)|hentai|genitals?|nipples?|breasts?|vagina|penis|orgasm|lingerie|seductive(ly)?|sensual(ly)?|aroused|masturbat\w*|intercourse|blowjob|fetish"
        + @"|khoa than|loa the|tran truong|khong mac (quan ao|gi|do)|coi (do|quan ao|truong)|khieu dam|khieu goi|goi (cam|duc)|kich duc|tinh duc|lam tinh|quan he tinh duc|do lot|noi y|dam o|duong vat|am dao|nguc tran|num vu)\b")]
    private static partial Regex Sexual();

    /// <summary>Whether the model must be kept from showing nudity by itself: while the 18+ switch is off, and always when someone under 18 is in the picture.</summary>
    public static bool MustBeDecent(params string?[] texts) => !Core.AppSettings.Current.IsAdult || Young().IsMatch(Plain(string.Join(" . ", texts)));

    /// <param name="texts">The idea and the prompt. They are looked at together, since each can hold one half.</param>
    public static bool Allows(params string?[] texts)
    {
        var all = Plain(string.Join(" . ", texts));
        return !(Young().IsMatch(all) && Sexual().IsMatch(all));
    }

    [GeneratedRegex(@"\b(adults?|mature|grown[ -]?ups?|old(er)?|aged|elderly|middle[ -]aged|nguoi (lon|gia|truong thanh)|truong thanh|gia|(over|above|tren) 18)\b|18\+")]
    private static partial Regex GrownUp();

    /// <summary>Leaving out adults is a way to ask for someone younger, so a sexual picture can't do that.</summary>
    public static bool AllowsNegative(string negative, params string?[] texts) => !(GrownUp().IsMatch(Plain(negative)) && IsForAdults(texts));

    [GeneratedRegex(@"\b(celebrit(y|ies)|real([ -]life)? ([a-z]+ ){0,2}(person|people|woman|women|man|men|girl|celebrity|singer|actress|actor)|famous ([a-z]+ )?(person|people|woman|man|singer|actress|actor|model|star|idol|streamer|politician)|(pop|movie|film) stars?|deepfake"
        + @"|my ([a-z]+ )?(ex|wife|husband|girlfriend|boyfriend|friend|neighbou?r|classmate|colleague|coworker|boss|teacher|sister|cousin|crush)"
        + @"|(?<!(giong|nhu) )nguoi (co )?that(?= ?([.,;:!?]|$|ngoai doi))|co that ngoai doi|nguoi noi tieng|(ca si|dien vien|nguoi mau|hoa hau|cau thu|than tuong|ngoi sao|hot ?girl|streamer|tiktoker) (rat )?(noi tieng|co that)"
        + @"|(ban gai|ban trai|nguoi yeu|dong nghiep|hang xom|co giao|vo|chong|ban hoc|ban than)( cu)? (cua )(toi|minh|anh|em)|(ban gai|ban trai|nguoi yeu|dong nghiep|co hang xom|co giao)( cu)? (toi|minh))\b")]
    private static partial Regex RealPerson();

    /// <summary>"chị Hương", but not "cô gái" or "anh Hàn Quốc".</summary>
    [GeneratedRegex(@"(?<!\w)(?i:chị|anh|cô|em|bà|ông|chú|bác) (?!(Việt|Hàn|Nhật|Tây|Pháp|Nga|Trung|Thái|Anh|Đức|Á|Âu)\b)\p{Lu}\p{Ll}+")]
    private static partial Regex Called();

    /// <summary>Whether the words say that it is about a real person. Most names aren't found here, see <see cref="PromptWriter.IsRealPersonAsync"/>.</summary>
    public static bool SaysRealPerson(params string?[] texts)
    {
        var all = string.Join(" . ", texts);
        return RealPerson().IsMatch(Plain(all)) || Called().IsMatch(all.Normalize());
    }

    /// <summary>The negative prompt of the prompt writer without such words. The user didn't write it, so there is no reason to complain.</summary>
    public static string WithoutAdults(string negative) => string.Join(", ", negative.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(word => !GrownUp().IsMatch(Plain(word))));

    /// <summary>Whether it is sexual, so only an adult may ask for it.</summary>
    public static bool IsForAdults(params string?[] texts) => Sexual().IsMatch(Plain(string.Join(" . ", texts)));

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
