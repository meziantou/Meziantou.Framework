using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the comma-separated lists that are too long for the matcher that tries every repetition (e.g. the vertices of a
/// polygon(), see <c>ValueMatcher.MaxRepetitions</c>): a list of components is as valid when it is repeated more times than this limit
/// as when it is repeated twice.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int LongListsMaxComponents = 6;

    /// <summary>The properties, the text around their list and the components of the list.</summary>
    private static readonly (string Property, string Start, string End, string[] Components)[] LongListsProperties =
    [
        ("shape-outside", "polygon(", ")", ["1px 2px", "0 0", "50% calc(1px + 2%)", "1px", "1px 2px 3px", "red", "", "evenodd", "calc(1px, 2px) 3px"]),
        ("clip-path", "polygon(evenodd, ", ") border-box", ["1px 2px", "0 0", "50% calc(1px + 2%)", "round 2px", "nonzero", "1px", ""]),
        ("clip-path", "shape(from 0 0, ", ")", ["line to 1px 2px", "hline by 3px", "curve to 1px 2px with 3px 4px", "arc to 1px 2px of 5px small cw", "close", "line 1px", "line to 1px", ""]),
        ("box-shadow", "", "", ["1px 2px", "red 1px 2px", "inset 1px 2px 3px 4px blue", "1px 2px inset", "none", "1px", "red", ""]),
        ("background-size", "", "", ["1px", "1px auto", "cover", "contain", "50% 2px", "1px 2px 3px", "red", ""]),
        ("background-image", "", "", ["none", "url(a.png)", "linear-gradient(red, blue)", "radial-gradient(circle, red, blue 50%)", "red", ""]),
        ("transition", "", "", ["color 1s", "all 1s ease 2s", "1s", "none", "color 1s 2s 3s", "cubic-bezier(0, 0, 1, 1) 1s", ""]),
        ("font-family", "", "", ["a", "a b", "\"c\"", "serif", "1", ""]),
        ("will-change", "", "", ["auto", "color", "scroll-position", "1px", ""]),
    ];

    [FuzzTarget("webplatform-long-lists", MaxLength = 2 + LongListsMaxComponents)]
    [FuzzSeedSource(nameof(GetLongListsSeeds))]
    internal static void LongLists(ReadOnlySpan<byte> data)
    {
        // The property, whether something follows the list, then its components
        if (data.Length < 3)
            return;

        var (property, start, end, choices) = LongListsProperties[data[0] % LongListsProperties.Length];
        var suffix = (data[1] % 4) switch
        {
            1 => ",",
            2 => ", " + choices[(data[1] >> 2) % choices.Length],
            3 => " " + choices[(data[1] >> 2) % choices.Length],
            _ => "",
        };
        var components = new string[Math.Min(LongListsMaxComponents, data.Length - 2)];
        for (var i = 0; i < components.Length; i++)
        {
            components[i] = choices[data[i + 2] % choices.Length];
        }

        var list = string.Join(", ", components);
        var isValid = Matches(2);
        var count = (ValueMatcher.MaxRepetitions / components.Length) + 2;
        FuzzAssert.Equal(isValid, Matches(count), string.Create(CultureInfo.InvariantCulture, $"the validity of '{property}: {start}{list}{suffix}{end}' when the list is repeated {count} times"));

        bool Matches(int repetitions)
        {
            var value = start + string.Join(", ", Enumerable.Repeat(list, repetitions)) + suffix + end;
            var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
            return ValueMatcher.Matches(CssPropertyRegistry.GetGrammar(CssPropertyRegistry.Get(property)!)!, values);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLongListsSeeds()
    {
        for (var i = 0; i < LongListsProperties.Length; i++)
        {
            var name = "long-lists-" + i.ToString(CultureInfo.InvariantCulture);
            yield return (name, [(byte)i, 0, 0, 1, 2]);
            yield return (name + "-comma", [(byte)i, 1, 0, 1]);
            yield return (name + "-last", [(byte)i, 2 + (2 << 2), 1]);
            yield return (name + "-invalid", [(byte)i, 3 + (3 << 2), 0, 3]);
        }
    }
}
