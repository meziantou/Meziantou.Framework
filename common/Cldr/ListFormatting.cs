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

    private readonly string _two;
    private readonly string _end;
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
        _end = locale.GetString(CldrCategory.Misc, name + "end") ?? "{0}, {1}";
        _two = locale.GetString(CldrCategory.Misc, name + "2") ?? "{0}, {1}";

        switch (locale.Language)
        {
            case "es":
                if (_two is SpanishY || _end is SpanishY)
                {
                    _useContextual = ShouldChangeToE;
                    _contextualTwo = _two is SpanishY ? SpanishE : _two;
                    _contextualEnd = _end is SpanishY ? SpanishE : _end;
                }
                else if (_two is SpanishO || _end is SpanishO)
                {
                    _useContextual = ShouldChangeToU;
                    _contextualTwo = _two is SpanishO ? SpanishU : _two;
                    _contextualEnd = _end is SpanishO ? SpanishU : _end;
                }

                break;

            case "he":
                if (_two is HebrewVav || _end is HebrewVav)
                {
                    _useContextual = ShouldChangeToVavDash;
                    _contextualTwo = _two is HebrewVav ? HebrewVavDash : _two;
                    _contextualEnd = _end is HebrewVav ? HebrewVavDash : _end;
                }

                break;
        }
    }

    public string Start { get; }

    public string Middle { get; }

    /// <summary>Gets the pattern of a list of two elements, for the second element.</summary>
    public string GetTwo(string next) => _useContextual is not null && _useContextual(next) ? _contextualTwo! : _two;

    /// <summary>Gets the pattern of the last two elements of a list of three or more elements, for the last element.</summary>
    public string GetEnd(string next) => _useContextual is not null && _useContextual(next) ? _contextualEnd! : _end;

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
            DeconstructPattern(parts, templates.GetTwo(list[1]), [new CldrListPart("element", list[0])], [new CldrListPart("element", list[1])]);
            return parts;
        }

        List<CldrListPart> tail = [new CldrListPart("element", list[size - 1])];
        for (var i = size - 2; i >= 0; i--)
        {
            var pattern = i == 0 ? templates.Start : i < size - 2 ? templates.Middle : templates.GetEnd(list[size - 1]);
            var result = new List<CldrListPart>();
            DeconstructPattern(result, pattern, [new CldrListPart("element", list[i])], tail);
            tail = result;
        }

        return tail;
    }

    /// <summary>DeconstructPattern(pattern, placeables) for the placeables {0} and {1}.</summary>
    private static void DeconstructPattern(List<CldrListPart> result, string pattern, List<CldrListPart> first, List<CldrListPart> second)
    {
        var position = 0;
        while (position < pattern.Length)
        {
            var open = pattern.IndexOf('{', position, StringComparison.Ordinal);
            if (open < 0 || open + 2 >= pattern.Length || pattern[open + 2] != '}' || pattern[open + 1] is not ('0' or '1'))
            {
                if (open < 0)
                {
                    AddLiteral(result, pattern[position..]);
                    return;
                }

                // Not a placeable: keep the brace as a literal
                AddLiteral(result, pattern[position..(open + 1)]);
                position = open + 1;
                continue;
            }

            if (open > position)
            {
                AddLiteral(result, pattern[position..open]);
            }

            result.AddRange(pattern[open + 1] == '0' ? first : second);
            position = open + 3;
        }
    }

    private static void AddLiteral(List<CldrListPart> result, string value)
    {
        if (result.Count > 0 && result[^1].Type is "literal")
        {
            result[^1] = new CldrListPart("literal", result[^1].Value + value);
        }
        else
        {
            result.Add(new CldrListPart("literal", value));
        }
    }
}
