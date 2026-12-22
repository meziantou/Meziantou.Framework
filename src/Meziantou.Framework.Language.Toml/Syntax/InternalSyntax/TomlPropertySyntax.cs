using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Toml.Syntax.InternalSyntax;

/// <summary>A key/value pair.</summary>
internal sealed class TomlPropertySyntax : TomlEntrySyntax
{
    private readonly GreenNode _key;
    private readonly GreenNode _equalsToken;
    private readonly GreenNode _value;

    public TomlPropertySyntax(GreenNode key, GreenNode equalsToken, GreenNode value)
        : this(key, equalsToken, value, hasSkippedTextOnItsLine: false, diagnostics: null, annotations: null)
    {
    }

    private TomlPropertySyntax(GreenNode key, GreenNode equalsToken, GreenNode value, bool hasSkippedTextOnItsLine, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(SyntaxKind.TomlProperty, hasSkippedTextOnItsLine, diagnostics, annotations)
    {
        SlotCount = 3;
        AdjustFlagsAndWidth(key);
        _key = key;
        AdjustFlagsAndWidth(equalsToken);
        _equalsToken = equalsToken;
        AdjustFlagsAndWidth(value);
        _value = value;
    }

    /// <summary>Creates a key/value pair from parts built or edited by hand.</summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> starts with a line break or a comment.</exception>
    public static TomlPropertySyntax Create(GreenNode key, GreenNode equalsToken, GreenNode value)
    {
        CheckValue(equalsToken, value);

        return new TomlPropertySyntax(key, equalsToken, value);
    }

    /// <remarks>
    /// The value of a key/value pair has to start on the line of its <c>=</c>. One that comes from a multi-line array, or
    /// from <see cref="Toml.SyntaxFactory.ParseValue"/>, can have a line break or a comment in front of it, which the pair cannot hold.
    /// Text the parser skipped in an inline table is the value of a pair that has no <c>=</c>, and can be on any line.
    /// </remarks>
    private static void CheckValue(GreenNode equalsToken, GreenNode value)
    {
        if (equalsToken.IsMissing)
            return;

        var leading = (value.GetFirstTerminal() as GreenToken)?.LeadingTrivia;
        var count = GreenNodeList.Count(leading);
        for (var i = 0; i < count; i++)
        {
            if (GreenNodeList.ElementAt(leading, i)?.RawKind is (int)SyntaxKind.EndOfLineTrivia or (int)SyntaxKind.CommentTrivia)
                throw new ArgumentException("The value of a key/value pair has to start on the same line as its '=', so it cannot start with a line break or a comment.", nameof(value));
        }
    }

    internal override GreenNode? GetSlot(int index) => index switch
    {
        0 => _key,
        1 => _equalsToken,
        2 => _value,
        _ => null,
    };

    internal override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots)
    {
        var equalsToken = RequiredSlot(slots[1]);
        var value = RequiredSlot(slots[2]);
        if (!ReferenceEquals(value, _value))
        {
            CheckValue(equalsToken, value);
        }

        return new TomlPropertySyntax(RequiredSlot(slots[0]), equalsToken, value, HasSkippedTextOnItsLine, GetDiagnostics(), GetAnnotations());
    }

    internal override bool CanContain(int index, GreenNode child) => (index is 0 && child is TomlKeySyntax) || (index is 2 && child is TomlValueSyntax);
    internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new TomlPropertySyntax(_key, _equalsToken, _value, HasSkippedTextOnItsLine, diagnostics, GetAnnotations());
    internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new TomlPropertySyntax(_key, _equalsToken, _value, HasSkippedTextOnItsLine, GetDiagnostics(), annotations);
    public override TomlEntrySyntax WithSkippedTextOnItsLine() => new TomlPropertySyntax(_key, _equalsToken, _value, hasSkippedTextOnItsLine: true, GetDiagnostics(), GetAnnotations());
    internal override SyntaxNode CreateRed(SyntaxNode? parent, int position) => new Toml.TomlPropertySyntax(this, parent, position);
}
