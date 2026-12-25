using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The bounds of the items of a painting order, by blocks of consecutive items, then by blocks of blocks: the hit testing skips
/// the blocks whose bounds do not contain the point, instead of mapping the point to each fragment of a long document.
/// </summary>
/// <remarks>
/// The bounds are in the coordinates of a <see cref="Space"/>, whose contents only have a fixed offset: the scroll positions and
/// the transforms can change without a new index, and the point is mapped once to each space. They only exclude items: the hit
/// testing tests the ones that are not excluded.
/// </remarks>
internal sealed class HitTestIndex
{
    private const int BlockSizeLog2 = 4;
    private const int BlockSize = 1 << BlockSizeLog2;

    /// <summary>The number of items from which a painting order is indexed.</summary>
    public const int MinItemCount = 128;

    // The offsets are added in another order by the hit testing
    private const double Tolerance = 0.01;

    // The space of the blocks whose items are in several spaces, or can be hit outside of known bounds
    private const int UnknownSpace = -1;

    private readonly int _itemCount;
    private readonly List<Space> _spaces = [];

    // The blocks of BlockSize items, then the blocks of BlockSize blocks of the previous level...
    private readonly Block[][] _levels;

    public HitTestIndex(List<PaintItem> items)
    {
        _itemCount = items.Count;
        var spaceIndexes = new Dictionary<Space, int>();
        var positions = new Dictionary<Fragment, Position>(ReferenceEqualityComparer.Instance);
        var blocks = new Block[GetBlockCount(items.Count)];
        for (var i = 0; i < blocks.Length; i++)
        {
            var end = Math.Min((i + 1) * BlockSize, items.Count);
            var block = GetBounds(items[i * BlockSize], spaceIndexes, positions);
            for (var item = (i * BlockSize) + 1; item < end && block.Space != UnknownSpace; item++)
            {
                block = Union(block, GetBounds(items[item], spaceIndexes, positions));
            }

            blocks[i] = block;
        }

        var levels = new List<Block[]> { blocks };
        while (blocks.Length > 1)
        {
            var parents = new Block[GetBlockCount(blocks.Length)];
            for (var i = 0; i < parents.Length; i++)
            {
                var block = blocks[i * BlockSize];
                foreach (var child in blocks.AsSpan((i * BlockSize) + 1, Math.Min(BlockSize, blocks.Length - (i * BlockSize)) - 1))
                {
                    block = Union(block, child);
                }

                parents[i] = block;
            }

            levels.Add(parents);
            blocks = parents;
        }

        _levels = [.. levels];
    }

    /// <summary>
    /// The coordinates of the bounds: the ones of a box that moves (a transform, a sticky position), or the ones of the scrolled
    /// contents of a scroll container.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Space(Fragment Fragment, bool IsScrolledContents);

    /// <summary>The position of the origin of a fragment in a space.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Position(int Space, PhysicalOffset Offset);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Block(int Space, double Left, double Top, double Right, double Bottom);

    /// <summary>Whether <see cref="SkipBlocks"/> can skip a block that ends at an item.</summary>
    public bool IsEndOfBlock(int item) => ((item + 1) & (BlockSize - 1)) == 0 || item == _itemCount - 1;

    /// <summary>Returns the last item, up to the item at the end of a block, that is not in a block that does not contain the point, or -1.</summary>
    /// <param name="item">The item at the end of a block.</param>
    /// <param name="getPoint">Returns the point in the coordinates of a space, or null when nothing can be hit in the space.</param>
    public int SkipBlocks(int item, Func<int, Space, PhysicalOffset?> getPoint)
    {
        while (item >= 0)
        {
            // From the largest block that ends at the item
            var level = 0;
            while (level + 1 < _levels.Length && IsEndOfBlock(item, level + 1))
            {
                level++;
            }

            while (level >= 0 && CanContain(_levels[level][item >> (BlockSizeLog2 * (level + 1))], getPoint))
            {
                level--;
            }

            if (level < 0)
                return item;

            var shift = BlockSizeLog2 * (level + 1);
            item = ((item >> shift) << shift) - 1;
        }

        return -1;
    }

    private bool IsEndOfBlock(int item, int level) => ((item + 1) & ((1 << (BlockSizeLog2 * (level + 1))) - 1)) == 0 || item == _itemCount - 1;

    private bool CanContain(in Block block, Func<int, Space, PhysicalOffset?> getPoint)
    {
        if (block.Space == UnknownSpace)
            return true;

        return getPoint(block.Space, _spaces[block.Space]) is { } point
            && point.X >= block.Left - Tolerance && point.X <= block.Right + Tolerance && point.Y >= block.Top - Tolerance && point.Y <= block.Bottom + Tolerance;
    }

    private static int GetBlockCount(int count) => (count + BlockSize - 1) >> BlockSizeLog2;

    private static Block Union(in Block a, in Block b)
    {
        if (a.Space != b.Space)
            return new Block(UnknownSpace, 0, 0, 0, 0);

        return new Block(a.Space, Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));
    }

    /// <summary>Returns the bounds in which the hit testing can hit an item.</summary>
    private Block GetBounds(PaintItem item, Dictionary<Space, int> spaceIndexes, Dictionary<Fragment, Position> positions)
    {
        // The band of a block split out of inline boxes is in its block container, at the position of each inline box, and a border
        // shaped by border-shape can be outside of the border box
        var fragment = item.Fragment;
        if (item.IsSplitInlineBand || (fragment is BoxFragment box && BorderShapeGeometry.Get(box) is not null))
            return new Block(UnknownSpace, 0, 0, 0, 0);

        var rect = fragment.LocalRect;
        var (space, offset) = GetPosition(fragment, spaceIndexes, positions);
        return new Block(space, offset.X + rect.Left, offset.Y + rect.Top, offset.X + rect.Right, offset.Y + rect.Bottom);
    }

    private Position GetPosition(Fragment fragment, Dictionary<Space, int> spaceIndexes, Dictionary<Fragment, Position> positions)
    {
        // (iterative: the fragment trees can be deep)
        var walked = new Stack<Fragment>();
        Position position;
        for (var current = fragment; !positions.TryGetValue(current, out position); current = current.Parent)
        {
            walked.Push(current);
            if (current.Parent is null)
                break;
        }

        while (walked.TryPop(out var current))
        {
            if (current.Parent is not { } parent || IsMoving(current))
            {
                position = new Position(GetSpace(new Space(current, IsScrolledContents: false)), PhysicalOffset.Zero);
            }
            else if (parent is BoxFragment { ScrollState.IsViewport: false })
            {
                position = new Position(GetSpace(new Space(parent, IsScrolledContents: true)), current.Offset);
            }
            else
            {
                position = position with { Offset = position.Offset + current.Offset };
            }

            positions.Add(current, position);
        }

        return position;

        int GetSpace(Space space)
        {
            ref var index = ref CollectionsMarshal.GetValueRefOrAddDefault(spaceIndexes, space, out var exists);
            if (!exists)
            {
                index = _spaces.Count;
                _spaces.Add(space);
            }

            return index;
        }
    }

    /// <summary>Whether the position of a fragment in its parent is not only its offset, or can change without a layout.</summary>
    private static bool IsMoving(Fragment fragment)
        => fragment is BoxFragment { Box: var box } boxFragment
            && (boxFragment.SvgTransform is not null || box.Style.Layout.HasTransform || box.IsFixedToViewport || box.IsScopedViewTransitionRoot
                || box.Style.Layout.Position == PositionKind.Sticky || LayoutTransforms.ParticipatesIn3DRenderingContext(boxFragment));
}
