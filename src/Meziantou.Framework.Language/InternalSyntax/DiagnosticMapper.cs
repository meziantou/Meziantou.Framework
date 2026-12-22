using System.Runtime.InteropServices;

namespace Meziantou.Framework.Language.InternalSyntax;

/// <summary>Finds where the diagnostics of a node are once an edit replaced some of its children.</summary>
/// <remarks>
/// A diagnostic is stored on the node that was being read when it was found, with an offset in that node, so a change before
/// the text it is about moves it. The text is looked for in the new children: a diagnostic whose text is still there follows
/// it, and one whose text was changed is dropped, because nothing says that the new text has the same problem.
/// </remarks>
internal sealed class DiagnosticMapper
{
    // An edit gives most lists back with the same elements at both ends. How many is worked out once for each list.
    private readonly Dictionary<GreenNode, (int Prefix, int Suffix)> _commonElements = new(ReferenceEqualityComparer.Instance);

    private DiagnosticMapper()
    {
    }

    /// <summary>Returns the diagnostics of <paramref name="oldNode"/> as they apply to <paramref name="newNode"/>.</summary>
    public static SyntaxDiagnosticInfo[] Map(GreenNode oldNode, GreenNode newNode, SyntaxDiagnosticInfo[] diagnostics)
    {
        if (diagnostics.Length == 0)
            return diagnostics;

        var mapper = new DiagnosticMapper();
        var result = new List<SyntaxDiagnosticInfo>(diagnostics.Length);
        foreach (var diagnostic in diagnostics)
        {
            if (mapper.TryMap(oldNode, newNode, diagnostic.Offset, diagnostic.Width, out var offset))
            {
                result.Add(offset == diagnostic.Offset ? diagnostic : diagnostic.WithOffset(offset));
            }
        }

        return result.Count == diagnostics.Length && result.SequenceEqual(diagnostics) ? diagnostics : [.. result];
    }

    /// <summary>Returns the diagnostics of <paramref name="token"/> as they apply to the same token with other trivia.</summary>
    public static SyntaxDiagnosticInfo[] MapTrivia(SyntaxToken token, GreenNode? leadingTrivia, GreenNode? trailingTrivia)
    {
        var diagnostics = token.GetDiagnostics();
        if (diagnostics.Length == 0)
            return diagnostics;

        var result = new List<SyntaxDiagnosticInfo>(diagnostics.Length);
        foreach (var diagnostic in diagnostics)
        {
            if (TryMapInToken(token, leadingTrivia, trailingTrivia, diagnostic.Offset, diagnostic.Width, out var offset))
            {
                result.Add(offset == diagnostic.Offset ? diagnostic : diagnostic.WithOffset(offset));
            }
        }

        return [.. result];
    }

    private bool TryMap(GreenNode oldNode, GreenNode newNode, int offset, int width, out int newOffset)
    {
        newOffset = offset;
        if (ReferenceEquals(oldNode, newNode))
            return offset + width <= newNode.FullWidth;

        newOffset = 0;
        if (offset + width > oldNode.FullWidth)
            return false;

        // The offsets are relative to the pair of nodes being compared, which start at oldStart and newStart
        var newStart = 0;
        while (!ReferenceEquals(oldNode, newNode))
        {
            if (oldNode is SyntaxToken oldToken)
            {
                if (newNode is not SyntaxToken newToken
                    || oldToken.RawKind != newToken.RawKind
                    || oldToken.IsMissing != newToken.IsMissing
                    || !string.Equals(oldToken.Text, newToken.Text, StringComparison.Ordinal)
                    || !TryMapInToken(oldToken, newToken.LeadingTrivia, newToken.TrailingTrivia, offset, width, out offset))
                {
                    return false;
                }

                break;
            }

            // A list of one is the element itself, so a list that gains or loses elements can stop or start being a list
            var isList = oldNode.IsList || newNode.IsList;
            if (newNode.IsToken || (!isList && (oldNode.RawKind != newNode.RawKind || oldNode.SlotCount != newNode.SlotCount)))
                return false;

            if (!isList && width == 0 && HasFilledSlotAt(oldNode, newNode, offset))
                return false;

            if (width == 0 ? !TryFindChildAt(oldNode, newNode, isList, offset, out var index) : !TryFindChildCovering(oldNode, newNode, isList, offset, width, out index))
                return false;

            var newIndex = MapIndex(oldNode, newNode, isList, index);
            var oldChild = ChildAt(oldNode, isList, index)!;
            var newChild = ChildAt(newNode, isList, newIndex);
            if (newChild is null)
                return false;

            var oldChildStart = OffsetOf(oldNode, isList, index);
            newStart += OffsetOf(newNode, isList, newIndex);
            offset -= oldChildStart;

            // The text goes over several children, which TryFindChildCovering checked are all the same as before
            if (offset + width > oldChild.FullWidth)
                break;

            oldNode = oldChild;
            newNode = newChild;
        }

        newOffset = newStart + offset;

        return true;
    }

    private static bool TryMapInToken(SyntaxToken token, GreenNode? leadingTrivia, GreenNode? trailingTrivia, int offset, int width, out int newOffset)
    {
        newOffset = offset;
        var textStart = token.GetLeadingTriviaWidth();
        var textEnd = textStart + token.Text.Length;
        var delta = (leadingTrivia?.FullWidth ?? 0) - textStart;
        var hasSameLeadingTrivia = ReferenceEquals(leadingTrivia, token.LeadingTrivia);
        if (offset < textStart && !hasSameLeadingTrivia)
            return false;

        if (offset + width > textEnd && !ReferenceEquals(trailingTrivia, token.TrailingTrivia))
            return false;

        newOffset = offset + delta;

        return true;
    }

    /// <summary>Determines whether something was put, or changed, exactly where a diagnostic says something is missing.</summary>
    private static bool HasFilledSlotAt(GreenNode oldNode, GreenNode newNode, int offset)
    {
        var position = 0;
        for (var i = 0; i < oldNode.SlotCount && position <= offset; i++)
        {
            var oldChild = oldNode.GetSlot(i);
            var width = oldChild?.FullWidth ?? 0;
            if (position == offset && width == 0 && !ReferenceEquals(oldChild, newNode.GetSlot(i)))
                return true;

            position += width;
        }

        return false;
    }

    /// <summary>Finds the child a diagnostic without width is about: the one that ends there, or else the one that starts there.</summary>
    private bool TryFindChildAt(GreenNode oldNode, GreenNode newNode, bool isList, int offset, out int index)
    {
        if (offset > 0)
        {
            index = IndexContaining(oldNode, isList, offset - 1);
            var isInside = offset < OffsetOf(oldNode, isList, index) + ChildAt(oldNode, isList, index)!.FullWidth;
            if (isInside || IsSameChild(oldNode, newNode, isList, index))
                return true;
        }

        if (offset < oldNode.FullWidth)
        {
            var following = IndexContaining(oldNode, isList, offset);
            if (offset == 0 || IsSameChild(oldNode, newNode, isList, following))
            {
                index = following;

                return true;
            }
        }

        // Both sides changed. What the diagnostic is about may still be there, further down in the child that ends there.
        index = offset > 0 ? IndexContaining(oldNode, isList, offset - 1) : -1;

        return index >= 0;
    }

    /// <summary>Finds the child a diagnostic starts in. When it goes over several, none of them can have changed.</summary>
    private bool TryFindChildCovering(GreenNode oldNode, GreenNode newNode, bool isList, int offset, int width, out int index)
    {
        index = IndexContaining(oldNode, isList, offset);
        var last = IndexContaining(oldNode, isList, offset + width - 1);
        if (index == last)
            return true;

        var expected = MapIndex(oldNode, newNode, isList, index);
        for (var i = index; i <= last; i++, expected++)
        {
            if (MapIndex(oldNode, newNode, isList, i) != expected || !ReferenceEquals(ChildAt(oldNode, isList, i), ChildAt(newNode, isList, expected)))
                return false;
        }

        return true;
    }

    private bool IsSameChild(GreenNode oldNode, GreenNode newNode, bool isList, int index)
        => ReferenceEquals(ChildAt(oldNode, isList, index), ChildAt(newNode, isList, MapIndex(oldNode, newNode, isList, index)));

    /// <summary>Gets the place in <paramref name="newNode"/> of the child at <paramref name="index"/> of <paramref name="oldNode"/>, or -1.</summary>
    private int MapIndex(GreenNode oldNode, GreenNode newNode, bool isList, int index)
    {
        if (!isList)
            return index;

        var oldCount = GreenNodeList.Count(oldNode);
        var newCount = GreenNodeList.Count(newNode);
        if (oldCount == newCount)
            return index;

        ref var common = ref CollectionsMarshal.GetValueRefOrAddDefault(_commonElements, oldNode, out var exists);
        if (!exists)
        {
            var max = Math.Min(oldCount, newCount);
            var prefix = 0;
            while (prefix < max && ReferenceEquals(GreenNodeList.ElementAt(oldNode, prefix), GreenNodeList.ElementAt(newNode, prefix)))
            {
                prefix++;
            }

            var suffix = 0;
            while (suffix < max - prefix && ReferenceEquals(GreenNodeList.ElementAt(oldNode, oldCount - suffix - 1), GreenNodeList.ElementAt(newNode, newCount - suffix - 1)))
            {
                suffix++;
            }

            common = (prefix, suffix);
        }

        if (index < common.Prefix)
            return index;

        return index >= oldCount - common.Suffix ? index + newCount - oldCount : -1;
    }

    private static GreenNode? ChildAt(GreenNode node, bool isList, int index)
    {
        if (index < 0)
            return null;

        return isList ? GreenNodeList.ElementAt(node, index) : node.GetSlot(index);
    }

    private static int OffsetOf(GreenNode node, bool isList, int index) => isList ? GreenNodeList.OffsetAt(node, index) : node.GetSlotOffset(index);

    /// <summary>Gets the index of the child that holds the character at <paramref name="offset"/>.</summary>
    private static int IndexContaining(GreenNode node, bool isList, int offset)
    {
        if (isList)
            return node is SyntaxList list ? list.FindSlotIndexContainingOffset(offset) : 0;

        var end = 0;
        for (var i = 0; i < node.SlotCount; i++)
        {
            end += node.GetSlot(i)?.FullWidth ?? 0;
            if (offset < end)
                return i;
        }

        return node.SlotCount - 1;
    }
}
