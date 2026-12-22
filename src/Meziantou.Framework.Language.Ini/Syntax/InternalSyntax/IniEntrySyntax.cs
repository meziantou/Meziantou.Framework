using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Ini.Syntax.InternalSyntax;

/// <summary>The green base type for INI document entries.</summary>
internal abstract class IniEntrySyntax : IniSyntaxNode
{
    private protected IniEntrySyntax(SyntaxKind kind, IniParseOptions? options = null, SyntaxDiagnosticInfo[]? diagnostics = null, SyntaxAnnotation[]? annotations = null)
        : base(kind, diagnostics, annotations)
    {
        Options = options;
    }

    /// <summary>Gets the options the entry is written for, or <see langword="null"/> when it was built without any.</summary>
    /// <remarks>
    /// An entry an edit returns belongs to no document until it is put in one, so it keeps the options of the one it comes
    /// from: the next edit of the entry writes for them, and the document it goes into knows whether it has to write it again.
    /// </remarks>
    public IniParseOptions? Options { get; }

    /// <summary>Returns this entry written for <paramref name="options"/>, without changing its text.</summary>
    internal virtual IniEntrySyntax WithOptions(IniParseOptions options) => this;
}
