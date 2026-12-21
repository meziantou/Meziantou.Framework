using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the counter styles (https://drafts.csswg.org/css-counter-styles-3/): the first line of the input is a counter
/// style name, the second one a counter value. The name is canonicalized the same way everywhere it is used (the predefined
/// names in lowercase, without their legacy aliases), and the positional representations of the value in the predefined
/// styles are read back as the value.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int CounterStylesMaxLength = 128;

    /// <summary>The tokens of the target: the names of the predefined styles, their legacy aliases, and the bounds of the ranges.</summary>
    private static string[] CounterStylesTokens =>
    [
        .. CounterStyle.Predefined.Keys.Order(StringComparer.Ordinal), "japanese-informal", "korean-hangul-formal", "korean-hanja-informal",
        "simp-chinese-informal", "trad-chinese-informal", "cjk-ideographic", "Hebrew", "UPPER-ROMAN", "none", "default", "inherit", "foo",
        "\n", "-", "0", "3999", "4999", "9999", "10000", "2147483647", "-2147483648",
    ];

    /// <summary>Checks the canonicalization of a counter style name and the representations of a counter value.</summary>
    public static void CounterStyles(string input)
    {
        var lines = input.Split('\n');

        // The null characters and the lone surrogates are replacement characters in the style sheets
        // (https://drafts.csswg.org/css-syntax-3/#input-preprocessing), as in the enumerated runes for the surrogates
        CheckCounterStyleName(string.Concat(lines[0].Replace('\0', '\uFFFD').EnumerateRunes()));
        if (lines.Length > 1 && int.TryParse(lines[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            foreach (var style in CounterStyle.Predefined.Values)
            {
                CheckRepresentation(style, value);
            }
        }
    }

    private static void CheckCounterStyleName(string name)
    {
        if (name.Length == 0)
            return;

        var expected = CounterStyle.NormalizeName(name);
        FuzzAssert.Equal(expected, CounterStyle.NormalizeName(expected), $"The canonical name of {FuzzAssert.Format(name)} is not canonical");
        if (CounterStyle.Predefined.ContainsKey(expected))
        {
            FuzzAssert.Equal(expected, CounterStyle.NormalizeName(name.ToUpperInvariant()), $"The predefined name {FuzzAssert.Format(name)} is case-sensitive");
        }
        else
        {
            FuzzAssert.Equal(name, expected, $"The name {FuzzAssert.Format(name)}, which is not predefined, is changed");
        }

        var identifier = CssSerializer.SerializeIdentifier(name);
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@counter-style " + identifier + " { system: cyclic; symbols: A } @counter-style other { system: cyclic; symbols: A }");
        var other = (CssCounterStyleRule)sheet.CssRules[^1];
        other.Name = identifier;
        if (sheet.CssRules.Count == 1)
        {
            FuzzAssert.Equal("other", other.Name, $"The name {FuzzAssert.Format(name)} is accepted by the setter, not by the parser");
            return;
        }

        FuzzAssert.False(CounterStyle.IsNonOverridableName(name), $"The name {FuzzAssert.Format(name)} cannot be redefined");
        // (a rule keeps the legacy alias it is named as)
        var ruleName = ((CssCounterStyleRule)sheet.CssRules[0]).Name;
        FuzzAssert.Equal(expected, CounterStyle.NormalizeName(ruleName), $"The name of the rule {FuzzAssert.Format(name)} is another name");
        FuzzAssert.True(ruleName == expected || ruleName == name.ToLowerInvariant(), $"The name of the rule {FuzzAssert.Format(name)} is not in lowercase");
        FuzzAssert.Equal(ruleName, other.Name, $"The name {FuzzAssert.Format(name)} set to a rule is not the one of the parsed rule");

        // A name that a rule can define is a valid counter style of the properties
        var canonical = CssSerializer.SerializeIdentifier(expected);
        var style = ((HtmlElement)HtmlDocumentParser.ParseDocument("<p>").QuerySelector("p")!).Style;
        style.SetProperty("list-style-type", identifier);
        FuzzAssert.Equal(canonical, style.GetPropertyValue("list-style-type"), $"The list-style-type {FuzzAssert.Format(name)} is not canonical");
        style.SetProperty("content", "counter(a, " + identifier + ")");
        FuzzAssert.Equal("counter(a, " + canonical + ")", style.GetPropertyValue("content"), $"The counter style {FuzzAssert.Format(name)} of counter() is not canonical");
    }

    private static void CheckRepresentation(CounterStyle style, int value)
    {
        var representation = style.Generate(value, WritingMode.HorizontalTb, Direction.Ltr);
        if (!style.IsInRange(value))
        {
            FuzzAssert.True(representation is null, $"{style} represents {value}, which is out of its range");
            return;
        }

        // The systems that represent all the values of their range
        if (style.System is not (CounterStyleSystem.Fixed or CounterStyleSystem.Symbolic or CounterStyleSystem.Additive))
        {
            FuzzAssert.True(representation is not null, $"{style} does not represent {value}");
        }

        var isPositional = style.System is CounterStyleSystem.Numeric or CounterStyleSystem.NkoOrdinal or CounterStyleSystem.Alphabetic;
        if (!isPositional || representation is null || style.PadLength > 0)
            return;

        if (value < 0)
        {
            FuzzAssert.True(representation.StartsWith(style.NegativePrefix, StringComparison.Ordinal), $"The representation of {value} in {style} has no negative sign");
            representation = representation[style.NegativePrefix.Length..];
        }

        if (style.System == CounterStyleSystem.NkoOrdinal)
        {
            FuzzAssert.Equal(value % 10 is 1 or -1 ? '\u0307' : '\u0323', representation[^1], $"The dot of {value} in {style} is not the one of its final digit");
            representation = representation[..^1];
        }

        // The distinct symbols of the same length are read back without ambiguity (gumuz and other styles have duplicate symbols)
        var length = style.Symbols[0].Length;
        if (!Array.TrueForAll(style.Symbols, symbol => symbol.Length == length) || style.Symbols.Distinct(StringComparer.Ordinal).Count() != style.Symbols.Length)
            return;

        FuzzAssert.Equal(0, representation.Length % length, $"The representation of {value} in {style} is not made of its symbols");
        long result = 0;
        for (var i = 0; i < representation.Length; i += length)
        {
            var digit = Array.IndexOf(style.Symbols, representation.Substring(i, length));
            FuzzAssert.True(digit >= 0, $"The representation of {value} in {style} is not made of its symbols");
            result = (result * style.Symbols.Length) + digit + (style.System == CounterStyleSystem.Alphabetic ? 1 : 0);
        }

        FuzzAssert.Equal(Math.Abs((long)value), result, $"The representation of {value} in {style} is the one of another value");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCounterStylesSeeds()
    {
        // The names and the values of the unit tests (CounterStyleTests)
        string[] values =
        [
            "decimal\n0", "UPPER-ROMAN\n3999", "Japanese-Informal\n-5", "cjk-ideographic\n10000", "nko-ordinal\n-4321", "Foo\n27", "Red\n28", "DISC\n1",
            "none\n4999", "1 a\n2147483647", "Circled-Decimal\n-2147483648", "inherit", "\u212Aannada\n60",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("counter-styles-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
