using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Svg;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <summary>
/// Rewrites the values of the SVG attributes with fewer characters: the numbers are written in their shortest form, the
/// path data and the transforms with the shortest commands and separators, and the colors with their shortest notation.
/// The values are exact: no number is rounded, unless a precision is given.
/// </summary>
/// <remarks>Each method returns the new value, or null when it is not shorter or when the value is not read to the end by the renderers.</remarks>
internal static partial class SvgValueMinifier
{
    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789ABCDEFabcdef");

    /// <summary>The shortest name of each named color, by its sRGB value (the first one in alphabetical order when two names have the same length).</summary>
    private static readonly FrozenDictionary<uint, string> ShortestColorNames = CssColor.NamedColorValues
        .OrderBy(entry => entry.Key.Length)
        .ThenBy(entry => entry.Key, StringComparer.Ordinal)
        .DistinctBy(entry => entry.Value)
        .ToFrozenDictionary(entry => entry.Value, entry => entry.Key);

    /// <summary>
    /// Rewrites path data (https://svgwg.org/svg2-draft/paths.html#PathDataBNF): each segment is written with the absolute or
    /// relative command that is the shortest, a lineto that is horizontal or vertical as <c>H</c> or <c>V</c>, a curve whose
    /// first control point is the reflection of the previous one as <c>S</c> or <c>T</c>, the repeated command letters are
    /// omitted and the separators are only written when needed. The path data that contains an error is not rewritten.
    /// </summary>
    /// <param name="value">The path data.</param>
    /// <param name="simplification">
    /// The segments that can be replaced or removed when the path has the same geometry without them (see
    /// <see cref="PathSimplification"/>). The simplified path data is only written when it is shorter.
    /// </param>
    /// <param name="precision">
    /// The number of digits after the decimal point that the coordinates are rounded to (see <see cref="TryRoundPathData"/>),
    /// or null to keep them exact. The rounded path data is only written when it is shorter.
    /// </param>
    public static string? MinifyPathData(string value, PathSimplification simplification = PathSimplification.None, int? precision = null)
    {
        // A number with more digits is not rounded (see SvgDecimal.IsArithmeticSafe)
        precision = precision > MaxPrecision ? MaxPrecision : precision;
        var result = MinifyPathDataOnce(value, simplification, precision);
        if (precision is null)
            return result;

        // The rounded path data is minified again until it does not change, so minifying the output gives the same output: the
        // simplification of the rounded segments may give a path that can be rounded or simplified again, and an end point that
        // has more digits because of an arc may be rounded to less digits
        while (result is not null && MinifyPathDataOnce(result, simplification, precision) is { } next)
        {
            result = next;
        }

        return result;
    }

    private static string? MinifyPathDataOnce(string value, PathSimplification simplification, int? precision)
    {
        // The renderers render the path data up to the first error: it is written as is
        if (SvgPathData.Parse(value, out var complete).Count == 0 || !complete)
            return null;

        if (!TryParsePathData(value, out var segments))
            return null;

        var result = EncodeSimplifiedPathData(segments, simplification);
        if (precision is { } digits && TryRoundPathData(segments, digits, out var rounded))
        {
            var roundedResult = EncodeSimplifiedPathData(rounded, simplification);
            if (roundedResult.Length < result.Length)
            {
                result = roundedResult;
            }
        }

        return result.Length < value.Length ? result : null;
    }

    /// <summary>Writes the segments, or the simplified ones when their text is shorter.</summary>
    private static string EncodeSimplifiedPathData(List<PathSegment> segments, PathSimplification simplification)
    {
        var result = EncodePathData(segments);
        if (simplification != PathSimplification.None && TrySimplifyPathData(segments, simplification, out var simplified))
        {
            var simplifiedResult = EncodePathData(simplified);
            if (simplifiedResult.Length < result.Length)
                return simplifiedResult;
        }

        return result;
    }

    /// <summary>
    /// Rewrites a transform list (https://svgwg.org/svg2-draft/coords.html#TransformProperty): the shortest separators, the
    /// <c>matrix()</c> that is a translation or a scale as <c>translate()</c> or <c>scale()</c>, and without the arguments that
    /// have their default value (<c>translate(10 0)</c> is written <c>translate(10)</c>).
    /// </summary>
    /// <param name="value">The transform list.</param>
    /// <param name="precision">
    /// The number of digits after the decimal point that the arguments are rounded to, or null to keep them exact. A
    /// <c>matrix()</c> or a <c>scale()</c> that would flatten the content is not rounded.
    /// </param>
    public static string? MinifyTransform(string value, int? precision = null)
    {
        if (!SvgTransform.TryParseList(value, out _) || !TryParseTransforms(value, out var transforms))
            return null;

        var builder = new StringBuilder(value.Length);
        foreach (var (name, arguments) in transforms)
        {
            var (simplifiedName, simplifiedArguments) = SimplifyTransform(name, precision is { } digits ? RoundTransform(name, arguments, digits) : arguments);
            builder.Append(simplifiedName).Append('(');
            AppendNumbers(builder, simplifiedArguments);
            builder.Append(')');
        }

        return builder.Length < value.Length ? builder.ToString() : null;
    }

    /// <summary>Rewrites a list of numbers separated by whitespace or commas (e.g. <c>viewBox</c> or <c>points</c>): the numbers are separated by a space.</summary>
    /// <param name="value">The list of numbers.</param>
    /// <param name="precision">The number of digits after the decimal point that the numbers are rounded to, or null to keep them exact.</param>
    public static string? MinifyNumberList(string value, int? precision = null)
    {
        if (!TryParseNumberList(value, out var numbers))
            return null;

        var result = string.Join(' ', numbers.Select(number => (precision is { } digits ? number.Round(digits) : number).ToString()));
        return result.Length < value.Length ? result : null;
    }

    /// <summary>Parses a list of numbers separated by whitespace or commas. Returns false when the list is not valid, or when a number has too many digits.</summary>
    private static bool TryParseNumberList(string value, out List<SvgDecimal> numbers)
    {
        numbers = [];
        var span = value.AsSpan();
        var position = 0;
        SvgParsing.SkipWhitespace(span, ref position);
        while (position < span.Length)
        {
            // A number that is not a finite single-precision float makes the list invalid: the value is written as is
            if (!SvgDecimal.TryRead(span, ref position, out var number) || !number.FitsInFloat)
                return false;

            numbers.Add(number);

            // The grammar requires a separator between two numbers (a renderer may split the list on the separators)
            var separatorStart = position;
            var comma = SvgParsing.SkipCommaWhitespace(span, ref position);
            if (position < span.Length ? position == separatorStart : comma)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Rewrites a number or a length (a number followed by a unit or a percent sign), or a list of them separated by whitespace
    /// or commas: the numbers are written in their shortest form and the units as is. A list separated by commas is separated
    /// by commas, otherwise by spaces. A value with leading or trailing whitespace, or with a number that is not a finite
    /// single-precision float, is not rewritten.
    /// </summary>
    /// <param name="value">The number, the length or the list.</param>
    /// <param name="precision">
    /// The number of digits after the decimal point that the numbers of user units (without unit, or in pixels) are rounded to,
    /// or null to keep them exact. The other units are not rounded: they can be much larger than a user unit.
    /// </param>
    /// <param name="keepNonZero">Whether a number that is not zero is kept exact when it would be rounded to zero (e.g. the size of a shape, which would not be rendered).</param>
    public static string? MinifyLengths(string value, int? precision = null, bool keepNonZero = false)
    {
        var span = value.AsSpan();
        if (span.IsEmpty || InfraAscii.IsAsciiWhitespace(span[0]) || InfraAscii.IsAsciiWhitespace(span[^1]))
            return null;

        var builder = new StringBuilder(value.Length);
        var position = 0;
        while (true)
        {
            if (!SvgDecimal.TryRead(span, ref position, out var number) || !number.FitsInFloat)
                return null;

            var unitStart = position;
            if (position < span.Length && span[position] == '%')
            {
                position++;
            }
            else
            {
                while (position < span.Length && char.IsAsciiLetter(span[position]))
                {
                    position++;
                }
            }

            var unit = span[unitStart..position];
            if (precision is { } digits && (unit.IsEmpty || unit.Equals("px", StringComparison.OrdinalIgnoreCase)) && number.Round(digits) is var rounded && !(keepNonZero && rounded.IsZero))
            {
                number = rounded;
            }

            builder.Append(number.ToString()).Append(unit);
            if (position >= span.Length)
                break;

            var separatorStart = position;
            var comma = SvgParsing.SkipCommaWhitespace(span, ref position);
            if (position == separatorStart || position >= span.Length)
                return null;

            builder.Append(comma ? ',' : ' ');
        }

        return builder.Length < value.Length ? builder.ToString() : null;
    }

    /// <summary>
    /// Rewrites a color in its shortest notation: <c>#rgb</c>, <c>#rrggbb</c> or a named color (<c>#ff0000</c> is written
    /// <c>red</c>, <c>white</c> is written <c>#fff</c>). Only the hexadecimal colors, the named colors and the <c>rgb()</c>
    /// colors whose components are integers are rewritten.
    /// </summary>
    public static string? MinifyColor(string value)
    {
        var text = InfraAscii.StripLeadingAndTrailingAsciiWhitespace(value);
        if (!TryParseColor(text, out var rgb))
            return null;

        var hex = rgb.ToString("x6", CultureInfo.InvariantCulture);
        var result = hex[0] == hex[1] && hex[2] == hex[3] && hex[4] == hex[5] ? "#" + hex[0] + hex[2] + hex[4] : "#" + hex;
        if (ShortestColorNames.TryGetValue(rgb, out var name) && name.Length < result.Length)
        {
            result = name;
        }

        return result.Length < value.Length ? result : null;
    }

    private static bool TryParseColor(ReadOnlySpan<char> text, out uint rgb)
    {
        rgb = 0;
        if (text.Length is 4 or 7 && text[0] == '#')
        {
            // (uint.TryParse ignores trailing NUL characters)
            if (text[1..].ContainsAnyExcept(HexDigits) || !uint.TryParse(text[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                return false;

            rgb = text.Length == 7 ? value : ((value & 0xF00) * 0x1100) | ((value & 0xF0) * 0x110) | ((value & 0xF) * 0x11);
            return true;
        }

        if (text.Length > 4 && text[..4].Equals("rgb(", StringComparison.OrdinalIgnoreCase) && text[^1] == ')')
            return TryParseRgbComponents(text[4..^1], out rgb);

        foreach (var c in text)
        {
            if (!char.IsAsciiLetter(c))
                return false;
        }

        return !text.IsEmpty && CssColor.TryGetNamedColor(text.ToString(), out rgb);
    }

    /// <summary>Parses the components of <c>rgb()</c>: three integers between 0 and 255, separated by commas or by whitespace.</summary>
    private static bool TryParseRgbComponents(ReadOnlySpan<char> text, out uint rgb)
    {
        rgb = 0;
        var position = 0;
        bool? commas = null;
        for (var component = 0; component < 3; component++)
        {
            SvgParsing.SkipWhitespace(text, ref position);
            var start = position;
            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                position++;
            }

            if (position == start || position - start > 3 || !int.TryParse(text[start..position], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > 255)
                return false;

            rgb = (rgb << 8) | (uint)value;
            var separatorStart = position;
            SvgParsing.SkipWhitespace(text, ref position);
            if (component == 2)
                break;

            var comma = position < text.Length && text[position] == ',';
            if (comma)
            {
                position++;
            }
            else if (position == separatorStart)
            {
                return false;
            }

            if (commas is not null && commas != comma)
                return false;

            commas = comma;
        }

        return position == text.Length;
    }

    private static void AppendNumbers(StringBuilder builder, SvgDecimal[] numbers)
    {
        string? previous = null;
        foreach (var number in numbers)
        {
            var text = number.ToString();
            if (previous is not null && NeedsSeparator(previous, text))
            {
                builder.Append(' ');
            }

            builder.Append(text);
            previous = text;
        }
    }

    /// <summary>
    /// Whether a separator is needed between two numbers: a number can follow another one without separator when it starts with
    /// a minus sign, or with a decimal point when the previous number has a decimal point (<c>.5.5</c> is read as <c>.5</c> and
    /// <c>.5</c>).
    /// </summary>
    private static bool NeedsSeparator(string previous, string next)
    {
        if (next[0] == '-')
            return false;

        return !(next[0] == '.' && previous.Contains('.', StringComparison.Ordinal) && !previous.Contains('e', StringComparison.Ordinal));
    }

    private static bool IsNumberStart(char c) => char.IsAsciiDigit(c) || c is '+' or '-' or '.';

    /// <summary>
    /// Parses the transforms of a list accepted by <see cref="SvgTransform.TryParseList"/>, with their exact arguments.
    /// Returns false when a number has too many digits.
    /// </summary>
    private static bool TryParseTransforms(string value, out List<(string Name, SvgDecimal[] Arguments)> transforms)
    {
        transforms = [];
        var span = value.AsSpan();
        var position = 0;
        SvgParsing.SkipWhitespace(span, ref position);
        var arguments = new List<SvgDecimal>();
        while (position < span.Length)
        {
            var nameStart = position;
            while (position < span.Length && char.IsAsciiLetter(span[position]))
            {
                position++;
            }

            var name = value[nameStart..position];
            SvgParsing.SkipWhitespace(span, ref position);
            if (position >= span.Length || span[position] != '(')
                return false;

            position++;
            SvgParsing.SkipWhitespace(span, ref position);
            arguments.Clear();
            while (position < span.Length && span[position] != ')')
            {
                if (!SvgDecimal.TryRead(span, ref position, out var number))
                    return false;

                arguments.Add(number);
                SvgParsing.SkipCommaWhitespace(span, ref position);
            }

            if (position >= span.Length)
                return false;

            position++;
            transforms.Add((name, [.. arguments]));
            SvgParsing.SkipCommaWhitespace(span, ref position);
        }

        return true;
    }

    /// <summary>Returns the shortest transform function equivalent to a transform function.</summary>
    private static (string Name, SvgDecimal[] Arguments) SimplifyTransform(string name, SvgDecimal[] arguments)
    {
        if (name == "matrix" && arguments is [var a, var b, var c, var d, var e, var f] && b.IsZero && c.IsZero)
        {
            if (a == SvgDecimal.One && d == SvgDecimal.One)
            {
                name = "translate";
                arguments = [e, f];
            }
            else if (e.IsZero && f.IsZero)
            {
                name = "scale";
                arguments = [a, d];
            }
        }

        return (name, arguments) switch
        {
            ("translate", [var x, { IsZero: true }]) => (name, [x]),
            ("scale", [var x, var y]) when x == y => (name, [x]),
            ("rotate", [var angle, { IsZero: true }, { IsZero: true }]) => (name, [angle]),
            _ => (name, arguments),
        };
    }

    /// <summary>
    /// Simplifies path data without changing its geometry. The segments are converted to absolute coordinates and explicit
    /// commands (<c>M</c>, <c>L</c>, <c>C</c>, <c>Q</c>, <c>A</c> and <c>Z</c>), then simplified until no rule applies.
    /// Returns false when nothing is simplified, or when a number is too large for exact arithmetic or for a single-precision
    /// float.
    /// </summary>
    private static bool TrySimplifyPathData(List<PathSegment> segments, PathSimplification simplification, out List<PathSegment> simplified)
    {
        if (!TryNormalizePathData(segments, out simplified))
            return false;

        var changed = false;
        while (SimplifyPathDataOnce(simplified, simplification, out var next))
        {
            simplified = next;
            changed = true;
        }

        return changed && simplified.Count > 0;
    }

    /// <summary>Converts the segments to absolute coordinates and explicit commands: <c>H</c> and <c>V</c> to <c>L</c>, <c>S</c> to <c>C</c> and <c>T</c> to <c>Q</c>.</summary>
    private static bool TryNormalizePathData(List<PathSegment> segments, out List<PathSegment> normalized)
    {
        normalized = new(segments.Count);

        // The current point, the start of the subpath and the last control point
        SvgDecimal x = default, y = default, startX = default, startY = default, controlX = default, controlY = default;
        var previousType = '\0';
        foreach (var segment in segments)
        {
            if (!Array.TrueForAll(segment.Values, value => value.IsArithmeticSafe))
                return false;

            var relative = char.IsAsciiLetterLower(segment.Command);
            var v = segment.Values;
            PathSegment normalizedSegment = char.ToUpperInvariant(segment.Command) switch
            {
                'M' => new('M', [X(v[0]), Y(v[1])]),
                'L' => new('L', [X(v[0]), Y(v[1])]),
                'H' => new('L', [X(v[0]), y]),
                'V' => new('L', [x, Y(v[0])]),
                'C' => new('C', [X(v[0]), Y(v[1]), X(v[2]), Y(v[3]), X(v[4]), Y(v[5])]),
                'S' => new('C', [.. Reflect('C'), X(v[0]), Y(v[1]), X(v[2]), Y(v[3])]),
                'Q' => new('Q', [X(v[0]), Y(v[1]), X(v[2]), Y(v[3])]),
                'T' => new('Q', [.. Reflect('Q'), X(v[0]), Y(v[1])]),
                'A' => new('A', [v[0], v[1], v[2], v[3], v[4], X(v[5]), Y(v[6])]),
                _ => new('Z', []),
            };

            var (type, values) = (normalizedSegment.Command, normalizedSegment.Values);
            if (!Array.TrueForAll(values, value => value.FitsInFloat))
                return false;

            normalized.Add(normalizedSegment);
            switch (type)
            {
                case 'Z':
                    x = startX;
                    y = startY;
                    break;

                case 'C':
                    (controlX, controlY) = (values[2], values[3]);
                    break;

                case 'Q':
                    (controlX, controlY) = (values[0], values[1]);
                    break;
            }

            if (type != 'Z')
            {
                (x, y) = (values[^2], values[^1]);
                if (type == 'M')
                {
                    (startX, startY) = (x, y);
                }
            }

            previousType = type;

            SvgDecimal X(SvgDecimal value) => relative ? x + value : value;

            SvgDecimal Y(SvgDecimal value) => relative ? y + value : value;

            // The first control point of S and T: the reflection of the previous control point when the previous segment
            // is a curve of the same kind, the current point otherwise
            SvgDecimal[] Reflect(char curveType) => previousType == curveType ? [x + (x - controlX), y + (y - controlY)] : [x, y];
        }

        return true;
    }

    /// <summary>
    /// Applies the simplification rules once to normalized segments (see <see cref="TryNormalizePathData"/>). Returns false
    /// when no rule applies.
    /// </summary>
    private static bool SimplifyPathDataOnce(List<PathSegment> segments, PathSimplification simplification, out List<PathSegment> result)
    {
        var removeVertices = simplification == PathSimplification.All;
        bool[]? subpathHasLength = null;
        int[]? subpathIndexes = null;
        if (removeVertices)
        {
            subpathHasLength = GetSubpathsWithLength(segments, out subpathIndexes);
        }

        result = new(segments.Count);
        var changed = false;

        // The current point, the start of the subpath, and the start of the last segment of the result
        SvgDecimal x = default, y = default, startX = default, startY = default, previousX = default, previousY = default;
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            switch (segment.Command)
            {
                case 'M':
                {
                    var (endX, endY) = (segment.Values[0], segment.Values[1]);
                    if (removeVertices)
                    {
                        // A moveto followed by a moveto or ending the path data starts a subpath that is not rendered
                        if (i + 1 == segments.Count || segments[i + 1].Command == 'M')
                        {
                            changed = true;
                            continue;
                        }

                        // After a closepath, the next subpath starts at the start of the closed one
                        if (result.Count > 0 && result[^1].Command == 'Z' && endX == startX && endY == startY && segments[i + 1].Command != 'Z')
                        {
                            changed = true;
                            continue;
                        }
                    }

                    result.Add(segment);
                    (x, y) = (startX, startY) = (previousX, previousY) = (endX, endY);
                    break;
                }

                case 'Z':
                {
                    // A non-zero lineto to the start of the subpath before a closepath: the closepath draws the same line
                    if (removeVertices && result[^1].Command == 'L' && x == startX && y == startY && (previousX != x || previousY != y))
                    {
                        result.RemoveAt(result.Count - 1);
                        changed = true;
                    }

                    result.Add(segment);
                    (previousX, previousY) = (x, y);
                    (x, y) = (startX, startY);
                    break;
                }

                default:
                {
                    var simplified = SimplifySegment(segment, x, y);
                    if (!ReferenceEquals(simplified.Values, segment.Values))
                    {
                        changed = true;
                    }

                    var (endX, endY) = (simplified.Values[^2], simplified.Values[^1]);

                    // A segment of zero length does not change the rendering of a subpath that has a length (a subpath of
                    // zero length is rendered as a dot with round or square caps)
                    if (removeVertices && subpathHasLength![subpathIndexes![i]] && IsZeroLength(simplified, x, y))
                    {
                        changed = true;
                        continue;
                    }

                    // Two lines in the same direction are merged
                    if (removeVertices && simplified.Command == 'L' && result[^1].Command == 'L' && IsSameDirection(x - previousX, y - previousY, endX - x, endY - y))
                    {
                        result[^1] = simplified;
                        (x, y) = (endX, endY);
                        changed = true;
                        continue;
                    }

                    result.Add(simplified);
                    (previousX, previousY) = (x, y);
                    (x, y) = (endX, endY);
                    break;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Returns, for each subpath, whether it has a segment whose length is not zero, and the index of the subpath of each
    /// segment. A subpath starts at a moveto, or at the segment that follows a closepath.
    /// </summary>
    private static bool[] GetSubpathsWithLength(List<PathSegment> segments, out int[] subpathIndexes)
    {
        subpathIndexes = new int[segments.Count];
        var hasLength = new List<bool>();
        SvgDecimal x = default, y = default, startX = default, startY = default;
        var previous = '\0';
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (segment.Command == 'M' || previous is '\0' or 'Z')
            {
                hasLength.Add(false);
            }

            subpathIndexes[i] = hasLength.Count - 1;
            switch (segment.Command)
            {
                case 'M':
                    (x, y) = (startX, startY) = (segment.Values[0], segment.Values[1]);
                    break;

                case 'Z':
                    (x, y) = (startX, startY);
                    break;

                default:
                    if (!IsZeroLength(segment, x, y))
                    {
                        hasLength[^1] = true;
                    }

                    (x, y) = (segment.Values[^2], segment.Values[^1]);
                    break;
            }

            previous = segment.Command;
        }

        return [.. hasLength];
    }

    /// <summary>
    /// Returns the simplest segment with the same geometry as a normalized segment that starts at (<paramref name="x"/>,
    /// <paramref name="y"/>): a cubic Bézier curve that is a quadratic one as <c>Q</c>, a curve that is a straight line and an
    /// arc whose radius is zero as <c>L</c>. Returns the segment itself when it cannot be simplified.
    /// </summary>
    private static PathSegment SimplifySegment(PathSegment segment, SvgDecimal x, SvgDecimal y)
    {
        var values = segment.Values;
        switch (segment.Command)
        {
            case 'C':
            {
                var (x1, y1, x2, y2, endX, endY) = (values[0], values[1], values[2], values[3], values[4], values[5]);

                // The degree elevation of a quadratic curve whose control point is Q: C1 = P0 + 2/3 (Q - P0) and C2 = P3 + 2/3 (Q - P3)
                var qx3 = x1 + x1 + x1 - x;
                var qy3 = y1 + y1 + y1 - y;
                if (qx3 == x2 + x2 + x2 - endX && qy3 == y2 + y2 + y2 - endY)
                {
                    var (qx, qy) = (qx3 * SvgDecimal.Half, qy3 * SvgDecimal.Half);
                    if (qx.FitsInFloat && qy.FitsInFloat)
                        return SimplifySegment(new PathSegment('Q', [qx, qy, endX, endY]), x, y);
                }

                return IsStraightCubic(x, y, x1, y1, x2, y2, endX, endY) ? new PathSegment('L', [endX, endY]) : segment;
            }

            case 'Q':
            {
                var (x1, y1, endX, endY) = (values[0], values[1], values[2], values[3]);
                var (dx, dy) = (endX - x, endY - y);
                if (dx.IsZero && dy.IsZero)
                    return segment;

                // The control point is on the segment between the end points: the curve goes along the segment once
                var (cx, cy) = (x1 - x, y1 - y);
                var projection = Dot(cx, cy, dx, dy);
                return Cross(cx, cy, dx, dy).IsZero && projection.Sign >= 0 && (Dot(dx, dy, dx, dy) - projection).Sign >= 0
                    ? new PathSegment('L', [endX, endY])
                    : segment;
            }

            case 'A':
                // An arc whose radius is zero is a straight line (https://svgwg.org/svg2-draft/paths.html#ArcOutOfRangeParameters);
                // an arc whose end point is the current point is not rendered, unlike a line of zero length
                return (values[0].IsZero || values[1].IsZero) && (values[5] != x || values[6] != y)
                    ? new PathSegment('L', [values[5], values[6]])
                    : segment;

            default:
                return segment;
        }
    }

    /// <summary>
    /// Whether a cubic Bézier curve is the straight segment between its end points: the control points are on the line, and
    /// the projection of the curve on the line goes from the start to the end without going back. The projection is a
    /// cubic polynomial whose Bernstein coefficients are 0, a, b and 1; its derivative is not negative on [0, 1] when
    /// a ≥ 0, 1 - b ≥ 0, and b - a ≥ 0 or (b - a)² ≤ a (1 - b).
    /// </summary>
    private static bool IsStraightCubic(SvgDecimal x, SvgDecimal y, SvgDecimal x1, SvgDecimal y1, SvgDecimal x2, SvgDecimal y2, SvgDecimal endX, SvgDecimal endY)
    {
        var (dx, dy) = (endX - x, endY - y);
        if (dx.IsZero && dy.IsZero)
            return false;

        var (c1x, c1y, c2x, c2y) = (x1 - x, y1 - y, x2 - x, y2 - y);
        if (!Cross(c1x, c1y, dx, dy).IsZero || !Cross(c2x, c2y, dx, dy).IsZero)
            return false;

        // The coefficients multiplied by the squared length of the segment
        var length = Dot(dx, dy, dx, dy);
        var a = Dot(c1x, c1y, dx, dy);
        var b = Dot(c2x, c2y, dx, dy);
        var middle = b - a;
        var end = length - b;
        return a.Sign >= 0 && end.Sign >= 0 && (middle.Sign >= 0 || ((a * end) - (middle * middle)).Sign >= 0);
    }

    /// <summary>Whether a normalized segment that starts at (<paramref name="x"/>, <paramref name="y"/>) has all its points at the start: its length is zero.</summary>
    private static bool IsZeroLength(PathSegment segment, SvgDecimal x, SvgDecimal y)
    {
        var values = segment.Values;

        // The values of an arc are its radii, its rotation and its flags, then its end point (an arc whose end point is its start point is not rendered)
        var first = segment.Command == 'A' ? values.Length - 2 : 0;
        for (var i = first; i < values.Length; i += 2)
        {
            if (values[i] != x || values[i + 1] != y)
                return false;
        }

        return true;
    }

    /// <summary>Whether two vectors that are not zero have the same direction.</summary>
    private static bool IsSameDirection(SvgDecimal x1, SvgDecimal y1, SvgDecimal x2, SvgDecimal y2) =>
        !(x1.IsZero && y1.IsZero) && !(x2.IsZero && y2.IsZero) && Cross(x1, y1, x2, y2).IsZero && Dot(x1, y1, x2, y2).Sign > 0;

    private static SvgDecimal Cross(SvgDecimal x1, SvgDecimal y1, SvgDecimal x2, SvgDecimal y2) => (x1 * y2) - (y1 * x2);

    private static SvgDecimal Dot(SvgDecimal x1, SvgDecimal y1, SvgDecimal x2, SvgDecimal y2) => (x1 * x2) + (y1 * y2);

    /// <summary>A segment of path data as written: its command letter (the implicit command for the segments without letter) and its values.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PathSegment(char Command, SvgDecimal[] Values);

    /// <summary>A way to write a segment: its command letter and the text of its values.</summary>
    private sealed class PathCandidate(char letter, string[] tokens)
    {
        public char Letter { get; } = letter;

        public string[] Tokens { get; } = tokens;

        /// <summary>The length of the values and of the separators between them, without the command letter.</summary>
        public int Length { get; } = ComputeLength(tokens);

        private static int ComputeLength(string[] tokens)
        {
            var length = 0;
            for (var i = 0; i < tokens.Length; i++)
            {
                length += tokens[i].Length;
                if (i > 0 && NeedsSeparator(tokens[i - 1], tokens[i]))
                {
                    length++;
                }
            }

            return length;
        }
    }

    /// <summary>
    /// Parses path data accepted by <see cref="SvgPathData.Parse(ReadOnlySpan{char}, out bool)"/>, with the exact values of
    /// the segments. Returns false when a number has too many digits, or when a comma precedes a command letter or ends the path
    /// data: the grammar does not allow it, so the renderers may stop at the comma.
    /// </summary>
    private static bool TryParsePathData(string value, out List<PathSegment> segments)
    {
        segments = [];
        var span = value.AsSpan();
        var position = 0;
        SvgParsing.SkipWhitespace(span, ref position);
        var previous = '\0';
        while (position < span.Length)
        {
            var c = span[position];
            char command;
            if (SvgPathData.GetValueCount(c) >= 0)
            {
                if (previous == '\0' && c is not ('M' or 'm'))
                    return false;

                command = c;
                position++;
            }
            else if (previous is not ('\0' or 'Z' or 'z') && IsNumberStart(c))
            {
                // An implicit command: the same command, or a lineto after a moveto
                command = previous switch
                {
                    'M' => 'L',
                    'm' => 'l',
                    _ => previous,
                };
            }
            else
            {
                return false;
            }

            var count = SvgPathData.GetValueCount(command);
            var values = count == 0 ? [] : new SvgDecimal[count];
            SvgParsing.SkipWhitespace(span, ref position);
            var comma = false;
            for (var i = 0; i < count; i++)
            {
                if (command is 'A' or 'a' && i is 3 or 4)
                {
                    if (position >= span.Length || span[position] is not ('0' or '1'))
                        return false;

                    values[i] = span[position] == '1' ? SvgDecimal.One : SvgDecimal.Zero;
                    position++;
                }
                else if (!SvgDecimal.TryRead(span, ref position, out values[i]))
                {
                    return false;
                }

                comma = SvgParsing.SkipCommaWhitespace(span, ref position);
            }

            if (comma && (position >= span.Length || !IsNumberStart(span[position])))
                return false;

            segments.Add(new PathSegment(command, values));
            previous = command;
        }

        return segments.Count > 0;
    }

    /// <summary>
    /// Writes the segments with the shortest text: the candidates of each segment (absolute or relative, the shorthands) are
    /// chosen by dynamic programming, as the separators and the command letters depend on the previous segment.
    /// </summary>
    private static string EncodePathData(List<PathSegment> segments)
    {
        var candidates = GetPathCandidates(segments);
        var costs = new int[candidates.Count][];
        var previousIndexes = new int[candidates.Count][];
        for (var i = 0; i < candidates.Count; i++)
        {
            var current = candidates[i];
            costs[i] = new int[current.Count];
            previousIndexes[i] = new int[current.Count];
            for (var j = 0; j < current.Count; j++)
            {
                if (i == 0)
                {
                    costs[i][j] = 1 + current[j].Length;
                    continue;
                }

                var best = int.MaxValue;
                for (var k = 0; k < candidates[i - 1].Count; k++)
                {
                    var cost = costs[i - 1][k] + GetJoinedLength(candidates[i - 1][k], current[j]);
                    if (cost < best)
                    {
                        best = cost;
                        previousIndexes[i][j] = k;
                    }
                }

                costs[i][j] = best;
            }
        }

        // The candidates of the shortest text, from the last segment to the first
        var chosen = new PathCandidate[candidates.Count];
        var index = Array.IndexOf(costs[^1], costs[^1].Min());
        for (var i = candidates.Count - 1; i >= 0; i--)
        {
            chosen[i] = candidates[i][index];
            index = previousIndexes[i][index];
        }

        var builder = new StringBuilder();
        for (var i = 0; i < chosen.Length; i++)
        {
            var candidate = chosen[i];
            if (i > 0 && CanOmitLetter(chosen[i - 1], candidate))
            {
                if (NeedsSeparator(chosen[i - 1].Tokens[^1], candidate.Tokens[0]))
                {
                    builder.Append(' ');
                }
            }
            else
            {
                builder.Append(candidate.Letter);
            }

            for (var j = 0; j < candidate.Tokens.Length; j++)
            {
                if (j > 0 && NeedsSeparator(candidate.Tokens[j - 1], candidate.Tokens[j]))
                {
                    builder.Append(' ');
                }

                builder.Append(candidate.Tokens[j]);
            }
        }

        return builder.ToString();
    }

    /// <summary>The length of a candidate written after another one: without its command letter when it is implicit.</summary>
    private static int GetJoinedLength(PathCandidate previous, PathCandidate candidate)
    {
        if (CanOmitLetter(previous, candidate))
            return (NeedsSeparator(previous.Tokens[^1], candidate.Tokens[0]) ? 1 : 0) + candidate.Length;

        return 1 + candidate.Length;
    }

    /// <summary>Whether the command letter of a candidate is implied after the previous one: the same command, or a lineto after a moveto.</summary>
    private static bool CanOmitLetter(PathCandidate previous, PathCandidate candidate)
    {
        if (previous.Tokens.Length == 0 || candidate.Tokens.Length == 0 || candidate.Letter is 'M' or 'm')
            return false;

        var implicitLetter = previous.Letter switch
        {
            'M' => 'L',
            'm' => 'l',
            _ => previous.Letter,
        };

        return candidate.Letter == implicitLetter;
    }

    /// <summary>
    /// Returns the candidates of each segment. When the numbers are small enough for exact arithmetic, a segment can be
    /// written with an absolute or a relative command and with a shorthand; otherwise each segment is written with its command.
    /// </summary>
    private static List<List<PathCandidate>> GetPathCandidates(List<PathSegment> segments)
    {
        var result = new List<List<PathCandidate>>(segments.Count);
        var arithmetic = segments.TrueForAll(segment => Array.TrueForAll(segment.Values, value => value.IsArithmeticSafe));
        if (!arithmetic)
        {
            foreach (var segment in segments)
            {
                result.Add([CreateCandidate(segment.Command, segment.Values)]);
            }

            return result;
        }

        // The current point, the start of the subpath and the last control point, in absolute coordinates
        SvgDecimal x = default, y = default, startX = default, startY = default, controlX = default, controlY = default;
        var previousType = '\0';
        foreach (var segment in segments)
        {
            var type = char.ToUpperInvariant(segment.Command);
            var relative = char.IsAsciiLetterLower(segment.Command);
            var values = segment.Values;
            var candidates = new List<PathCandidate>(6) { CreateCandidate(segment.Command, values) };
            result.Add(candidates);
            switch (type)
            {
                case 'M':
                case 'L':
                {
                    var (endX, endY) = ToAbsolute(values[0], values[1]);
                    var lineto = type == 'L';
                    AddCandidates(type, relative, [endX, endY], [endX - x, endY - y]);
                    if (lineto && endY == y)
                    {
                        AddCandidates('H', relativeOriginal: null, [endX], [endX - x]);
                    }

                    if (lineto && endX == x)
                    {
                        AddCandidates('V', relativeOriginal: null, [endY], [endY - y]);
                    }

                    x = endX;
                    y = endY;
                    if (!lineto)
                    {
                        startX = x;
                        startY = y;
                    }

                    break;
                }

                case 'H':
                {
                    var endX = relative ? x + values[0] : values[0];
                    AddCandidates(type, relative, [endX], [endX - x]);
                    x = endX;
                    break;
                }

                case 'V':
                {
                    var endY = relative ? y + values[0] : values[0];
                    AddCandidates(type, relative, [endY], [endY - y]);
                    y = endY;
                    break;
                }

                case 'C':
                case 'S':
                {
                    var (reflectionX, reflectionY) = previousType is 'C' or 'S' ? (x + (x - controlX), y + (y - controlY)) : (x, y);
                    var offset = type == 'C' ? 2 : 0;
                    var (x1, y1) = type == 'C' ? ToAbsolute(values[0], values[1]) : (reflectionX, reflectionY);
                    var (x2, y2) = ToAbsolute(values[offset], values[offset + 1]);
                    var (endX, endY) = ToAbsolute(values[offset + 2], values[offset + 3]);
                    if (type == 'C')
                    {
                        AddCandidates(type, relative, [x1, y1, x2, y2, endX, endY], [x1 - x, y1 - y, x2 - x, y2 - y, endX - x, endY - y]);
                    }

                    if (x1 == reflectionX && y1 == reflectionY)
                    {
                        AddCandidates('S', type == 'S' ? relative : null, [x2, y2, endX, endY], [x2 - x, y2 - y, endX - x, endY - y]);
                    }

                    controlX = x2;
                    controlY = y2;
                    x = endX;
                    y = endY;
                    break;
                }

                case 'Q':
                case 'T':
                {
                    var (reflectionX, reflectionY) = previousType is 'Q' or 'T' ? (x + (x - controlX), y + (y - controlY)) : (x, y);
                    var offset = type == 'Q' ? 2 : 0;
                    var (x1, y1) = type == 'Q' ? ToAbsolute(values[0], values[1]) : (reflectionX, reflectionY);
                    var (endX, endY) = ToAbsolute(values[offset], values[offset + 1]);
                    if (type == 'Q')
                    {
                        AddCandidates(type, relative, [x1, y1, endX, endY], [x1 - x, y1 - y, endX - x, endY - y]);
                    }

                    if (x1 == reflectionX && y1 == reflectionY)
                    {
                        AddCandidates('T', type == 'T' ? relative : null, [endX, endY], [endX - x, endY - y]);
                    }

                    controlX = x1;
                    controlY = y1;
                    x = endX;
                    y = endY;
                    break;
                }

                case 'A':
                {
                    var (endX, endY) = ToAbsolute(values[5], values[6]);
                    AddCandidates(type, relative, [values[0], values[1], values[2], values[3], values[4], endX, endY], [values[0], values[1], values[2], values[3], values[4], endX - x, endY - y]);
                    x = endX;
                    y = endY;
                    break;
                }

                default:
                    // A closepath: the current point is the start of the subpath
                    candidates[0] = CreateCandidate('z', []);
                    x = startX;
                    y = startY;
                    break;
            }

            previousType = type;

            (SvgDecimal X, SvgDecimal Y) ToAbsolute(SvgDecimal valueX, SvgDecimal valueY) => relative ? (x + valueX, y + valueY) : (valueX, valueY);

            // Adds the absolute and relative candidates of a command (the candidate written as in the original is already added:
            // its values are the original values); a candidate whose values may not be finite single-precision floats is not added
            void AddCandidates(char letter, bool? relativeOriginal, SvgDecimal[] absoluteValues, SvgDecimal[] relativeValues)
            {
                if (relativeOriginal != false && Array.TrueForAll(absoluteValues, value => value.FitsInFloat))
                {
                    candidates.Add(CreateCandidate(letter, absoluteValues));
                }

                if (relativeOriginal != true && Array.TrueForAll(relativeValues, value => value.FitsInFloat))
                {
                    candidates.Add(CreateCandidate(char.ToLowerInvariant(letter), relativeValues));
                }
            }
        }

        return result;
    }

    private static PathCandidate CreateCandidate(char letter, SvgDecimal[] values)
    {
        var tokens = new string[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            tokens[i] = values[i].ToString();
        }

        return new PathCandidate(letter, tokens);
    }
}

/// <summary>The segments of path data that <see cref="SvgValueMinifier.MinifyPathData"/> can replace or remove.</summary>
internal enum PathSimplification
{
    /// <summary>The segments are kept: they are only written with fewer characters.</summary>
    None,

    /// <summary>
    /// A segment can be replaced by a simpler one with the same geometry and the same directions at its ends: a cubic Bézier
    /// curve that is a quadratic one, a curve that is a straight line, an arc whose radius is zero. The vertices are kept,
    /// so the markers and the motion animations are the same.
    /// </summary>
    KeepVertices,

    /// <summary>
    /// Also removes the vertices that do not change the geometry: the segments of zero length, the vertex between two lines
    /// in the same direction, the line to the start of the subpath before a closepath, the movetos that start no rendered
    /// subpath, and the moveto to the start of the subpath after a closepath.
    /// </summary>
    All,
}
