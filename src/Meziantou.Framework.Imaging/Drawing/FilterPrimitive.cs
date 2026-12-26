using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Drawing;

/// <summary>A primitive of a <see cref="FilterGraph"/>: an element <c>fe*</c> of an SVG filter.</summary>
/// <remarks>
/// A primitive computes an image from its inputs (the drawing, its alpha, or the results of earlier primitives) in
/// its <see cref="Subregion"/>, and nothing outside it. Its lengths are lengths of the drawing.
/// </remarks>
public abstract class FilterPrimitive
{
    private protected FilterPrimitive()
    {
    }

    /// <summary>
    /// Gets the rectangle of the drawing the primitive computes its result in, or <see langword="null"/> (the default)
    /// for the union of the subregions of its inputs, or the region of the filter when one of its inputs is the drawing
    /// or its alpha, when it has no input, or for a <see cref="TilePrimitive"/> (<c>x</c>, <c>y</c>, <c>width</c> and
    /// <c>height</c> of SVG).
    /// </summary>
    /// <exception cref="ArgumentException">A coordinate is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The magnitude of a coordinate exceeds 16777216.</exception>
    public RectangleD? Subregion
    {
        get;
        init
        {
            if (value is { } rectangle)
            {
                DrawingGuard.Rectangle(rectangle, nameof(value));
            }

            field = value;
        }
    }

    /// <summary>Gets the colors the primitive computes with. Defaults to <see cref="FilterColorSpace.LinearRgb"/>, as in SVG.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="FilterColorSpace"/>.</exception>
    public FilterColorSpace ColorSpace
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The color space is not valid.");

            field = value;
        }
    }

    /// <summary>Gets the number of inputs of the primitive.</summary>
    internal abstract int InputCount { get; }

    /// <summary>Gets an input of the primitive.</summary>
    internal abstract FilterInput GetInput(int index);

    /// <summary>Gets a value indicating whether the color space of the primitive makes no difference to its result: it copies or moves pixels, or makes a color of its own.</summary>
    /// <remarks>The result of such a primitive is in the colors of its first input (sRGB when it has none), which are not converted.</remarks>
    internal virtual bool IsColorSpaceNeutral => false;

    /// <summary>
    /// Computes the result of the primitive in the part of its subregion on the surface, from its inputs
    /// (<see cref="FilterGraphContext.GetInput(int)"/>). The surface is transparent when it is called outside that part, and
    /// in it too unless the primitive writes every pixel of it (<see cref="WritesEveryPixel"/>).
    /// </summary>
    internal abstract void Evaluate(FilterGraphContext context, FilterSurface result, Rectangle subregion);

    /// <summary>
    /// Gets a value indicating whether <see cref="Evaluate"/> writes every pixel of the part of the subregion on the surface,
    /// and reads none of them before: the surface is not cleared there, and holds the pixels of another image until then.
    /// </summary>
    internal virtual bool WritesEveryPixel => true;

    /// <summary>Gets how far, in the drawing, the primitive moves what it reads.</summary>
    internal virtual (double X, double Y) GetReach() => (0, 0);

    /// <summary>
    /// Gets what the result of the primitive depends on far from what is drawn, when it reads transparent pixels beyond the
    /// canvas, and gives the pixels within its reach from the pixels of its inputs within that reach alone.
    /// </summary>
    /// <param name="inputs">What each input depends on.</param>
    /// <param name="isAfterReach"><see langword="true"/> when a blur comes before this primitive, see <see cref="Filter.GetLocalSteps"/>.</param>
    internal virtual FilterLocality GetLocality(ReadOnlySpan<FilterLocality> inputs, bool isAfterReach) => FilterLocality.Everywhere;

    /// <summary>Gets the number of pixels the primitive may read beyond its reach (<see cref="GetReach"/>), which a transformation of the canvas does not scale.</summary>
    internal virtual int LocalSteps => 1;

    /// <summary>Gets a value indicating whether the running sums of the primitive leave values of a few units of the last place beyond its reach.</summary>
    internal virtual bool HasRunningSums => false;

    /// <summary>Gets the least local of the inputs of a primitive that gives a transparent pixel where they are all transparent.</summary>
    private protected static FilterLocality GetLeast(ReadOnlySpan<FilterLocality> inputs)
    {
        var result = FilterLocality.Local;
        foreach (var input in inputs)
        {
            result = (FilterLocality)Math.Min((byte)result, (byte)input);
        }

        return result;
    }

    /// <summary>
    /// Gets what the result of a primitive that changes each pixel on its own depends on: a local input stays local when a
    /// transparent pixel stays transparent (<paramref name="keepsTransparent"/>).
    /// </summary>
    private protected static FilterLocality GetPixelLocality(FilterLocality input, bool keepsTransparent)
        => input == FilterLocality.Local && !keepsTransparent ? FilterLocality.Pointwise : input;

    /// <summary>
    /// Gets a value indicating whether a factor and a constant of an alpha keep a transparent pixel transparent, and the
    /// values the running sums of a blur leave as small as they are.
    /// </summary>
    private protected static bool KeepsTransparent(double factor, double constant) => constant <= 0 && factor <= 1;

    /// <summary>
    /// Gets a value indicating whether the result of the primitive depends on the first pixel of the surfaces of the graph,
    /// and not only on the pixels they hold: the running sums of a box blur start at the first pixel of each line, and an
    /// edge mode that is not transparent adds to them pixels the edges give before the subregion of the input.
    /// </summary>
    /// <param name="edgeOverride">The edge mode of every filter (<see cref="FilterProcessor.EdgeOverride"/>).</param>
    internal virtual bool DependsOnSurfaceOrigin(FilterEdgeMode? edgeOverride) => false;
}
