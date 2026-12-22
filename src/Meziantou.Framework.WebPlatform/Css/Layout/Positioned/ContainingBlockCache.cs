using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The containing blocks found from some of the boxes during a layout pass (see <see cref="PositionedLayout.FindContainingBlock"/>):
/// the search of the containing block of a deeply nested box stops at the first box whose result is known, instead of walking all its
/// ancestors. Only one box every <see cref="Interval"/> ancestors is remembered: the cache of an ordinary page stays empty.
/// </summary>
internal sealed class ContainingBlockCache(LayoutEngine engine)
{
    /// <summary>The number of ancestors walked by a search between two boxes whose result is remembered.</summary>
    public const int Interval = 32;

    private readonly Dictionary<Key, ContainerBox> _containingBlocks = [];
    private int _contentsVersion = engine.BoxTree?.ContentsVersion ?? 0;

    /// <summary>Returns the result of a search that reaches a box, or null when it is not known.</summary>
    public ContainerBox? Find(ContainerBox box, bool isFixed)
    {
        if (_containingBlocks.Count == 0)
            return null;

        // (the layout of a size container may build its contents again: the boxes that are not in the tree anymore are released)
        if (engine.BoxTree is { } boxTree && boxTree.ContentsVersion != _contentsVersion)
        {
            _contentsVersion = boxTree.ContentsVersion;
            _containingBlocks.Clear();
            return null;
        }

        return _containingBlocks.GetValueOrDefault(new Key(box, isFixed));
    }

    /// <summary>Remembers the result of a search that reached a box.</summary>
    public void Add(ContainerBox box, bool isFixed, ContainerBox containingBlock) => _containingBlocks[new Key(box, isFixed)] = containingBlock;

    /// <summary>Counts the ancestors walked by a search (see <see cref="LayoutEngine.WalkedContainingBlockAncestorCount"/>).</summary>
    public void CountWalkedAncestors(int count) => engine.WalkedContainingBlockAncestorCount += count;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Key(ContainerBox Box, bool IsFixed);
}
