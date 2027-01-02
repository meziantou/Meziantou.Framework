using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>Parses the values of the attributes of the XPS markup. A value that is not valid is null, as a value that is missing.</summary>
internal static class XpsValues
{
    // Far more than a page: the products of the numbers stay finite
    private const double MaxNumber = 1e9;

    public static double? ParseNumber(ReadOnlySpan<char> value)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && Math.Abs(result) <= MaxNumber ? result : null;

    /// <summary>Parses numbers separated by spaces or by commas, or returns null when one of them is not valid.</summary>
    public static double[]? ParseNumbers(ReadOnlySpan<char> value)
    {
        var result = new List<double>();
        foreach (var range in value.SplitAny(" \t\r\n,"))
        {
            if (value[range].IsEmpty)
                continue;

            if (ParseNumber(value[range]) is not { } number)
                return null;

            result.Add(number);
        }

        return [.. result];
    }

    public static (double X, double Y)? ParsePoint(ReadOnlySpan<char> value) => ParseNumbers(value) is [var x, var y] ? (x, y) : null;

    public static PdfMatrix? ParseMatrix(ReadOnlySpan<char> value) => ParseNumbers(value) is [var a, var b, var c, var d, var e, var f] ? new PdfMatrix(a, b, c, d, e, f) : null;

    public static XpsRect? ParseRect(ReadOnlySpan<char> value) => ParseNumbers(value) is [var x, var y, var width and >= 0, var height and >= 0] ? XpsRect.FromSize(x, y, width, height) : null;

    /// <summary>
    /// Parses a color: sRGB (<c>#RRGGBB</c>, <c>#AARRGGBB</c>), scRGB (<c>sc#R,G,B</c>, <c>sc#A,R,G,B</c>), or the channels of an ICC
    /// profile (<c>ContextColor profile.icc A,C1,C2...</c>), converted to sRGB without their profile.
    /// </summary>
    public static XpsColor? ParseColor(string value)
    {
        value = value.Trim();
        if (value.StartsWith("sc#", StringComparison.Ordinal))
        {
            return ParseNumbers(value.AsSpan(3)) switch
            {
                [var r, var g, var b] => XpsColor.FromLinear(1, r, g, b),
                [var a, var r, var g, var b] => XpsColor.FromLinear(a, r, g, b),
                _ => null,
            };
        }

        if (value.StartsWith("ContextColor", StringComparison.Ordinal))
        {
            // The URI of the profile, then the channels
            var parts = value["ContextColor".Length..].Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            return parts is [_, var channels] ? ParseNumbers(channels) switch
            {
                [var a, var gray] => new XpsColor(a, gray, gray, gray).Clamp(),
                [var a, var r, var g, var b] => new XpsColor(a, r, g, b).Clamp(),
                [var a, var c, var m, var y, var k] => new XpsColor(a, (1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k)).Clamp(),
                _ => null,
            }
            : null;
        }

        if (value is not ['#', ..] || value.Length is not (7 or 9) || !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var argb))
            return null;

        if (value.Length is 7)
        {
            argb |= 0xFF000000;
        }

        return new XpsColor((argb >> 24) / 255d, ((argb >> 16) & 0xFF) / 255d, ((argb >> 8) & 0xFF) / 255d, (argb & 0xFF) / 255d);
    }
}
