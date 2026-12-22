using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Toml.Syntax.InternalSyntax;

/// <summary>Text the parser could not use, kept so the document still round-trips.</summary>
internal sealed class TomlSkippedTextSyntax : TomlEntrySyntax
{
    private readonly GreenNode? _tokens;

    /// <param name="tokens">The text.</param>
    /// <param name="isRestOfLine">Whether the text is what follows an entry on its line, rather than a line of its own, or <see langword="null"/> when it was not parsed.</param>
    public TomlSkippedTextSyntax(GreenNode? tokens, bool? isRestOfLine)
        : this(tokens, isRestOfLine, diagnostics: null, annotations: null)
    {
    }

    private TomlSkippedTextSyntax(GreenNode? tokens, bool? isRestOfLine, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(SyntaxKind.TomlSkippedText, hasSkippedTextOnItsLine: false, diagnostics, annotations)
    {
        SlotCount = 1;
        AdjustFlagsAndWidth(tokens);
        _tokens = tokens;
        IsRestOfLine = isRestOfLine;
        SetFlags(NodeFlags.ContainsSkippedText);
    }

    /// <summary>Gets a value indicating whether the text is what the parser found after an entry on its line, or <see langword="null"/> when it was not parsed.</summary>
    /// <remarks>On a line of its own, it could read as an entry: the text <c>b = 2</c> of <c>a = 1 b = 2</c> does.</remarks>
    public bool? IsRestOfLine { get; }

    internal override GreenNode? GetSlot(int index) => index == 0 ? _tokens : null;
    internal override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots) => new TomlSkippedTextSyntax(slots[0], IsRestOfLine, GetDiagnostics(), GetAnnotations());
    internal override bool IsListSlot(int index) => index is 0;
    internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new TomlSkippedTextSyntax(_tokens, IsRestOfLine, diagnostics, GetAnnotations());
    internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new TomlSkippedTextSyntax(_tokens, IsRestOfLine, GetDiagnostics(), annotations);
    internal override SyntaxNode CreateRed(SyntaxNode? parent, int position) => new Toml.TomlSkippedTextSyntax(this, parent, position);
}
