using System.Globalization;
using System.Text;
using System.Xml;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;
using Meziantou.Framework.WebPlatform.Svg;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of the SVG minifier (<see cref="SvgMinifyFormatter"/>): the input of the document target is an SVG document,
/// whose minified markup is well-formed when the document is, is minified to itself, and keeps the rendered elements and the
/// geometry of the paths. The input of the HTML target is an HTML document, whose markup minified with its SVG content
/// (<see cref="HtmlMinifyFormatter.SvgElementFormatter"/>) is minified to itself, and keeps the rendered SVG elements and the
/// geometry of the paths. The input of the value target is a kind of value (the first byte) and a value, whose rewritten value
/// is shorter, is parsed to the same numbers, path, transform or color, and is not rewritten again. The simplified path data
/// has the same geometry: the same subpaths, with the same length and the same points along them. The rounded values have the
/// same numbers, up to the error of the rounding.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SvgMinifyValueMaxLength = 1024;
    private const int SvgMinifyValueKinds = 13;

    private static readonly SvgMinifyFormatter SvgMinifier = new();

    private static readonly HtmlMinifyFormatter HtmlMinifier = new();

    private static readonly HtmlMinifyFormatter HtmlSvgMinifier = new() { SvgElementFormatter = SvgMinifier };

    /// <summary>The elements that are rendered: the minifier never removes them.</summary>
    private static readonly string[] SvgRenderedElements = ["path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "use", "image", "foreignObject"];

    /// <summary>The tokens of the SVG minifier targets: the markup, the elements, the attributes and the tokens of their values.</summary>
    private static string[] SvgMinifyTokens =>
    [
        "<svg xmlns=\"http://www.w3.org/2000/svg\">", "</svg>", "xmlns:xlink=\"http://www.w3.org/1999/xlink\"", "xlink:href=\"#a\"", "href=\"#a\"",
        "xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\"", "inkscape:label=\"a\"", "<metadata>", "</metadata>", "<!-- c -->", "<![CDATA[", "]]>",
        "<g>", "</g>", "<g ", "<defs>", "</defs>", "<switch>", "</switch>", "<path d=\"", "<rect ", "<circle ", "<line ", "<polygon points=\"", "<text>", "</text>",
        "<tspan>", "</tspan>", "<style>", "</style>", "<use ", "<linearGradient ", "<radialGradient ", "<pattern ", "<filter ", "<mask ", "<marker ", "<animate attributeName=\"",
        "/>", "\"", "id=\"a\"", "class=\"a\"", "fill=\"", "stroke=\"", "opacity=\"", "fill-opacity=\"", "stroke-width=\"", "transform=\"", "viewBox=\"", "x=\"", "y=\"", "width=\"",
        "height=\"", "x1=\"", "x2=\"", "gradientUnits=\"objectBoundingBox\"", "preserveAspectRatio=\"xMidYMid meet\"", "xml:space=\"preserve\"", "style=\"",
        "M", "m", "L", "l", "H", "h", "V", "v", "C", "c", "S", "s", "Q", "q", "T", "t", "A", "a", "Z", "z", "matrix(", "translate(", "scale(", "rotate(", "skewX(", ")",
        "rgb(", "#ff0000", "#fff", "red", "black", "none", "currentColor", "0", "1", ".5", "-1", "1e3", "1E-2", "100%", "px", "em", ",", " ",
        "[fill]", ":first-child", "{fill:red}",
    ];

    /// <summary>Minifies an SVG document and checks the minified markup.</summary>
    public static void SvgMinify(string input)
    {
        var document = new DomParser().ParseFromString(input, DomParserSupportedType.ImageSvgXml);
        var minified = document.ToXml(SvgMinifier);
        if (!IsWellFormedXml(input))
            return;

        FuzzAssert.True(IsWellFormedXml(minified), $"The minified markup of {FuzzAssert.Format(input)} is not well-formed: {FuzzAssert.Format(minified)}");
        var minifiedDocument = new DomParser().ParseFromString(minified, DomParserSupportedType.ImageSvgXml);
        FuzzAssert.Equal(minified, minifiedDocument.ToXml(SvgMinifier), $"The minified markup of {FuzzAssert.Format(input)} is minified again");

        foreach (var name in SvgRenderedElements)
        {
            FuzzAssert.Equal(CountRenderedElements(document, name), CountRenderedElements(minifiedDocument, name), $"The number of {name} elements of {FuzzAssert.Format(input)} changed: {FuzzAssert.Format(minified)}");
        }

        var paths = GetRenderedElements(document, "path").ToList();
        var minifiedPaths = GetRenderedElements(minifiedDocument, "path").ToList();
        for (var i = 0; i < paths.Count; i++)
        {
            if (paths[i].GetAttribute("d") is { } d)
            {
                var minifiedD = minifiedPaths[i].GetAttribute("d");
                FuzzAssert.True(minifiedD is not null, $"The path data of {FuzzAssert.Format(input)} is removed");
                AssertSamePathGeometry(d, minifiedD);
            }
        }

        static int CountRenderedElements(Document document, string name) => GetRenderedElements(document, name).Count();
    }

    private static bool IsWellFormedXml(string markup)
    {
        try
        {
            _ = XmlDocumentParser.ParseDocument(markup);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>The tokens of the HTML target: the ones of the SVG documents, and the HTML markup around the SVG content.</summary>
    private static string[] SvgMinifyHtmlTokens =>
    [
        .. SvgMinifyTokens, "<svg>", "<!DOCTYPE html>", "<p>", "</p>", "<div>", "</div>", "<link rel=stylesheet href=a.css>", "<foreignObject>", "</foreignObject>",
        "<title>", "</title>", "<desc>", "</desc>", "<math>", "</math>", "<template>", "</template>", "<table>", "<td>", "xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\"",
        "<sodipodi:namedview>", "a:b=", "=a/", "='", "=",
    ];

    /// <summary>Minifies an HTML document with its SVG content, and checks the minified markup.</summary>
    public static void SvgMinifyHtml(string input)
    {
        var document = HtmlDocumentParser.ParseDocument(input);
        var minified = document.ToHtml(HtmlSvgMinifier);

        // The markup minified without the SVG content is the reference: the checks are skipped when the HTML minifier does
        // not give the same markup after a round trip (the parser fixes up the trees that the markup cannot express)
        var referenceMarkup = document.ToHtml(HtmlMinifier);
        var reference = HtmlDocumentParser.ParseDocument(referenceMarkup);
        if (reference.ToHtml(HtmlMinifier) != referenceMarkup)
            return;

        var minifiedDocument = HtmlDocumentParser.ParseDocument(minified);
        FuzzAssert.Equal(minified, minifiedDocument.ToHtml(HtmlSvgMinifier), $"The minified markup of {FuzzAssert.Format(input)} is minified again");

        foreach (var name in SvgRenderedElements)
        {
            FuzzAssert.Equal(GetRenderedElements(reference, name).Count(), GetRenderedElements(minifiedDocument, name).Count(), $"The number of {name} elements of {FuzzAssert.Format(input)} changed: {FuzzAssert.Format(minified)}");
        }

        var paths = GetRenderedElements(reference, "path").ToList();
        var minifiedPaths = GetRenderedElements(minifiedDocument, "path").ToList();
        for (var i = 0; i < paths.Count; i++)
        {
            if (paths[i].GetAttribute("d") is { } d)
            {
                var minifiedD = minifiedPaths[i].GetAttribute("d");
                FuzzAssert.True(minifiedD is not null, $"The path data of {FuzzAssert.Format(input)} is removed");
                AssertSamePathGeometry(d, minifiedD);
            }
        }
    }

    /// <summary>
    /// The SVG elements of a document with a local name, other than the descendants of a <c>metadata</c> element or of an
    /// element of another namespace than SVG and HTML (the elements of the editors), which are not rendered and are removed.
    /// In HTML, the elements of the editors are SVG elements whose local name has a prefix.
    /// </summary>
    private static IEnumerable<Element> GetRenderedElements(Document document, string name)
        => document.GetElementsByTagNameNS(Namespaces.Svg, name).Where(element => !element.Ancestors().OfType<Element>().Any(ancestor =>
            ancestor.NamespaceUri is not (Namespaces.Svg or Namespaces.Html) ||
            (ancestor.NamespaceUri == Namespaces.Svg && (ancestor.LocalName == "metadata" || ancestor.LocalName.Contains(':', StringComparison.Ordinal)))));

    /// <summary>Minifies a value of an SVG attribute: the first byte is the kind of value and the precision of the rounded values, the rest is the value.</summary>
    public static void SvgMinifyValue(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var kind = data[0] % SvgMinifyValueKinds;
        var precision = data[0] / SvgMinifyValueKinds % 4;
        var value = FuzzText.Decode(data[1..]);
        var result = kind switch
        {
            0 => SvgValueMinifier.MinifyPathData(value),
            1 => SvgValueMinifier.MinifyTransform(value),
            2 => SvgValueMinifier.MinifyNumberList(value),
            3 => SvgValueMinifier.MinifyLengths(value),
            4 => SvgValueMinifier.MinifyColor(value),
            5 => SvgValueMinifier.MinifyPathData(value, PathSimplification.All),
            6 => SvgValueMinifier.MinifyPathData(value, PathSimplification.KeepVertices),
            7 => SvgValueMinifier.MinifyPathData(value, PathSimplification.None, precision),
            8 => SvgValueMinifier.MinifyPathData(value, PathSimplification.All, precision),
            9 => SvgValueMinifier.MinifyPathData(value, PathSimplification.KeepVertices, precision),
            10 => SvgValueMinifier.MinifyTransform(value, precision),
            11 => SvgValueMinifier.MinifyNumberList(value, precision),
            _ => SvgValueMinifier.MinifyLengths(value, precision, keepNonZero: true),
        };

        if (result is null)
            return;

        FuzzAssert.True(result.Length < value.Length, $"The value {FuzzAssert.Format(value)} is rewritten with more characters: {FuzzAssert.Format(result)}");
        switch (kind)
        {
            case 0:
                AssertSamePathData(value, result);
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyPathData(result), $"The path data {FuzzAssert.Format(result)} is rewritten again");
                break;

            case 5:
                AssertSamePathGeometry(value, result);
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyPathData(result, PathSimplification.All), $"The path data {FuzzAssert.Format(result)} is simplified again");
                break;

            case 6:
                AssertSamePathGeometry(value, result);
                AssertSameVertices(value, result);
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyPathData(result, PathSimplification.KeepVertices), $"The path data {FuzzAssert.Format(result)} is simplified again");
                break;

            case 1:
                FuzzAssert.True(SvgTransform.TryParseList(value, out var transforms), $"The transform {FuzzAssert.Format(value)} is not valid");
                FuzzAssert.True(SvgTransform.TryParseList(result, out var minifiedTransforms), $"The transform {FuzzAssert.Format(value)} is rewritten as an invalid transform: {FuzzAssert.Format(result)}");
                AssertSameMatrix(GetMatrix(transforms), GetMatrix(minifiedTransforms), value, result);
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyTransform(result), $"The transform {FuzzAssert.Format(result)} is rewritten again");
                break;

            case 2:
                FuzzAssert.True(SvgParsing.TryParseNumberList(value, out var numbers), $"The number list {FuzzAssert.Format(value)} is not valid");
                FuzzAssert.True(SvgParsing.TryParseNumberList(result, out var minifiedNumbers), $"The number list {FuzzAssert.Format(value)} is rewritten as an invalid list: {FuzzAssert.Format(result)}");
                FuzzAssert.Equal(FormatNumbers(numbers), FormatNumbers(minifiedNumbers), $"The number list {FuzzAssert.Format(value)} is rewritten as other numbers: {FuzzAssert.Format(result)}");
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyNumberList(result), $"The number list {FuzzAssert.Format(result)} is rewritten again");
                break;

            case 3:
                FuzzAssert.Equal(ReadLengths(value), ReadLengths(result), $"The lengths {FuzzAssert.Format(value)} are rewritten as other lengths: {FuzzAssert.Format(result)}");
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyLengths(result), $"The lengths {FuzzAssert.Format(result)} are rewritten again");
                break;

            case 7:
                AssertRoundedPathData(value, result, precision);
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyPathData(result, PathSimplification.None, precision), $"The path data {FuzzAssert.Format(result)} is rounded again");
                break;

            case 8:
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyPathData(result, PathSimplification.All, precision), $"The path data {FuzzAssert.Format(result)} is rounded again");
                break;

            case 9:
                AssertSameVertices(value, result, MaxEndPointError * Math.Pow(10, -precision));
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyPathData(result, PathSimplification.KeepVertices, precision), $"The path data {FuzzAssert.Format(result)} is rounded again");
                break;

            case 10:
                FuzzAssert.True(SvgTransform.TryParseList(value, out var exactTransforms), $"The transform {FuzzAssert.Format(value)} is not valid");
                FuzzAssert.True(SvgTransform.TryParseList(result, out var roundedTransforms), $"The transform {FuzzAssert.Format(value)} is rounded to an invalid transform: {FuzzAssert.Format(result)}");
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyTransform(result, precision), $"The transform {FuzzAssert.Format(result)} is rounded again");
                FuzzAssert.Equal(exactTransforms.Count, roundedTransforms.Count, $"The transform {FuzzAssert.Format(value)} is rounded to another list: {FuzzAssert.Format(result)}");
                break;

            case 11:
                FuzzAssert.True(SvgParsing.TryParseNumberList(value, out var exactNumbers), $"The number list {FuzzAssert.Format(value)} is not valid");
                FuzzAssert.True(SvgParsing.TryParseNumberList(result, out var roundedNumbers), $"The number list {FuzzAssert.Format(value)} is rounded to an invalid list: {FuzzAssert.Format(result)}");
                AssertRounded(exactNumbers, roundedNumbers);
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyNumberList(result, precision), $"The number list {FuzzAssert.Format(result)} is rounded again");
                break;

            case 12:
                AssertRounded(ReadNumbers(value), ReadNumbers(result));
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyLengths(result, precision, keepNonZero: true), $"The lengths {FuzzAssert.Format(result)} are rounded again");
                break;

            default:
                FuzzAssert.Equal(ParseColor(value), ParseColor(result), $"The color {FuzzAssert.Format(value)} is rewritten as another color: {FuzzAssert.Format(result)}");
                FuzzAssert.True(ParseColor(result) is not null, $"The color {FuzzAssert.Format(value)} is rewritten as an invalid color: {FuzzAssert.Format(result)}");
                FuzzAssert.Equal(null, SvgValueMinifier.MinifyColor(result), $"The color {FuzzAssert.Format(result)} is rewritten again");
                break;
        }

        // Each number moves by at most half a unit of the last digit
        void AssertRounded(List<float> exact, List<float> rounded)
        {
            var message = $"The numbers of {FuzzAssert.Format(value)} are rounded to other numbers: {FuzzAssert.Format(result)}";
            FuzzAssert.Equal(exact.Count, rounded.Count, message);
            for (var i = 0; i < exact.Count; i++)
            {
                FuzzAssert.True(Math.Abs((double)exact[i] - rounded[i]) <= (0.5 * Math.Pow(10, -precision)) + (2.4e-7 * Math.Max(1, Math.Abs(exact[i]))), message);
                FuzzAssert.True(kind != 12 || exact[i] == 0 || rounded[i] != 0, message);
            }
        }

        static List<float> ReadNumbers(string value)
        {
            var numbers = new List<float>();
            var position = 0;
            while (position < value.Length && SvgParsing.TryParseNumber(value, ref position, out var number))
            {
                numbers.Add((float)number);
                while (position < value.Length && (value[position] == '%' || char.IsAsciiLetter(value[position])))
                {
                    position++;
                }

                SvgParsing.SkipCommaWhitespace(value, ref position);
            }

            return numbers;
        }

        static (double A, double B, double C, double D, double E, double F) GetMatrix(List<SvgTransform> transforms)
        {
            double a = 1, b = 0, c = 0, d = 1, e = 0, f = 0;
            foreach (var transform in transforms)
            {
                var t = transform.Matrix;
                (a, b, c, d, e, f) = ((a * t.A) + (c * t.B), (b * t.A) + (d * t.B), (a * t.C) + (c * t.D), (b * t.C) + (d * t.D), (a * t.E) + (c * t.F) + e, (b * t.E) + (d * t.F) + f);
            }

            return (a, b, c, d, e, f);
        }

        static void AssertSameMatrix((double A, double B, double C, double D, double E, double F) expected, (double A, double B, double C, double D, double E, double F) actual, string value, string result)
        {
            double[] left = [expected.A, expected.B, expected.C, expected.D, expected.E, expected.F];
            double[] right = [actual.A, actual.B, actual.C, actual.D, actual.E, actual.F];
            for (var i = 0; i < left.Length; i++)
            {
                FuzzAssert.True(AreClose(left[i], right[i], 1e-5), $"The transform {FuzzAssert.Format(value)} is rewritten as another transform: {FuzzAssert.Format(result)} ({left[i].ToString(CultureInfo.InvariantCulture)} != {right[i].ToString(CultureInfo.InvariantCulture)})");
            }
        }

        // The numbers and the units of a list of lengths, read by the parser of the SVG numbers
        static string ReadLengths(string value)
        {
            var builder = new StringBuilder();
            var position = 0;
            while (position < value.Length)
            {
                if (!SvgParsing.TryParseNumber(value, ref position, out var number))
                {
                    builder.Append('?');
                    break;
                }

                // -0 is written 0: they are the same length
                builder.Append((number == 0 ? 0f : (float)number).ToString("R", CultureInfo.InvariantCulture));
                while (position < value.Length && (value[position] == '%' || char.IsAsciiLetter(value[position])))
                {
                    builder.Append(value[position]);
                    position++;
                }

                builder.Append(SvgParsing.SkipCommaWhitespace(value, ref position) ? ',' : ' ');
            }

            return builder.ToString();
        }

        static string FormatNumbers(List<float> numbers) => string.Join(' ', numbers.Select(number => (number == 0 ? 0f : number).ToString("R", CultureInfo.InvariantCulture)));

        static (double R, double G, double B, double A)? ParseColor(string value)
            => CssParser.ParseComponentValue(value, out _) is { } component ? CssColor.Parse(component)?.ToRgb() : null;
    }

    /// <summary>
    /// Checks that two path data have the same segments: the same commands (a horizontal or vertical lineto is a lineto, a
    /// smooth curve is a curve) with the same absolute points, up to the rounding of the single-precision coordinates that
    /// the renderers add.
    /// </summary>
    private static void AssertSamePathData(string expected, string actual)
    {
        var expectedCommands = SvgPathData.Parse(expected, out var expectedComplete);
        var actualCommands = SvgPathData.Parse(actual, out var actualComplete);
        if (!expectedComplete)
        {
            FuzzAssert.Equal(expected, actual, $"The path data with an error {FuzzAssert.Format(expected)} is rewritten");
            return;
        }

        FuzzAssert.True(actualComplete, $"The path data {FuzzAssert.Format(expected)} is rewritten with an error: {FuzzAssert.Format(actual)}");
        var expectedSegments = GetAbsoluteSegments(expectedCommands);
        var actualSegments = GetAbsoluteSegments(actualCommands);
        FuzzAssert.Equal(expectedSegments.Count, actualSegments.Count, $"The path data {FuzzAssert.Format(expected)} is rewritten with other segments: {FuzzAssert.Format(actual)}");

        // The relative coordinates are added in single precision: the error grows with the number of segments and the magnitude of the coordinates
        var magnitude = 1d;
        foreach (var (_, values) in expectedSegments.Concat(actualSegments))
        {
            foreach (var value in values)
            {
                if (double.IsFinite(value))
                {
                    magnitude = Math.Max(magnitude, Math.Abs(value));
                }
            }
        }

        for (var i = 0; i < expectedSegments.Count; i++)
        {
            var (expectedType, expectedValues) = expectedSegments[i];
            var (actualType, actualValues) = actualSegments[i];
            FuzzAssert.Equal(expectedType, actualType, $"The segment {i.ToString(CultureInfo.InvariantCulture)} of {FuzzAssert.Format(expected)} is rewritten as another command: {FuzzAssert.Format(actual)}");
            for (var j = 0; j < expectedValues.Length; j++)
            {
                var tolerance = (i + 2) * 2.4e-7 * magnitude;
                FuzzAssert.True(!double.IsFinite(expectedValues[j]) || Math.Abs(expectedValues[j] - actualValues[j]) <= tolerance,
                    $"The segment {i.ToString(CultureInfo.InvariantCulture)} of {FuzzAssert.Format(expected)} is rewritten with other points: {FuzzAssert.Format(actual)} ({expectedValues[j].ToString(CultureInfo.InvariantCulture)} != {actualValues[j].ToString(CultureInfo.InvariantCulture)})");
            }
        }
    }

    /// <summary>
    /// Returns the error of the radii of an arc that are scaled up because they are too small for its ends, for an error of the
    /// coordinates of the ends. The radii are scaled up by sqrt(lambda), computed from the half distance between the ends (x1, y1)
    /// in the axes of the ellipse: its relative error, (|x1| / rx² + |y1| / ry²) / lambda times the error of the ends, is the
    /// one of the radii, and of the points far from the ends (a thin half ellipse).
    /// </summary>
    private static double GetScaledArcError(SvgPathData.SvgArc arc, double[] values, SvgPathData.SvgPoint start, SvgPathData.SvgPoint end, double error)
    {
        var (rx, ry) = (Math.Abs(values[0]), Math.Abs(values[1]));
        if (arc.RadiusX <= rx)
            return 0;

        var (dx, dy) = ((start.X - end.X) / 2, (start.Y - end.Y) / 2);
        var x1 = Math.Abs((arc.Cos * dx) + (arc.Sin * dy));
        var y1 = Math.Abs((-arc.Sin * dx) + (arc.Cos * dy));
        var lambda = (x1 * x1 / (rx * rx)) + (y1 * y1 / (ry * ry));
        return error * Math.Max(arc.RadiusX, arc.RadiusY) * ((x1 / (rx * rx)) + (y1 / (ry * ry))) / lambda;
    }

    /// <summary>
    /// Checks that two path data have the same geometry, whatever their segments: the same subpaths that have a length, open or
    /// closed, with the same start, the same length and the same points along them, up to the rounding of the coordinates and
    /// the approximation of the length of the curves. The length and the points are computed by <see cref="SvgPathGeometry"/>,
    /// not by the minifier.
    /// </summary>
    private static void AssertSamePathGeometry(string expected, string actual)
    {
        var expectedCommands = SvgPathData.Parse(expected, out var expectedComplete);
        var actualCommands = SvgPathData.Parse(actual, out var actualComplete);
        if (!expectedComplete)
        {
            FuzzAssert.Equal(expected, actual, $"The path data with an error {FuzzAssert.Format(expected)} is rewritten");
            return;
        }

        FuzzAssert.True(actualComplete, $"The path data {FuzzAssert.Format(expected)} is rewritten with an error: {FuzzAssert.Format(actual)}");
        var expectedSegments = GetAbsoluteSegments(expectedCommands);
        var actualSegments = GetAbsoluteSegments(actualCommands);
        var values = expectedSegments.Concat(actualSegments).SelectMany(segment => segment.Values).ToList();

        // The geometry of coordinates that overflow is not compared
        if (!values.TrueForAll(value => double.IsFinite(value) && Math.Abs(value) < 1e30))
            return;

        var magnitude = values.Aggregate(1d, (max, value) => Math.Max(max, Math.Abs(value)));
        var coordinateTolerance = (Math.Max(expectedSegments.Count, actualSegments.Count) + 2) * 2.4e-7 * magnitude;
        var arcTolerance = Math.Max(GetArcsTolerance(expectedSegments, coordinateTolerance), GetArcsTolerance(actualSegments, coordinateTolerance));
        var expectedSubpaths = GetSubpathsWithLength(expectedSegments);
        var actualSubpaths = GetSubpathsWithLength(actualSegments);
        // Several pairs of subpaths can match when they are short, so the search goes back to the other choices when it fails
        string? firstDifference = null;
        var visited = new HashSet<(int Expected, int Actual)>();
        var pending = new Stack<(int Expected, int Actual)>();
        pending.Push((0, 0));
        var isSame = false;
        while (pending.TryPop(out var position))
        {
            if (!visited.Add(position))
                continue;

            var (expectedIndex, actualIndex) = position;
            if (expectedIndex == expectedSubpaths.Count && actualIndex == actualSubpaths.Count)
            {
                isSame = true;
                break;
            }

            var expectedSubpath = expectedIndex < expectedSubpaths.Count ? expectedSubpaths[expectedIndex] : default;
            var actualSubpath = actualIndex < actualSubpaths.Count ? actualSubpaths[actualIndex] : default;
            if (IsNegligible(actualSubpath.Geometry))
            {
                pending.Push((expectedIndex, actualIndex + 1));
            }

            if (IsNegligible(expectedSubpath.Geometry))
            {
                pending.Push((expectedIndex + 1, actualIndex));
            }

            if (GetDifference(expectedSubpath, actualSubpath) is { } difference)
            {
                firstDifference ??= $"subpath {expectedIndex.ToString(CultureInfo.InvariantCulture)}: {difference}";
            }
            else
            {
                pending.Push((expectedIndex + 1, actualIndex + 1));
            }
        }

        FuzzAssert.True(isSame, $"The path data {FuzzAssert.Format(expected)} is rewritten with another geometry: {FuzzAssert.Format(actual)} ({firstDifference})");

        // A subpath that is shorter than the error of its points can have no length once its coordinates are rounded (v500v50v5 and
        // v555 at y=11217141760, where the single-precision numbers are multiples of 1024)
        bool IsNegligible(SvgPathGeometry? geometry) => geometry is not null && geometry.TotalLength <= coordinateTolerance;

        string? GetDifference((SvgPathGeometry? Geometry, bool Closed) expectedSubpath, (SvgPathGeometry? Geometry, bool Closed) actualSubpath)
        {
            if (expectedSubpath.Geometry is not { } expectedGeometry || actualSubpath.Geometry is not { } actualGeometry)
                return $"{expectedSubpaths.Count} subpaths, then {actualSubpaths.Count}";

            if (expectedSubpath.Closed != actualSubpath.Closed)
                return $"closed: {expectedSubpath.Closed}, then {actualSubpath.Closed}";

            // The length of a curve is approximated within a relative error of 1e-5
            var length = Math.Max(expectedGeometry.TotalLength, actualGeometry.TotalLength);
            var lengthTolerance = (1e-5 * Math.Max(1, length)) + (4 * coordinateTolerance) + arcTolerance;
            if (!(Math.Abs(expectedGeometry.TotalLength - actualGeometry.TotalLength) <= lengthTolerance))
                return $"length {expectedGeometry.TotalLength.ToString(CultureInfo.InvariantCulture)} != {actualGeometry.TotalLength.ToString(CultureInfo.InvariantCulture)}";

            var commonLength = Math.Min(expectedGeometry.TotalLength, actualGeometry.TotalLength);
            for (var k = 0; k <= 16; k++)
            {
                var distance = commonLength * k / 16;
                var expectedPoint = expectedGeometry.GetPointAtLength(distance);
                var actualPoint = actualGeometry.GetPointAtLength(distance);
                if (!((expectedPoint - actualPoint).Length <= (2 * lengthTolerance) + coordinateTolerance))
                    return $"the point at {distance.ToString(CultureInfo.InvariantCulture)} is {FormatPoint(actualPoint)} instead of {FormatPoint(expectedPoint)}";
            }

            return null;
        }

        // The error of the length of the arcs whose radii are scaled up: at most the one of the circumference of an ellipse. An arc
        // with a radius smaller than the error of its ends can be any part of its ellipse, or not be drawn when its ends are equal.
        static double GetArcsTolerance(List<(char Type, double[] Values)> segments, double error)
        {
            var result = 0d;
            SvgPathData.SvgPoint current = default, start = default;
            foreach (var (type, values) in segments)
            {
                if (type == 'Z')
                {
                    current = start;
                    continue;
                }

                var end = new SvgPathData.SvgPoint(values[^2], values[^1]);
                if (type == 'A' && Math.Min(Math.Abs(values[0]), Math.Abs(values[1])) is > 0 and var minRadius && minRadius <= error)
                {
                    result += 2 * Math.PI * Math.Max(Math.Abs(values[0]), Math.Abs(values[1]));
                }

                if (type == 'A' && SvgPathData.SvgArc.TryCreate(current, values[0], values[1], values[2], values[3] != 0, values[4] != 0, end, out var arc))
                {
                    result += 2 * Math.PI * GetScaledArcError(arc, values, current, end, error);
                }

                current = end;
                if (type == 'M')
                {
                    start = end;
                }
            }

            return result;
        }

        static string FormatPoint(SvgPathData.SvgPoint point) => point.X.ToString("R", CultureInfo.InvariantCulture) + " " + point.Y.ToString("R", CultureInfo.InvariantCulture);

        // The subpaths that have a length, as the geometry of a path that starts with a moveto; a subpath ends at a moveto or
        // at a closepath (the segments that follow a closepath start a subpath at the same point)
        static List<(SvgPathGeometry Geometry, bool Closed)> GetSubpathsWithLength(List<(char Type, double[] Values)> segments)
        {
            var result = new List<(SvgPathGeometry Geometry, bool Closed)>();
            StringBuilder? subpath = null;
            double startX = 0, startY = 0;
            foreach (var (type, values) in segments)
            {
                switch (type)
                {
                    case 'M':
                        Flush(closed: false);
                        (startX, startY) = (values[0], values[1]);
                        break;

                    case 'Z':
                        subpath ??= Start();
                        subpath.Append('Z');
                        Flush(closed: true);
                        break;

                    default:
                        subpath ??= Start();
                        subpath.Append(type);
                        foreach (var value in values)
                        {
                            subpath.Append(' ').Append(value.ToString("R", CultureInfo.InvariantCulture));
                        }

                        break;
                }
            }

            Flush(closed: false);
            return result;

            StringBuilder Start() => new StringBuilder("M ").Append(startX.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(startY.ToString("R", CultureInfo.InvariantCulture)).Append(' ');

            void Flush(bool closed)
            {
                if (subpath is not null)
                {
                    var geometry = new SvgPathGeometry(SvgPathData.Parse(subpath.ToString(), out _));
                    if (geometry.TotalLength > 0)
                    {
                        result.Add((geometry, closed));
                    }
                }

                subpath = null;
            }
        }
    }

    /// <summary>Checks that two path data have the same vertices: the same number of segments, with the same end points up to a maximum error along each axis.</summary>
    private static void AssertSameVertices(string expected, string actual, double maxError = 0)
    {
        var expectedSegments = GetAbsoluteSegments(SvgPathData.Parse(expected, out _));
        var actualSegments = GetAbsoluteSegments(SvgPathData.Parse(actual, out _));
        FuzzAssert.Equal(expectedSegments.Count, actualSegments.Count, $"The path data {FuzzAssert.Format(expected)} is rewritten with other vertices: {FuzzAssert.Format(actual)}");
        var magnitude = expectedSegments.Concat(actualSegments).SelectMany(segment => segment.Values).Where(double.IsFinite).Aggregate(1d, (max, value) => Math.Max(max, Math.Abs(value)));
        for (var i = 0; i < expectedSegments.Count; i++)
        {
            var (expectedType, expectedValues) = expectedSegments[i];
            var (actualType, actualValues) = actualSegments[i];
            FuzzAssert.Equal(expectedType is 'M' or 'Z' ? expectedType : '-', actualType is 'M' or 'Z' ? actualType : '-', $"The vertex {i.ToString(CultureInfo.InvariantCulture)} of {FuzzAssert.Format(expected)} is rewritten: {FuzzAssert.Format(actual)}");
            if (expectedType != 'Z')
            {
                var tolerance = maxError + ((i + 2) * 2.4e-7 * magnitude);
                for (var j = 1; j <= 2; j++)
                {
                    FuzzAssert.True(!double.IsFinite(expectedValues[^j]) || Math.Abs(expectedValues[^j] - actualValues[^j]) <= tolerance,
                        $"The vertex {i.ToString(CultureInfo.InvariantCulture)} of {FuzzAssert.Format(expected)} is moved: {FuzzAssert.Format(actual)}");
                }
            }
        }
    }

    /// <summary>
    /// Returns the segments of path data in absolute coordinates, with the control points of the smooth curves: a moveto, a
    /// lineto (L, H and V), a cubic curve (C and S), a quadratic curve (Q and T), an arc (its radii, its rotation and its flags,
    /// then its end point) and a closepath.
    /// </summary>
    private static List<(char Type, double[] Values)> GetAbsoluteSegments(List<SvgPathCommand> commands)
    {
        var result = new List<(char Type, double[] Values)>(commands.Count);
        double x = 0, y = 0, controlX = 0, controlY = 0;
        var previousType = '\0';
        foreach (var command in SvgPathData.ToAbsolute(commands))
        {
            var values = command.Values;
            var (reflectionX, reflectionY) = (previousType, command.Type) switch
            {
                ('C' or 'S', 'S') or ('Q' or 'T', 'T') => ((2 * x) - controlX, (2 * y) - controlY),
                _ => (x, y),
            };

            switch (command.Type)
            {
                case 'M':
                case 'L':
                    result.Add((command.Type, [values[0], values[1]]));
                    break;
                case 'H':
                    result.Add(('L', [values[0], y]));
                    break;
                case 'V':
                    result.Add(('L', [x, values[0]]));
                    break;
                case 'C':
                    result.Add(('C', [values[0], values[1], values[2], values[3], values[4], values[5]]));
                    break;
                case 'S':
                    result.Add(('C', [reflectionX, reflectionY, values[0], values[1], values[2], values[3]]));
                    break;
                case 'Q':
                    result.Add(('Q', [values[0], values[1], values[2], values[3]]));
                    break;
                case 'T':
                    result.Add(('Q', [reflectionX, reflectionY, values[0], values[1]]));
                    break;
                case 'A':
                    result.Add(('A', [values[0], values[1], values[2], values[3] != 0 ? 1 : 0, values[4] != 0 ? 1 : 0, values[5], values[6]]));
                    break;
                default:
                    result.Add(('Z', []));
                    break;
            }

            var segment = result[^1].Values;
            (controlX, controlY) = result[^1].Type switch
            {
                'C' => (segment[2], segment[3]),
                'Q' => (segment[0], segment[1]),
                _ => (x, y),
            };

            if (command.Type == 'Z')
            {
                var start = result.FindLast(s => s.Type == 'M').Values;
                (x, y) = start is null ? (0d, 0d) : (start[0], start[1]);
            }
            else
            {
                (x, y) = (segment[^2], segment[^1]);
            }

            previousType = result[^1].Type == 'C' ? 'C' : result[^1].Type == 'Q' ? 'Q' : command.Type;
        }

        return result;
    }

    private static bool AreClose(double expected, double actual, double relativeTolerance)
    {
        if (!double.IsFinite(expected) || !double.IsFinite(actual))
            return expected.Equals(actual);

        return Math.Abs(expected - actual) <= relativeTolerance * Math.Max(1, Math.Max(Math.Abs(expected), Math.Abs(actual)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgMinifySeeds()
    {
        string[] documents =
        [
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><!-- Generator --><svg xmlns=\"http://www.w3.org/2000/svg\"><!-- a --><rect width=\"1\" height=\"1\"/></svg>",
            "<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\"><svg xmlns=\"http://www.w3.org/2000/svg\"/>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\">\n  <g fill=\"red\">\n    <rect width=\"1\" height=\"1\" fill=\"red\"/>\n  </g>\n  <text> a  <tspan> b </tspan> </text>\n</svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\" xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\" inkscape:version=\"1.0\"><sodipodi:namedview pagecolor=\"#fff\"/><metadata>m</metadata><g inkscape:label=\"Layer 1\"><rect width=\"1\" height=\"1\"/></g></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><defs/><g/><switch><g/></switch><use xlink:href=\"#a\"/></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M 12 2 C 6.48 2 2 6.48 2 12 S 6.48 22 12 22 S 22 17.52 22 12 S 17.52 2 12 2 Z\" fill=\"#000000\"/></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><g transform=\"matrix(1 0 0 1 10 20) scale(2, 2)\"><polygon points=\"0.0,0.0 10,0 10,10\" stroke-dasharray=\"1.0, 2.0\"/></g></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\" preserveAspectRatio=\"xMidYMid meet\" xml:space=\"preserve\"><line x1=\"0\" y1=\"0\" x2=\"10\" y2=\"0\" stroke=\"rgb(255, 0, 0)\" opacity=\"1\"/><linearGradient id=\"a\" gradientUnits=\"objectBoundingBox\" x1=\"0\" x2=\"100%\"/></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><style>.a{fill:blue} [opacity]{fill:red} g:first-child{fill:red}</style><g fill=\"red\"><rect class=\"a\" width=\"1\" height=\"1\" fill=\"red\" opacity=\"1\"/></g></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><style><![CDATA[a>b{fill:red}]]></style><text font-family='\"A B\", serif'>a &amp; b &lt; c &gt; d</text></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><foreignObject width=\"1\" height=\"1\"><div xmlns=\"http://www.w3.org/1999/xhtml\"> a <!-- b --> </div></foreignObject></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M 0 0 Q 10 10 20 0 T 40 0 A 10 10 0 0 1 60 0 L 60 0 Z m 5 5 h 10 v 10\"><animate attributeName=\"d\" values=\"M0 0\"/></path></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M 0 0 L 5 0 L 10 0 C 12 0 18 0 20 0 L 20 10 L 0 0 Z M 0 0 L 0 -10 M 5 5\"/><path d=\"M 0 0 C 10 10 20 10 30 0 S 50 -10 60 0 A 0 5 0 0 1 70 0\"/></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><marker id=\"m\"/><path d=\"M 0 0 L 5 0 L 10 0 L 10 0 C 12 0 18 0 20 0\" marker-mid=\"url(#m)\"/></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><style>[fill=\"#ff0000\"]{stroke:blue} text::after{content:attr(x)}</style><rect width=\"10.0\" height=\"10\" fill=\"#ff0000\"/><text x=\"1.0\">a</text></svg>",
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\">\n<style>rect:nth-child(4){fill:red} g:empty+rect{fill:blue}</style>\n<metadata/><sodipodi:namedview/>\n<g> </g><rect width=\"10\" height=\"10\"/>\n</svg>",
        ];

        for (var i = 0; i < documents.Length; i++)
        {
            yield return ("svg-minify-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(documents[i]));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgMinifyHtmlSeeds()
    {
        string[] documents =
        [
            "<p>a<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 24.0 24.0\">\n  <path d=\"M 2.0 2.0 L 22.0 2.0\" fill=\"#ff0000\"/>\n</svg>",
            "<svg>\n <g>\n  <rect width=\"10.0\"></rect>\n </g>\n</svg><svg><g></g></svg>",
            "<svg><use xlink:href=#a /><a href=\"/\"></a><rect x=\"1\" y=\"1\"/><circle r=\"1.50\" fill=\"none\"/></svg>",
            "<svg><g fill=\"red\"><rect fill=\"red\" opacity=\"1\"/></g><metadata>m</metadata><!-- c --><rect/></svg>",
            "<svg><text> a  b &lt; c </text><title></title><desc> d </desc><foreignObject><svg></svg></foreignObject><foreignObject><p>a</p></foreignObject></svg>",
            "<svg xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\" xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\" inkscape:version=\"1.3\"><sodipodi:namedview pagecolor=\"#fff\"><path d=\"M0 0\"/></sodipodi:namedview><g inkscape:label=\"Layer\"><rect width=\"10\"/></g></svg>",
            "<svg xmlns:a=\"urn:a\"><rect a:b=\"1\" c:d=\"1\"/><a:e/></svg>",
            "<link rel=stylesheet href=a.css><svg><metadata></metadata><path d=\"M 0 0 L 10 0\"/></svg>",
            "<style>li+li{color:red} [fill=\"#ff0000\"]{stroke:blue}</style><svg><metadata></metadata><rect fill=\"#ff0000\" stroke=\"#0000ff\"/></svg>",
            "<svg><path d=\"M 0 0 L 10 0\"><animate attributeName=\"d\" to=\"M 0 0 L 20 0\"/></path><style>rect > a { fill : #ff0000 }</style><rect style=\"fill : #ff0000\"/></svg>",
            "<math><annotation-xml encoding=\"image/svg+xml\"><svg><rect/></svg></annotation-xml></math><table><svg><rect/></svg></table><template><svg><g></g></svg></template>",
        ];

        for (var i = 0; i < documents.Length; i++)
        {
            yield return ("svg-minify-html-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(documents[i]));
        }

        foreach (var seed in GetSvgMinifySeeds())
        {
            yield return seed;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgMinifyValueSeeds()
    {
        (byte Kind, string Value)[] values =
        [
            (0, "M 10,10 l 5,5 5,5"), (0, "m 10 10 20 0 0 20 z m 5 5 h 10"), (0, "M 0 0 L 10 0 L 10 10 Z L 20 20"), (0, "M 0 0 Q 10 10 20 0 Q 30 -10 40 0"),
            (0, "M 0 0 C 10 0 20 10 20 20 S 30 40 40 40"), (0, "M 0 0 a 1 1 0 0 0 10 10"), (0, "M0 0a1 1 0 0010 10"), (0, "M 1E+02 0.0 L 2.50e1 -3"),
            (0, "M 0.1234567890123456789012345678901234567890123 0 L 1 1"), (0, "M 0.1 0.2 L 0.30000000000000004 0.2"), (0, "M 0 0, L 10 10"),
            (1, "translate(10 20) , scale(2)"), (1, "matrix(2 0 0 2 0 0)"), (1, "matrix(1,0,0,1,0,0)"), (1, "skewX(10.0) rotate(30, 1, 2)"), (1, "translate(-1 -2)"),
            (2, "0, 0, 100, 100"), (2, " 1  2 "), (2, "0.50 1.0"), (2, "1,,2"),
            (3, "10.0px"), (3, "1.50em"), (3, "50.0%"), (3, "1000.0"), (3, "0.00012"), (3, "-0.0"), (3, "1.0, 2.0"), (3, "1.0  2.0"),
            (4, "#FF0000"), (4, "#aabbcc"), (4, "WHITE"), (4, "rgb(255,255,255)"), (4, "rgb(0 0 255)"), (4, "rgb(256,0,0)"),
            (5, "M 0 0 C 2 0 8 0 10 0"), (5, "M 0 0 C 6 0 4 0 10 0"), (5, "M 0 0 C 15 0 -5 0 10 0"), (5, "M 0 0 Q 5 5 10 10"), (5, "M 0 0 C 10 10 20 10 30 0"),
            (5, "M 0 0 A 0 5 0 0 1 10 0"), (5, "M 0 0 L 10 0 A 5 5 0 0 1 10 0"), (5, "M 0 0 L 5 0 L 10 0 l 5 0"), (5, "M 0 0 L 10 0 L 5 0"), (5, "M 0 0 L 0 0 L 10 0"),
            (5, "M 0 0 L 0 0 Z M 5 5 L 10 10"), (5, "M 0 0 L 10 0 L 10 10 L 0 0 Z"), (5, "M 0 0 L 10 0 L 10 10 Z M 0 0 L -10 0"), (5, "M 0 0 L 10 0 Z M 0 0 Z"),
            (5, "M 0 0 M 10 10 L 20 20"), (5, "M 0 0 L 10 10 M 20 20"), (5, "M 0 0 C 2 0 8 0 10 0 S 20 10 20 20"), (5, "M 0 0 L 3e38 0 l 3e38 0"),
            (6, "M 0 0 C 2 0 8 0 10 0 L 20 0"), (6, "M 0 0 C 10 10 20 10 30 0"), (6, "M 0 0 L 0 0 L 10 0"), (6, "M 0 0 L 10 0 L 10 10 L 0 0 Z"), (6, "M 0 0 M 10 10"),
            (7, "M 0.123456 0.654321 L 10.987654 20.123456"), (7 + (2 * SvgMinifyValueKinds), "M 0 0 l 0.333333 1 l 0.333333 1 l 0.333334 1"), (7 + SvgMinifyValueKinds, "M -0.25 0 h 1 h 1"),
            (7 + SvgMinifyValueKinds, "M 0 0 C 1.111 2.222 3.333 4.444 5.555 5.555 S 7.777 8.888 9.999 9.999"), (7 + SvgMinifyValueKinds, "M 0 0 Q 1.111 2.222 3.333 3.333 T 6.666 6.666"),
            (7 + (2 * SvgMinifyValueKinds), "M 10 5 A 5 5 0 1 1 10 4.9999 Z"), (7 + (2 * SvgMinifyValueKinds), "M 0 0 A 100.004 100.004 0 0 1 199.996 0"), (7, "M 0 0 A 100.5 100.5 0 0 1 200 0"),
            (7, "m9.995 35 a18 18 45.5 0 0 -26.5 -24.04 h8 h29"), (7 + (2 * SvgMinifyValueKinds), "M 0.123456 0 V 5 A 100.004 100.004 0 0 1 199.996 5 L 200.123456 10.123456"),
            (8 + (2 * SvgMinifyValueKinds), "M 0 0 L 5 0.001 L 10 0"), (8 + SvgMinifyValueKinds, "M 0 0 C 1.04 0.02 3.01 0 4.04 0"), (9 + SvgMinifyValueKinds, "M 0 0 C 1.04 0.02 3.01 0 4.04 0 L 8 0.01"),
            (10 + (3 * SvgMinifyValueKinds), "matrix(0.70710678 0.70710678 -0.70710678 0.70710678 10.123456 0)"), (10 + SvgMinifyValueKinds, "scale(0.0001) rotate(45.00001 0.00001 0)"),
            (11 + (2 * SvgMinifyValueKinds), "0.001,0 1.23456,-1.235 1,1"), (12 + (2 * SvgMinifyValueKinds), "1.23456px"), (12 + SvgMinifyValueKinds, "0.001, 1.23456em"),
        ];

        for (var i = 0; i < values.Length; i++)
        {
            yield return ("svg-minify-value-" + i.ToString(CultureInfo.InvariantCulture), [values[i].Kind, .. Encoding.UTF8.GetBytes(values[i].Value)]);
        }
    }
}
