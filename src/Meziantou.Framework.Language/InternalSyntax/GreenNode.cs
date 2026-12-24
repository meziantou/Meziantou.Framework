using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Language.InternalSyntax;

/// <summary>
/// The immutable, position-independent half of a syntax tree.
/// </summary>
/// <remarks>
/// <para>
/// A green node stores its <em>width</em>, never its position, so the same instance can appear at any offset in any
/// number of trees. That is what makes structural sharing possible: an edit rebuilds only the spine from the changed
/// node up to the root, and every untouched subtree is carried over by reference.
/// </para>
/// <para>
/// Each concrete node exposes its children as numbered <em>slots</em>. A slot may be empty, and a slot may hold a
/// list, which the red layer flattens when it presents children. Constructors must call
/// <see cref="AdjustFlagsAndWidth"/> for every slot, in slot order: that is what accumulates
/// <see cref="FullWidth"/> and propagates the flags upward.
/// </para>
/// </remarks>
[DebuggerDisplay("{KindText,nq} {ToStringForDebugger(),nq}")]
internal abstract class GreenNode
{
    /// <summary>The kind every language shares for a list of children.</summary>
    internal const int ListKind = 1;

    private static readonly ConditionalWeakTable<GreenNode, SyntaxDiagnosticInfo[]> DiagnosticsTable = new();
    private static readonly ConditionalWeakTable<GreenNode, SyntaxAnnotation[]> AnnotationsTable = new();
    private static readonly SyntaxDiagnosticInfo[] NoDiagnostics = [];
    private static readonly SyntaxAnnotation[] NoAnnotations = [];

    private NodeFlags _flags;

    // The trivia at the outer edges, taken from the children as they are added. Looking for the first and last tokens each
    // time instead would cost the depth of the node, so reading the span of every node of a long operator chain would be
    // quadratic.
    internal int _leadingTriviaWidth;
    internal int _trailingTriviaWidth;

    protected GreenNode(int rawKind) => RawKind = rawKind;

    protected GreenNode(int rawKind, int fullWidth)
        : this(rawKind) => FullWidth = fullWidth;

    protected GreenNode(int rawKind, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : this(rawKind)
    {
        if (diagnostics is { Length: > 0 })
        {
            _flags |= NodeFlags.ContainsDiagnostics;
            DiagnosticsTable.Add(this, diagnostics);
        }

        if (annotations is { Length: > 0 })
        {
            _flags |= NodeFlags.ContainsAnnotations;
            AnnotationsTable.Add(this, annotations);
        }
    }

    /// <summary>Properties a node inherits from its children.</summary>
    [Flags]
    internal enum NodeFlags : byte
    {
        None = 0,
        ContainsDiagnostics = 1 << 0,
        ContainsAnnotations = 1 << 1,
        ContainsSkippedText = 1 << 2,

        /// <summary>
        /// Set on any terminal that came from real source text. It is positive rather than negative so that
        /// <see cref="AdjustFlagsAndWidth"/> can OR it upward: a node is missing only when everything below it is.
        /// </summary>
        IsNotMissing = 1 << 3,

        /// <summary>Set on a token, or on a node that has a token below it.</summary>
        ContainsToken = 1 << 4,

        /// <summary>
        /// Set on the terminal that is itself skipped text, whereas <see cref="ContainsSkippedText"/> is also set on what
        /// contains it, such as a token whose trivia is skipped text.
        /// </summary>
        IsSkippedText = 1 << 5,

        IsToken = 1 << 6,
        IsTrivia = 1 << 7,

        InheritMask = ContainsDiagnostics | ContainsAnnotations | ContainsSkippedText | IsNotMissing,
    }

    public int RawKind { get; }

    /// <summary>Gets the name of <see cref="RawKind"/>, for diagnostics and the debugger.</summary>
    /// <remarks>
    /// Each language overrides this once, on the base class of its own nodes, to return the name of its kind enum
    /// member. The shared token, trivia, and list types are not tied to a language and keep the numeric default.
    /// </remarks>
    public virtual string KindText => RawKind.ToString(CultureInfo.InvariantCulture);

    public bool IsToken => (_flags & NodeFlags.IsToken) != NodeFlags.None;
    public bool IsTrivia => (_flags & NodeFlags.IsTrivia) != NodeFlags.None;
    public bool IsList => RawKind == ListKind;

    /// <summary>Gets the number of characters this node covers, including the trivia at both of its ends.</summary>
    public int FullWidth { get; protected set; }

    /// <summary>Gets the number of characters this node covers, excluding the trivia at both of its ends.</summary>
    public int Width => FullWidth - _leadingTriviaWidth - _trailingTriviaWidth;

    public int GetLeadingTriviaWidth() => _leadingTriviaWidth;
    public int GetTrailingTriviaWidth() => _trailingTriviaWidth;

    public int SlotCount { get; protected set; }

    /// <summary>Gets the child in <paramref name="index"/>, which may be empty.</summary>
    internal abstract GreenNode? GetSlot(int index);

    internal GreenNode GetRequiredSlot(int index)
    {
        var slot = GetSlot(index);
        Debug.Assert(slot is not null, "The slot was expected to be occupied.");

        return slot;
    }

    /// <summary>Gets the offset of slot <paramref name="index"/>, relative to the full start of this node.</summary>
    internal virtual int GetSlotOffset(int index)
    {
        var offset = 0;
        for (var i = 0; i < index; i++)
        {
            offset += GetSlot(i)?.FullWidth ?? 0;
        }

        return offset;
    }

    /// <summary>Returns a copy of this node whose slots are <paramref name="slots"/>.</summary>
    /// <remarks>
    /// This is what lets the shared replace machinery rebuild any language's tree without knowing its node types.
    /// An implementation must consume the slots in the same order <see cref="GetSlot"/> produces them. A list whose
    /// last child was removed returns <see langword="null"/>, which the caller reads as an empty slot.
    /// </remarks>
    internal abstract GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots);

    /// <summary>Returns <paramref name="slot"/>, refusing the empty slot a required child cannot become.</summary>
    /// <remarks>
    /// A <see cref="WithSlots"/> override passes every required slot through here, so an edit that would leave a
    /// node without a child its type says it always has is reported rather than producing a tree whose non-nullable
    /// properties return <see langword="null"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException"><paramref name="slot"/> is <see langword="null"/>.</exception>
    protected static GreenNode RequiredSlot(GreenNode? slot)
        => slot ?? throw new InvalidOperationException("The node cannot be left without this child, because it is not optional and does not sit in a list. Replace it instead of removing it, or remove the node that holds it.");

    /// <summary>
    /// Determines whether slot <paramref name="index"/> holds a list whose elements are separated by tokens.
    /// </summary>
    /// <remarks>
    /// A list of one element holds no separator yet, so its contents cannot say what kind of list it is. Each node
    /// type that has such a slot overrides this, which is what lets an insertion put the separator in.
    /// </remarks>
    internal virtual bool IsSeparatedListSlot(int index) => false;

    /// <summary>Determines whether slot <paramref name="index"/> holds a list of children rather than a single one.</summary>
    /// <remarks>
    /// A list of one element collapses to that element, so a slot holding one child looks exactly like a slot that
    /// only ever holds one. Editing needs to tell them apart, because several nodes can go where a list is and
    /// nowhere else. A separated list is a list, so a node whose only lists are separated need not answer twice.
    /// </remarks>
    internal virtual bool IsListSlot(int index) => IsSeparatedListSlot(index);

    /// <summary>The separator the separated list in <paramref name="index"/> holds between its elements.</summary>
    /// <remarks>
    /// A language may use a different separator in different places -- a shell joins the commands of a pipeline with
    /// <c>|</c> and the statements of a list with <c>;</c> -- so the node that owns the slot answers, falling back to
    /// the one separator the language uses everywhere else.
    /// </remarks>
    internal virtual GreenNode? CreateSeparator(int index) => CreateSeparator();

    /// <summary>
    /// Returns what gives the separator to put after an element when elements are added to a separated list, or
    /// <see langword="null"/> when the language has no separator.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A list that already holds a separator says what it looks like, so its spacing carries over, but not its comments:
    /// they are about the elements around it. A separator the text does not have separates nothing, so it is not reused.
    /// </para>
    /// <para>
    /// The node that owns the list answers, or, when the list is not part of a node, one of its elements.
    /// </para>
    /// </remarks>
    /// <param name="index">The slot of the list, or -1 when the list is not part of a node.</param>
    /// <param name="items">The elements and the separators of the list, before the change.</param>
    /// <param name="tree">The tree the list belongs to, when there is one.</param>
    /// <returns>A function that takes the element the separator follows.</returns>
    internal virtual Func<GreenNode?, GreenNode>? GetSeparatorFactory(int index, IReadOnlyList<GreenNode?> items, SyntaxTree? tree)
    {
        var separator = SeparatorHelper.FindReusable(items) ?? (index < 0 ? CreateSeparator() : CreateSeparator(index));

        return separator is null ? null : _ => separator;
    }

    /// <summary>Determines whether <paramref name="child"/> has a type that slot <paramref name="index"/> can hold.</summary>
    /// <remarks>
    /// For a slot that holds a list, <paramref name="child"/> is one of its nodes. An edit asks before it puts a node of
    /// another type there, which would build a tree whose typed properties throw when they are read.
    /// </remarks>
    internal virtual bool CanContain(int index, GreenNode child) => true;

    public bool ContainsDiagnostics => (_flags & NodeFlags.ContainsDiagnostics) != NodeFlags.None;
    public bool ContainsAnnotations => (_flags & NodeFlags.ContainsAnnotations) != NodeFlags.None;
    public bool ContainsSkippedText => (_flags & NodeFlags.ContainsSkippedText) != NodeFlags.None;

    /// <summary>Gets a value indicating whether this is a token, or has one below it.</summary>
    internal bool ContainsToken => (_flags & NodeFlags.ContainsToken) != NodeFlags.None;

    /// <summary>Gets a value indicating whether this is a terminal marked as text the parser could not use.</summary>
    internal bool IsSkippedText => (_flags & NodeFlags.IsSkippedText) != NodeFlags.None;

    public bool IsMissing => (_flags & NodeFlags.IsNotMissing) == NodeFlags.None;

    /// <summary>Gets a value indicating whether the node is anonymous enough to be shared between trees and positions.</summary>
    internal bool IsCacheable => (_flags & NodeFlags.InheritMask) == NodeFlags.IsNotMissing;

    internal NodeFlags Flags => _flags;

    /// <summary>Accumulates a slot's width and inheritable flags into this node. Must be called for every slot, in slot order.</summary>
    protected void AdjustFlagsAndWidth(GreenNode? node)
    {
        if (node is null)
            return;

        if ((node._flags & NodeFlags.ContainsToken) != NodeFlags.None)
        {
            if ((_flags & NodeFlags.ContainsToken) == NodeFlags.None)
            {
                _flags |= NodeFlags.ContainsToken;
                _leadingTriviaWidth = node._leadingTriviaWidth;
            }

            _trailingTriviaWidth = node._trailingTriviaWidth;
        }

        _flags |= node._flags & NodeFlags.InheritMask;
        FullWidth += node.FullWidth;
    }

    protected void SetFlags(NodeFlags flags) => _flags |= flags;
    protected void ClearFlags(NodeFlags flags) => _flags &= ~flags;

    public SyntaxDiagnosticInfo[] GetDiagnostics()
        => ContainsDiagnostics && DiagnosticsTable.TryGetValue(this, out var diagnostics) ? diagnostics : NoDiagnostics;

    public SyntaxAnnotation[] GetAnnotations()
        => ContainsAnnotations && AnnotationsTable.TryGetValue(this, out var annotations) ? annotations : NoAnnotations;

    /// <summary>Returns a copy of this node carrying <paramref name="diagnostics"/> instead of its own.</summary>
    internal abstract GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics);

    /// <summary>Returns a copy of this node carrying <paramref name="annotations"/> instead of its own.</summary>
    internal abstract GreenNode SetAnnotations(SyntaxAnnotation[]? annotations);

    /// <summary>
    /// Returns a copy of this node whose slots are <paramref name="slots"/>, for an edit: its diagnostics move with the text
    /// they are about, and the ones whose text was changed go away.
    /// </summary>
    internal GreenNode? WithEditedSlots(ReadOnlySpan<GreenNode?> slots)
    {
        var result = WithSlots(slots);
        if (result is null || result.IsToken || ReferenceEquals(result, this))
            return result;

        // A list of one collapses to its element, which has diagnostics of its own.
        if (IsList != result.IsList)
            return result;

        return result.WithDiagnosticsOf(this);
    }

    /// <summary>
    /// Returns a copy of this node, which was built to replace <paramref name="original"/>, that carries the annotations of
    /// the original, and its diagnostics about what is still there.
    /// </summary>
    internal GreenNode WithStateOf(GreenNode original) => WithDiagnosticsOf(original).WithAdditionalAnnotations(original.GetAnnotations());

    private GreenNode WithDiagnosticsOf(GreenNode original)
    {
        var updated = RefreshDiagnostics(DiagnosticMapper.Map(original, this, original.GetDiagnostics()));

        return updated.Length == 0 && GetDiagnostics().Length == 0 ? this : SetDiagnostics(updated);
    }

    /// <summary>
    /// Replaces, in the diagnostics an edited node keeps, the ones that depend on several of its children with the ones its
    /// children give now.
    /// </summary>
    internal virtual SyntaxDiagnosticInfo[] RefreshDiagnostics(SyntaxDiagnosticInfo[] diagnostics) => diagnostics;

    internal GreenNode WithAdditionalDiagnostics(params SyntaxDiagnosticInfo[] diagnostics)
    {
        if (diagnostics.Length == 0)
            return this;

        return SetDiagnostics([.. GetDiagnostics(), .. diagnostics]);
    }

    internal GreenNode WithAdditionalAnnotations(params SyntaxAnnotation[] annotations)
    {
        if (annotations.Length == 0)
            return this;

        var existing = GetAnnotations();
        var added = annotations.Where(annotation => !existing.Contains(annotation)).ToArray();
        if (added.Length == 0)
            return this;

        return SetAnnotations([.. existing, .. added]);
    }

    internal GreenNode WithoutAnnotations(params SyntaxAnnotation[] annotations)
    {
        var existing = GetAnnotations();
        if (existing.Length == 0)
            return this;

        var remaining = existing.Where(annotation => !annotations.Contains(annotation)).ToArray();
        if (remaining.Length == existing.Length)
            return this;

        return SetAnnotations(remaining.Length == 0 ? null : remaining);
    }

    /// <summary>
    /// Returns the leftmost token below this node, which is this node when it is itself a terminal, or
    /// <see langword="null"/> when no token is below it.
    /// </summary>
    public GreenNode? GetFirstTerminal() => FindTerminal(fromEnd: false);

    /// <summary>
    /// Returns the rightmost token below this node, which is this node when it is itself a terminal, or
    /// <see langword="null"/> when no token is below it.
    /// </summary>
    public GreenNode? GetLastTerminal() => FindTerminal(fromEnd: true);

    private GreenNode? FindTerminal(bool fromEnd)
    {
        if (IsToken || IsTrivia)
            return this;

        // A child may be a node with no token below it, whose search ends empty-handed and must resume at its next
        // sibling. Only a child with no width can be such a node, since width only comes from terminals, so the places
        // to resume at are remembered for those children alone, and forgotten once the search enters a child with width.
        List<(GreenNode Node, int Slot)>? resumePoints = null;
        var step = fromEnd ? -1 : 1;
        var node = this;
        var slot = fromEnd ? node.SlotCount - 1 : 0;
        while (true)
        {
            GreenNode? child = null;
            for (; slot >= 0 && slot < node.SlotCount; slot += step)
            {
                child = node.GetSlot(slot);
                if (child is not null)
                    break;
            }

            if (child is null)
            {
                if (resumePoints is not { Count: > 0 })
                    return null;

                (node, slot) = resumePoints[^1];
                resumePoints.RemoveAt(resumePoints.Count - 1);
                continue;
            }

            if (child.IsToken)
                return child;

            if (child.FullWidth == 0)
            {
                (resumePoints ??= []).Add((node, slot + step));
            }
            else
            {
                resumePoints?.Clear();
            }

            node = child;
            slot = fromEnd ? node.SlotCount - 1 : 0;
        }
    }

    /// <summary>Gets the source text of a terminal, or <see langword="null"/> when this node has children.</summary>
    internal virtual string? TerminalText => null;

    /// <summary>Gets the value a token carries, which is its text unless the language decoded something else.</summary>
    internal virtual object? GetValue() => null;

    /// <summary>
    /// Determines whether <paramref name="trivia"/> ends a line in this language.
    /// </summary>
    /// <remarks>
    /// Asked of a node, about one of the trivia below it, because a trivium is shared across languages and so does
    /// not know which kind number its own language uses for a line break. Each language overrides this once, on the
    /// base class of its own nodes.
    /// </remarks>
    internal virtual bool IsEndOfLineTrivia(GreenNode trivia) => false;

    /// <summary>
    /// Creates the token a language puts between the elements of a separated list, or <see langword="null"/> when it
    /// has none.
    /// </summary>
    /// <remarks>
    /// Adding an element to a separated list needs a separator to go with it, and only the language knows what that
    /// looks like. Each language overrides this once, on the base class of its own nodes.
    /// </remarks>
    internal virtual GreenNode? CreateSeparator() => null;

    public virtual void WriteTo(TextWriter writer) => WriteTo(writer, leading: true, trailing: true);

    /// <summary>Writes this node, optionally including the trivia at its outer edges.</summary>
    /// <remarks>The walk is iterative so a deeply nested document cannot overflow the stack.</remarks>
    protected internal virtual void WriteTo(TextWriter writer, bool leading, bool trailing)
    {
        Debug.Assert(SlotCount > 0, "A node with no slots must override WriteTo.");

        var stack = new Stack<(GreenNode Node, bool Leading, bool Trailing)>();
        stack.Push((this, leading, trailing));

        while (stack.TryPop(out var entry))
        {
            var node = entry.Node;
            if (node.SlotCount == 0)
            {
                node.WriteTo(writer, entry.Leading, entry.Trailing);
                continue;
            }

            var firstIndex = -1;
            var lastIndex = -1;
            for (var i = 0; i < node.SlotCount; i++)
            {
                if (node.GetSlot(i) is null)
                    continue;

                if (firstIndex < 0)
                {
                    firstIndex = i;
                }

                lastIndex = i;
            }

            // Pushed in reverse so the children are written left to right. Only the outermost child on each side
            // sees the caller's flags; trivia between children is always written.
            for (var i = lastIndex; i >= firstIndex; i--)
            {
                var child = node.GetSlot(i);
                if (child is null)
                    continue;

                stack.Push((child, entry.Leading || i != firstIndex, entry.Trailing || i != lastIndex));
            }
        }
    }

    /// <summary>Returns the text of this node without the trivia at its outer edges.</summary>
    public sealed override string ToString() => WriteToString(leading: false, trailing: false);

    /// <summary>Returns the text of this node including the trivia at its outer edges.</summary>
    public virtual string ToFullString() => WriteToString(leading: true, trailing: true);

    /// <summary>Creates the red node that presents this node at <paramref name="position"/> under <paramref name="parent"/>.</summary>
    internal abstract SyntaxNode CreateRed(SyntaxNode? parent, int position);

    internal SyntaxNode CreateRed() => CreateRed(parent: null, position: 0);

    /// <summary>
    /// Determines whether the two nodes have the same structure and text, ignoring trivia, diagnostics and annotations.
    /// </summary>
    /// <remarks>
    /// Trivia takes no part, so two nodes written with different whitespace or comments around the same tokens are
    /// equivalent. Use <see cref="SyntaxNode.IsIncrementallyIdenticalTo"/> to ask whether they are the very same node.
    /// </remarks>
    public bool IsEquivalentTo(GreenNode? other)
    {
        if (ReferenceEquals(this, other))
            return true;

        if (other is null)
            return false;

        var stack = new Stack<(GreenNode Left, GreenNode Right)>();
        stack.Push((this, other));

        while (stack.TryPop(out var pair))
        {
            var (left, right) = pair;
            if (ReferenceEquals(left, right))
                continue;

            if (left.RawKind != right.RawKind || left.SlotCount != right.SlotCount)
                return false;

            if (left.IsMissing != right.IsMissing)
                return false;

            if (!string.Equals(left.TerminalText, right.TerminalText, StringComparison.Ordinal))
                return false;

            for (var i = 0; i < left.SlotCount; i++)
            {
                var leftChild = left.GetSlot(i);
                var rightChild = right.GetSlot(i);
                if (leftChild is null || rightChild is null)
                {
                    if (leftChild is not null || rightChild is not null)
                        return false;

                    continue;
                }

                stack.Push((leftChild, rightChild));
            }
        }

        return true;
    }

    private string WriteToString(bool leading, bool trailing)
    {
        var builder = new StringBuilder(FullWidth);
        using var writer = new StringWriter(builder, CultureInfo.InvariantCulture);
        WriteTo(writer, leading, trailing);

        return builder.ToString();
    }

    private string ToStringForDebugger()
    {
        const int MaxLength = 40;
        var text = ToFullString();

        return text.Length <= MaxLength ? text : string.Concat(text.AsSpan(0, MaxLength), "...");
    }
}
