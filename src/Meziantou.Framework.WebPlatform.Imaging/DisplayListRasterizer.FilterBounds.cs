using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <content>
/// The bounds of the drawings of the layers with filters. Each nested filter draws on a layer that is larger than the one it is
/// drawn on (by the offset of a shadow, by the reach of a blur): without bounds, the layers of nested shadows grow with the depth, and
/// each shadow that is cast from far draws its content twice, 2^depth times for the innermost one.
/// </content>
internal sealed partial class DisplayListRasterizer
{
    /// <summary>The bounds of the drawings of each layer with filters of <see cref="_list"/>, by index of its item, in the coordinates of the layer; null when they are not known.</summary>
    private Dictionary<int, PhysicalRect?>? _filteredBounds;

    /// <summary>The display list of <see cref="_filteredBounds"/>.</summary>
    private DisplayList? _filteredBoundsList;

    /// <summary>
    /// Returns the area that a layer with filters can draw in (in the current coordinates), or null when it is not known: the bounds
    /// of its drawings, spread by the reach of its filters.
    /// </summary>
    /// <param name="layer">The layer, whose items are the next ones.</param>
    private PhysicalRect? GetFilterRegion(SaveLayerItem layer)
    {
        if (_filteredBounds is null || !ReferenceEquals(_filteredBoundsList, _list))
        {
            _filteredBounds = ComputeFilteredBounds(_list);
            _filteredBoundsList = _list;
        }

        var bounds = _filteredBounds.GetValueOrDefault(_index - 1);
        if (GetFilterRegion(layer, bounds) is not { } region)
        {
            // Under a 3D transform, the ink overflow of the box is better than nothing (a drawing that is not known, e.g. of the
            // glyphs of a color font, is most often in it)
            if (_transform3DDepth == 0 || layer.Bounds is null || GetFilterRegion(layer, layer.Bounds) is not { } inkRegion)
                return null;

            region = inkRegion;
        }

        // (the rounding of the radius of a blur and the interpolation of an offset)
        var margin = CullingMargin * GetPixelLength();
        return new PhysicalRect(region.X - margin, region.Y - margin, region.Width + (2 * margin), region.Height + (2 * margin));
    }

    private static PhysicalRect? GetFilterRegion(SaveLayerItem layer, PhysicalRect? bounds)
    {
        if (layer.Filters is not { Length: > 0 } filters)
            return bounds;

        foreach (var filter in filters)
        {
            // A matrix that adds to the alpha paints where nothing is drawn
            if (filter is ColorMatrixFilter { Matrix: { Length: 20 } matrix } && matrix[19] > 0)
                return null;
        }

        // An SVG filter draws in its region, whatever its input is
        if (bounds is null && filters[^1] is not FilterGraph)
            return null;

        return DisplayFilter.GetReach(filters, bounds ?? default);
    }

    private static Dictionary<int, PhysicalRect?> ComputeFilteredBounds(DisplayList list)
    {
        var result = new Dictionary<int, PhysicalRect?>();
        var scopes = new Stack<BoundsScope>();
        var scope = new BoundsScope(-1, Layer: null, DisplayMatrix.Identity);
        var items = list.Items;
        for (var i = 0; i < items.Length; i++)
        {
            switch (items[i])
            {
                case SaveItem:
                    scopes.Push(scope);
                    scope = new BoundsScope(i, Layer: null, scope.Matrix) { Clip = scope.Clip };
                    break;

                case SaveLayerItem layer:
                    // The bounds of a layer are in its own coordinates
                    scopes.Push(scope);
                    scope = new BoundsScope(i, layer, DisplayMatrix.Identity);
                    break;

                case RestoreItem when scopes.Count > 0:
                {
                    var ended = scope;
                    scope = scopes.Pop();
                    var bounds = ended.Bounds;
                    if (ended.Layer is not { } endedLayer)
                    {
                        // (in the coordinates of the same layer)
                        scope.Bounds.Add(bounds);
                        break;
                    }

                    PhysicalRect? drawn = bounds.IsUnknown ? null : bounds.Rect;
                    if (endedLayer.Filters is { Length: > 0 })
                    {
                        result.Add(ended.Index, drawn);
                    }

                    // A transparent layer draws nothing, even when its bounds are not known (e.g. an element that crosses the plane of the viewer)
                    if (endedLayer.Opacity <= 0)
                        break;

                    if (endedLayer.BackdropFilters is { Length: > 0 })
                    {
                        scope.Bounds.IsUnknown = true;
                    }
                    else if (!bounds.IsEmpty || endedLayer.Filters is { Length: > 0 })
                    {
                        scope.Add(GetFilterRegion(endedLayer, drawn), reach: 0);
                    }

                    break;
                }

                case TransformItem transform:
                    scope.Matrix = scope.Matrix.PreConcat(transform.Matrix);
                    break;

                case ClipRectItem clip:
                    scope.AddClip(clip.Rect);
                    break;

                case ClipRoundedRectItem clip:
                    scope.AddClip(clip.Rect.Rect);
                    break;

                case ClipPathItem clip:
                    scope.AddClip(clip.Path.GetBounds());
                    break;

                case DrawRectItem draw:
                    scope.Add(draw.Rect, GetReach(draw.Paint));
                    break;

                case DrawRoundedRectItem draw:
                    scope.Add(draw.Rect.Rect, GetReach(draw.Paint));
                    break;

                case DrawRingItem draw:
                    scope.Add(Union(draw.Outer.Rect, draw.Inner.Rect), GetReach(draw.Paint));
                    break;

                case DrawPathItem draw:
                    if (draw.Path.Points.Count > 0)
                    {
                        scope.Add(draw.Path.GetBounds(), GetReach(draw.Paint));
                    }

                    break;

                case DrawLineItem draw:
                    scope.Add(new PhysicalRect(draw.Start.X, draw.Start.Y, draw.End.X - draw.Start.X, draw.End.Y - draw.Start.Y), GetReach(draw.Paint));
                    break;

                case DrawGlyphsItem draw:
                    scope.Add(TryGetInkBounds(draw, out var ink, out var reach) ? ink : draw.Run.Glyphs.Length == 0 ? default : null, reach);
                    break;

                case DrawImageItem draw:
                    scope.Add(draw.DestinationRect, reach: 0);
                    break;

                case DrawPaintItem:
                    scope.Add(rect: null, reach: 0);
                    break;
            }
        }

        // The scopes that the display list does not end
        foreach (var ended in scopes.Prepend(scope))
        {
            if (ended.Layer?.Filters is { Length: > 0 })
            {
                result[ended.Index] = null;
            }
        }

        return result;
    }

    /// <summary>The bounds of drawings: a rectangle, nothing, or unknown bounds.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct DrawnBounds
    {
        public PhysicalRect Rect;

        public bool HasRect;

        public bool IsUnknown;

        public readonly bool IsEmpty => !HasRect && !IsUnknown;

        public void Add(PhysicalRect rect)
        {
            Rect = HasRect ? Union(Rect, rect) : rect;
            HasRect = true;
        }

        public void Add(DrawnBounds other)
        {
            IsUnknown |= other.IsUnknown;
            if (other.HasRect)
            {
                Add(other.Rect);
            }
        }
    }

    /// <summary>A scope of the display list (a save or a layer): what it draws, in the coordinates of the innermost layer.</summary>
    /// <param name="Index">The index of the item that starts the scope.</param>
    /// <param name="Layer">The item, when it starts a layer.</param>
    /// <param name="Matrix">The transform from the current coordinates to the ones of the innermost layer.</param>
    private sealed record BoundsScope(int Index, SaveLayerItem? Layer, DisplayMatrix Matrix)
    {
        public DisplayMatrix Matrix { get; set; } = Matrix;

        /// <summary>The bounds of the clip, in the coordinates of the innermost layer.</summary>
        public PhysicalRect? Clip { get; set; }

        public DrawnBounds Bounds;

        public void AddClip(PhysicalRect rect)
        {
            if (Map(rect, reach: 0) is { } mapped)
            {
                Clip = Clip is { } clip ? Intersect(clip, mapped) : mapped;
            }
        }

        /// <summary>Adds a drawing in a rectangle spread by a distance, both in the current coordinates; the rectangle is null when it is not known.</summary>
        public void Add(PhysicalRect? rect, double reach)
        {
            if (rect is { } known && Map(known, reach) is { } mapped)
            {
                Bounds.Add(Clip is { } clip ? Intersect(clip, mapped) : mapped);
            }
            else if (Clip is { } clip)
            {
                Bounds.Add(clip);
            }
            else
            {
                Bounds.IsUnknown = true;
            }
        }

        private PhysicalRect? Map(PhysicalRect rect, double reach)
        {
            var m = Matrix;
            if (m.Matrix3d is not null)
                return null;

            var (left, right) = (Math.Min(rect.X, rect.X + rect.Width) - reach, Math.Max(rect.X, rect.X + rect.Width) + reach);
            var (top, bottom) = (Math.Min(rect.Y, rect.Y + rect.Height) - reach, Math.Max(rect.Y, rect.Y + rect.Height) + reach);
            var minX = Math.Min(m.A * left, m.A * right) + Math.Min(m.C * top, m.C * bottom) + m.E;
            var maxX = Math.Max(m.A * left, m.A * right) + Math.Max(m.C * top, m.C * bottom) + m.E;
            var minY = Math.Min(m.B * left, m.B * right) + Math.Min(m.D * top, m.D * bottom) + m.F;
            var maxY = Math.Max(m.B * left, m.B * right) + Math.Max(m.D * top, m.D * bottom) + m.F;
            return double.IsFinite(minX) && double.IsFinite(maxX) && double.IsFinite(minY) && double.IsFinite(maxY) ? new PhysicalRect(minX, minY, maxX - minX, maxY - minY) : null;
        }

        private static PhysicalRect Intersect(PhysicalRect a, PhysicalRect b)
        {
            var left = Math.Max(a.X, b.X);
            var top = Math.Max(a.Y, b.Y);
            return new PhysicalRect(left, top, Math.Max(Math.Min(a.X + a.Width, b.X + b.Width) - left, 0), Math.Max(Math.Min(a.Y + a.Height, b.Y + b.Height) - top, 0));
        }
    }
}
