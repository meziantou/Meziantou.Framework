using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Toml.Syntax.InternalSyntax;

/// <summary>An array: brackets around a comma-separated list of values.</summary>
internal sealed class TomlArraySyntax : TomlValueSyntax
{
    private readonly GreenNode _openBracketToken;
    private readonly GreenNode? _elements;
    private readonly GreenNode _closeBracketToken;

    public TomlArraySyntax(GreenNode openBracketToken, GreenNode? elements, GreenNode closeBracketToken)
        : this(openBracketToken, elements, closeBracketToken, diagnostics: null, annotations: null)
    {
    }

    private TomlArraySyntax(GreenNode openBracketToken, GreenNode? elements, GreenNode closeBracketToken, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(SyntaxKind.TomlArray, diagnostics, annotations)
    {
        SlotCount = 3;
        AdjustFlagsAndWidth(openBracketToken);
        _openBracketToken = openBracketToken;
        AdjustFlagsAndWidth(elements);
        _elements = elements;
        AdjustFlagsAndWidth(closeBracketToken);
        _closeBracketToken = closeBracketToken;
    }

    /// <summary>Creates one from parts built or edited by hand, ending the line of each comment that would hide what follows it.</summary>
    public static TomlArraySyntax Create(GreenNode openBracketToken, GreenNode? elements, GreenNode closeBracketToken) => Create(openBracketToken, elements, closeBracketToken, diagnostics: null, annotations: null);

    private static TomlArraySyntax Create(GreenNode openBracketToken, GreenNode? elements, GreenNode closeBracketToken, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
    {
        CommentLines.EndInList(ref openBracketToken, ref elements, ref closeBracketToken);

        return new TomlArraySyntax(openBracketToken, elements, closeBracketToken, diagnostics, annotations);
    }

    internal override GreenNode? GetSlot(int index) => index switch
    {
        0 => _openBracketToken,
        1 => _elements,
        2 => _closeBracketToken,
        _ => null,
    };

    internal override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots) => Create(RequiredSlot(slots[0]), slots[1], RequiredSlot(slots[2]), GetDiagnostics(), GetAnnotations());
    internal override bool IsSeparatedListSlot(int index) => index is 1;
    internal override bool CanContain(int index, GreenNode child) => index is 1 && child is TomlValueSyntax;
    internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new TomlArraySyntax(_openBracketToken, _elements, _closeBracketToken, diagnostics, GetAnnotations());
    internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new TomlArraySyntax(_openBracketToken, _elements, _closeBracketToken, GetDiagnostics(), annotations);
    internal override SyntaxNode CreateRed(SyntaxNode? parent, int position) => new Toml.TomlArraySyntax(this, parent, position);
}
