using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The typed values of the painting properties of a style that the painter reads for each box and each text at each paint,
/// parsed on first use (see <see cref="LayoutStyle.Paint"/>).
/// </summary>
internal sealed class PaintingStyle(ComputedStyle style)
{
    private DisplayColor? _backgroundColor;
    private DisplayColor? _textFillColor;
    private CornerRadii? _cornerRadii;
    private List<Painter.Shadow>? _boxShadows;
    private List<Painter.Shadow>? _textShadows;
    private bool _areBoxShadowsResolved;
    private bool _areTextShadowsResolved;

    /// <summary>The used value of <c>background-color</c>.</summary>
    public DisplayColor BackgroundColor => GetColor(ref _backgroundColor, "background-color");

    /// <summary>The used value of <c>-webkit-text-fill-color</c>.</summary>
    public DisplayColor TextFillColor => GetColor(ref _textFillColor, "-webkit-text-fill-color");

    /// <summary>The computed radii of the corners.</summary>
    public CornerRadii CornerRadii => _cornerRadii ??= style.Engine.LayoutStyleGroups.GetCornerRadii(style, style.Layout.EffectiveZoom);

    /// <summary>The shadows of <c>box-shadow</c>, or null for none.</summary>
    public List<Painter.Shadow>? BoxShadows => GetShadows(ref _boxShadows, ref _areBoxShadowsResolved, "box-shadow");

    /// <summary>The shadows of <c>text-shadow</c>, or null for none.</summary>
    public List<Painter.Shadow>? TextShadows => GetShadows(ref _textShadows, ref _areTextShadowsResolved, "text-shadow");

    /// <summary>
    /// Whether the colors only depend on the style, so that they can be kept: not in the scopes that change the conversion of the
    /// colors (e.g. another gamut), nor in a visited link, whose snapshot in a canvas has the colors of an unvisited link (see
    /// <see cref="ComputedStyle.PaintsUnvisitedColors"/>: the scripts can read its pixels, which must not reveal the history).
    /// </summary>
    private bool AreColorsConstant => DisplayColor.IsConversionConstant && style.VisitedLink is null;

    private DisplayColor GetColor(ref DisplayColor? field, string property)
    {
        if (!AreColorsConstant)
            return Painter.ParseColor(style, property);

        return field ??= Painter.ParseColor(style, property);
    }

    private List<Painter.Shadow>? GetShadows(ref List<Painter.Shadow>? field, ref bool isResolved, string property)
    {
        if (!AreColorsConstant)
            return Painter.ParseShadows(style, property);

        if (!isResolved)
        {
            field = Painter.ParseShadows(style, property);
            isResolved = true;
        }

        return field;
    }
}

/// <summary>The computed values of the <c>border-*-radius</c> properties (https://drafts.csswg.org/css-backgrounds/#border-radius), whose percentages refer to the border box.</summary>
internal sealed record CornerRadii(CornerRadius TopLeft, CornerRadius TopRight, CornerRadius BottomRight, CornerRadius BottomLeft)
{
    /// <summary>The radii of the corners without radius.</summary>
    public static CornerRadii None { get; } = new(default, default, default, default);
}

/// <summary>The computed horizontal and vertical radius of a corner.</summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct CornerRadius(LengthPercentage Horizontal, LengthPercentage Vertical)
{
    /// <summary>Parses the computed value of a radius (one or two &lt;length-percentage&gt;): a value that is not valid is 0.</summary>
    public static CornerRadius Parse(string value, double zoom)
    {
        if (value is "0px" or "0" or "")
            return default;

        // The two values are separated by a space outside of the math functions
        var separator = -1;
        var depth = 0;
        for (var i = 0; i < value.Length; i++)
        {
            switch (value[i])
            {
                case '(':
                    depth++;
                    break;

                case ')':
                    depth--;
                    break;

                case ' ' when depth == 0:
                    separator = i;
                    break;
            }

            if (separator >= 0)
                break;
        }

        var horizontal = separator < 0 ? value : value[..separator];
        var vertical = separator < 0 ? value : value[(separator + 1)..];
        return new CornerRadius(
            LengthPercentage.TryParse(horizontal, zoom, nonNegative: true, out var h) ? h : default,
            LengthPercentage.TryParse(vertical, zoom, nonNegative: true, out var v) ? v : default);
    }

    /// <summary>Returns the horizontal and vertical radius of the corner of a border box.</summary>
    public (double X, double Y) Resolve(PhysicalSize size) => (Math.Max(0, Horizontal.Resolve(size.Width)), Math.Max(0, Vertical.Resolve(size.Height)));
}
