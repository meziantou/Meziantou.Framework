using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the clipPath and mask elements referenced by several elements, whose content is painted once for the references that give
/// the same operations: the input is decoded to resources that reference each other, and to elements with boxes, transforms and viewports of
/// their own. The painting is the same as with a copy of the resources for each element.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SvgSharedResourcesMaxShapes = 24;
    private const int SvgSharedResourcesMaxReferences = 5;
    private const int SvgSharedResourcesCount = 3;

    [GeneratedRegex("s[0-9]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex SvgSharedResourcesCopyRegex { get; }

    [FuzzTarget("webplatform-svg-shared-resources", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetSvgSharedResourcesSeeds))]
    public static void SvgSharedResources(ReadOnlySpan<byte> data)
    {
        // The kinds of the resources, the elements (3 bytes each), then the shapes of the resources (3 bytes each)
        if (data.Length < SvgSharedResourcesCount + 1)
            return;

        var kinds = data[..SvgSharedResourcesCount].ToArray();
        var referenceCount = 2 + (data[SvgSharedResourcesCount] % (SvgSharedResourcesMaxReferences - 1));
        var rest = data[(SvgSharedResourcesCount + 1)..];
        var references = rest[..Math.Min(rest.Length, referenceCount * 3)].ToArray();
        var shapes = rest[references.Length..].ToArray();
        referenceCount = references.Length / 3;

        var shared = Paint(copies: false);
        var copied = Paint(copies: true);
        FuzzAssert.Equal(copied, shared, "The painting is not the same as with a copy of the resources for each element");

        string Paint(bool copies)
        {
            var markup = new StringBuilder("<!DOCTYPE html><style>body { margin: 0 }</style><svg width=200 height=200 style='display: block'><defs>");
            for (var copy = 0; copy < Math.Max(referenceCount, 1); copy++)
            {
                for (var resource = 0; resource < SvgSharedResourcesCount; resource++)
                {
                    AppendResource(markup, resource, copy);
                }
            }

            markup.Append("</defs>");
            for (var i = 0; i < referenceCount; i++)
            {
                var (box, wrapper, target) = (references[i * 3], references[(i * 3) + 1], references[(i * 3) + 2]);
                var (start, end) = (wrapper % 6) switch
                {
                    0 => ("<g transform='scale(2)'>", "</g>"),
                    1 => ("<svg width=100 height=80 viewBox='0 0 50 50'>", "</svg>"),
                    2 => ("<g opacity='.5'>", "</g>"),
                    _ => ("", ""),
                };
                markup.Append(start).Append(CultureInfo.InvariantCulture, $"<rect x={box % 4} width={10 + (box / 64)} height=20 {GetReference(target, copies ? i : 0)} />").Append(end);
            }

            using var context = new BrowsingContext();
            var document = context.Navigate("https://example.com/", _ => markup.Append("</svg>").ToString());
            context.EventLoop.RunUntilIdle();
            return SvgSharedResourcesCopyRegex.Replace(document.GetDisplayList()!.Dump(), "s");
        }

        string GetReference(int target, int copy)
        {
            var resource = target % SvgSharedResourcesCount;
            return string.Create(CultureInfo.InvariantCulture, $"{(kinds[resource] % 2 == 0 ? "clip-path" : "mask")}='url(#r{resource}s{copy})'");
        }

        void AppendResource(StringBuilder markup, int resource, int copy)
        {
            var kind = kinds[resource];
            var units = (kind & 2) != 0 ? "objectBoundingBox" : "userSpaceOnUse";
            markup.Append(kind % 2 == 0 ? "<clipPath clipPathUnits=" : "<mask maskContentUnits=").Append(units).Append(CultureInfo.InvariantCulture, $" id=r{resource}s{copy}");
            if ((kind & 4) != 0)
            {
                markup.Append(' ').Append(GetReference(kind / 8, copy));
            }

            markup.Append('>');
            for (var i = 0; i + 2 < shapes.Length && i / 3 < SvgSharedResourcesMaxShapes; i += 3)
            {
                if (shapes[i] % SvgSharedResourcesCount != resource)
                    continue;

                var size = (shapes[i + 1] % 40) / ((kind & 2) != 0 ? 40d : 1);
                var attributes = "fill=white " + (shapes[i + 2] >= 128 ? GetReference(shapes[i + 2], copy) : "");
                markup.Append(CultureInfo.InvariantCulture, $"{((shapes[i] / 4 % 4) switch
                {
                    0 => string.Create(CultureInfo.InvariantCulture, $"<circle r={size} {attributes} />"),
                    1 => string.Create(CultureInfo.InvariantCulture, $"<text y={size} {attributes}>text</text>"),
                    2 => string.Create(CultureInfo.InvariantCulture, $"<rect width='{shapes[i + 1] % 100}%' height={size} {attributes} />"),
                    _ => string.Create(CultureInfo.InvariantCulture, $"<path d='M0 0L{size} {size}L0 {size}z' {attributes} />"),
                })}");
            }

            markup.Append(kind % 2 == 0 ? "</clipPath>" : "</mask>");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgSharedResourcesSeeds()
    {
        byte[][] inputs =
        [
            [0, 0, 0, 0, 0, 3, 0, 0, 3, 0, 0, 20, 0, 12, 9, 0],
            [2, 0, 0, 1, 0, 3, 0, 255, 3, 0, 0, 3, 0, 0, 20, 0, 12, 9, 0],
            [1, 1, 1, 0, 0, 3, 0, 64, 3, 0, 0, 20, 0, 4, 9, 0],
            [3, 1, 1, 0, 0, 3, 0, 255, 3, 0, 0, 20, 0, 12, 9, 0],
            [12, 2, 0, 2, 0, 3, 0, 255, 3, 0, 0, 0, 0, 0, 1, 0, 0, 20, 0, 12, 9, 0, 1, 20, 0, 13, 9, 0],
            [0, 2, 0, 2, 0, 3, 0, 255, 3, 0, 0, 2, 0, 0, 20, 130, 12, 9, 128, 13, 9, 0, 16, 9, 0],
            [1, 1, 0, 1, 0, 3, 0, 0, 3, 1, 0, 3, 0, 0, 20, 130, 12, 9, 128, 4, 9, 129, 13, 30, 0],
            [4, 12, 1, 3, 0, 3, 0, 0, 1, 1, 0, 2, 2, 255, 0, 0, 0, 20, 129, 13, 9, 130, 8, 50, 128, 14, 7, 0],
        ];

        for (var i = 0; i < inputs.Length; i++)
        {
            yield return ("svg-shared-resources-" + i.ToString(CultureInfo.InvariantCulture), inputs[i]);
        }
    }
}
