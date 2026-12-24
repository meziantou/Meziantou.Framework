using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <content>The clips of the fragments: the overflow clips and the <c>clip</c> rectangles of their ancestors.</content>
internal sealed partial class Painter
{
    /// <summary>The clip chains created by the painting, by their innermost clip and the clips around it: two equal chains are the same object.</summary>
    private readonly Dictionary<(ClipChain? Outer, ClipEntry Entry), ClipChain> _clipChains = [];

    /// <summary>The boxes walked by <see cref="GetClipsOfAncestors"/> whose clips are not known yet.</summary>
    private readonly List<WalkedBox> _walkedBoxes = [];

    /// <summary>The clips to apply in <see cref="SyncClips"/>, from the innermost.</summary>
    private readonly List<ClipEntry> _addedClips = [];

    /// <summary>The groups of the stacking contexts that are being painted, by their root.</summary>
    private readonly Dictionary<BoxFragment, Group> _openGroups = new(ReferenceEqualityComparer.Instance);

    /// <summary>The number of boxes that have a clip rectangle among a box and its ancestors in the box tree (see <see cref="CountCssClips"/>).</summary>
    private readonly Dictionary<LayoutBox, int> _cssClipCounts = new(ReferenceEqualityComparer.Instance);

    // The last result of GetClipsOfAncestors: the children of a box are often painted one after the other
    private BoxFragment? _lastClipsBox;
    private Group? _lastClipsGroup;
    private bool _lastClipsInFloat;
    private AncestorClips _lastClips;

    /// <summary>A clip of the clip chain of a fragment: the overflow clip of a box, or its <c>clip</c> rectangle (https://drafts.fxtf.org/css-masking/#clip-property).</summary>
    /// <param name="Fragment">The box that clips.</param>
    /// <param name="IsCssClip">Whether the clip is the <c>clip</c> rectangle of the box (else its overflow clip).</param>
    /// <param name="IsLineClampClip">Whether the clip is the block-end content edge of a clamped line-clamp container, which clips its floats (see <see cref="LineClamp"/>).</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ClipEntry(BoxFragment Fragment, bool IsCssClip, bool IsLineClampClip = false);

    /// <summary>
    /// A clip and the clips around it. The chains share their outer clips: the chain of a box only adds its own clips to the one of
    /// its parent, so the size of the chains of nested boxes does not depend on their depth. The empty chain is null.
    /// </summary>
    private sealed class ClipChain(ClipEntry entry, ClipChain? outer, int cssClipCount)
    {
        /// <summary>The innermost clip.</summary>
        public ClipEntry Entry { get; } = entry;

        /// <summary>The clips around the innermost one, or null.</summary>
        public ClipChain? Outer { get; } = outer;

        /// <summary>The number of clips.</summary>
        public int Count { get; } = (outer?.Count ?? 0) + 1;

        /// <summary>The number of clips that are the clip rectangle of the first fragment of a box (the ones counted by <see cref="CountCssClips"/>).</summary>
        public int CssClipCount { get; } = cssClipCount;
    }

    /// <summary>The clips of the children of a box.</summary>
    /// <param name="Clips">The clips.</param>
    /// <param name="ReachesGroup">Whether the root of the current stacking context is an ancestor in the fragment tree: the clips end with its deferred clips (see <see cref="Group.DeferredClips"/>).</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct AncestorClips(ClipChain? Clips, bool ReachesGroup);

    /// <summary>An ancestor whose clips apply to a fragment.</summary>
    /// <param name="Fragment">The ancestor.</param>
    /// <param name="InFloat">Whether the fragment is in a float that is in the ancestor.</param>
    /// <param name="TableGrid">The table grid box that also clips the fragment, or null.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct WalkedBox(BoxFragment Fragment, bool InFloat, BoxFragment? TableGrid);

    /// <summary>
    /// Returns the clips of a fragment in the current stacking context: its ancestors in the fragment tree (its
    /// containing block chain) that clip their overflow or have a <c>clip</c> rectangle, up to the root of the stacking context (its
    /// clips apply to its descendants), the <c>clip</c> rectangle of the fragment itself (it clips the box and its contents), and
    /// its overflow clip when <paramref name="includeSelf"/> is set (the contents of a replaced box). The clips of the ancestors of
    /// the stacking context were applied when it started. When the containing block of the fragment is outside of the stacking
    /// context, its clips are the ones up to the root of the enclosing stacking context that contains it: the ones around that
    /// root were applied when it started, in the coordinates of its parent, and its transform must not apply to them.
    /// </summary>
    private ClipChain? GetClipChain(Fragment fragment, bool includeSelf, bool includeSelfCssClip = true)
    {
        // "If the root element clips its overflow, the ::view-transition pseudo-element is exempted from that clip": the clips of
        // the ancestors of the root element of a scoped view transition were applied by the group of its transform
        var box = fragment as BoxFragment;
        if (box is { Box.IsScopedViewTransitionRoot: true })
            return null;

        ClipChain? chain;
        if (ReferenceEquals(fragment, _group.Fragment))
        {
            chain = _group.DeferredClips;
        }
        else
        {
            var ancestorClips = GetClipsOfAncestors(fragment);
            chain = ancestorClips.Clips;
            if (_hasCssClips && fragment.Box is { } layoutBox)
            {
                chain = AddCssClipsOutsideOfContainingBlocks(ancestorClips, layoutBox);
            }

            // The clip rectangle of the root of the stacking context is applied by the stacking context (after its filters)
            if (includeSelfCssClip && box is not null && HasCssClip(box))
            {
                chain = AddClip(chain, new ClipEntry(box, IsCssClip: true));
            }
        }

        if (includeSelf && box is { ClipsOverflow: true, Parent: not null })
        {
            chain = AddClip(chain, new ClipEntry(box, IsCssClip: false));
        }

        return chain;
    }

    /// <summary>Returns the chain of a clip in other clips.</summary>
    private ClipChain AddClip(ClipChain? outer, ClipEntry entry)
    {
        ref var chain = ref CollectionsMarshal.GetValueRefOrAddDefault(_clipChains, (outer, entry), out _);
        return chain ??= new ClipChain(entry, outer, (outer?.CssClipCount ?? 0) + (entry.IsCssClip && ReferenceEquals(_engine.GetFirstFragment(entry.Fragment.Box), entry.Fragment) ? 1 : 0));
    }

    /// <summary>
    /// Returns the clips of the ancestors of a fragment, up to the root of the current stacking context or of the enclosing one that
    /// contains the fragment, and the clips of the ancestors of this root that are applied in its stacking context
    /// (<see cref="Group.DeferredClips"/>).
    /// </summary>
    /// <remarks>
    /// They are kept by box: a box has the clips of its parent and its own ones, and walking up all the ancestors of each
    /// fragment takes a time quadratic in the depth of the boxes.
    /// </remarks>
    private AncestorClips GetClipsOfAncestors(Fragment fragment)
    {
        // https://drafts.csswg.org/css-overflow-4/#line-clamp: the floats of a line-clamp container (that are not hidden) are
        // clipped to its block-end content edge (WPT css/css-overflow/line-clamp/line-clamp-with-floats-005.html)
        var group = _group;
        var inFloat = IsFloat(fragment);
        var walked = _walkedBoxes;
        walked.Clear();

        // The nearest ancestor whose clips are known, or the root of the stacking context
        AncestorClips result = default;
        var child = fragment;
        for (var ancestor = fragment.Parent; ancestor is not null; child = ancestor, ancestor = ancestor.Parent)
        {
            _walkedAncestorCount++;
            if (ancestor is not BoxFragment box)
                continue;

            // The table grid box takes the overflow of the table (see ScrollContainers.GetUsedOverflow): it also clips the
            // absolutely positioned children of the table wrapper box, their containing block (as in the browsers)
            var tableGrid = box.Box.Kind == ContainerBoxKind.TableWrapper && child is BoxFragment { Box.IsOutOfFlow: true } positioned && PositionedLayout.IsAbsolutelyPositioned(positioned.Box)
                ? box.GetClippingTableGrid()
                : null;
            if (tableGrid is null)
            {
                if (ReferenceEquals(box, _lastClipsBox) && ReferenceEquals(group, _lastClipsGroup) && inFloat == _lastClipsInFloat)
                {
                    result = _lastClips;
                    break;
                }

                if (group.GetChildrenClips(inFloat).TryGetValue(box, out result))
                    break;
            }

            // Another fragment of the inline box of the group, or a block split out of it
            if (ReferenceEquals(box, group.InlineContainer))
            {
                result = new AncestorClips(group.DeferredClips, ReachesGroup: true);
                break;
            }

            walked.Add(new WalkedBox(box, inFloat, tableGrid));
            if (ReferenceEquals(box, group.Fragment))
            {
                result = new AncestorClips(group.DeferredClips, ReachesGroup: true);
                break;
            }

            if (_openGroups.TryGetValue(box, out var enclosingGroup))
            {
                result = new AncestorClips(enclosingGroup.DeferredClips, ReachesGroup: false);
                break;
            }

            inFloat |= IsFloat(box);
        }

        for (var i = walked.Count - 1; i >= 0; i--)
        {
            var (box, isInFloat, tableGrid) = walked[i];
            var chain = result.Clips;
            if (!_openGroups.ContainsKey(box) && HasCssClip(box))
            {
                chain = AddClip(chain, new ClipEntry(box, IsCssClip: true));
            }

            if (tableGrid is not null)
            {
                chain = AddClip(chain, new ClipEntry(tableGrid, IsCssClip: false));
            }

            // The viewport only clips to itself
            if (box is { ClipsOverflow: true, Parent: not null })
            {
                chain = AddClip(chain, new ClipEntry(box, IsCssClip: false));
            }

            if (isInFloat && box.IsLineClampContainer)
            {
                chain = AddClip(chain, new ClipEntry(box, IsCssClip: false, IsLineClampClip: true));
            }

            result = result with { Clips = chain };
            if (tableGrid is null)
            {
                group.GetChildrenClips(isInFloat).Add(box, result);
                (_lastClipsBox, _lastClipsGroup, _lastClipsInFloat, _lastClips) = (box, group, isInFloat, result);
            }
        }

        return result;

        static bool IsFloat(Fragment fragment) => fragment is BoxFragment { Box.IsOutOfFlow: true } box && !PositionedLayout.IsAbsolutelyPositioned(box.Box);
    }

    /// <summary>
    /// Adds the clip rectangles of the ancestors of a box in the box tree that are not in the clips of its containing blocks, outside of
    /// these clips and inside of the deferred clips of the stacking context (https://drafts.fxtf.org/css-masking/#clip-property: the
    /// clip rectangle clips all the descendants, also the ones whose containing block is outside of the box, e.g. a fixed
    /// positioned descendant).
    /// </summary>
    private ClipChain? AddCssClipsOutsideOfContainingBlocks(AncestorClips ancestorClips, LayoutBox layoutBox)
    {
        var chain = ancestorClips.Clips;
        var cssClipCount = CountCssClips(layoutBox.Parent);
        if (cssClipCount == 0)
            return chain;

        // The containing blocks are ancestors in the box tree: no clip rectangle is missing when there are as many ones in both, up
        // to the root of the stacking context, or up to the root of the document when no box has one from the root of the stacking
        // context (the walk up the ancestors is only done for the boxes that escape a clip rectangle)
        var groupBox = _group.Fragment?.Box;
        var groupCssClipCount = CountCssClips(groupBox);
        var deferredClips = ancestorClips.ReachesGroup ? _group.DeferredClips : null;
        if ((ancestorClips.ReachesGroup || groupCssClipCount == 0) && cssClipCount - groupCssClipCount == (chain?.CssClipCount ?? 0) - (deferredClips?.CssClipCount ?? 0))
            return chain;

        var containingBlockClips = new List<ClipEntry>();
        var cssClips = new HashSet<BoxFragment>(ReferenceEqualityComparer.Instance);
        for (var clip = chain; clip is not null && !ReferenceEquals(clip, deferredClips); clip = clip.Outer)
        {
            containingBlockClips.Add(clip.Entry);
            if (clip.Entry.IsCssClip)
            {
                cssClips.Add(clip.Entry.Fragment);
            }
        }

        var containingBlockClipCount = containingBlockClips.Count;
        for (var box = layoutBox.Parent; box is not null && !ReferenceEquals(box, groupBox); box = box.Parent)
        {
            _walkedAncestorCount++;
            if (GetFirstCssClipFragment(box) is { } clipper && cssClips.Add(clipper))
            {
                containingBlockClips.Add(new ClipEntry(clipper, IsCssClip: true));
            }
        }

        // The containing block is outside of the stacking context: the deferred clips of the stacking context do not apply to the box,
        // except the clip rectangles
        if (!ancestorClips.ReachesGroup)
        {
            for (var clip = _group.DeferredClips; clip is not null; clip = clip.Outer)
            {
                if (clip.Entry.IsCssClip && cssClips.Add(clip.Entry.Fragment))
                {
                    containingBlockClips.Add(clip.Entry);
                }
            }
        }

        if (containingBlockClips.Count == containingBlockClipCount)
            return chain;

        chain = deferredClips;
        for (var i = containingBlockClips.Count - 1; i >= 0; i--)
        {
            chain = AddClip(chain, containingBlockClips[i]);
        }

        return chain;
    }

    /// <summary>Returns the first fragment of a box when it has a clip rectangle, or null.</summary>
    private BoxFragment? GetFirstCssClipFragment(LayoutBox box) => !box.IsAnonymous && _engine.GetFirstFragment(box) is BoxFragment fragment && HasCssClip(fragment) ? fragment : null;

    /// <summary>Returns the number of boxes that have a clip rectangle among a box and its ancestors in the box tree.</summary>
    private int CountCssClips(LayoutBox? box)
    {
        if (box is null)
            return 0;

        if (_cssClipCounts.TryGetValue(box, out var count))
            return count;

        var walked = new Stack<LayoutBox>();
        for (LayoutBox? ancestor = box; ancestor is not null && !_cssClipCounts.TryGetValue(ancestor, out count); ancestor = ancestor.Parent)
        {
            walked.Push(ancestor);
        }

        while (walked.TryPop(out var current))
        {
            if (GetFirstCssClipFragment(current) is not null)
            {
                count++;
            }

            _cssClipCounts.Add(current, count);
        }

        return count;
    }

    /// <summary>Returns the clips that two chains have in common, from the outermost.</summary>
    private static ClipChain? GetCommonClips(ClipChain? first, ClipChain? second)
    {
        // The equal chains are the same object (see AddClip)
        while (!ReferenceEquals(first, second))
        {
            var firstCount = first?.Count ?? 0;
            var secondCount = second?.Count ?? 0;
            if (firstCount >= secondCount)
            {
                first = first!.Outer;
            }

            if (secondCount >= firstCount)
            {
                second = second!.Outer;
            }
        }

        return first;
    }

    /// <summary>Returns the clips of a chain that are inside of the outer clips <paramref name="outer"/>, without them.</summary>
    private ClipChain? RemoveOuterClips(ClipChain? chain, ClipChain? outer)
    {
        if (outer is null)
            return chain;

        var clips = new List<ClipEntry>();
        for (var clip = chain; !ReferenceEquals(clip, outer); clip = clip!.Outer)
        {
            clips.Add(clip!.Entry);
        }

        ClipChain? result = null;
        for (var i = clips.Count - 1; i >= 0; i--)
        {
            result = AddClip(result, clips[i]);
        }

        return result;
    }

    /// <summary>Restores the clips of the current group that are not in <paramref name="chain"/>, and applies the missing ones.</summary>
    private void SyncClips(ClipChain? chain)
    {
        var group = _group;
        if (ReferenceEquals(group.Clips, chain))
            return;

        var common = GetCommonClips(group.Clips, chain);
        if (!ReferenceEquals(common, group.Clips))
        {
            _builder.RestoreTo(group.SaveCount + (common?.Count ?? 0));
        }

        var added = _addedClips;
        added.Clear();
        for (var clip = chain; !ReferenceEquals(clip, common); clip = clip!.Outer)
        {
            added.Add(clip!.Entry);
        }

        for (var i = added.Count - 1; i >= 0; i--)
        {
            var clip = added[i];
            _builder.Save();
            var offset = GetOffsetInRoot(clip.Fragment) - group.Origin;
            if (clip.IsLineClampClip)
            {
                AddLineClampClip(clip.Fragment, offset);
            }
            else if (clip.IsCssClip)
            {
                AddCssClip(clip.Fragment, offset);
            }
            else
            {
                AddOverflowClip(clip.Fragment, offset);
            }
        }

        group.Clips = chain;
    }
}
