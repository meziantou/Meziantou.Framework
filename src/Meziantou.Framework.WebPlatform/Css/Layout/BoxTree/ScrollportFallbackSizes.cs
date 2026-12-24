using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The sizes of the nearest scroll containers that the layouts of the orthogonal flows of a box tree used
/// (https://drafts.csswg.org/css-writing-modes-4/#orthogonal-auto, see <see cref="FormattingContext.GetScrollportFallbackSize"/>). An
/// orthogonal flow reads the style of an ancestor that may be far above it: the size is not in the constraint spaces of the boxes between
/// them, which are the keys of the layout result cache and of the caches of the measures (<see cref="LayoutResultCache"/>). When the styles
/// of the boxes above a flow change, <see cref="Invalidate"/> drops the results that used another size.
/// </summary>
internal sealed class ScrollportFallbackSizes
{
    private const int MinPruneCount = 64;

    private readonly Dictionary<ContainerBox, (double Size, bool Horizontal)> _sizes = [];
    private int _pruneCount = MinPruneCount;

    /// <summary>The boxes that contain the boxes of <see cref="_sizes"/> (and boxes that contained them), or null when they are not known: the flows of a box are found without reading all the flows of the tree.</summary>
    private HashSet<ContainerBox>? _containers;

    /// <summary>Records the size used by the layout of an orthogonal flow. The results that used the previous one must be dropped already (see <see cref="Invalidate"/>).</summary>
    public void Record(ContainerBox box, double size, bool horizontal)
    {
        CollectionsMarshal.GetValueRefOrAddDefault(_sizes, box, out var exists) = (size, horizontal);
        if (_containers is not null)
        {
            AddContainers(_containers, box);
        }

        if (!exists && _sizes.Count > _pruneCount)
        {
            // (the layout may build boxes again: the previous ones are not in the tree anymore)
            foreach (var recordedBox in _sizes.Keys)
            {
                if (!IsInTree(recordedBox))
                {
                    _sizes.Remove(recordedBox);
                }
            }

            _pruneCount = Math.Max(MinPruneCount, _sizes.Count * 2);
        }

        static bool IsInTree(ContainerBox box)
        {
            for (var current = box.Parent; current is not null; current = current.Parent)
            {
                if (current.Kind == ContainerBoxKind.Viewport)
                    return true;
            }

            return false;
        }
    }

    private static void AddContainers(HashSet<ContainerBox> containers, ContainerBox box)
    {
        // (the containers of a box of the set are in the set)
        for (var current = box.Parent; current is not null && containers.Add(current); current = current.Parent)
        {
        }
    }

    /// <summary>
    /// Drops the results of the orthogonal flows in a box whose nearest scroll container has another size than the one they used, and the
    /// ones of the boxes that contain them, up to <paramref name="root"/>: its style or the ones of its descendants changed.
    /// </summary>
    public void Invalidate(ContainerBox root)
    {
        if (_sizes.Count == 0)
            return;

        if (root.Kind == ContainerBoxKind.Viewport)
        {
            // (after a change of the tree: the boxes may have other containers)
            _containers = null;
            foreach (var box in _sizes.Keys)
            {
                if (IsDescendant(box, root))
                {
                    InvalidateFlow(box, root);
                }
            }

            return;
        }

        // A layout sets the styles of each of the anchor-positioned boxes several times: only their own flows are read
        if (_containers is null)
        {
            _containers = [];
            foreach (var box in _sizes.Keys)
            {
                AddContainers(_containers, box);
            }
        }

        if (!_containers.Contains(root))
            return;

        var containers = new Stack<ContainerBox>();
        containers.Push(root);
        while (containers.TryPop(out var container))
        {
            for (var child = container.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is not ContainerBox childBox)
                    continue;

                if (_sizes.ContainsKey(childBox))
                {
                    InvalidateFlow(childBox, root);
                }

                if (_containers.Contains(childBox))
                {
                    containers.Push(childBox);
                }
            }
        }

        void InvalidateFlow(ContainerBox box, ContainerBox root)
        {
            var (size, horizontal) = _sizes[box];
            if (FormattingContext.GetScrollportFallbackSize(box, horizontal) == size)
                return;

            LayoutResultCache.Invalidate(box, root);

            // (the results that remain do not use a size)
            _sizes.Remove(box);
        }

        static bool IsDescendant(ContainerBox box, ContainerBox root)
        {
            for (var current = box.Parent; current is not null; current = current.Parent)
            {
                if (ReferenceEquals(current, root))
                    return true;
            }

            return false;
        }
    }
}
