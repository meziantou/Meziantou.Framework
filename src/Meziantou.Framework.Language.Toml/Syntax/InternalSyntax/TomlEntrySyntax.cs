using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Toml.Syntax.InternalSyntax;

/// <summary>The green base type for TOML document entries.</summary>
internal abstract class TomlEntrySyntax : TomlSyntaxNode
{
    private protected TomlEntrySyntax(SyntaxKind kind, bool hasSkippedTextOnItsLine = false, SyntaxDiagnosticInfo[]? diagnostics = null, SyntaxAnnotation[]? annotations = null)
        : base(kind, diagnostics, annotations)
    {
        HasSkippedTextOnItsLine = hasSkippedTextOnItsLine;
    }

    /// <summary>Gets a value indicating whether the parser found text to skip after the entry on its line, so that the text goes back there when an edit puts something in between.</summary>
    public bool HasSkippedTextOnItsLine { get; }

    /// <summary>Returns this entry with <see cref="HasSkippedTextOnItsLine"/> set.</summary>
    public virtual TomlEntrySyntax WithSkippedTextOnItsLine() => this;
}
