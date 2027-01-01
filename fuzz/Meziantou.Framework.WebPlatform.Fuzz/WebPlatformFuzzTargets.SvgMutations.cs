using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of what is kept between the changes of an SVG content: the bounding boxes, the layouts of the texts, the lists whose
/// attribute is serialized when it is read, the styles invalidated element by element and the boxes of the outermost svg element.
/// Each group of 3 bytes changes an element, then the elements are measured with the verification of the styles
/// (<see cref="StyleEngine.VerifyInvalidations"/>) and of the boxes (<see cref="LayoutEngine.VerifyIncrementalLayout"/>). At the end,
/// the bounding boxes and the pixels are the ones of a new document parsed from the serialization of the document. The elements that
/// the intersection queries and the hit testing return are rendered: the conditional processing attributes and the switch elements
/// do not exclude them. The rectangles and the matrices read before a change follow the attribute they reflect.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SvgMutationsMaxLength = 90;
    private const int SvgMutationsWidth = 120;
    private const int SvgMutationsHeight = 100;

    private const string SvgMutationsMarkup = """
        <!DOCTYPE html><style>body { margin: 0; font: 10px/1 sans-serif } .a { transform: translate(10px, 5px) rotate(20deg); transform-box: fill-box; transform-origin: center } .b > :first-child { fill: green }
        .c { stroke: blue; stroke-width: 3px } g + .a { opacity: 0.5 } .b .c { display: none } g > rect ~ path { fill: teal } .d:last-child, .d:empty { fill: orange } svg:has(.d .c) .a { fill: purple }</style>
        <body><svg id=e0 width=100 height=80 viewBox="0 0 100 80"><defs id=e1><pattern id=e2 width=5 height=5 patternUnits=userSpaceOnUse><rect id=e3 width=3 height=3 fill=red /></pattern>
        <marker id=e4 markerWidth=4 markerHeight=4 orient=auto><path id=e5 d="M0 0L4 2L0 4z" fill=context-stroke /></marker></defs>
        <g id=e6><rect id=e7 x=5 y=5 width=20 height=15 fill=url(#e2) /><polyline id=e8 points="10,30 20,40 30,30" fill=none stroke=red marker-mid=url(#e4) /><g id=e9 transform="translate(40 5)"><path id=e10 d="M0 0C10 0 10 10 0 10z"/></g></g>
        <text id=e11 x="5 15" y=60>ab<tspan id=e12 dx=3>cd</tspan><a id=e13 href=#a>e</a></text><use id=e14 href=#e9 x=20 y=30 /><svg id=e15 x=60 y=40 width=30 height=30 viewBox="0 0 10 10"><circle id=e16 r=4 fill=url(#e2) /></svg>
        <foreignObject id=e17 x=70 y=5 width=25 height=20><div id=e18>f</div></foreignObject>
        <switch id=e19 transform="translate(45 65)"><rect id=e20 width=8 height=8 systemLanguage="x-none" /><g id=e21 systemLanguage="fr, en-GB"><circle id=e22 cx=4 cy=4 r=4 /></g><rect id=e23 width=14 height=6 /></switch></svg></body>
        """;

    private const int SvgMutationsElementCount = 24;

    private static readonly ImagingRenderingBackend SvgMutationsBackend = new();

    private static readonly (string Name, string? Value)[] SvgMutationsAttributes =
    [
        ("x", "8"), ("x", "2 12 30"), ("y", "20"), ("dx", "4 -3"), ("width", "12"), ("height", "0"), ("r", "7"), ("points", "5,5 25,5 15,25"), ("points", null), ("d", "M0 0A5 9 30 1 0 12 3L4 4"), ("transform", "scale(2) skewX(20)"),
        ("transform", null), ("viewBox", "0 0 50 80"), ("viewBox", null), ("preserveAspectRatio", "xMaxYMin slice"), ("fill", "url(#e2)"), ("stroke", "green"), ("marker-start", "url(#e4)"), ("href", "#e7"), ("href", "#e11"),
        ("id", "e2"), ("style", "transform: translateX(6px)"), ("style", "display: none"), ("style", null), ("display", "none"), ("patternUnits", "objectBoundingBox"), ("text-anchor", "end"), ("textLength", "50"), ("clip-path", "url(#e1)"),
        ("systemLanguage", "en"), ("systemLanguage", "x-none"), ("systemLanguage", null), ("requiredExtensions", ""), ("requiredExtensions", null),
    ];

    [FuzzTarget("webplatform-svg-mutations", MaxLength = SvgMutationsMaxLength)]
    [FuzzSeedSource(nameof(GetSvgMutationsSeeds))]
    internal static void SvgMutations(ReadOnlySpan<byte> data)
    {
        var previousVerify = StyleEngine.VerifyInvalidations;
        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        StyleEngine.VerifyInvalidations = true;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = CreateContext();
            var document = context.Navigate("https://example.com/", _ => SvgMutationsMarkup);
            var elements = Enumerable.Range(0, SvgMutationsElementCount).Select(i => document.GetElementById("e" + i.ToString(CultureInfo.InvariantCulture))!).ToArray();
            _ = Measure(document);
            for (var i = 0; i + 2 < Math.Min(data.Length, SvgMutationsMaxLength); i += 3)
            {
                var held = HoldGeometry(elements);
                Change(elements, elements[data[i] % elements.Length], data[i + 1], data[i + 2]);
                CheckHeldGeometry(held);

                // (several changes are applied together when the elements are not measured)
                if (data[i + 1] < 128)
                {
                    _ = Measure(document);
                }
            }

            var actual = Measure(document);
            var pixels = Rasterize(document);
            var markup = "<!DOCTYPE html>" + document.DocumentElement!.OuterHtml;
            using var expectedContext = CreateContext();
            var expectedDocument = expectedContext.Navigate("https://example.com/", _ => markup);
            FuzzAssert.Equal(document.DocumentElement.OuterHtml, expectedDocument.DocumentElement!.OuterHtml, "The markup does not round-trip");
            FuzzAssert.Equal(Measure(expectedDocument), actual, $"The bounding boxes are not the ones of a new document: {markup}");

            // (the viewport keeps its scrollbars when the content that made them necessary would fit without them: the documents then
            // have not the same viewport)
            if (GetViewportSize(document) != GetViewportSize(expectedDocument))
                return;

            var index = Rasterize(expectedDocument).AsSpan().CommonPrefixLength(pixels);
            FuzzAssert.True(index == pixels.Length, $"The pixel ({index % SvgMutationsWidth}, {index / SvgMutationsWidth}) is not the one of a new document: {markup}");
        }
        finally
        {
            StyleEngine.VerifyInvalidations = previousVerify;
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static (int Width, int Height) GetViewportSize(Document document) => (document.DocumentElement!.ClientWidth, document.DocumentElement.ClientHeight);

        static BrowsingContext CreateContext() => new(new BrowsingContextOptions
        {
            TimeProvider = FrozenTimeProvider.Instance,
            Viewport = new ViewportOptions { Width = SvgMutationsWidth, Height = SvgMutationsHeight },
            RenderingBackend = SvgMutationsBackend,
        });

        // The rectangles of the viewBox attributes and the matrices of the transform attributes
        static List<(Func<object?> Get, object Value)> HoldGeometry(Element[] elements)
        {
            var result = new List<(Func<object?>, object)>();
            foreach (var element in elements)
            {
                if (element is SvgSvgElement svg)
                {
                    Hold(() => svg.ViewBox.BaseVal);
                    Hold(() => svg.ViewBox.AnimVal);
                }

                if (element is SvgGraphicsElement graphics)
                {
                    foreach (var list in new[] { graphics.Transform.BaseVal, graphics.Transform.AnimVal })
                    {
                        for (var i = 0; i < list.Count; i++)
                        {
                            var index = i;
                            Hold(() => index < list.Count ? list[index].Matrix : null);
                        }
                    }
                }
            }

            return result;

            void Hold(Func<object?> get) => result.Add((get, get()!));
        }

        static void CheckHeldGeometry(List<(Func<object?> Get, object Value)> held)
        {
            foreach (var (get, value) in held)
            {
                // (the held object is read first: getting it again synchronizes it. An object that the change removed is not updated)
                var actual = Describe(value);
                if (get() is { } current && ReferenceEquals(current, value))
                {
                    FuzzAssert.Equal(Describe(current), actual, "A held rectangle or matrix has not the value of its attribute");
                }
            }

            static string Describe(object value) => value switch
            {
                DomRect rect => string.Create(CultureInfo.InvariantCulture, $"{rect.Right} {rect.Bottom} {rect.X} {rect.Y}"),
                DomMatrix matrix => string.Create(CultureInfo.InvariantCulture, $"{matrix.E} {matrix.F} {matrix.A} {matrix.B} {matrix.C} {matrix.D}"),
                _ => "",
            };
        }

        static void Change(Element[] elements, Element element, byte operation, byte argument)
        {
            var document = elements[0].OwnerDocument!;
            switch (operation % 16)
            {
                // The outermost svg element stays in the document. The markup of a tree that the HTML parser cannot create does not
                // round-trip: the div element stays in its parent, and only an svg element is an SVG element in a div or foreignObject element
                case < 3 when element is SvgElement && !ReferenceEquals(element, elements[0]):
                {
                    var parent = elements[argument % (elements.Length - 1)];
                    if (!element.Contains(parent) && (parent is not (SvgForeignObjectElement or HtmlElement) || element is SvgSvgElement))
                    {
                        parent.InsertBefore(element, argument >= 128 && !ReferenceEquals(parent.FirstChild, element) ? parent.FirstChild : null);
                    }

                    break;
                }

                case 3 when !ReferenceEquals(element, elements[0]):
                    element.Remove();
                    break;

                case < 7:
                    element.ClassList.Toggle(((char)('a' + (argument % 4))).ToString());
                    break;

                case < 11:
                {
                    var (name, value) = SvgMutationsAttributes[argument % SvgMutationsAttributes.Length];
                    if (value is null)
                    {
                        element.RemoveAttribute(name);
                    }
                    else
                    {
                        element.SetAttribute(name, value);
                    }

                    break;
                }

                case 11 when element is SvgTextElement or SvgTSpanElement or SvgAElement or HtmlDivElement:
                    element.TextContent = argument % 2 == 0 ? "xyz" : "";
                    break;

                case 12 when element.AttributeCount > 0:
                    // The value of the attribute of a list is serialized
                    var attributeNames = element.GetAttributeNames();
                    _ = element.GetAttribute(attributeNames[argument % attributeNames.Count]);
                    break;

                default:
                    ChangeList(document, element, argument);
                    break;
            }
        }

        static void ChangeList(Document document, Element element, byte argument)
        {
            var svg = document.QuerySelector("svg") as SvgSvgElement;
            var count = argument / 8;
            if (element is SvgPolylineElement polyline)
            {
                var points = polyline.Points;
                var index = points.NumberOfItems == 0 ? 0 : (uint)count % points.NumberOfItems;
                switch (argument % 5)
                {
                    case 0 or 1:
                        points.AppendItem(new DomPoint(count, 40 - count));
                        break;
                    case 2 when points.NumberOfItems > 0:
                        points[(int)index].X = count;
                        break;
                    case 3 when points.NumberOfItems > 0:
                        points.RemoveItem(index);
                        break;
                    case 4:
                        points.InsertItemBefore(new DomPoint(count, count), index);
                        break;
                }
            }
            else if (element is SvgTextContentElement and (SvgTextElement or SvgTSpanElement) && svg is not null)
            {
                var positions = ((SvgTextPositioningElement)element).X.BaseVal;
                if (argument % 3 == 0 && positions.NumberOfItems > 0)
                {
                    positions[0].Value = count;
                }
                else if (argument % 3 == 1)
                {
                    var length = svg.CreateSvgLength();
                    length.Value = count;
                    positions.AppendItem(length);
                }
                else
                {
                    positions.Clear();
                }
            }
            else if (element is SvgGraphicsElement graphics && svg is not null)
            {
                var transforms = graphics.Transform.BaseVal;
                if (argument % 5 == 0 && transforms.NumberOfItems > 0)
                {
                    transforms[0].SetTranslate(count, 4);
                }
                else if (argument % 5 == 3)
                {
                    Consolidate(graphics);
                }
                else if (argument % 5 == 4)
                {
                    InsertItemOfAnotherList(document, transforms, count);
                }
                else if (argument % 5 == 1)
                {
                    var transform = svg.CreateSvgTransform();
                    transform.SetTranslate(count, -count);
                    transforms.AppendItem(transform);
                }
                else if (transforms.NumberOfItems > 0)
                {
                    transforms.RemoveItem(transforms.NumberOfItems - 1);
                }
            }
        }

        static void Consolidate(SvgGraphicsElement element)
        {
            var transforms = element.Transform.BaseVal;
            var count = transforms.NumberOfItems;
            var before = element.GetCtm();
            var result = transforms.Consolidate();
            FuzzAssert.Equal(count == 0, result is null, "Consolidate() returns an item when the list is not empty");
            if (result is null)
                return;

            FuzzAssert.True(transforms.NumberOfItems == 1 && ReferenceEquals(transforms[0], result) && result.Type == SvgTransform.SvgTransformMatrix, "The consolidated list is not the returned matrix transform");
            if (before is not null && element.GetCtm() is { } after)
            {
                var (expected, actual) = (before.ToFloat64Array(), after.ToFloat64Array());
                for (var i = 0; i < expected.Length; i++)
                {
                    FuzzAssert.True(Math.Abs(expected[i] - actual[i]) <= 1e-3 * Math.Max(1, Math.Abs(expected[i])), $"Consolidate() changes the transform of the element: {before} instead of {after}");
                }
            }
        }

        // The inserted copy has the value that the attribute of its source gives to it
        static void InsertItemOfAnotherList(Document document, SvgTransformList transforms, int count)
        {
            foreach (var node in document.QuerySelectorAll("[transform]"))
            {
                if (node is not SvgGraphicsElement { Transform.BaseVal: { NumberOfItems: > 0 } source } sourceElement || ReferenceEquals(source, transforms))
                    continue;

                var item = source[0];
                sourceElement.SetAttribute("transform", count % 2 == 0 ? "rotate(30 4 5)" : "skewX(20) scale(2)");
                var copy = transforms.AppendItem(item);
                FuzzAssert.False(ReferenceEquals(copy, item), "An item of a list is inserted in another one without a copy");
                FuzzAssert.Equal((item.Type, item.Angle, item.Matrix.ToString()), (copy.Type, copy.Angle, copy.Matrix.ToString()), "The copy has not the value of its source");
                return;
            }
        }

        // The bounding boxes of the elements of the document, in tree order
        static string Measure(Document document)
        {
            var result = new System.Text.StringBuilder();
            foreach (var node in document.QuerySelectorAll("body *"))
            {
                if (node is not Element element)
                    continue;

                result.Append(element.LocalName);
                if (element is SvgGraphicsElement graphics)
                {
                    var box = graphics.GetBBox();
                    Append(box.X);
                    Append(box.Y);
                    Append(box.Width);
                    Append(box.Height);
                }

                var rect = element.GetBoundingClientRect();
                Append(rect.X);
                Append(rect.Y);
                Append(rect.Width);
                Append(rect.Height);
                result.Append('\n');
            }

            CheckRenderedElements(document);
            return result.ToString();

            void Append(double value) => result.Append(' ').Append((value == 0 ? 0 : value).ToString("G6", CultureInfo.InvariantCulture));
        }

        static void CheckRenderedElements(Document document)
        {
            if (document.QuerySelector("svg") is SvgSvgElement svg)
            {
                foreach (var node in svg.GetIntersectionList(new DomRect(-1000, -1000, 2000, 2000), referenceElement: null))
                {
                    Check(node, "GetIntersectionList()");
                }
            }

            for (var x = 4; x < SvgMutationsWidth; x += 20)
            {
                for (var y = 4; y < SvgMutationsHeight; y += 20)
                {
                    foreach (var element in document.ElementsFromPoint(x, y))
                    {
                        Check(element, "elementsFromPoint()");
                    }
                }
            }

            static void Check(Node node, string source)
            {
                // (the queries also return the content of an svg element of zero height, whose boxes are empty)
                if (node is SvgGraphicsElement element && element.Closest("svg[height='0']") is null)
                {
                    var rect = element.GetBoundingClientRect();
                    FuzzAssert.True(rect.Width > 0 || rect.Height > 0, $"{source} returns the {element.LocalName} element {element.Id}, which is not rendered");
                }
            }
        }

        static Rgba64[] Rasterize(Document document)
        {
            var engine = document.GetLayoutEngine();
            var pixels = new Rgba64[SvgMutationsWidth * SvgMutationsHeight];
            if (engine.EnsureLayout() is not { } fragment)
                return pixels;

            var displayList = Painter.Paint(engine, document, fragment, engine.ViewportScrollState.Offset, DisplayColor.White, hidesAnimatedCaret: false, out _, out _, null);
            using var image = new Image<Rgba64>(SvgMutationsWidth, SvgMutationsHeight);
            DisplayListRasterizer.Rasterize(SvgMutationsBackend, image.Frames[0], displayList, RenderingColorSpace.Srgb);
            image.Frames[0].CopyPixelDataTo(pixels);
            return pixels;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgMutationsSeeds()
    {
        for (var i = 0; i < SvgMutationsAttributes.Length; i++)
        {
            // The attribute on several elements, with the changes of a list before and after it
            yield return ("svg-mutations-attribute-" + i.ToString(CultureInfo.InvariantCulture), [8, 13, 40, 7, 7, (byte)i, 8, 135, (byte)i, 9, 7, (byte)i, 11, 7, (byte)i, 14, 7, (byte)i, 8, 13, 82, 15, 7, (byte)i]);
        }

        // A list of one and of several items is consolidated, and receives an item of another list after a change of its attribute
        yield return ("svg-mutations-consolidate", [9, 13, 3, 9, 13, 41, 9, 13, 3, 7, 13, 3, 19, 13, 3, 0, 7, 12, 15, 7, 13]);
        yield return ("svg-mutations-insert-item", [6, 13, 4, 6, 13, 12, 9, 13, 4, 19, 7, 11, 19, 7, 10, 7, 13, 20, 7, 13, 3]);

        for (var i = 0; i < SvgMutationsElementCount; i++)
        {
            // The insertion in each element, the removal and the classes
            yield return ("svg-mutations-element-" + i.ToString(CultureInfo.InvariantCulture), [7, 0, (byte)i, 8, 4, 2, (byte)i, 4, 0, (byte)i, 4, 1, 10, 128, (byte)i, (byte)i, 3, 0, 9, 13, 81, (byte)i, 0, 6, 17, 3, 0, 17, 0, 134, 11, 13, 121, 11, 11, 0, 8, 12, 1]);
        }
    }
}
