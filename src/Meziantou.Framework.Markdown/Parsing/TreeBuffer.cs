using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;

namespace Meziantou.Framework.Markdown.Parsing;

/// <summary>The elements of a tree being built, in the order of the text: a node is followed by its descendants.</summary>
/// <remarks>The array is rented: <see cref="Dispose"/> returns it.</remarks>
internal sealed class TreeBuffer : IDisposable
{
    private BuildElement[] _items;
    private TriviaSpan[]? _triviaSpans;
    private int _triviaCount;

    public TreeBuffer(int capacity = 256)
    {
        _items = ArrayPool<BuildElement>.Shared.Rent(capacity);
    }

    public int Count { get; private set; }

    public MarkdownRareKinds RareKinds { get; private set; }

    public BuildElement this[int index] => _items[index];

    public ReadOnlySpan<BuildElement> AsSpan() => _items.AsSpan(0, Count);

    public ReadOnlySpan<TriviaSpan> AsTriviaSpan() => _triviaSpans is null ? [] : _triviaSpans.AsSpan(0, _triviaCount);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddTriviaSpan(TriviaSpan span)
    {
        var triviaSpans = _triviaSpans;
        var count = _triviaCount;
        if (triviaSpans is null || count == triviaSpans.Length)
        {
            GrowTrivia(count + 1);
            triviaSpans = _triviaSpans!;
        }

        triviaSpans[count] = span;
        _triviaCount = count + 1;
    }

    /// <summary>Starts a node, whose descendants are the elements added until <see cref="EndNode"/>. Returns its index.</summary>
    public int StartNode(SyntaxKind kind)
    {
        RecordNodeKind(kind);
        Add(BuildElement.Node(kind, descendantCount: 0));
        return Count - 1;
    }

    public void EndNode(int index) => _items[index] = BuildElement.Node(_items[index].Kind, Count - index - 1);

    public void AddToken(SyntaxKind kind, int start, int end, int value = 0)
    {
        if (end > start)
        {
            Add(BuildElement.Token(kind, start, end, value));
        }
    }

    // A line of a code block is a token even when it is empty: it is still a line of the code
    public void AddLineToken(SyntaxKind kind, int start, int end, int value) => Add(BuildElement.Token(kind, start, end, value));

    public void AddElement(BuildElement element)
    {
        if (!element.IsToken)
        {
            RecordNodeKind(element.Kind);
        }

        Add(element);
    }

    /// <summary>Adds elements found before the tree is built, such as the tokens of a block, which can have nodes.</summary>
    public void AddRange(List<BuildElement>? elements)
    {
        if (elements is not null)
        {
            AddRange(CollectionsMarshal.AsSpan(elements));
        }
    }

    public void AddRange(ReadOnlySpan<BuildElement> elements)
    {
        EnsureCapacity(Count + elements.Length);
        elements.CopyTo(_items.AsSpan(Count));
        Count += elements.Length;
        foreach (var element in elements)
        {
            if (!element.IsToken)
            {
                RecordNodeKind(element.Kind);
            }
        }
    }

    /// <summary>Removes the elements from <paramref name="count"/>.</summary>
    public void Truncate(int count) => Count = count;

    public void Dispose()
    {
        var items = _items;
        _items = [];
        Count = 0;
        if (items.Length > 0)
        {
            ArrayPool<BuildElement>.Shared.Return(items);
        }

        var trivia = _triviaSpans;
        _triviaSpans = null;
        _triviaCount = 0;
        if (trivia is not null)
        {
            ArrayPool<TriviaSpan>.Shared.Return(trivia);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RecordNodeKind(SyntaxKind kind)
    {
        switch (kind)
        {
            case SyntaxKind.GenericAttributes:
                RareKinds |= MarkdownRareKinds.GenericAttributes;
                break;
            case SyntaxKind.GridTable:
                RareKinds |= MarkdownRareKinds.GridTable;
                break;
            case SyntaxKind.FootnoteDefinition or SyntaxKind.FootnoteReference:
                RareKinds |= MarkdownRareKinds.Footnote;
                break;
            case SyntaxKind.AbbreviationDefinition or SyntaxKind.Abbreviation:
                RareKinds |= MarkdownRareKinds.Abbreviation;
                break;
            case SyntaxKind.ExtensionBlock or SyntaxKind.ExtensionInline:
                RareKinds |= MarkdownRareKinds.Extension;
                break;
            case SyntaxKind.MathBlock or SyntaxKind.MathInline:
                RareKinds |= MarkdownRareKinds.Math;
                break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Add(BuildElement element)
    {
        if (Count == _items.Length)
        {
            EnsureCapacity(Count + 1);
        }

        _items[Count++] = element;
    }

    private void EnsureCapacity(int capacity)
    {
        if (capacity <= _items.Length)
        {
            return;
        }

        var items = ArrayPool<BuildElement>.Shared.Rent(Math.Max(capacity, _items.Length * 2));
        _items.AsSpan(0, Count).CopyTo(items);
        ArrayPool<BuildElement>.Shared.Return(_items);
        _items = items;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowTrivia(int capacity)
    {
        var previous = _triviaSpans;
        var nextCapacity = previous is null ? Math.Max(64, capacity) : Math.Max(capacity, previous.Length * 2);
        var next = ArrayPool<TriviaSpan>.Shared.Rent(nextCapacity);
        if (previous is not null)
        {
            previous.AsSpan(0, _triviaCount).CopyTo(next);
            ArrayPool<TriviaSpan>.Shared.Return(previous);
        }

        _triviaSpans = next;
    }
}
