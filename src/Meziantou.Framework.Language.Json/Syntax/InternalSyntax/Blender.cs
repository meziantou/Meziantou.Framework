using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenList = Meziantou.Framework.Language.InternalSyntax.SyntaxList;

namespace Meziantou.Framework.Language.Json.Syntax.InternalSyntax;

/// <summary>Offers the parser pieces of the previous tree that the edit did not touch.</summary>
/// <remarks>
/// <para>
/// The rule that keeps this honest is that the parser is always driven by the lexer. A position only moves because a
/// token was really read out of the new text, or because a node was adopted whose text is known to match. Nothing is
/// worked out by arithmetic alone.
/// </para>
/// <para>
/// That matters more than it sounds. Type a single quote in the middle of a document and the lexer reads one
/// unterminated string running to the end of the file; it never again stops where an old node began, so nothing after
/// the quote is offered. A blender that trusted its own sums would happily reuse all of it and produce a tree that
/// does not match its own text.
/// </para>
/// <para>
/// The cursor walks the immutable nodes, which know their widths, and carries the position itself. Walking the nodes that
/// callers see would create one for every item of a list the edit is in, and the previous tree would keep them all.
/// </para>
/// </remarks>
internal sealed class Blender
{
    private readonly string _oldTextValue;
    private readonly string _newTextValue;
    private readonly TextChangeRange _change;
    private readonly TextSpan _untouchable;

    // The nodes from the root down to the parent of the current one
    private readonly List<Frame> _path = [];
    private GreenNode? _current;

    // How many of the nodes of the path are objects or arrays, which is how deep the current one was nested
    private int _currentDepth;

    /// <param name="oldText">The text of the previous tree.</param>
    /// <param name="newText">The text to parse.</param>
    /// <param name="change">What differs between the two texts.</param>
    /// <param name="oldRoot">The root of the previous tree, which is what parsing <paramref name="oldText"/> gave.</param>
    public Blender(SourceText oldText, SourceText newText, TextChangeRange change, GreenNode oldRoot)
    {
        _oldTextValue = oldText.Text;
        _newTextValue = newText.Text;
        _change = change;
        _untouchable = change.Span;

        Enter(oldRoot, start: 0);
    }

    /// <summary>Gets how many nodes were taken from the previous tree rather than parsed again.</summary>
    public int ReusedNodeCount { get; private set; }

    /// <summary>Where in the grammar a node is being asked for. A member cannot stand in for a value.</summary>
    public enum NodeContext
    {
        Value,
        Member,
    }

    /// <summary>Returns the node from the previous tree that belongs at <paramref name="newPosition"/>, if any.</summary>
    /// <param name="newPosition">Where the parser is in the new text.</param>
    /// <param name="depth">How many objects and arrays the parser is inside.</param>
    /// <param name="context">What the parser is asking for.</param>
    public GreenNode? TryTakeNode(int newPosition, int depth, NodeContext context)
    {
        var oldPosition = MapToOld(newPosition);
        if (oldPosition < 0)
            return null;

        // The parser only ever moves forward, so the cursor does too.
        MoveTo(oldPosition);

        // A node and its first child start at the same place, so the widest one is offered first and the search
        // descends only when it is turned down.
        while (_current is not null && CurrentStart == oldPosition)
        {
            if (!_current.IsToken && CanReuse(_current, oldPosition, depth, context))
            {
                AssertSameText(newPosition, oldPosition, _current.FullWidth);
                ReusedNodeCount++;

                // The cursor stays on the node until the parser asks for something after it
                return _current;
            }

            MoveToFirstChildOrNext();
        }

        return null;
    }

    /// <summary>
    /// Adds to <paramref name="items"/> the separators and the nodes that follow, in its list, the node that was last taken.
    /// </summary>
    /// <remarks>
    /// The text from there up to the edit, or up to the end of the text when the edit is before, is the same in both trees.
    /// Read from the same place, it gives the same tokens, and a node that can be reused is the one the parser would build.
    /// </remarks>
    /// <param name="newPosition">Where the parser is in the new text.</param>
    /// <param name="depth">How many objects and arrays the parser is inside.</param>
    /// <param name="context">What the parser asks for in the list it is building.</param>
    /// <param name="items">The list the parser is building, which ends with a node.</param>
    /// <returns>How many characters the added items cover.</returns>
    public int TakeFollowingItems(int newPosition, int depth, NodeContext context, List<GreenNode?> items)
    {
        if (_current is null || !IsCurrentInListOf(context))
            return 0;

        ref var frame = ref CollectionsMarshal.AsSpan(_path)[^1];
        var start = frame.ChildStart + _current.FullWidth;
        if (frame.Index % 2 != 0 || MapToOld(newPosition) != start)
            return 0;

        var list = frame.Node;
        var width = 0;
        for (var index = frame.Index + 1; index < list.SlotCount; index++)
        {
            var item = list.GetSlot(index)!;
            var itemStart = start + width;
            if (index % 2 != 0)
            {
                if (item.RawKind != (int)SyntaxKind.CommaToken || !IsUntouched(item, itemStart))
                    break;
            }
            else
            {
                if (item.IsToken || !CanReuse(item, itemStart, depth, context))
                    break;

                ReusedNodeCount++;
            }

            if (width == 0)
            {
                items.EnsureCapacity(items.Count + list.SlotCount - index);
            }

            items.Add(item);
            width += item.FullWidth;
            frame.Index = index;
            frame.ChildStart = itemStart;
            _current = item;
        }

        AssertSameText(newPosition, start, width);

        return width;
    }

    /// <summary>
    /// Gets which object of the previous tree holds <paramref name="member"/>, the member that was just parsed, or
    /// <see langword="null"/> when it was not taken from one whose names are known to be distinct.
    /// </summary>
    /// <returns>The position of the object, as the same node can be at several places of a tree.</returns>
    public int? GetOriginOfDistinctMember(GreenNode member)
    {
        if (!ReferenceEquals(member, _current) || !IsCurrentInListOf(NodeContext.Member))
            return null;

        // The names used twice are diagnostics of the object itself
        var parent = _path[^2];

        return parent.Node.GetDiagnostics().Length == 0 ? parent.Start : null;
    }

    [Conditional("DEBUG")]
    private void AssertSameText(int newPosition, int oldPosition, int length)
        => Debug.Assert(
            string.CompareOrdinal(_newTextValue, newPosition, _oldTextValue, oldPosition, length) == 0,
            "A node was about to be reused where the text does not match.");

    /// <summary>Determines whether the current node is an item of the separated list a construct that holds <paramref name="context"/> has.</summary>
    private bool IsCurrentInListOf(NodeContext context)
    {
        if (_path.Count < 2 || !_path[^1].Node.IsList)
            return false;

        return (SyntaxKind)_path[^2].Node.RawKind == (context == NodeContext.Member ? SyntaxKind.JsonObject : SyntaxKind.JsonArray);
    }

    /// <summary>Maps a place in the new text back to the old one, or -1 when it falls inside what changed.</summary>
    private int MapToOld(int newPosition)
    {
        if (newPosition < _change.Span.Start)
            return newPosition;

        var newChangeEnd = _change.Span.Start + _change.NewLength;

        return newPosition >= newChangeEnd ? newPosition - _change.Delta : -1;
    }

    private bool CanReuse(GreenNode node, int oldStart, int depth, NodeContext context)
        => IsAllowedInContext((SyntaxKind)node.RawKind, context) && FitsUnderMaxDepth(node, depth) && IsUntouched(node, oldStart);

    /// <summary>Determines whether a node or a token says all there is to know about its text, which the edit did not reach.</summary>
    private bool IsUntouched(GreenNode node, int oldStart)
    {
        if (node.FullWidth == 0 || node.IsMissing)
            return false;

        // A node carrying any of these was shaped by its surroundings, and those may not survive the edit.
        if (node.ContainsDiagnostics || node.ContainsSkippedText || node.ContainsAnnotations)
            return false;

        // A character either side, because an insertion touching an edge can join two lexemes into one: 12 and 3
        // become 123, / and / become a comment.
        var probe = TextSpan.FromBounds(Math.Max(0, oldStart - 1), oldStart + node.FullWidth + 1);

        return !probe.IntersectsWith(_untouchable);
    }

    /// <summary>Determines whether the current node, or a sibling, still nests no deeper than the parser allows when placed at <paramref name="depth"/>.</summary>
    /// <remarks>
    /// The parser keeps what nests past <see cref="LanguageParser.MaxDepth"/> as skipped text, so a node parsed whole
    /// near the limit would be cut short if an edit moved it deeper, by opening a bracket before it for instance. A node
    /// parsed whole at some depth parses whole at any depth that is not greater. Deeper, it still does when the limit is
    /// further away than the node is wide, as each level of nesting takes at least one character.
    /// </remarks>
    private bool FitsUnderMaxDepth(GreenNode node, int depth) => depth <= _currentDepth || depth + node.FullWidth <= LanguageParser.MaxDepth;

    private static bool IsAllowedInContext(SyntaxKind kind, NodeContext context) => context switch
    {
        NodeContext.Member => kind == SyntaxKind.JsonMember,
        NodeContext.Value => kind is SyntaxKind.JsonObject or SyntaxKind.JsonArray or SyntaxKind.JsonString
            or SyntaxKind.JsonNumber or SyntaxKind.JsonTrueLiteral or SyntaxKind.JsonFalseLiteral or SyntaxKind.JsonNullLiteral,
        _ => false,
    };

    private int CurrentStart => _path[^1].ChildStart;

    /// <summary>Moves to the first node or token that starts at <paramref name="oldPosition"/>, or after it when there is none.</summary>
    private void MoveTo(int oldPosition)
    {
        while (_current is not null && CurrentStart < oldPosition)
        {
            if (CurrentStart + _current.FullWidth > oldPosition)
            {
                MoveToFirstChildOrNext();
                continue;
            }

            // The item of a long list is searched for, rather than reached one item at a time
            ref var frame = ref CollectionsMarshal.AsSpan(_path)[^1];
            if (frame.Node is GreenList list && list.FindSlotIndexContainingOffset(oldPosition - frame.Start) is var index && index > frame.Index)
            {
                frame.Index = index;
                frame.ChildStart = frame.Start + list.GetSlotOffset(index);
                MoveToSlotWithText();
            }
            else
            {
                MoveToNext();
            }
        }
    }

    /// <summary>Steps to the next item, looking inside the current one first.</summary>
    private void MoveToFirstChildOrNext()
    {
        if (_current!.IsToken)
        {
            MoveToNext();
        }
        else
        {
            Enter(_current, CurrentStart);
        }
    }

    /// <summary>Steps to the next item without looking inside the current one.</summary>
    private void MoveToNext()
    {
        ref var frame = ref CollectionsMarshal.AsSpan(_path)[^1];
        frame.ChildStart += _current!.FullWidth;
        frame.Index++;
        MoveToSlotWithText();
    }

    private void Enter(GreenNode node, int start)
    {
        if (IsNestingNode(node))
        {
            _currentDepth++;
        }

        _path.Add(new Frame { Node = node, Start = start, ChildStart = start });
        MoveToSlotWithText();
    }

    /// <summary>Makes the current node the first one that has text from the current slot on, leaving the nodes that have none left.</summary>
    private void MoveToSlotWithText()
    {
        while (_path.Count > 0)
        {
            ref var frame = ref CollectionsMarshal.AsSpan(_path)[^1];
            for (; frame.Index < frame.Node.SlotCount; frame.Index++)
            {
                if (frame.Node.GetSlot(frame.Index) is { FullWidth: > 0 } child)
                {
                    _current = child;
                    return;
                }
            }

            if (IsNestingNode(frame.Node))
            {
                _currentDepth--;
            }

            var end = frame.Start + frame.Node.FullWidth;
            _path.RemoveAt(_path.Count - 1);
            if (_path.Count > 0)
            {
                ref var parent = ref CollectionsMarshal.AsSpan(_path)[^1];
                parent.ChildStart = end;
                parent.Index++;
            }
        }

        _current = null;
    }

    private static bool IsNestingNode(GreenNode node) => (SyntaxKind)node.RawKind is SyntaxKind.JsonObject or SyntaxKind.JsonArray;

    /// <summary>A node the cursor is inside, and the child it is at.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Frame
    {
        public required GreenNode Node { get; init; }

        /// <summary>Gets where the node starts in the old text.</summary>
        public required int Start { get; init; }

        /// <summary>Gets or sets the slot of the child.</summary>
        public int Index { get; set; }

        /// <summary>Gets or sets where the child starts in the old text.</summary>
        public required int ChildStart { get; set; }
    }
}
