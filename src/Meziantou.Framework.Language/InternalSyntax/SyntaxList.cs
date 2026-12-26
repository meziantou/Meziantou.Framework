using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Language.InternalSyntax;

/// <summary>A sequence of children held in a single slot of its parent.</summary>
/// <remarks>
/// A list of one is represented by the element itself rather than by a list node, and an empty list by nothing at
/// all, so the common shapes cost no allocation. Lists of 2 or 3 children store them directly as fields without an array
/// allocation. The red layer flattens lists when it presents children, which is why a list is never visible as a node of its own.
/// </remarks>
internal abstract class SyntaxList : GreenNode
{
    /// <summary>
    /// Past this many children, the offset of each child is precomputed. Without it, walking a list would ask for
    /// offsets one at a time and re-sum the widths before each, which is quadratic in the length of the list.
    /// </summary>
    private const int PrecomputeOffsetsThreshold = 9;

    private protected SyntaxList()
        : base(ListKind)
    {
    }

    private protected SyntaxList(SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(ListKind, diagnostics, annotations)
    {
    }

    public sealed override string KindText => "List";

    /// <summary>Builds the node that holds <paramref name="children"/>, collapsing the empty and single-child cases.</summary>
    /// <returns><see langword="null"/> for no children, the child itself for one, otherwise a list.</returns>
    internal static GreenNode? List(ReadOnlySpan<GreenNode?> children)
    {
        var length = children.Length;
        if (length == 0)
            return null;

        if (length == 1)
            return children[0];

        if (length == 2)
        {
            var c0 = children[0];
            var c1 = children[1];
            if (c0 is not null && c1 is not null)
                return new WithTwoChildren(c0, c1);
            return c0 ?? c1;
        }

        if (length == 3)
        {
            var c0 = children[0];
            var c1 = children[1];
            var c2 = children[2];
            if (c0 is not null && c1 is not null && c2 is not null)
                return new WithThreeChildren(c0, c1, c2);
        }

        if (length == 4)
        {
            var c0 = children[0];
            var c1 = children[1];
            var c2 = children[2];
            var c3 = children[3];
            if (c0 is not null && c1 is not null && c2 is not null && c3 is not null)
                return new WithFourChildren(c0, c1, c2, c3);
        }

        var count = 0;
        foreach (var child in children)
        {
            if (child is not null)
            {
                count++;
            }
        }

        if (count == 0)
            return null;

        if (count == length)
        {
            // A bulk copy: storing the children one by one checks the type of the array for each of them
            // The children are not null: count is the number of non-null children
            var copy = new GreenNode[count];
            children.CopyTo(copy!);
            return new WithManyChildren(copy);
        }

        if (count == 1)
        {
            foreach (var child in children)
            {
                if (child is not null)
                    return child;
            }
        }

        if (count == 2)
        {
            GreenNode? first = null;
            foreach (var child in children)
            {
                if (child is not null)
                {
                    if (first is null)
                        first = child;
                    else
                        return new WithTwoChildren(first, child);
                }
            }
        }

        if (count == 3)
        {
            GreenNode? first = null;
            GreenNode? second = null;
            foreach (var child in children)
            {
                if (child is not null)
                {
                    if (first is null)
                        first = child;
                    else if (second is null)
                        second = child;
                    else
                        return new WithThreeChildren(first, second, child);
                }
            }
        }

        if (count == 4)
        {
            GreenNode? first = null;
            GreenNode? second = null;
            GreenNode? third = null;
            foreach (var child in children)
            {
                if (child is not null)
                {
                    if (first is null)
                        first = child;
                    else if (second is null)
                        second = child;
                    else if (third is null)
                        third = child;
                    else
                        return new WithFourChildren(first, second, third, child);
                }
            }
        }

        var compacted = new GreenNode[count];
        var index = 0;
        foreach (var child in children)
        {
            if (child is not null)
            {
                compacted[index++] = child;
            }
        }

        return new WithManyChildren(compacted);
    }

    /// <summary>Builds the node that holds non-null <paramref name="children"/>, collapsing the empty and single-child cases without scanning for nulls.</summary>
    internal static GreenNode? ListNonNull(ReadOnlySpan<GreenNode?> children)
    {
        switch (children.Length)
        {
            case 0:
                return null;
            case 1:
                return children[0];
            case 2:
                return new WithTwoChildren(children[0]!, children[1]!);
            case 3:
                return new WithThreeChildren(children[0]!, children[1]!, children[2]!);
            case 4:
                return new WithFourChildren(children[0]!, children[1]!, children[2]!, children[3]!);
            default:
                var copy = new GreenNode[children.Length];
                children.CopyTo(copy!);
                return new WithManyChildren(copy);
        }
    }

    /// <summary>Builds a list node even for a single child, for callers that must project the result into a red node.</summary>
    /// <remarks>
    /// <see cref="List"/> collapses a single child to the child itself, which is right for trivia and tokens because
    /// those are read straight off the green node. A sequence that has to become a red list cannot collapse to a bare
    /// token, because a token has no red node of its own.
    /// </remarks>
    internal static GreenNode? ListNode(ReadOnlySpan<GreenNode?> children)
    {
        if (List(children) is not { } collapsed)
            return null;

        if (collapsed.IsList || !collapsed.IsToken)
            return collapsed;

        return new WithOneChild(collapsed);
    }

    /// <summary>Appends one sequence of children to another, treating a non-list as a sequence of one.</summary>
    internal static GreenNode? Concat(GreenNode? left, GreenNode? right)
    {
        if (left is null)
            return right;

        if (right is null)
            return left;

        var leftCount = left.IsList ? left.SlotCount : 1;
        var rightCount = right.IsList ? right.SlotCount : 1;
        if (leftCount == 1 && rightCount == 1)
            return new WithTwoChildren(left, right);

        var children = new GreenNode[leftCount + rightCount];
        CopyTo(left, children, 0);
        CopyTo(right, children, leftCount);

        return children.Length switch
        {
            3 => new WithThreeChildren(children[0], children[1], children[2]),
            4 => new WithFourChildren(children[0], children[1], children[2], children[3]),
            _ => new WithManyChildren(children),
        };

        static void CopyTo(GreenNode node, GreenNode[] destination, int offset)
        {
            if (!node.IsList)
            {
                destination[offset] = node;
                return;
            }

            for (var i = 0; i < node.SlotCount; i++)
            {
                destination[offset + i] = node.GetSlot(i)!;
            }
        }
    }

    /// <summary>Returns the index of the child that covers <paramref name="offset"/>, which is relative to this list.</summary>
    internal abstract int FindSlotIndexContainingOffset(int offset);

    /// <remarks>
    /// A list that holds a single token was built that way on purpose, to be projected into a red list, so it stays a
    /// list rather than collapsing to the token.
    /// </remarks>
    internal sealed override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots) => ListNode(slots);

    internal sealed override SyntaxNode CreateRed(SyntaxNode? parent, int position) => new Syntax.SyntaxListNode(this, parent, position);

    private sealed class WithOneChild : SyntaxList
    {
        private readonly GreenNode _child0;

        internal WithOneChild(GreenNode child0)
        {
            _child0 = child0;
            SlotCount = 1;
            FullWidth = child0.FullWidth;
            var childFlags = child0.Flags;
            if ((childFlags & NodeFlags.ContainsToken) != NodeFlags.None)
            {
                _leadingTriviaWidth = child0._leadingTriviaWidth;
                _trailingTriviaWidth = child0._trailingTriviaWidth;
                SetFlags((childFlags & NodeFlags.InheritMask) | NodeFlags.ContainsToken);
            }
            else
            {
                SetFlags(childFlags & NodeFlags.InheritMask);
            }
        }

        private WithOneChild(GreenNode child0, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
            : base(diagnostics, annotations)
        {
            _child0 = child0;
            SlotCount = 1;
            FullWidth = child0.FullWidth;
            var childFlags = child0.Flags;
            if ((childFlags & NodeFlags.ContainsToken) != NodeFlags.None)
            {
                _leadingTriviaWidth = child0._leadingTriviaWidth;
                _trailingTriviaWidth = child0._trailingTriviaWidth;
                SetFlags((childFlags & NodeFlags.InheritMask) | NodeFlags.ContainsToken);
            }
            else
            {
                SetFlags(childFlags & NodeFlags.InheritMask);
            }
        }

        internal override GreenNode? GetSlot(int index) => index == 0 ? _child0 : null;

        internal override int GetSlotOffset(int index) => 0;

        internal override int FindSlotIndexContainingOffset(int offset) => 0;

        internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new WithOneChild(_child0, diagnostics, GetAnnotations());
        internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new WithOneChild(_child0, GetDiagnostics(), annotations);
    }

    private sealed class WithTwoChildren : SyntaxList
    {
        private readonly GreenNode _child0;
        private readonly GreenNode _child1;

        internal WithTwoChildren(GreenNode child0, GreenNode child1)
        {
            _child0 = child0;
            _child1 = child1;
            SlotCount = 2;
            FullWidth = child0.FullWidth + child1.FullWidth;
            InitFlags(child0, child1);
        }

        private WithTwoChildren(GreenNode child0, GreenNode child1, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
            : base(diagnostics, annotations)
        {
            _child0 = child0;
            _child1 = child1;
            SlotCount = 2;
            FullWidth = child0.FullWidth + child1.FullWidth;
            InitFlags(child0, child1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void InitFlags(GreenNode child0, GreenNode child1)
        {
            var f0 = child0.Flags;
            var f1 = child1.Flags;
            var flags = (f0 | f1) & NodeFlags.InheritMask;
            if ((f0 & NodeFlags.ContainsToken) != NodeFlags.None)
            {
                flags |= NodeFlags.ContainsToken;
                _leadingTriviaWidth = child0._leadingTriviaWidth;
                _trailingTriviaWidth = (f1 & NodeFlags.ContainsToken) != NodeFlags.None ? child1._trailingTriviaWidth : child0._trailingTriviaWidth;
            }
            else if ((f1 & NodeFlags.ContainsToken) != NodeFlags.None)
            {
                flags |= NodeFlags.ContainsToken;
                _leadingTriviaWidth = child1._leadingTriviaWidth;
                _trailingTriviaWidth = child1._trailingTriviaWidth;
            }

            SetFlags(flags);
        }

        internal override GreenNode? GetSlot(int index) => index switch
        {
            0 => _child0,
            1 => _child1,
            _ => null,
        };

        internal override int GetSlotOffset(int index) => index == 0 ? 0 : _child0.FullWidth;

        internal override int FindSlotIndexContainingOffset(int offset) => offset < _child0.FullWidth ? 0 : 1;

        internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new WithTwoChildren(_child0, _child1, diagnostics, GetAnnotations());
        internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new WithTwoChildren(_child0, _child1, GetDiagnostics(), annotations);
    }

    private sealed class WithThreeChildren : SyntaxList
    {
        private readonly GreenNode _child0;
        private readonly GreenNode _child1;
        private readonly GreenNode _child2;

        internal WithThreeChildren(GreenNode child0, GreenNode child1, GreenNode child2)
        {
            _child0 = child0;
            _child1 = child1;
            _child2 = child2;
            SlotCount = 3;
            FullWidth = child0.FullWidth + child1.FullWidth + child2.FullWidth;
            InitFlags(child0, child1, child2);
        }

        private WithThreeChildren(GreenNode child0, GreenNode child1, GreenNode child2, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
            : base(diagnostics, annotations)
        {
            _child0 = child0;
            _child1 = child1;
            _child2 = child2;
            SlotCount = 3;
            FullWidth = child0.FullWidth + child1.FullWidth + child2.FullWidth;
            InitFlags(child0, child1, child2);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void InitFlags(GreenNode child0, GreenNode child1, GreenNode child2)
        {
            var f0 = child0.Flags;
            var f1 = child1.Flags;
            var f2 = child2.Flags;
            var combined = f0 | f1 | f2;
            var flags = combined & NodeFlags.InheritMask;
            if ((combined & NodeFlags.ContainsToken) != NodeFlags.None)
            {
                flags |= NodeFlags.ContainsToken;
                _leadingTriviaWidth = (f0 & NodeFlags.ContainsToken) != NodeFlags.None
                    ? child0._leadingTriviaWidth
                    : (f1 & NodeFlags.ContainsToken) != NodeFlags.None ? child1._leadingTriviaWidth : child2._leadingTriviaWidth;
                _trailingTriviaWidth = (f2 & NodeFlags.ContainsToken) != NodeFlags.None
                    ? child2._trailingTriviaWidth
                    : (f1 & NodeFlags.ContainsToken) != NodeFlags.None ? child1._trailingTriviaWidth : child0._trailingTriviaWidth;
            }

            SetFlags(flags);
        }

        internal override GreenNode? GetSlot(int index) => index switch
        {
            0 => _child0,
            1 => _child1,
            2 => _child2,
            _ => null,
        };

        internal override int GetSlotOffset(int index) => index switch
        {
            0 => 0,
            1 => _child0.FullWidth,
            _ => _child0.FullWidth + _child1.FullWidth,
        };

        internal override int FindSlotIndexContainingOffset(int offset)
        {
            var w0 = _child0.FullWidth;
            if (offset < w0)
                return 0;

            return offset < w0 + _child1.FullWidth ? 1 : 2;
        }

        internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new WithThreeChildren(_child0, _child1, _child2, diagnostics, GetAnnotations());
        internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new WithThreeChildren(_child0, _child1, _child2, GetDiagnostics(), annotations);
    }

    private sealed class WithFourChildren : SyntaxList
    {
        private readonly GreenNode _child0;
        private readonly GreenNode _child1;
        private readonly GreenNode _child2;
        private readonly GreenNode _child3;

        internal WithFourChildren(GreenNode child0, GreenNode child1, GreenNode child2, GreenNode child3)
        {
            _child0 = child0;
            _child1 = child1;
            _child2 = child2;
            _child3 = child3;
            SlotCount = 4;
            FullWidth = child0.FullWidth + child1.FullWidth + child2.FullWidth + child3.FullWidth;
            InitFlags(child0, child1, child2, child3);
        }

        private WithFourChildren(GreenNode child0, GreenNode child1, GreenNode child2, GreenNode child3, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
            : base(diagnostics, annotations)
        {
            _child0 = child0;
            _child1 = child1;
            _child2 = child2;
            _child3 = child3;
            SlotCount = 4;
            FullWidth = child0.FullWidth + child1.FullWidth + child2.FullWidth + child3.FullWidth;
            InitFlags(child0, child1, child2, child3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void InitFlags(GreenNode child0, GreenNode child1, GreenNode child2, GreenNode child3)
        {
            var f0 = child0.Flags;
            var f1 = child1.Flags;
            var f2 = child2.Flags;
            var f3 = child3.Flags;
            var combined = f0 | f1 | f2 | f3;
            var flags = combined & NodeFlags.InheritMask;
            if ((combined & NodeFlags.ContainsToken) != NodeFlags.None)
            {
                flags |= NodeFlags.ContainsToken;
                _leadingTriviaWidth = (f0 & NodeFlags.ContainsToken) != NodeFlags.None
                    ? child0._leadingTriviaWidth
                    : (f1 & NodeFlags.ContainsToken) != NodeFlags.None
                        ? child1._leadingTriviaWidth
                        : (f2 & NodeFlags.ContainsToken) != NodeFlags.None ? child2._leadingTriviaWidth : child3._leadingTriviaWidth;
                _trailingTriviaWidth = (f3 & NodeFlags.ContainsToken) != NodeFlags.None
                    ? child3._trailingTriviaWidth
                    : (f2 & NodeFlags.ContainsToken) != NodeFlags.None
                        ? child2._trailingTriviaWidth
                        : (f1 & NodeFlags.ContainsToken) != NodeFlags.None ? child1._trailingTriviaWidth : child0._trailingTriviaWidth;
            }

            SetFlags(flags);
        }

        internal override GreenNode? GetSlot(int index) => index switch
        {
            0 => _child0,
            1 => _child1,
            2 => _child2,
            3 => _child3,
            _ => null,
        };

        internal override int GetSlotOffset(int index) => index switch
        {
            0 => 0,
            1 => _child0.FullWidth,
            2 => _child0.FullWidth + _child1.FullWidth,
            _ => _child0.FullWidth + _child1.FullWidth + _child2.FullWidth,
        };

        internal override int FindSlotIndexContainingOffset(int offset)
        {
            var running = _child0.FullWidth;
            if (offset < running)
                return 0;

            running += _child1.FullWidth;
            if (offset < running)
                return 1;

            running += _child2.FullWidth;
            return offset < running ? 2 : 3;
        }

        internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new WithFourChildren(_child0, _child1, _child2, _child3, diagnostics, GetAnnotations());
        internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new WithFourChildren(_child0, _child1, _child2, _child3, GetDiagnostics(), annotations);
    }

    internal sealed class WithManyChildren : SyntaxList
    {
        private readonly GreenNode[] _children;
        private int[]? _childOffsets;

        internal WithManyChildren(GreenNode[] children)
        {
            _children = children;
            Init(children);
        }

        private WithManyChildren(GreenNode[] children, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
            : base(diagnostics, annotations)
        {
            _children = children;
            Init(children);
        }

        internal GreenNode[] Children => _children;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Init(GreenNode[] children)
        {
            var length = children.Length;
            SlotCount = length;

            var fullWidth = 0;
            var combinedFlags = NodeFlags.None;
            for (var i = 0; i < length; i++)
            {
                var child = children[i];
                fullWidth += child.FullWidth;
                combinedFlags |= child.Flags;
            }

            FullWidth = fullWidth;
            if ((combinedFlags & NodeFlags.ContainsToken) != NodeFlags.None)
            {
                SetFlags((combinedFlags & NodeFlags.InheritMask) | NodeFlags.ContainsToken);
                if ((children[0].Flags & NodeFlags.ContainsToken) != NodeFlags.None)
                {
                    _leadingTriviaWidth = children[0]._leadingTriviaWidth;
                }
                else
                {
                    for (var i = 1; i < length; i++)
                    {
                        var child = children[i];
                        if ((child.Flags & NodeFlags.ContainsToken) != NodeFlags.None)
                        {
                            _leadingTriviaWidth = child._leadingTriviaWidth;
                            break;
                        }
                    }
                }

                if ((children[length - 1].Flags & NodeFlags.ContainsToken) != NodeFlags.None)
                {
                    _trailingTriviaWidth = children[length - 1]._trailingTriviaWidth;
                }
                else
                {
                    for (var i = length - 2; i >= 0; i--)
                    {
                        var child = children[i];
                        if ((child.Flags & NodeFlags.ContainsToken) != NodeFlags.None)
                        {
                            _trailingTriviaWidth = child._trailingTriviaWidth;
                            break;
                        }
                    }
                }
            }
            else
            {
                SetFlags(combinedFlags & NodeFlags.InheritMask);
            }
        }

        private int[] EnsureChildOffsets()
        {
            var offsets = Volatile.Read(ref _childOffsets);
            if (offsets is not null)
                return offsets;

            var children = _children;
            var length = children.Length;
            offsets = new int[length];
            var running = 0;
            for (var i = 0; i < length; i++)
            {
                offsets[i] = running;
                running += children[i].FullWidth;
            }

            return Interlocked.CompareExchange(ref _childOffsets, offsets, comparand: null) ?? offsets;
        }

        internal override GreenNode? GetSlot(int index) => _children[index];

        internal override int GetSlotOffset(int index)
        {
            var children = _children;
            if (children.Length >= PrecomputeOffsetsThreshold)
                return EnsureChildOffsets()[index];

            var offset = 0;
            for (var i = 0; i < index; i++)
            {
                offset += children[i].FullWidth;
            }

            return offset;
        }

        internal override int FindSlotIndexContainingOffset(int offset)
        {
            var children = _children;
            if (children.Length < PrecomputeOffsetsThreshold)
            {
                var running = 0;
                for (var i = 0; i < children.Length; i++)
                {
                    running += children[i].FullWidth;
                    if (offset < running)
                        return i;
                }

                return children.Length - 1;
            }

            var offsets = EnsureChildOffsets();
            var low = 0;
            var high = offsets.Length - 1;
            while (low < high)
            {
                var middle = low + ((high - low + 1) / 2);
                if (offsets[middle] <= offset)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return low;
        }

        internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new WithManyChildren(_children, diagnostics, GetAnnotations());
        internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new WithManyChildren(_children, GetDiagnostics(), annotations);
    }
}
