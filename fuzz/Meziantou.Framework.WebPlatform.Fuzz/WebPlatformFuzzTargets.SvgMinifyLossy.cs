using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;
using Meziantou.Framework.WebPlatform.Svg;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of the options of the SVG minifier that are not set by default (<see cref="SvgMinifyFormatter.Precision"/>,
/// <see cref="SvgMinifyFormatter.ConvertShapesToPaths"/>...): the input is an SVG document or an HTML document. The markup
/// minified with all the options is well-formed and is minified to itself, the shapes converted to paths and merged draw the
/// same subpaths in the same order, and the references resolve to the same elements when the identifiers are renamed.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private static readonly SvgMinifyFormatter SvgLossyMinifier = new()
    {
        Precision = 2,
        TransformPrecision = 4,
        ConvertShapesToPaths = true,
        MergePaths = true,
        ShortenIdentifiers = true,
        RemoveTitles = true,
        RemoveDescriptions = true,
    };

    /// <summary>Changes the elements that draw the geometry, but not the geometry.</summary>
    private static readonly SvgMinifyFormatter SvgPathMinifier = new() { ConvertShapesToPaths = true, MergePaths = true };

    /// <summary>Keeps all the elements, so the ones of the minified document are the ones of the document.</summary>
    private static readonly SvgMinifyFormatter SvgStructureMinifier = new() { RemoveMetadata = false, RemoveEditorData = false, RemoveEmptyContainers = false, RemoveDefaultAttributes = false };

    /// <summary>Converts the shapes to paths with the largest errors, and keeps all the elements.</summary>
    private static readonly SvgMinifyFormatter SvgRoundedPathMinifier = new() { RemoveMetadata = false, RemoveEditorData = false, RemoveEmptyContainers = false, RemoveDefaultAttributes = false, ConvertShapesToPaths = true, Precision = 0 };

    /// <summary>Changes the identifiers, and removes the metadata that no reference needs.</summary>
    private static readonly SvgMinifyFormatter SvgIdentifierMinifier = new() { RemoveEmptyContainers = false, RemoveDefaultAttributes = false, ShortenIdentifiers = true };

    private static readonly HtmlMinifyFormatter HtmlSvgLossyMinifier = new() { SvgElementFormatter = SvgLossyMinifier };

    private static readonly HtmlMinifyFormatter HtmlSvgPathMinifier = new() { SvgElementFormatter = SvgPathMinifier };

    private static readonly HtmlMinifyFormatter HtmlSvgStructureMinifier = new() { SvgElementFormatter = SvgStructureMinifier };

    private static readonly HtmlMinifyFormatter HtmlSvgIdentifierMinifier = new() { SvgElementFormatter = SvgIdentifierMinifier };

    /// <summary>The attribute that identifies an element in the minified documents, whatever the elements that are removed.</summary>
    private const string ElementMarkerAttribute = "data-element";

    /// <summary>The maximum error of the end points of rounded path data, in units of the last digit: a point can be rounded to more digits, then to one digit less each time (0.5 + 0.05 + 0.005...).</summary>
    private const double MaxEndPointError = 0.5556;

    private static string[] SvgMinifyLossyTokens =>
    [
        .. SvgMinifyHtmlTokens, "id=\"first\"", "id=\"b\"", "href=\"#first\"", "fill=\"url(#first)\"", "style=\"clip-path:url('#first')\"", "aria-labelledby=\"a first\"",
        "begin=\"first.end+1s\"", "#first{fill:red}", "clipPathUnits=\"objectBoundingBox\"", "gradientUnits=\"userSpaceOnUse\"", "stroke-linejoin=\"round\"", "<polyline points=\"",
        "<clipPath ", "<rect width=\"4\" height=\"4\"/>", "<path d=\"M0 0H4V4z\"/>", "<use href=\"#first\" fill=\"url(#b)\"/>", "onclick=\"a\"", "<script>", "</script>", "1.23456", "0.005", "-.125",
    ];

    /// <summary>Minifies an SVG document with the options that are not set by default, and checks the minified markup.</summary>
    public static void SvgMinifyLossy(string input)
    {
        var document = new DomParser().ParseFromString(input, DomParserSupportedType.ImageSvgXml);
        var minified = document.ToXml(SvgLossyMinifier);
        if (!IsWellFormedXml(input))
            return;

        FuzzAssert.True(IsWellFormedXml(minified), $"The minified markup of {FuzzAssert.Format(input)} is not well-formed: {FuzzAssert.Format(minified)}");
        FuzzAssert.Equal(minified, Parse(minified).ToXml(SvgLossyMinifier), $"The minified markup of {FuzzAssert.Format(input)} is minified again");

        var paths = document.ToXml(SvgPathMinifier);
        FuzzAssert.Equal(paths, Parse(paths).ToXml(SvgPathMinifier), $"The markup of {FuzzAssert.Format(input)} with merged paths is minified again");
        var reference = Parse(document.ToXml(SvgMinifier));
        AssertSameShapes(reference, Parse(paths), input, paths);
        AssertSameReusedShapes(reference, Parse(paths), input, paths);

        var rounded = document.ToXml(SvgRoundedPathMinifier);
        AssertRenderedRectangles(Parse(document.ToXml(SvgStructureMinifier)), Parse(rounded), input, rounded);

        MarkElements(document);
        var identifiers = document.ToXml(SvgIdentifierMinifier);
        AssertSameReferences(Parse(document.ToXml(SvgStructureMinifier)), Parse(identifiers), input, identifiers);

        static Document Parse(string markup) => new DomParser().ParseFromString(markup, DomParserSupportedType.ImageSvgXml);
    }

    /// <summary>Minifies an HTML document with the options of the SVG content that are not set by default, and checks the minified markup.</summary>
    public static void SvgMinifyHtmlLossy(string input)
    {
        var document = HtmlDocumentParser.ParseDocument(input);
        var minified = document.ToHtml(HtmlSvgLossyMinifier);

        // The checks are skipped when the HTML minifier does not give the same markup after a round trip (see SvgMinifyHtml)
        var referenceMarkup = document.ToHtml(HtmlMinifier);
        if (HtmlDocumentParser.ParseDocument(referenceMarkup).ToHtml(HtmlMinifier) != referenceMarkup)
            return;

        FuzzAssert.Equal(minified, HtmlDocumentParser.ParseDocument(minified).ToHtml(HtmlSvgLossyMinifier), $"The minified markup of {FuzzAssert.Format(input)} is minified again");

        var paths = document.ToHtml(HtmlSvgPathMinifier);
        var reference = HtmlDocumentParser.ParseDocument(document.ToHtml(HtmlSvgMinifier));
        AssertSameShapes(reference, HtmlDocumentParser.ParseDocument(paths), input, paths);
        AssertSameReusedShapes(reference, HtmlDocumentParser.ParseDocument(paths), input, paths);

        MarkElements(document);
        var identifiers = document.ToHtml(HtmlSvgIdentifierMinifier);
        AssertSameReferences(HtmlDocumentParser.ParseDocument(document.ToHtml(HtmlSvgStructureMinifier)), HtmlDocumentParser.ParseDocument(identifiers), input, identifiers);
    }

    /// <summary>Checks that the paths and the shapes that can be converted to paths draw the same subpaths, in the order of the document.</summary>
    private static void AssertSameShapes(Document expected, Document actual, string input, string minified)
    {
        var expectedPathData = GetShapes(expected);
        var actualPathData = GetShapes(actual);
        FuzzAssert.Equal(expectedPathData.Length is 0, actualPathData.Length is 0, $"The shapes of {FuzzAssert.Format(input)} are removed: {FuzzAssert.Format(minified)}");
        AssertSamePathGeometry(expectedPathData, actualPathData);

        static string GetShapes(Document document)
        {
            var builder = new StringBuilder();
            foreach (var element in document.GetElementsByTagNameNS(Namespaces.Svg, "*"))
            {
                var commands = element.LocalName == "path" ? SvgPathData.Parse(element.GetAttribute("d") ?? "", out _) : GetShapeCommands(element);

                // The segments before the error of a path, in absolute coordinates
                foreach (var (type, values) in GetAbsoluteSegments(commands))
                {
                    builder.Append(type);
                    foreach (var value in values)
                    {
                        builder.Append(' ').Append(value.ToString("R", CultureInfo.InvariantCulture));
                    }
                }
            }

            return builder.ToString();
        }

        // The equivalent path of a shape that the minifier can convert, or no command
        static List<SvgPathCommand> GetShapeCommands(Element element)
        {
            switch (element.LocalName)
            {
                case "rect" when Number("width") is > 0 and var width && Number("height") is > 0 and var height && Number("rx") is 0 && Number("ry") is 0 && Number("x") is { } x && Number("y") is { } y:
                    return Parse([x, y, x + width, y, x + width, y + height, x, y + height], closed: true);

                case "line" when Number("x1") is { } x1 && Number("y1") is { } y1 && Number("x2") is { } x2 && Number("y2") is { } y2:
                    return Parse([x1, y1, x2, y2], closed: false);

                case "polyline" or "polygon" when SvgParsing.TryParseNumberList(element.GetAttribute("points") ?? "", out var points) && points.Count >= 4 && points.Count % 2 == 0:
                    return Parse(points.ConvertAll(point => (double)point), closed: element.LocalName == "polygon");

                default:
                    return [];
            }

            double? Number(string name)
            {
                var value = (element.GetAttribute(name) ?? "0").Trim(' ', '\t', '\n', '\f', '\r');
                var position = 0;
                return SvgParsing.TryParseNumber(value, ref position, out var number) && (position == value.Length || value[position..].Equals("px", StringComparison.OrdinalIgnoreCase)) ? (float)number : null;
            }

            static List<SvgPathCommand> Parse(List<double> points, bool closed)
                => SvgPathData.Parse("M" + string.Join(' ', points.Select(point => point.ToString("R", CultureInfo.InvariantCulture))) + (closed ? "Z" : ""), out _);
        }
    }

    /// <summary>Checks that each <c>use</c> element draws as many shapes: it can give them a paint that depends on the box of each one, so they are not merged.</summary>
    private static void AssertSameReusedShapes(Document expected, Document actual, string input, string minified)
    {
        var expectedCounts = CountReusedShapes(expected);
        var actualCounts = CountReusedShapes(actual);
        FuzzAssert.True(expectedCounts.SequenceEqual(actualCounts), $"The shapes of {FuzzAssert.Format(input)} that a use element draws are merged: {FuzzAssert.Format(minified)}");

        static List<int> CountReusedShapes(Document document)
        {
            var counts = new Dictionary<Element, int>(ReferenceEqualityComparer.Instance);
            var result = new List<int>();
            foreach (var use in document.GetElementsByTagNameNS(Namespaces.Svg, "use"))
            {
                // (a reference to an element that is not an SVG element is invalid, the use element draws nothing:
                // https://svgwg.org/svg2-draft/struct.html#UseElement)
                if ((use.GetAttribute("href") ?? use.GetAttribute("xlink:href"))?.Trim(' ', '\t', '\n', '\f', '\r') is not ['#', _, ..] href || document.GetElementById(href[1..]) is not { NamespaceUri: Namespaces.Svg } target)
                    continue;

                if (!counts.TryGetValue(target, out var count))
                {
                    count = target.GetElementsByTagNameNS(Namespaces.Svg, "*").Count(element => element.LocalName is "path" or "rect" or "line" or "polyline" or "polygon");
                    counts.Add(target, count);
                }

                result.Add(count);
            }

            return result;
        }
    }

    /// <summary>Checks that the rectangles converted to rounded paths still have a width and a height.</summary>
    private static void AssertRenderedRectangles(Document expected, Document actual, string input, string minified)
    {
        var expectedElements = expected.GetElementsByTagName("*").ToList();
        var actualElements = actual.GetElementsByTagName("*").ToList();
        FuzzAssert.Equal(expectedElements.Count, actualElements.Count, $"The elements of {FuzzAssert.Format(input)} changed: {FuzzAssert.Format(minified)}");
        for (var i = 0; i < expectedElements.Count; i++)
        {
            if (expectedElements[i] is not { NamespaceUri: Namespaces.Svg, LocalName: "rect" } || actualElements[i].LocalName != "path")
                continue;

            var points = GetAbsoluteSegments(SvgPathData.Parse(actualElements[i].GetAttribute("d") ?? "", out _)).Where(segment => segment.Values.Length == 2).ToList();
            FuzzAssert.True(points.Select(point => point.Values[0]).Distinct().Count() > 1 && points.Select(point => point.Values[1]).Distinct().Count() > 1,
                $"A rectangle of {FuzzAssert.Format(input)} is rounded to a path without width or height: {FuzzAssert.Format(minified)}");
        }
    }

    /// <summary>Gives a number to the elements of a document, for <see cref="AssertSameReferences"/>.</summary>
    private static void MarkElements(Document document)
    {
        var index = 0;
        foreach (var element in document.GetElementsByTagName("*").ToList())
        {
            element.SetAttribute(ElementMarkerAttribute, index.ToString(CultureInfo.InvariantCulture));
            index++;
        }
    }

    /// <summary>
    /// Checks that each reference of a document (<c>href</c>, <c>url()</c>, lists of identifiers, timing of the animations)
    /// resolves to the same element when the elements have other identifiers, and that the only elements removed are the
    /// metadata and the elements of the editors. The elements are numbered by <see cref="MarkElements"/>.
    /// </summary>
    private static void AssertSameReferences(Document expected, Document actual, string input, string minified)
    {
        var expectedElements = expected.GetElementsByTagName("*").Where(element => element.HasAttribute(ElementMarkerAttribute)).ToList();
        var actualElements = new Dictionary<string, Element>(StringComparer.Ordinal);
        foreach (var element in actual.GetElementsByTagName("*"))
        {
            if (element.GetAttribute(ElementMarkerAttribute) is { } marker)
            {
                actualElements.TryAdd(marker, element);
            }
        }

        var keptElements = expectedElements.Select(element => element.GetAttribute(ElementMarkerAttribute)!).Distinct(StringComparer.Ordinal).Where(actualElements.ContainsKey);
        FuzzAssert.True(keptElements.SequenceEqual(actualElements.Keys, StringComparer.Ordinal), $"The elements of {FuzzAssert.Format(input)} are in another order: {FuzzAssert.Format(minified)}");
        foreach (var expectedElement in expectedElements)
        {
            if (!actualElements.TryGetValue(expectedElement.GetAttribute(ElementMarkerAttribute)!, out var actualElement))
            {
                FuzzAssert.True(IsInRemovableElement(expectedElement), $"An element {expectedElement.LocalName} of {FuzzAssert.Format(input)} is removed: {FuzzAssert.Format(minified)}");
                continue;
            }

            FuzzAssert.Equal(expectedElement.LocalName, actualElement.LocalName, $"The elements of {FuzzAssert.Format(input)} changed: {FuzzAssert.Format(minified)}");
            foreach (var name in expectedElement.GetAttributeNames())
            {
                // The style sheets are not written again: an identifier that they use is kept. The attributes of the editors are
                // removed. xlink:href is not a reference on the HTML elements, such as the content of a title in an HTML document. The
                // value of a namespace declaration (xmlns) is a URI, not a reference.
                // The prefix xlink can also be the one of the namespace of an editor.
                if (name is "id" or "xmlns" || (name.Contains(':', StringComparison.Ordinal) && (name is not "xlink:href" || expectedElement.NamespaceUri != Namespaces.Svg || expectedElement.GetAttributeNode(name)?.NamespaceUri != Namespaces.XLink)))
                    continue;

                var message = $"The attribute {name} of {FuzzAssert.Format(input)} references another element: {FuzzAssert.Format(minified)}";
                var actualValue = actualElement.GetAttribute(name);
                FuzzAssert.True(actualValue is not null, message);
                var expectedReferences = GetReferences(expectedElement, name, expectedElement.GetAttribute(name)!).ToList();
                var actualReferences = GetReferences(actualElement, name, actualValue).ToList();
                FuzzAssert.Equal(expectedReferences.Count, actualReferences.Count, message);
                for (var j = 0; j < expectedReferences.Count; j++)
                {
                    // A reference to the metadata has no effect, so it can be removed, but the reference must not resolve to another element
                    var expectedTarget = expected.GetElementById(expectedReferences[j]);
                    var actualTarget = actual.GetElementById(actualReferences[j]);
                    if (actualTarget is not null || expectedTarget is null || !IsRemovable(expectedTarget))
                    {
                        FuzzAssert.Equal(expectedTarget?.GetAttribute(ElementMarkerAttribute), actualTarget?.GetAttribute(ElementMarkerAttribute), message);
                    }
                }
            }
        }

        static bool IsInRemovableElement(Element element)
        {
            for (Node? node = element; node is Element ancestor; node = node.ParentNode)
            {
                if (IsRemovable(ancestor))
                    return true;
            }

            return false;
        }

        static bool IsRemovable(Element element) => element.NamespaceUri == Namespaces.Svg
            ? element.LocalName == "metadata" || element.LocalName.Contains(':', StringComparison.Ordinal)
            : element.NamespaceUri is { } ns && SvgMinifyFormatter.EditorNamespaces.Contains(ns);

        static IEnumerable<string> GetReferences(Element element, string name, string value)
        {
            var text = value.Trim(' ', '\t', '\n', '\f', '\r');
            if (name is "href" or "xlink:href")
                return GetFragment(text);

            // The timing and the values of the other elements (an unknown element, for example) have no effect
            var isAnimation = element.NamespaceUri == Namespaces.Svg && element.LocalName is "animate" or "set" or "animateColor" or "animateMotion" or "animateTransform" or "discard";
            // (nor has a value without event name: begin="a.")
            if (name is "begin" or "end" && isAnimation)
                return value.Split(';').Where(item => !item.Contains('\\', StringComparison.Ordinal) && item.IndexOf('.', StringComparison.Ordinal) is var dot && dot >= 0 && !string.IsNullOrWhiteSpace(item[(dot + 1)..])).Select(item => item[..item.IndexOf('.', StringComparison.Ordinal)].Trim(' ', '\t', '\n', '\f', '\r'));

            if (name is "values" or "to" or "from" or "by" && isAnimation && element.GetAttribute("attributeName")?.Trim(' ', '\t', '\n', '\f', '\r') is "href" or "xlink:href")
                return value.Split(';').SelectMany(item => GetFragment(item.Trim(' ', '\t', '\n', '\f', '\r')));

            // The ARIA attributes whose value is an ID reference or a list of ID references (https://w3c.github.io/aria/): url(#a) is the identifier "url(#a)"
            if (name is "aria-actions" or "aria-activedescendant" or "aria-controls" or "aria-describedby" or "aria-details" or "aria-errormessage" or "aria-flowto" or "aria-labelledby" or "aria-owns")
                return value.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);

            // The attributes of the HTML elements whose value is an identifier or a list of identifiers (https://html.spec.whatwg.org/multipage/indices.html#attributes-3)
            if (element.NamespaceUri == Namespaces.Html && name is "for" or "form" or "list" or "headers" or "itemref" or "popovertarget" or "commandfor" or "interestfor" or "anchor")
                return value.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);

            return GetUrls(value).SelectMany(GetFragment);
        }

        static IEnumerable<string> GetFragment(string url) => url is ['#', _, ..] ? [Uri.UnescapeDataString(url[1..])] : [];

        static List<string> GetUrls(string value)
        {
            var result = new List<string>();
            var tokenizer = new CssTokenizer(value);
            var isUrlFunction = false;
            while (tokenizer.ConsumeToken() is { Type: not CssTokenType.EndOfFile } token)
            {
                if (token.Type == CssTokenType.Url || (token.Type == CssTokenType.String && isUrlFunction))
                {
                    result.Add(token.Value.Trim(' ', '\t', '\n', '\f', '\r'));
                }

                isUrlFunction = token.Type == CssTokenType.Whitespace ? isUrlFunction : token.Type == CssTokenType.Function && token.Value.Equals("url", StringComparison.OrdinalIgnoreCase);
            }

            return result;
        }
    }

    /// <summary>
    /// Checks that rounded path data has the same segments, whose points moved by at most the error of the rounding: half a
    /// unit of the last digit for the end points (and a bit more for the ones that are rounded several times, see
    /// <see cref="MaxEndPointError"/>), more for the control points (a smooth curve is still one) and for the points of the arcs.
    /// </summary>
    private static void AssertRoundedPathData(string expected, string actual, int precision)
    {
        var expectedSegments = GetAbsoluteSegments(SvgPathData.Parse(expected, out var expectedComplete));
        var actualSegments = GetAbsoluteSegments(SvgPathData.Parse(actual, out var actualComplete));
        FuzzAssert.True(expectedComplete && actualComplete, $"The path data {FuzzAssert.Format(expected)} is rounded with an error: {FuzzAssert.Format(actual)}");
        FuzzAssert.Equal(expectedSegments.Count, actualSegments.Count, $"The path data {FuzzAssert.Format(expected)} is rounded with other segments: {FuzzAssert.Format(actual)}");

        // The renderers add the relative coordinates in single precision
        var values = expectedSegments.Concat(actualSegments).SelectMany(segment => segment.Values).ToList();
        if (!values.TrueForAll(value => double.IsFinite(value) && Math.Abs(value) < 1e30))
            return;

        var unit = Math.Pow(10, -precision);
        var error = (expectedSegments.Count + 2) * 4.8e-7 * values.Aggregate(1d, (max, value) => Math.Max(max, Math.Abs(value)));
        SvgPathData.SvgPoint expectedCurrent = default, actualCurrent = default, expectedStart = default, actualStart = default;
        for (var i = 0; i < expectedSegments.Count; i++)
        {
            var (expectedType, expectedValues) = expectedSegments[i];
            var (actualType, actualValues) = actualSegments[i];
            var message = $"The segment {i.ToString(CultureInfo.InvariantCulture)} of {FuzzAssert.Format(expected)} is rounded to other points: {FuzzAssert.Format(actual)}";
            FuzzAssert.Equal(expectedType, actualType, message);
            if (expectedType == 'Z')
            {
                (expectedCurrent, actualCurrent) = (expectedStart, actualStart);
                continue;
            }

            var firstPoint = expectedType == 'A' ? 5 : 0;
            for (var j = firstPoint; j < expectedValues.Length; j++)
            {
                var maxError = (j >= expectedValues.Length - 2 ? MaxEndPointError : 2) * unit;
                FuzzAssert.True(Math.Abs(expectedValues[j] - actualValues[j]) <= (maxError * 1.0001) + error, message);
            }

            var expectedEnd = new SvgPathData.SvgPoint(expectedValues[^2], expectedValues[^1]);
            var actualEnd = new SvgPathData.SvgPoint(actualValues[^2], actualValues[^1]);

            // The error of the single-precision numbers is multiplied for the arcs that are almost half an ellipse
            if (expectedType == 'A' && error < unit / 1000 && TryCreateArc(expectedCurrent, expectedValues, expectedEnd, out var expectedArc) && TryCreateArc(actualCurrent, actualValues, actualEnd, out var actualArc))
            {
                var maxRadius = Math.Max(expectedArc.RadiusX, expectedArc.RadiusY);
                var tolerance = (6 * unit) + Math.Sqrt(error * Math.Max(1, maxRadius)) + (4 * GetScaledArcError(expectedArc, expectedValues, expectedCurrent, expectedEnd, error));
                for (var k = 0; k <= 10; k++)
                {
                    var expectedPoint = expectedArc.PointAt(expectedArc.StartAngle + (expectedArc.SweepAngle * k / 10));
                    var actualPoint = actualArc.PointAt(actualArc.StartAngle + (actualArc.SweepAngle * k / 10));
                    FuzzAssert.True((expectedPoint - actualPoint).Length <= tolerance, message);
                }
            }

            (expectedCurrent, actualCurrent) = (expectedEnd, actualEnd);
            if (expectedType == 'M')
            {
                (expectedStart, actualStart) = (expectedEnd, actualEnd);
            }
        }

        static bool TryCreateArc(SvgPathData.SvgPoint start, double[] values, SvgPathData.SvgPoint end, out SvgPathData.SvgArc arc)
            => SvgPathData.SvgArc.TryCreate(start, values[0], values[1], values[2], values[3] != 0, values[4] != 0, end, out arc);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgMinifyLossySeeds()
    {
        string[] contents =
        [
            "<title>a</title><desc>b</desc><g><title>c</title></g><path d=\"M 0.12345 0 L 10 10\"><title>d</title></path>",
            "<rect x=\"1.23456\" y=\"0.001\" width=\"10.999\" height=\"0.001\" stroke-width=\"1.004\"/><circle cx=\"1.23456\" r=\"4.5678px\"/><polygon points=\"0.001,0 1.23456,0 1,1\"/>",
            "<rect x=\"1\" y=\"2\" width=\"3\" height=\"4\"/><line x1=\"5\" y1=\"60\" x2=\"10\" y2=\"60\" stroke=\"red\"/><polyline points=\"20,0 30,10 40,0\"/><polygon points=\"20,20 30,30 40,20\"/>",
            "<rect width=\"4\" height=\"4\"/><path d=\"M10 0H14V4z\"/><polygon points=\"20 0 24 0 24 4\"/><path d=\"M22 0H30V4z\"/>",
            "<g stroke=\"red\" stroke-width=\"2\"><path d=\"M0 0H10\"/><path d=\"M15 0H20\"/><path d=\"M40 0H50\"/></g>",
            "<g stroke=\"red\" stroke-width=\"2.004\" stroke-linejoin=\"round\"><path d=\"M0 0H10\"/><path d=\"M12.003 0H20\"/></g>",
            "<style>.a{stroke:red;stroke-width:2}</style><path class=\"a\" d=\"M0 0H10\"/><path class=\"a\" d=\"m15 0h5\"/><path class=\"a\" d=\"M40 0H50\"/>",
            "<linearGradient id=\"first\" gradientUnits=\"userSpaceOnUse\" x2=\"10.12345\"/><rect id=\"unused\" width=\"10\" height=\"10\" fill=\"url(#first)\"/><use href=\"#a\"/>",
            "<clipPath id=\"clip\" clipPathUnits=\"objectBoundingBox\"><path d=\"M.12345 0H1V1z\"/></clipPath><g style=\"fill:red;clip-path:url( '#clip' )\"/><g clip-path='url(\"#clip\")'/>",
            "<title id=\"title\">a</title><desc id=\"desc\">b</desc><g aria-labelledby=\"title desc missing\"/>",
            "<g><animate id=\"first\" attributeName=\"x\" begin=\"0s;last.end+1.5s\"/><animate id=\"last\" attributeName=\"href\" values=\"#first;#last\" begin=\"1.5s; first.end ;click\"/></g>",
            "<style>#first{fill:red}</style><g id=\"first\"/><g id=\"second\"/><use href=\"#first\"/><use href=\"#second\"/><use href=\"#a%20b\"/><g id=\"a b\"/>",
            "<g fill=\"red\"><path id=\"second\" d=\"M0 0H1\" fill=\"red\"/></g><rect width=\"10\" height=\"10\"><animate attributeName=\"width\" to=\"20\"/></rect>",
            "<marker id=\"m\"/><g marker-mid=\"url(#m)\"><rect width=\"10\" height=\"10\"/><polyline points=\"0 0 5 0 10 0\"/></g>",
            "<linearGradient id=\"b\"/><defs><g id=\"first\"><path d=\"M0 0H4V4z\"/><path d=\"M9 0h4v4z\"/></g></defs><use href=\"#first\" fill=\"url(#b)\"/><path d=\"M0 0H4V4z\"/><path d=\"M9 0h4v4z\"/>",
            "<metadata><linearGradient id=\"first\"/><metadata id=\"b\"/></metadata><metadata id=\"a\"/><rect id=\"a\" width=\"2\" height=\"3\" fill=\"url(#first)\"/><use href=\"#a\"/>",
            "<metadata><title><g id=\"first\">t</g></title><path id=\"b\" d=\"M0 0H4\"/></metadata><g aria-labelledby=\"first\"><rect width=\"2\" height=\"3\"/></g>",
            "<rect x=\".5\" y=\"7\" width=\".5\" height=\"10\"/><rect x=\"1.4\" y=\"7\" width=\".1\" height=\"10\"/><rect x=\"1.4\" y=\"1.4\" width=\"1.4\" height=\".05\"/>",
            "<g transform=\"matrix(0.70710678 0.70710678 -0.70710678 0.70710678 10.123456 0) scale(0.00001)\"><path d=\"M 0 0 A 100.004 100.004 0 0 1 199.996 0\"/></g>",
        ];

        for (var i = 0; i < contents.Length; i++)
        {
            yield return ("svg-minify-lossy-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\">" + contents[i] + "</svg>"));
        }

        foreach (var seed in GetSvgMinifySeeds())
        {
            yield return seed;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgMinifyHtmlLossySeeds()
    {
        yield return ("svg-minify-html-lossy-0", "<p id=a><a href=#menu>b</a></p><svg><linearGradient id=gradient></linearGradient><g id=menu fill=url(#gradient)></g></svg><svg><rect width=4.001 height=4 /><rect x=10 width=4 height=4 /></svg>"u8.ToArray());
        yield return ("svg-minify-html-lossy-1", "<template><svg><g id=first></g><use href=#first /><path d='M0 0H1'/><path d='M5 0H6'/></svg></template><div><template shadowrootmode=open><svg><g id=first></g><use href=#first /></svg></template></div>"u8.ToArray());
        yield return ("svg-minify-html-lossy-2", "<style>path{fill:red} #first{fill:red}</style><svg><g id=first /><rect width=4 height=4 /><foreignObject><label for=second>a</label></foreignObject><g id=second /></svg><button onclick=a()>b</button>"u8.ToArray());
        foreach (var seed in GetSvgMinifyLossySeeds().Concat(GetSvgMinifyHtmlSeeds()))
        {
            yield return seed;
        }
    }
}
