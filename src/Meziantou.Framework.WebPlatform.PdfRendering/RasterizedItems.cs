using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Rendering;
using PdfImage = Meziantou.Framework.Pdf.PdfImage;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>The image of rasterized items, and the pixels of the rasterized area it covers. The image of a mask of a single color has fewer pixels.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RasterizedImage(PdfImage Image, int Left, int Top, int Width, int Height);

/// <summary>
/// The key of the image of rasterized items: what they draw, their transform and the area of the pixels of the page. Two keys
/// are equal only when the images are the same; the nodes the items come from do not matter. The paths and the filters of the layers
/// are compared by value; the glyphs, the images and the gradients are compared by reference, so the keys of the same drawings can be different.
/// </summary>
internal sealed class RasterizedItems : IEquatable<RasterizedItems>
{
    private readonly DisplayItem[] _items;
    private readonly DisplayMatrix _transform;
    private readonly (double Left, double Top, int Width, int Height) _area;
    private readonly int _hashCode;

    public RasterizedItems(IReadOnlyList<DisplayItem> items, DisplayMatrix transform, (double Left, double Top, int Width, int Height) area)
    {
        _transform = transform;
        _area = area;
        _items = new DisplayItem[items.Count];
        var hashCode = new HashCode();
        hashCode.Add(transform);
        hashCode.Add(area);
        for (var i = 0; i < _items.Length; i++)
        {
            var item = items[i];
            if (item.Source is not null || item.IsAfterContent || item.IsRepeated || item.GeneratedContent is not null)
            {
                item = item with { Source = null, IsAfterContent = false, IsRepeated = false, GeneratedContent = null };
            }

            _items[i] = item;
            AddHashCode(ref hashCode, item);
        }

        _hashCode = hashCode.ToHashCode();
    }

    public bool Equals([NotNullWhen(true)] RasterizedItems? other)
        => other is not null && _hashCode == other._hashCode && _area == other._area && _transform == other._transform && _items.AsSpan().SequenceEqual(other._items, ItemComparer.Instance);

    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as RasterizedItems);

    public override int GetHashCode() => _hashCode;

    private static void AddHashCode(ref HashCode hashCode, DisplayItem item)
    {
        hashCode.Add(item.Kind);
        switch (item)
        {
            case DrawPathItem draw:
                AddHashCode(ref hashCode, draw.Path);
                hashCode.Add(draw.Paint);
                break;

            case ClipPathItem clip:
                AddHashCode(ref hashCode, clip.Path);
                break;

            case SaveLayerItem layer:
                hashCode.Add(layer.Opacity);
                hashCode.Add(layer.BlendMode);
                hashCode.Add(layer.Filters?.Length ?? 0);
                hashCode.Add(layer.BackdropFilters?.Length ?? 0);
                break;

            default:
                hashCode.Add(item);
                break;
        }
    }

    private static void AddHashCode(ref HashCode hashCode, DisplayPath path)
    {
        foreach (var point in path.Points)
        {
            hashCode.Add(point);
        }
    }

    private sealed class ItemComparer : IEqualityComparer<DisplayItem>
    {
        public static ItemComparer Instance { get; } = new();

        public bool Equals(DisplayItem? x, DisplayItem? y) => (x, y) switch
        {
            (DrawPathItem a, DrawPathItem b) => a.Paint == b.Paint && AreEqual(a.Path, b.Path),
            (ClipPathItem a, ClipPathItem b) => a.AntiAlias == b.AntiAlias && AreEqual(a.Path, b.Path),
            (SaveLayerItem a, SaveLayerItem b) => AreEqual(a.Filters, b.Filters) && AreEqual(a.BackdropFilters, b.BackdropFilters)
                && a with { Filters = null, BackdropFilters = null } == b with { Filters = null, BackdropFilters = null },
            _ => x == y,
        };

        public int GetHashCode(DisplayItem obj)
        {
            var hashCode = new HashCode();
            AddHashCode(ref hashCode, obj);
            return hashCode.ToHashCode();
        }

        private static bool AreEqual(DisplayPath x, DisplayPath y)
            => ReferenceEquals(x, y) || (x.FillRule == y.FillRule && x.RoundedRect == y.RoundedRect && x.Verbs.SequenceEqual(y.Verbs) && x.Points.SequenceEqual(y.Points));

        private static bool AreEqual(DisplayFilter[]? x, DisplayFilter[]? y)
        {
            if (x is null || y is null)
                return x == y;

            return x.AsSpan().SequenceEqual(y, FilterComparer.Instance);
        }
    }

    private sealed class FilterComparer : IEqualityComparer<DisplayFilter>
    {
        public static FilterComparer Instance { get; } = new();

        public bool Equals(DisplayFilter? x, DisplayFilter? y) => (x, y) switch
        {
            (ColorMatrixFilter a, ColorMatrixFilter b) => a.Matrix.AsSpan().SequenceEqual(b.Matrix),
            _ => x == y,
        };

        public int GetHashCode(DisplayFilter obj) => obj.GetType().GetHashCode();
    }
}
