using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using CssApi = Meziantou.Framework.WebPlatform.Css.Om.Css;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the easing functions of the Web Animations API (https://drafts.csswg.org/css-easing-2/): an easing function is
/// valid when <c>animation-timing-function</c> accepts it, its serialization is the same function, and the outputs of
/// <c>steps()</c> and <c>linear()</c> are in the range of their steps and of their stops.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    // The values that depend on the element, which only a property accepts
    private static readonly string[] EasingIgnoredTexts = ["\\", "env(", "var(", "attr(", "if(", "inherit(", "random", "sibling-", "ident(", "progress(", "--", "{"];

    private static readonly string[] EasingWideKeywords = ["initial", "inherit", "unset", "revert", "revert-layer", "revert-rule"];

    private static readonly double[] EasingInputs = [0, 0.1, 0.25, 1d / 3, 0.5, 0.6, 0.75, 0.999, 1];

    private static string[] EasingTokens =>
    [
        "linear", "ease", "ease-in", "ease-out", "ease-in-out", "step-start", "step-end", "linear(", "cubic-bezier(", "steps(", "calc(", "min(", ")", ",", " ",
        "jump-start", "jump-end", "jump-none", "jump-both", "start", "end", "0%", "50%", "100%", "0", "1", "2", "+2", "-1", "0.5", "2.0", "2e0", "2147483647", "4294967296", "1e300", "infinity", "NaN", "/**/",
    ];

    [FuzzTarget("webplatform-easing", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetEasingSeeds))]
    [FuzzDictionary(nameof(EasingTokens))]
    internal static void Easing(string input)
    {
        if (Array.Exists(EasingIgnoredTexts, text => input.Contains(text, StringComparison.OrdinalIgnoreCase)))
            return;

        var components = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(input));

        // The grammar of a property does not accept the numbers computed from percentages (calc(10% / 5%))
        if (components is [CssFunction { Value: var arguments }] && arguments.Exists(argument => argument is CssFunction math && ValueMatcher.ContainsPercentage(math.Value)))
            return;

        // The property also accepts a list of functions and the CSS-wide keywords
        var isValid = components is [var component]
            && !(component is CssPreservedToken { Type: CssTokenType.Ident } ident && EasingWideKeywords.Contains(ident.Value, StringComparer.OrdinalIgnoreCase))
            && CssApi.Supports("animation-timing-function", input);

        var easing = CssEasing.Parse(input);
        FuzzAssert.True(isValid == easing is not null, $"{FuzzAssert.Format(input)} is {(isValid ? "valid" : "invalid")} in animation-timing-function only");
        if (easing is null)
            return;

        var serialization = CssPropertyRules.SerializeEasingFunction(input)!;
        var outputs = Array.ConvertAll(EasingInputs, value => easing.Evaluate(value));
        if (components[0] is not CssFunction function || !HasRoundedNumber(function.Value))
        {
            var parsed = CssEasing.Parse(serialization);
            FuzzAssert.True(parsed is not null, $"The serialization of {FuzzAssert.Format(input)} is not valid: {FuzzAssert.Format(serialization)}");
            for (var i = 0; i < outputs.Length; i++)
            {
                FuzzAssert.True(outputs[i].Equals(parsed.Evaluate(EasingInputs[i])), $"The output of {FuzzAssert.Format(input)} and of its serialization {FuzzAssert.Format(serialization)} are different");
            }
        }

        if (components[0] is not CssFunction { Name: var name } easingFunction)
            return;

        if (name.Equals("steps", StringComparison.OrdinalIgnoreCase))
        {
            var previous = 0d;
            foreach (var output in outputs)
            {
                FuzzAssert.True(output >= previous && output <= 1, $"The outputs of {FuzzAssert.Format(input)} are not increasing in [0, 1]");
                previous = output;
            }

            if (easingFunction.Value.OfType<CssPreservedToken>().FirstOrDefault(token => token.Type is CssTokenType.Number) is not { NumericValue: var count })
                return;

            // The CSS animations parse the computed value, whose math functions are resolved
            var computed = CssPropertyRules.ComputeEasing(input);
            FuzzAssert.True(CssEasing.Parse(computed) is not null, $"The computed value of {FuzzAssert.Format(input)} is not valid: {FuzzAssert.Format(computed)}");

            // The first step takes one interval at most, so the output is close to the input when there are many steps
            if (count > 1000)
            {
                for (var i = 0; i < outputs.Length; i++)
                {
                    FuzzAssert.True(Math.Abs(outputs[i] - EasingInputs[i]) < 0.01, $"The output of {FuzzAssert.Format(input)} is far from its input");
                }
            }
        }
        else if (name.Equals("linear", StringComparison.OrdinalIgnoreCase) && easingFunction.Value.TrueForAll(value => value is CssPreservedToken { Type: not CssTokenType.Percentage }))
        {
            // Without percentages, the stops are spread from 0 to 1. The differences of the largest numbers overflow
            var stops = easingFunction.Value.OfType<CssPreservedToken>().Where(token => token.Type is CssTokenType.Number).Select(token => token.NumericValue).ToArray();
            var (minimum, maximum) = (stops.Min(), stops.Max());
            var largest = Math.Max(Math.Abs(minimum), Math.Abs(maximum));
            if (largest > 1e300)
                return;

            foreach (var output in outputs)
            {
                FuzzAssert.True(output >= minimum - (largest * 1e-12) && output <= maximum + (largest * 1e-12), $"An output of {FuzzAssert.Format(input)} is out of the range of its stops");
            }
        }
    }

    /// <summary>Returns whether the serialization rounds a number, or may simplify a math function.</summary>
    private static bool HasRoundedNumber(List<CssComponentValue> values) => values.Exists(value => value switch
    {
        CssPreservedToken { Type: CssTokenType.Number or CssTokenType.Percentage } number => CssParser.ParseListOfComponentValues(CssSerializer.SerializeNumber(number.NumericValue)) is not [CssPreservedToken { Type: CssTokenType.Number } serialized] || serialized.NumericValue != number.NumericValue || serialized.IsInteger != number.IsInteger,
        CssPreservedToken => false,
        _ => true,
    });

    private static IEnumerable<(string Name, byte[] Data)> GetEasingSeeds()
    {
        string[] values =
        [
            "linear", "ease", "EASE-in-out", "step-start", "step-end", "initial", "foo", "ease, linear", "ease /**/", "",
            "cubic-bezier(0, 1.5, 1, 1.5)", "cubic-bezier(calc(0.5 * 0.5), 0.1, 0.25, 1)", "cubic-bezier(2, 0, 1, 1)", "cubic-bezier(0, 0, 1)",
            "steps(4)", "steps(4, end)", "steps(4, jump-start)", "steps(4, jump-none)", "steps(1, jump-none)", "steps(+2)", "steps(2.0)", "steps(2e0)", "steps(1.5)", "steps(0)", "steps(2, middle)",
            "steps(calc(2.4))", "steps(calc(NaN))", "steps(calc(infinity))", "steps(1000000000000000000000)", "steps(2214798364847483)", "steps(2147483647, jump-both)", "steps(4294967296, jump-both)",
            "linear(0, 0.25, 1)", "linear(0 0%, 0.5 50% 70%, 1 100%)", "linear(0, 1 50%, 0 50%, 1)", "linear(0% 0, 1)", "linear(0% 0 50%, 1)", "linear(0% 50% 0, 1)", "linear(0)", "linear(1 0% 100%)", "linear(0 10px, 1)", "linear(0, calc(1 / 2) calc(50%), 1)",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText("easing-" + i.ToString(CultureInfo.InvariantCulture), values[i]);
        }
    }
}
