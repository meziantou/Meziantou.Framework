namespace Meziantou.Framework.Language.InternalSyntax;

/// <summary>A terminal of the grammar, together with the trivia that surrounds it.</summary>
/// <remarks>
/// Trivia is held as a single child: nothing, one trivium, or a list. That keeps
/// <see cref="GetLeadingTriviaWidth"/> an O(1) read, which is what makes a node's span O(1) as well.
/// </remarks>
internal class SyntaxToken : GreenNode
{
    internal SyntaxToken(int rawKind, string text, GreenNode? leadingTrivia, GreenNode? trailingTrivia, bool isMissing)
        : base(rawKind)
    {
        Text = text;
        LeadingTrivia = leadingTrivia;
        TrailingTrivia = trailingTrivia;

        AdjustFlagsAndWidth(leadingTrivia);
        AdjustFlagsAndWidth(trailingTrivia);
        FullWidth += text.Length;

        // Trivia is never missing and passes IsNotMissing up, so a missing token has to take the flag back off.
        if (isMissing)
        {
            ClearFlags(NodeFlags.IsNotMissing);
        }
        else
        {
            SetFlags(NodeFlags.IsNotMissing);
        }
    }

    protected SyntaxToken(int rawKind, string text, GreenNode? leadingTrivia, GreenNode? trailingTrivia, bool isMissing, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(rawKind, diagnostics, annotations)
    {
        Text = text;
        LeadingTrivia = leadingTrivia;
        TrailingTrivia = trailingTrivia;

        AdjustFlagsAndWidth(leadingTrivia);
        AdjustFlagsAndWidth(trailingTrivia);
        FullWidth += text.Length;

        // Trivia is never missing and passes IsNotMissing up, so a missing token has to take the flag back off.
        if (isMissing)
        {
            ClearFlags(NodeFlags.IsNotMissing);
        }
        else
        {
            SetFlags(NodeFlags.IsNotMissing);
        }
    }

    /// <summary>Gets the token exactly as it was spelled in the source.</summary>
    public string Text { get; }

    /// <summary>Gets the value the text denotes, which is the text itself unless the language decoded something else.</summary>
    public virtual string ValueText => Text;

    public GreenNode? LeadingTrivia { get; }
    public GreenNode? TrailingTrivia { get; }

    public sealed override bool IsToken => true;
    public sealed override int Width => Text.Length;
    public sealed override int GetLeadingTriviaWidth() => LeadingTrivia?.FullWidth ?? 0;
    public sealed override int GetTrailingTriviaWidth() => TrailingTrivia?.FullWidth ?? 0;
    internal sealed override string? TerminalText => Text;
    internal override object? GetValue() => Text;

    internal sealed override GreenNode? GetSlot(int index) => throw new InvalidOperationException("A token has no children.");
    internal sealed override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots) => this;

    internal virtual SyntaxToken WithTrivia(GreenNode? leadingTrivia, GreenNode? trailingTrivia)
        => new SyntaxToken(RawKind, Text, leadingTrivia, trailingTrivia, IsMissing, DiagnosticMapper.MapTrivia(this, leadingTrivia, trailingTrivia), GetAnnotations()).KeepSkippedText(this);

    internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics)
        => new SyntaxToken(RawKind, Text, LeadingTrivia, TrailingTrivia, IsMissing, diagnostics, GetAnnotations()).KeepSkippedText(this);

    internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations)
        => new SyntaxToken(RawKind, Text, LeadingTrivia, TrailingTrivia, IsMissing, GetDiagnostics(), annotations).KeepSkippedText(this);

    protected internal sealed override void WriteTo(TextWriter writer, bool leading, bool trailing)
    {
        if (leading)
        {
            WriteTrivia(writer, LeadingTrivia);
        }

        writer.Write(Text);

        if (trailing)
        {
            WriteTrivia(writer, TrailingTrivia);
        }
    }

    // A list of trivia holds only trivia, which have no children, so its items are written in a plain loop. Going
    // through the list's own WriteTo would allocate the stack of its iterative walk for every token.
    private static void WriteTrivia(TextWriter writer, GreenNode? trivia)
    {
        if (trivia is null)
            return;

        if (!trivia.IsList)
        {
            trivia.WriteTo(writer, leading: true, trailing: true);
            return;
        }

        for (var i = 0; i < trivia.SlotCount; i++)
        {
            trivia.GetSlot(i)?.WriteTo(writer, leading: true, trailing: true);
        }
    }

    internal sealed override SyntaxNode CreateRed(SyntaxNode? parent, int position) => throw new InvalidOperationException("A token is not projected into a node.");

    /// <summary>Marks this token as covering text the parser could not otherwise use.</summary>
    internal SyntaxToken AsSkippedText()
    {
        SetFlags(NodeFlags.ContainsSkippedText | NodeFlags.IsSkippedText);

        return this;
    }

    /// <summary>Marks this token, a copy of <paramref name="original"/>, as skipped text when the original is.</summary>
    /// <remarks>Only what the original says of itself is copied: what it says of its trivia comes from the trivia of the copy.</remarks>
    private protected SyntaxToken KeepSkippedText(SyntaxToken original) => original.IsSkippedText ? AsSkippedText() : this;
}
