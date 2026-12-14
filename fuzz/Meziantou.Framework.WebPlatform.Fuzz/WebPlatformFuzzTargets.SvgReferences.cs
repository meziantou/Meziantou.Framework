using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the references between the SVG elements: the input is decoded to elements (3 bytes per element: its kind, the
/// element it references, the previous element it is a child of), which can reference each other in cycles and are nested at any
/// depth. The bounding boxes (https://svgwg.org/svg2-draft/coords.html#BoundingBoxes) and the hit tests end, the boxes are finite,
/// and the box of a rendered group contains the one of its first shape.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SvgReferencesMaxElements = 48;

    [FuzzTarget("webplatform-svg-references")]
    [FuzzSeedSource(nameof(GetSvgReferencesSeeds))]
    public static void SvgReferences(ReadOnlySpan<byte> data)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0 }</style><svg id=svg width=200 height=200 style='display: block'></svg>");
        context.EventLoop.RunUntilIdle();
        var count = Math.Min(data.Length / 3, SvgReferencesMaxElements);
        var elements = new List<Element>(count);
        for (var i = 0; i < count; i++)
        {
            var kind = data[i * 3] % 6;
            var reference = "e" + (data[(i * 3) + 1] % count).ToString(CultureInfo.InvariantCulture);
            var parent = data[(i * 3) + 2] % (i + 1) is > 0 and var index ? elements[index - 1] : document.GetElementById("svg")!;
            var element = document.CreateElementNS("http://www.w3.org/2000/svg", kind switch { 0 => "g", 1 => "clipPath", 2 => "use", 3 => "symbol", 4 => "text", _ => "rect" });
            element.Id = "e" + i.ToString(CultureInfo.InvariantCulture);
            if (kind == 2)
            {
                element.SetAttribute("href", "#" + reference);
            }
            else if (data[(i * 3) + 1] >= 128)
            {
                element.SetAttribute("clip-path", "url(#" + reference + ")");
            }

            if (kind == 4)
            {
                element.TextContent = "X";
                element.SetAttribute("y", "20");
            }
            else if (kind == 5)
            {
                element.SetAttribute("width", (10 + i).ToString(CultureInfo.InvariantCulture));
                element.SetAttribute("height", (60 - i).ToString(CultureInfo.InvariantCulture));
            }

            parent.AppendChild(element);
            elements.Add(element);
        }

        foreach (var element in elements.OfType<SvgGraphicsElement>())
        {
            var box = element.GetBBox();
            FuzzAssert.True(double.IsFinite(box.X) && double.IsFinite(box.Y) && double.IsFinite(box.Width) && double.IsFinite(box.Height) && box.Width >= 0 && box.Height >= 0, $"The bounding box of {element.Id} is not finite");
            if (element is SvgGElement && element.FirstChild is SvgRectElement rect && element.Ancestors().All(ancestor => ancestor is SvgGElement or SvgSvgElement or not SvgElement))
            {
                var rectBox = rect.GetBBox();
                FuzzAssert.True(box.X <= rectBox.X && box.Y <= rectBox.Y && box.X + box.Width >= rectBox.X + rectBox.Width && box.Y + box.Height >= rectBox.Y + rectBox.Height, $"The bounding box of {element.Id} does not contain its first shape");
            }
        }

        var hit = document.ElementFromPoint(5, 5);
        FuzzAssert.True(hit is not null, "The document has no element at a point of the viewport");
        FuzzAssert.True(ReferenceEquals(hit, document.ElementFromPoint(5, 5)), "The hit test is not deterministic");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgReferencesSeeds()
    {
        byte[][] inputs =
        [
            [0, 0, 0, 5, 0, 1],
            [1, 129, 0, 5, 0, 1, 5, 129, 0],
            [0, 0, 0, 2, 0, 1],
            [2, 1, 0, 2, 0, 0],
            [1, 130, 0, 1, 129, 0, 5, 129, 0],
            [0, 0, 0, 3, 0, 1, 5, 0, 2, 2, 1, 1],
            [1, 0, 0, 4, 0, 1, 5, 129, 0],
            [0, 0, 0, 0, 0, 1, 0, 0, 2, 0, 0, 3, 5, 0, 4],
            [0, 0, 0, 1, 0, 1, 5, 0, 2, 5, 129, 1],
        ];

        for (var i = 0; i < inputs.Length; i++)
        {
            yield return ("svg-references-" + i.ToString(CultureInfo.InvariantCulture), inputs[i]);
        }
    }
}
