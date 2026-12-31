using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Dom;
using CssApi = Meziantou.Framework.WebPlatform.Css.Om.Css;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the math functions of the media queries, whose relative units refer to the initial values of the
/// properties: a length has the same value as in a property of an element whose properties have their initial values.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    // The functions and the units that depend on the element or on the property, and the units of the line height, whose value in
    // a property is the rounded one of the layout
    private static readonly string[] MediaQueryMathIgnoredTexts = ["%", "\\", "env(", "var(", "attr(", "if(", "inherit(", "random", "sibling-", "anchor", "ident(", "--", "cq", "lh", "url(", "src(", "{"];

    private static readonly string[] MediaQueryMathSteppedFunctions = ["mod(", "rem(", "round(", "sign("];

    [FuzzTarget("webplatform-media-query-math", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetMediaQueryMathSeeds))]
    [FuzzDictionary(nameof(CssTokens))]
    public static void MediaQueryMath(string input)
    {
        if (CssParser.ParseListOfComponentValues(input) is not [CssFunction function] || Array.Exists(MediaQueryMathIgnoredTexts, text => input.Contains(text, StringComparison.OrdinalIgnoreCase)))
            return;

        var length = MediaQueryEvaluator.EvaluateLength(function, MediaEnvironment.Default);
        if (!CssApi.Supports("margin-left", input))
        {
            FuzzAssert.True(length is null, "The length is valid in a media query but not in a property");

            // (as in the browsers, the media queries accept a math function that resolves to the number 0 as a length)
            if (!CssApi.Supports("opacity", input))
            {
                FuzzAssert.False(MediaQueryEvaluator.Matches("(min-width: " + input + ")", MediaEnvironment.Default), "A query with an invalid length matches");
            }

            return;
        }

        FuzzAssert.True(length is not null, "The length is valid in a property but not in a media query");

        // The stepped functions, and the operations on large numbers, turn the rounding errors of the units into other values
        if (Math.Abs(length!.Value) is not (< 1e6 and (0 or > 1e-3)) || Array.Exists(MediaQueryMathSteppedFunctions, text => input.Contains(text, StringComparison.OrdinalIgnoreCase)) || HasLargeNumber(function.Value))
            return;

        // The numbers of a specified value are rounded to 6 decimals, which some calculations turn into another value (a logarithm whose base is almost 1)
        if (!(Math.Abs(MediaQueryEvaluator.EvaluateLength(PerturbNumbers(function), MediaEnvironment.Default).GetValueOrDefault(double.NaN) - length.Value) <= GetMediaQueryMathTolerance(length.Value)))
            return;

        var document = CreateDocument();
        var element = document.CreateElement<HtmlElement>("p");
        document.Body!.AppendChild(element);
        element.Style.SetProperty("margin-left", input);
        var computed = document.GetStyleEngine().GetStyle(element).GetComputedValue("margin-left");
        FuzzAssert.True(computed.EndsWith("px", StringComparison.Ordinal), "The computed value is not a length");

        // The computed value is serialized with 6 significant digits
        var expected = double.Parse(computed.AsSpan(0, computed.Length - 2), CultureInfo.InvariantCulture);
        FuzzAssert.True(Math.Abs(expected - length.Value) <= GetMediaQueryMathTolerance(expected), $"{input} is {length.Value.ToString(CultureInfo.InvariantCulture)}px in a media query and {computed} in a property");
        if (Math.Abs(length.Value - MediaEnvironment.Default.Width) > 0.01)
        {
            FuzzAssert.Equal(MediaEnvironment.Default.Width >= length.Value, MediaQueryEvaluator.Matches("(min-width: " + input + ")", MediaEnvironment.Default), "The result of the media query");
        }
    }

    private static double GetMediaQueryMathTolerance(double value) => 1e-3 + (1e-5 * Math.Abs(value));

    /// <summary>Changes the numbers of a calculation by about the rounding error of a specified value, each by another amount so that the changes do not cancel each other.</summary>
    private static CssFunction PerturbNumbers(CssFunction function)
    {
        var index = 0;
        return PerturbFunction(function);

        CssFunction PerturbFunction(CssFunction value)
        {
            var result = new CssFunction(value.Name);
            result.Value.AddRange(value.Value.Select(Perturb));
            return result;
        }

        CssComponentValue Perturb(CssComponentValue value)
        {
            switch (value)
            {
                case CssPreservedToken { Type: CssTokenType.Number or CssTokenType.Dimension, NumericValue: not 0 } token:
                    return new CssPreservedToken(token.Token with { NumericValue = token.NumericValue * (1 + (5e-7 * (1 << (index++ % 3)))) });

                case CssFunction nested:
                    return PerturbFunction(nested);

                case CssSimpleBlock block:
                    var result = new CssSimpleBlock(block.AssociatedToken);
                    result.Value.AddRange(block.Value.Select(Perturb));
                    return result;

                default:
                    return value;
            }
        }
    }

    private static bool HasLargeNumber(IEnumerable<CssComponentValue> values) => values.Any(static value => value switch
    {
        CssPreservedToken token => Math.Abs(token.NumericValue) is > 1e4 or (> 0 and < 1e-4),
        CssFunction function => HasLargeNumber(function.Value),
        CssSimpleBlock block => HasLargeNumber(block.Value),
        _ => false,
    });

    private static IEnumerable<(string Name, byte[] Data)> GetMediaQueryMathSeeds()
    {
        string[] values =
        [
            "calc(2em + 1px)", "min(2em, 100px)", "clamp(1px, 2em, 20px)", "clamp(none, 2em, 20px)", "round(2em, 3px)", "round(up, 2em, 5px)", "round(down, 50vw, 7px)",
            "round(to-zero, -2em, 5px)", "mod(50vw, 60px)", "rem(-50vw, 60px)", "hypot(3em, 64px)", "abs(-2em)", "calc(1px * sign(2em - 1px))", "calc(1px * sqrt(4em / 1px))",
            "calc(1px * pow(1em / 1px, 2))", "calc(1px * log(1em / 1px, 2))", "calc(1px * exp(1em / 1px - 16))", "calc(1px * sin(1deg * (1em / 1px + 74)))",
            "calc(1px * (atan2(1em, 16px) / 1deg))", "calc(100px * progress(2em, 0px, 40px))", "calc-mix(0px 75%, 4em 25%)", "calc(1em * (1em - 6px) / 1px)",
            "calc(1px * pi + 1rem * e)", "calc(1ch + 1ex + 1cap + 1ic)", "calc(1svw + 1lvh + 1dvmin + 1vmax + 1vi + 1vb)", "calc(1in + 1cm - 1mm * 2 + 1q + 1pt + 1pc)",
            "calc(1px / 0)", "calc(1px * NaN)", "round(2em)", "round(2em, 3)", "hypot(2em, 1deg)", "calc(2em * 1em)", "calc-size(auto, size)", "foo(2em)", "calc(1px * (1 + (2 - (3 * (4 / 5)))))",
        ];
        foreach (var value in values)
        {
            yield return (value, Encoding.UTF8.GetBytes(value));
        }
    }
}
