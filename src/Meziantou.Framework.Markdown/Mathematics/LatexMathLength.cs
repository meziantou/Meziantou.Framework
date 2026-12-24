using System.Globalization;

namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>A length of TeX, in em.</summary>
internal static class LatexMathLength
{
    private const double Maximum = 100;

    /// <summary>Parses a number and a unit, such as <c>1.5em</c>. The length is at most 100 em, as a length can cover the page.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out string length)
    {
        length = "";
        text = text.Trim();
        if (text.Length < 3)
        {
            return false;
        }

        // 1 em is 10 pt
        var factor = text[^2..] switch
        {
            "em" => 1d,
            "ex" => 0.431,
            "mu" => 1d / 18,
            "pt" => 0.1,
            "mm" => 7227d / 25400,
            "cm" => 7227d / 2540,
            "in" => 7.227,
            "bp" => 803d / 8000,
            "pc" => 1.2,
            "dd" => 1238d / 11570,
            "cc" => 14856d / 11570,
            "nd" => 685d / 6420,
            "nc" => 1370d / 1070,
            "sp" => 1d / 655360,
            _ => 0,
        };

        // TryParse reads the names of the values that are not finite, such as NaN, whatever the styles
        var number = text[..^2].TrimEnd();
        if (factor == 0 || number.IsEmpty || !double.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
        {
            return false;
        }

        length = Format(Math.Clamp(value * factor, -Maximum, Maximum));
        return true;
    }

    public static string Format(double value)
    {
        var text = value.ToString("0.####", CultureInfo.InvariantCulture);
        return (text == "-0" ? "0" : text) + "em";
    }
}
