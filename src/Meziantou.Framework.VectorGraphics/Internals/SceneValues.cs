namespace Meziantou.Framework.VectorGraphics;

/// <summary>
/// What the renderers draw for the values that are not valid, as SVG defines it. The renderers of the images and of the
/// PDF link this file, so a scene has the same drawing with all of them.
/// </summary>
internal static class SceneValues
{
    /// <summary>Gets a value that indicates whether a stroke has a width that draws: a width of 0, negative or not finite draws nothing.</summary>
    public static bool HasStrokeWidth(double width) => width > 0 && double.IsFinite(width);

    /// <summary>
    /// Gets a value that indicates whether a stroke is dashed. It is a solid line when a length is negative or not finite,
    /// or when all the lengths are 0 (SVG 2, 13.5.6).
    /// </summary>
    public static bool HasDashes([NotNullWhen(true)] IReadOnlyList<double>? dashes)
    {
        if (dashes is null)
            return false;

        var isDashed = false;
        for (var i = 0; i < dashes.Count; i++)
        {
            var length = dashes[i];
            if (!(length >= 0) || !double.IsFinite(length))
                return false;

            isDashed |= length > 0;
        }

        return isDashed;
    }

    /// <summary>Gets the offset of a gradient stop, between 0 and 1 (SVG 2, 14.2.4.1): 0 when it is not a number.</summary>
    public static double GetStopOffset(double offset) => double.IsNaN(offset) ? 0 : Math.Clamp(offset, 0, 1);

    /// <summary>Gets a value that indicates whether the coordinates and the radius of a gradient are finite; if not, it paints the color of its last stop.</summary>
    public static bool HasFiniteGeometry(SceneGradientPaint gradient) => gradient switch
    {
        LinearGradientPaint linear => double.IsFinite(linear.X1) && double.IsFinite(linear.Y1) && double.IsFinite(linear.X2) && double.IsFinite(linear.Y2),
        RadialGradientPaint radial => double.IsFinite(radial.CenterX) && double.IsFinite(radial.CenterY) && double.IsFinite(radial.Radius) && double.IsFinite(radial.FocalX) && double.IsFinite(radial.FocalY),
        _ => true,
    };

    /// <summary>
    /// Gets a value that indicates whether a group has a property that applies to its children as a whole. The renderers
    /// draw the children of the root of a scene without a group around them when it has none.
    /// </summary>
    public static bool HasEffect(SceneGroup group) =>
        group.Transform is not null
        || !(group.Opacity >= 1)
        || group.Filter is not null
        || group.Mask is not null
        || group.ClippingPath is not null
        || group.Clip is not null
        || group.ClipPath is not null
        || group.ViewBox is not null
        || group.BlendMode is not SceneBlendMode.Normal
        || !string.IsNullOrEmpty(group.Hyperlink)
        || !string.IsNullOrEmpty(group.Tooltip)
        || !string.IsNullOrEmpty(group.CssClass)
        || group.DataAttributes.Count > 0;

    /// <summary>Gets a value that indicates whether a rectangle has an area and finite coordinates: a rectangle that has none cuts everything.</summary>
    public static bool HasArea(SceneBounds bounds) => bounds.Width > 0 && bounds.Height > 0 && double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height);
}
