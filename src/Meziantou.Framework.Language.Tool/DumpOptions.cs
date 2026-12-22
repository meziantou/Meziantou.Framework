namespace Meziantou.Framework.Language.Tool;

/// <summary>What the dump keeps. Everything is emitted unless a <c>--no-*</c> option turns it off, except the text of the nodes.</summary>
internal sealed record DumpOptions
{
    public bool IncludeTokens { get; init; } = true;
    public bool IncludeTrivia { get; init; } = true;
    public bool IncludeText { get; init; } = true;

    /// <summary>Whether to emit the text of the nodes, which is the text of their tokens again.</summary>
    public bool IncludeNodeText { get; init; }
    public bool IncludeSpans { get; init; } = true;
}
