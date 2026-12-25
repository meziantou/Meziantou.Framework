using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The painting order of a document, kept by the layout engine between the paintings that only differ by the scroll positions, with
/// a box on the document that contains everything that each item paints: the items outside of the viewport are not painted, and the
/// ones of a stacking context that is outside of it are not visited.
/// </summary>
/// <remarks>
/// The boxes are in the coordinates of the document (<see cref="Fragment.GetOffsetInRoot"/>, then the 2D transforms) for the scroll
/// positions when they were computed. They are larger than what is painted when its extent is not known precisely, and unlimited when
/// it is not known at all. What moves in the document when something is scrolled is in a <see cref="MovingSpace"/>.
/// </remarks>
internal sealed class ViewportPaintOrder(List<PaintItem> items)
{
    private readonly ItemBounds[] _bounds = new ItemBounds[items.Count];

    // (the first space is the one of the document, which does not move)
    private readonly List<MovingSpace> _spaces = [new MovingSpace(MovingSpaceKind.Document, Fragment: null, Parent: 0, DisplayMatrix.Identity, PaintBounds.Unlimited, PhysicalOffset.Zero)];

    /// <summary>The part of each space that can be painted in the window, in the coordinates of the boxes.</summary>
    private PaintBounds[] _windows = [];

    /// <summary>The painting order, with the markers of the stacking contexts.</summary>
    public List<PaintItem> Items { get; } = items;

    /// <summary>The stacking contexts that contain a stacking context with a blend mode, or null.</summary>
    public HashSet<BoxFragment>? IsolatedGroups { get; set; }

    /// <summary>The stacking contexts that contain a stacking context with a backdrop filter, or null.</summary>
    public HashSet<BoxFragment>? BackdropFilterAncestors { get; set; }

    /// <summary>Whether a box of the painting order has a clip rectangle.</summary>
    public bool HasCssClips { get; set; }

    /// <summary>The indexes of the stacking contexts that have out-of-flow descendants whose containing block is outside of them.</summary>
    public HashSet<int> EscapedStackingContexts { get; set; } = [];

    /// <summary>Whether the painting order, or a box, depends on the scroll positions of the scroll containers other than the viewport.</summary>
    public bool DependsOnScrollPositions { get; set; }

    /// <summary>Whether a box depends on the scroll position of the viewport.</summary>
    public bool DependsOnViewportScrollPosition { get; set; }

    /// <summary>Adds a space whose contents move, and returns its index.</summary>
    /// <param name="kind">What moves the contents.</param>
    /// <param name="fragment">The box that moves, or the scroll container that moves its contents.</param>
    /// <param name="parent">The index of the space that contains the box.</param>
    /// <param name="matrix">The transform to the document of the coordinates that the box is positioned in.</param>
    /// <param name="clip">What clips the contents, in the space that contains the box.</param>
    public int AddSpace(MovingSpaceKind kind, BoxFragment fragment, int parent, DisplayMatrix matrix, in PaintBounds clip)
    {
        var space = new MovingSpace(kind, fragment, parent, matrix, clip, PhysicalOffset.Zero);
        _spaces.Add(space with { InitialPosition = space.GetPosition() });
        return _spaces.Count - 1;
    }

    /// <summary>
    /// Returns the bounds, in the coordinates of a space, of what has some bounds in another space, whatever the scroll positions:
    /// the clip of the space.
    /// </summary>
    /// <param name="bounds">The bounds of what is painted.</param>
    /// <param name="from">The space of the bounds.</param>
    /// <param name="to">The space of the result.</param>
    /// <param name="isEscaped">Whether the space of the result does not contain the one of the bounds: a box escapes a scroll container that contains its stacking context, which does not clip it.</param>
    public PaintBounds ToSpace(PaintBounds bounds, int from, int to, out bool isEscaped)
    {
        isEscaped = false;
        while (from != to && !bounds.IsEmpty)
        {
            if (from == 0)
            {
                isEscaped = true;
                return PaintBounds.Unlimited;
            }

            var space = _spaces[from];
            bounds = space.Clip;
            from = space.Parent;
        }

        return bounds;
    }

    /// <summary>Sets the bounds of what an item paints, or of what the stacking context that it starts paints.</summary>
    /// <param name="index">The index of the item.</param>
    /// <param name="end">The index of the last item of the stacking context, or the index of the item.</param>
    /// <param name="bounds">The box in the coordinates of the document.</param>
    /// <param name="space">The index of the space of the box.</param>
    public void SetBounds(int index, int end, in PaintBounds bounds, int space)
        => _bounds[index] = new ItemBounds(MathF.BitDecrement((float)bounds.Left), MathF.BitDecrement((float)bounds.Top), MathF.BitIncrement((float)bounds.Right), MathF.BitIncrement((float)bounds.Bottom), space, end);

    /// <summary>Sets the part of the document that is painted, for the current scroll positions.</summary>
    public void SetWindow(in PaintBounds window)
    {
        if (_windows.Length != _spaces.Count)
        {
            _windows = new PaintBounds[_spaces.Count];
        }

        _windows[0] = window;
        for (var i = 1; i < _windows.Length; i++)
        {
            var space = _spaces[i];
            var position = space.GetPosition() - space.InitialPosition;
            var movement = new PhysicalOffset((space.Matrix.A * position.X) + (space.Matrix.C * position.Y), (space.Matrix.B * position.X) + (space.Matrix.D * position.Y));

            // (the parent space was added before)
            _windows[i] = _windows[space.Parent].Intersect(space.Clip).Translate(-movement);
        }
    }

    /// <summary>Whether an item, or the stacking context that it starts, paints nothing in the window.</summary>
    public bool IsOutsideOfWindow(int index)
    {
        ref readonly var bounds = ref _bounds[index];
        ref readonly var window = ref _windows[bounds.Space];

        // (a coordinate that is not a number is never outside)
        return bounds.Right < window.Left || bounds.Bottom < window.Top || bounds.Left > window.Right || bounds.Top > window.Bottom;
    }

    /// <summary>Returns the index of the end marker of the stacking context that starts at an index.</summary>
    public int GetEndOfStackingContext(int index) => _bounds[index].End;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ItemBounds(float Left, float Top, float Right, float Bottom, int Space, int End);

    /// <summary>A part of the document that moves when something is scrolled.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MovingSpace(MovingSpaceKind Kind, BoxFragment? Fragment, int Parent, DisplayMatrix Matrix, PaintBounds Clip, PhysicalOffset InitialPosition)
    {
        /// <summary>Returns the position that the scroll positions change, in the coordinates that the box is positioned in.</summary>
        public PhysicalOffset GetPosition() => Kind switch
        {
            MovingSpaceKind.Fixed => (Fragment!.Parent as BoxFragment)?.ScrollState?.Offset ?? PhysicalOffset.Zero,
            MovingSpaceKind.Shifted => Fragment!.Offset,
            MovingSpaceKind.Contents => PhysicalOffset.Zero - (Fragment!.ScrollState?.Offset ?? PhysicalOffset.Zero),
            _ => PhysicalOffset.Zero,
        };
    }
}

/// <summary>What moves the contents of a space of a <see cref="ViewportPaintOrder"/>.</summary>
internal enum MovingSpaceKind : byte
{
    /// <summary>Nothing: the document.</summary>
    Document,

    /// <summary>A box fixed to the viewport moves in the document as the viewport is scrolled.</summary>
    Fixed,

    /// <summary>The offset of a sticky positioned box, or of an anchor-positioned box, changes when a scroll container is scrolled.</summary>
    Shifted,

    /// <summary>The contents of a scroll container move when it is scrolled.</summary>
    Contents,
}

/// <summary>A box that can be empty (it contains nothing, not even a point) or unlimited.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PaintBounds(double Left, double Top, double Right, double Bottom)
{
    /// <summary>The bounds of nothing.</summary>
    public static PaintBounds Empty { get; } = new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    /// <summary>The bounds of what can be painted anywhere.</summary>
    public static PaintBounds Unlimited { get; } = new(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity);

    /// <summary>
    /// Whether the bounds contain nothing. What is outside of a clip keeps its position (its bounds are inverted, not
    /// <see cref="Empty"/>): a filter can move it into the clip, see <see cref="Spread"/>.
    /// </summary>
    public bool IsEmpty => Left > Right || Top > Bottom;

    /// <summary>Returns the bounds of a rectangle.</summary>
    public static PaintBounds FromRect(PhysicalRect rect) => new(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);

    /// <summary>Returns the smallest bounds that contain two bounds.</summary>
    public PaintBounds Union(in PaintBounds other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    /// <summary>Returns the bounds of what is in two bounds.</summary>
    public PaintBounds Intersect(in PaintBounds other) => new(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

    /// <summary>Returns the bounds moved by a distance.</summary>
    public PaintBounds Translate(PhysicalOffset offset) => new(Left + offset.X, Top + offset.Y, Right + offset.X, Bottom + offset.Y);

    /// <summary>
    /// Returns the bounds spread by a distance. <see cref="Empty"/> stays empty, but what is outside of a clip can reach it: the
    /// distance is added to the inverted bounds, which are empty while they are farther than the distance from the clip.
    /// </summary>
    public PaintBounds Spread(double distance) => double.IsPositiveInfinity(Left) ? Empty : new(Left - distance, Top - distance, Right + distance, Bottom + distance);

    /// <summary>Returns the box of the bounds transformed by a 2D matrix.</summary>
    public PaintBounds Transform(in DisplayMatrix matrix)
    {
        if (IsEmpty || double.IsInfinity(Left) || double.IsInfinity(Top) || double.IsInfinity(Right) || double.IsInfinity(Bottom))
            return IsEmpty ? Empty : Unlimited;

        return new PaintBounds(
            Math.Min(matrix.A * Left, matrix.A * Right) + Math.Min(matrix.C * Top, matrix.C * Bottom) + matrix.E,
            Math.Min(matrix.B * Left, matrix.B * Right) + Math.Min(matrix.D * Top, matrix.D * Bottom) + matrix.F,
            Math.Max(matrix.A * Left, matrix.A * Right) + Math.Max(matrix.C * Top, matrix.C * Bottom) + matrix.E,
            Math.Max(matrix.B * Left, matrix.B * Right) + Math.Max(matrix.D * Top, matrix.D * Bottom) + matrix.F);
    }
}
