namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>A part of a formatted list.</summary>
internal readonly record struct CldrListPart(string Type, string Value);

/// <summary>
/// The list patterns of a locale, type and style (CLDR listPatterns), with the contextual variants of the patterns
/// of the last two elements that ICU applies (Spanish "y" / "e" and "o" / "u", Hebrew "\u05D5" / "\u05D5-").
/// </summary>
internal sealed class ListPatterns
{
    private const string SpanishY = "{0} y {1}";
    private const string SpanishE = "{0} e {1}";
    private const string SpanishO = "{0} o {1}";
    private const string SpanishU = "{0} u {1}";
    private const string HebrewVav = "{0} \u05D5{1}";
    private const string HebrewVavDash = "{0} \u05D5-{1}";

    private readonly string? _contextualTwo;
    private readonly string? _contextualEnd;
    private readonly Func<string, bool>? _useContextual;

    public ListPatterns(CldrLocale locale, string type, string style)
    {
        var name = "listPatterns/listPattern-type-" + type switch
        {
            "disjunction" => "or",
            "unit" => "unit",
            _ => "standard",
        } + (style is "long" ? "" : "-" + style) + "/";
        Start = locale.GetString(CldrCategory.Misc, name + "start") ?? "{0}, {1}";
        Middle = locale.GetString(CldrCategory.Misc, name + "middle") ?? "{0}, {1}";
        End = locale.GetString(CldrCategory.Misc, name + "end") ?? "{0}, {1}";
        Two = locale.GetString(CldrCategory.Misc, name + "2") ?? "{0}, {1}";

        switch (locale.Language)
        {
            case "es":
                if (Two is SpanishY || End is SpanishY)
                {
                    _useContextual = ShouldChangeToE;
                    _contextualTwo = Two is SpanishY ? SpanishE : Two;
                    _contextualEnd = End is SpanishY ? SpanishE : End;
                }
                else if (Two is SpanishO || End is SpanishO)
                {
                    _useContextual = ShouldChangeToU;
                    _contextualTwo = Two is SpanishO ? SpanishU : Two;
                    _contextualEnd = End is SpanishO ? SpanishU : End;
                }

                break;

            case "he":
                if (Two is HebrewVav || End is HebrewVav)
                {
                    _useContextual = ShouldChangeToVavDash;
                    _contextualTwo = Two is HebrewVav ? HebrewVavDash : Two;
                    _contextualEnd = End is HebrewVav ? HebrewVavDash : End;
                }

                break;
        }
    }

    /// <summary>Gets the pattern of a list of two elements, before the change that <see cref="GetTwo"/> makes for some elements.</summary>
    public string Two { get; }

    public string Start { get; }

    public string Middle { get; }

    /// <summary>Gets the pattern of the last two elements of a list of three or more elements, before the change that <see cref="GetEnd"/> makes for some elements.</summary>
    public string End { get; }

    /// <summary>Gets the pattern of a list of two elements, for the second element.</summary>
    public string GetTwo(string next) => _useContextual is not null && _useContextual(next) ? _contextualTwo! : Two;

    /// <summary>Gets the pattern of the last two elements of a list of three or more elements, for the last element.</summary>
    public string GetEnd(string next) => _useContextual is not null && _useContextual(next) ? _contextualEnd! : End;

    // "y" becomes "e" before a word that starts with "i" or "hi", but not "hia" or "hie" (as ICU)
    private static bool ShouldChangeToE(string text)
    {
        if (text.Length == 0)
            return false;

        if (text[0] is 'h' or 'H' && text.Length > 1 && text[1] is 'i' or 'I' && (text.Length == 2 || text[2] is not ('a' or 'A' or 'e' or 'E')))
            return true;

        return text[0] is 'i' or 'I';
    }

    // "o" becomes "u" before a word that starts with "o", "ho" or "8", and before "11" alone or followed by a space (as ICU)
    private static bool ShouldChangeToU(string text)
    {
        if (text.Length == 0)
            return false;

        if (text[0] is 'o' or 'O' or '8')
            return true;

        if (text[0] is 'h' or 'H' && text.Length > 1 && text[1] is 'o' or 'O')
            return true;

        return text.Length >= 2 && text[0] == '1' && text[1] == '1' && (text.Length == 2 || text[2] == ' ');
    }

    // "\u05D5" becomes "\u05D5-" before a word that does not start with a Hebrew character (as ICU)
    private static bool ShouldChangeToVavDash(string text)
    {
        if (text.Length == 0)
            return false;

        return !IsHebrew(text[0]);
    }

    // The characters of the script Hebrew (Scripts.txt of Unicode 17), all in the BMP
    internal static bool IsHebrew(char c)
    {
        return c is (>= '\u0591' and <= '\u05C7') or (>= '\u05D0' and <= '\u05EA') or (>= '\u05EF' and <= '\u05F4')
            or (>= '\uFB1D' and <= '\uFB36') or (>= '\uFB38' and <= '\uFB3C') or '\uFB3E' or '\uFB40' or '\uFB41'
            or '\uFB43' or '\uFB44' or (>= '\uFB46' and <= '\uFB4F');
    }
}

/// <summary>The formatting of the lists (ECMA-402 CreatePartsFromList, CLDR listPatterns).</summary>
internal static class ListFormatting
{
    /// <summary>CreatePartsFromList(listFormat, list)</summary>
    public static List<CldrListPart> CreatePartsFromList(ListPatterns templates, IReadOnlyList<string> list)
    {
        var parts = new List<CldrListPart>();
        var size = list.Count;
        if (size == 0)
            return parts;

        if (size == 1)
        {
            parts.Add(new CldrListPart("element", list[0]));
            return parts;
        }

        if (size == 2)
        {
            DeconstructPattern(parts, templates.GetTwo(list[1]), list[0], list[1], mergeStart: 0);
            return parts;
        }

        // The placeable {1} of the pattern of an element is the rest of the list: the parts before the {1} of each pattern,
        // the last element, then the parts after the {1} of each pattern, from the last one. Building the rest of the list
        // for each element would copy it each time
        var end = templates.GetEnd(list[size - 1]);
        for (var i = 0; i < size - 1; i++)
        {
            AppendPattern(parts, GetPattern(i), list[i], afterRest: false);
        }

        parts.Add(new CldrListPart("element", list[size - 1]));
        for (var i = size - 2; i >= 0; i--)
        {
            AppendPattern(parts, GetPattern(i), list[i], afterRest: true);
        }

        return parts;

        string GetPattern(int index) => index == 0 ? templates.Start : index < size - 2 ? templates.Middle : end;
    }

    /// <summary>Appends the parts of a pattern before its placeable {1} (every pattern of CLDR has it once), or after it.</summary>
    private static void AppendPattern(List<CldrListPart> result, string pattern, string element, bool afterRest)
    {
        const string Rest = "{1}";
        var rest = pattern.IndexOf(Rest, StringComparison.Ordinal);
        if (afterRest)
        {
            // A literal at the end of the rest of the list and the one after it are a single part
            DeconstructPattern(result, pattern.AsSpan(rest + Rest.Length), element, second: "", mergeStart: 0);
        }
        else
        {
            // A literal at the start of the rest of the list and the one before it are two parts
            DeconstructPattern(result, pattern.AsSpan(0, rest), element, second: "", mergeStart: result.Count);
        }
    }

    /// <summary>
    /// DeconstructPattern(pattern, placeables) for the placeables {0} and {1}. A literal of the pattern is merged with a
    /// literal just before it when its index in <paramref name="result"/> is at least <paramref name="mergeStart"/>.
    /// </summary>
    private static void DeconstructPattern(List<CldrListPart> result, ReadOnlySpan<char> pattern, string first, string second, int mergeStart)
    {
        while (!pattern.IsEmpty)
        {
            var open = pattern.IndexOf('{');
            if (open < 0)
            {
                AddLiteral(result, pattern, mergeStart);
                return;
            }

            if (open + 2 >= pattern.Length || pattern[open + 2] != '}' || pattern[open + 1] is not ('0' or '1'))
            {
                // Not a placeable: keep the brace as a literal
                AddLiteral(result, pattern[..(open + 1)], mergeStart);
                pattern = pattern[(open + 1)..];
                continue;
            }

            if (open > 0)
            {
                AddLiteral(result, pattern[..open], mergeStart);
            }

            result.Add(new CldrListPart("element", pattern[open + 1] == '0' ? first : second));
            pattern = pattern[(open + 3)..];
        }
    }

    private static void AddLiteral(List<CldrListPart> result, ReadOnlySpan<char> value, int mergeStart)
    {
        if (result.Count > mergeStart && result[^1].Type is "literal")
        {
            result[^1] = new CldrListPart("literal", string.Concat(result[^1].Value, value));
        }
        else
        {
            result.Add(new CldrListPart("literal", value.ToString()));
        }
    }
}
