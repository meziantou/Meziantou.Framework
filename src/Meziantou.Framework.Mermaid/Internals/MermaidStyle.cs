using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Mermaid.Internals;

/// <summary>Reads and writes the CSS declarations of the <c>style</c>, <c>classDef</c> and <c>linkStyle</c> statements.</summary>
internal static class MermaidStyle
{
    private const int MaxDashes = 16;

    /// <summary>Parses <c>fill:#f9f,stroke:#333,stroke-width:4px</c>.</summary>
    public static DiagramStyle Parse(string text, ParseContext context, int offset)
    {
        var style = new DiagramStyle();
        double? fillOpacity = null;
        foreach (var declaration in SplitDeclarations(text))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                if (!string.IsNullOrWhiteSpace(declaration))
                {
                    context.Warn(offset, $"The style '{declaration.Trim()}' has no value and is ignored.");
                }

                continue;
            }

            var name = declaration[..colon].Trim().ToLowerInvariant();
            var value = declaration[(colon + 1)..].Trim();
            if (value.EndsWith("!important", StringComparison.OrdinalIgnoreCase))
            {
                value = value[..^"!important".Length].Trim();
            }

            var isValid = true;
            switch (name)
            {
                case "fill" or "background" or "background-color":
                    isValid = TryParsePaint(value, out var fill);
                    if (isValid)
                    {
                        style = style with { Fill = fill };
                    }

                    break;
                case "stroke":
                    isValid = TryParsePaint(value, out var stroke);
                    if (isValid)
                    {
                        style = style with { Stroke = stroke };
                    }

                    break;
                case "color":
                    isValid = SceneColor.TryParse(value, out var color);
                    if (isValid)
                    {
                        style = style with { TextColor = color };
                    }

                    break;
                case "stroke-width":
                    isValid = TryParseLength(value, IsValidStrokeWidth, out var width);
                    if (isValid)
                    {
                        style = style with { StrokeWidth = width };
                    }

                    break;
                case "stroke-dasharray":
                    var dashes = ParseDashes(value);
                    isValid = dashes is not null;
                    if (isValid)
                    {
                        style = style with { StrokeDashArray = dashes };
                    }

                    break;
                case "font-weight":
                    bool? isBold = value.ToLowerInvariant() switch
                    {
                        "bold" or "bolder" => true,
                        "normal" or "lighter" => false,
                        _ => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var weight) ? weight >= 600 : null,
                    };
                    isValid = isBold is not null;
                    if (isValid)
                    {
                        style = style with { Bold = isBold };
                    }

                    break;
                case "font-style":
                    bool? isItalic = value.ToLowerInvariant() switch
                    {
                        "italic" or "oblique" => true,
                        "normal" => false,
                        _ => null,
                    };
                    isValid = isItalic is not null;
                    if (isValid)
                    {
                        style = style with { Italic = isItalic };
                    }

                    break;
                case "font-size":
                    isValid = TryParseLength(value, IsValidFontSize, out var size);
                    if (isValid)
                    {
                        style = style with { FontSize = size };
                    }

                    break;
                case "opacity":
                    isValid = TryParseLength(value, IsValidOpacity, out var opacity);
                    if (isValid)
                    {
                        style = style with { Opacity = opacity };
                    }

                    break;
                case "fill-opacity":
                    isValid = TryParseLength(value, IsValidOpacity, out var parsedFillOpacity);
                    if (isValid)
                    {
                        fillOpacity = parsedFillOpacity;
                    }

                    break;
                default:
                    context.Warn(offset, $"The style property '{name}' is not supported.");
                    break;
            }

            if (!isValid)
            {
                context.Warn(offset, $"The value '{value}' of the style property '{name}' is not supported and is ignored.");
            }
        }

        // The order of the declarations does not matter, and an opacity does not draw a fill that is not drawn
        if (fillOpacity is { } alpha && style.Fill is not { A: 0 })
        {
            style = style with { Fill = (style.Fill ?? SceneColor.White).WithOpacity(alpha) };
        }

        return style;
    }

    /// <summary>Parses the color of a fill or of a stroke, where <c>none</c> draws nothing.</summary>
    private static bool TryParsePaint(string value, out SceneColor color)
    {
        if (string.Equals(value, "none", StringComparison.OrdinalIgnoreCase))
        {
            color = SceneColor.Transparent;
            return true;
        }

        return SceneColor.TryParse(value, out color);
    }

    // The same limits apply to the values that are read and to the values that are written
    private static bool IsValidStrokeWidth(double value) => value is >= 0 and <= 1000;

    private static bool IsValidFontSize(double value) => value is > 0 and <= 200;

    private static bool IsValidOpacity(double value) => value is >= 0 and <= 1;

    private static bool TryParseLength(string value, Func<double, bool> isValid, out double result)
    {
        result = ParseLength(value) ?? double.NaN;
        return isValid(result);
    }

    private static double? ParseLength(string value)
    {
        var text = value.Trim();
        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^2];
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result) ? result : null;
    }

    private static double[]? ParseDashes(string value)
    {
        if (value is "none")
            return [];

        var parts = value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > MaxDashes)
            return null;

        var result = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (ParseLength(parts[i]) is not (>= 0 and <= 1000 and var length))
                return null;

            result[i] = length;
        }

        // https://svgwg.org/svg2-draft/painting.html#StrokeDashing: dashes that sum to zero draw a solid outline, like none
        if (result.All(length => length is 0))
            return [];

        return result;
    }

    /// <summary>
    /// Splits on the commas that are not between parentheses; a part without a colon belongs to the previous declaration, as
    /// <c>5,5</c> in <c>stroke-dasharray: 5,5</c>. As in Mermaid, <c>\,</c> is a comma of a value: <c>stroke-dasharray: 5\,5</c>.
    /// </summary>
    private static List<string> SplitDeclarations(string text)
    {
        var declarations = new List<string>();
        var depth = 0;
        var declarationStart = 0;
        var declarationEnd = -1;
        var partStart = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length)
            {
                var c = text[i];
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth = Math.Max(0, depth - 1);
                }

                if (c != ',' || depth > 0 || (i > 0 && text[i - 1] == '\\'))
                    continue;
            }

            var part = text.AsSpan(partStart, i - partStart);
            if (declarationEnd >= 0 && (part.Contains(':') || part.IsWhiteSpace()))
            {
                declarations.Add(Unescape(text[declarationStart..declarationEnd]));
                declarationStart = partStart;
            }

            declarationEnd = i;
            partStart = i + 1;
        }

        declarations.Add(Unescape(text[declarationStart..declarationEnd]));
        return declarations;

        static string Unescape(string declaration) => declaration.Replace("\\,", ",", StringComparison.Ordinal);
    }

    /// <summary>Writes a style as CSS declarations, or returns an empty text when it has none.</summary>
    /// <exception cref="ArgumentException">The style has a number that <see cref="Parse"/> does not read.</exception>
    public static string Format(DiagramStyle style)
    {
        var parts = new List<string>();
        if (style.Fill is { } fill)
        {
            parts.Add("fill:" + fill);
        }

        if (style.Stroke is { } stroke)
        {
            parts.Add("stroke:" + stroke);
        }

        if (style.StrokeWidth is { } width)
        {
            parts.Add("stroke-width:" + Number(width, IsValidStrokeWidth, nameof(style.StrokeWidth)) + "px");
        }

        if (style.StrokeDashArray is { } dashes)
        {
            parts.Add("stroke-dasharray:" + FormatDashes(dashes));
        }

        if (style.TextColor is { } color)
        {
            parts.Add("color:" + color);
        }

        if (style.Bold is { } bold)
        {
            parts.Add("font-weight:" + (bold ? "bold" : "normal"));
        }

        if (style.Italic is { } italic)
        {
            parts.Add("font-style:" + (italic ? "italic" : "normal"));
        }

        if (style.FontSize is { } size)
        {
            parts.Add("font-size:" + Number(size, IsValidFontSize, nameof(style.FontSize)) + "px");
        }

        if (style.Opacity is { } opacity)
        {
            parts.Add("opacity:" + Number(opacity, IsValidOpacity, nameof(style.Opacity)));
        }

        return string.Join(',', parts);
    }

    private static string FormatDashes(IReadOnlyList<double> dashes)
    {
        if (dashes.All(length => length is 0))
            return "none";

        if (dashes.Count > MaxDashes)
            throw new ArgumentException($"A dash array has more than {MaxDashes} lengths: it cannot be written as Mermaid.", nameof(dashes));

        return string.Join(' ', dashes.Select(length => Number(length, IsValidStrokeWidth, nameof(DiagramStyle.StrokeDashArray))));
    }

    private static string Number(double value, Func<double, bool> isValid, string name)
    {
        if (!isValid(value))
            throw new ArgumentException($"The {name} {Number(value)} of a style cannot be written as Mermaid: it is out of range.", name);

        return Number(value);
    }

    /// <summary>Writes the shortest text that reads back as the same number.</summary>
    public static string Number(double value)
    {
        // .NET 10 writes two powers of two (2^-25 and 2^-958) with one digit too few
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture).Equals(value) ? text : value.ToString("G17", CultureInfo.InvariantCulture);
    }

    public static bool IsEmpty(DiagramStyle? style) => style is null || Format(style).Length is 0;

    public static StringBuilder AppendIndent(this StringBuilder builder, int depth) => builder.Append(' ', 4 * depth);
}
