using Meziantou.Framework.Language;

namespace Meziantou.Framework.Markdown;

/// <summary>What <see cref="MarkdownHtmlWriter"/> needs from the renderer that calls the node renderers.</summary>
internal interface INodeWriter
{
    MarkdownHtmlRendererOptions RendererOptions { get; }

    bool PlainText { get; }

    void AppendEscaped(ReadOnlySpan<char> text);

    void AppendMarkup(ReadOnlySpan<char> html);

    void AppendAttributeValue(ReadOnlySpan<char> value);

    void AppendUrl(string url);

    void AppendNodeAttributes(MarkdownSyntaxNode node, string? classes);

    void WriteBlock(MarkdownBlockSyntax block);

    void WriteInlineSequence(IEnumerable<SyntaxNodeOrToken> inlines);

    void WriteDefault(MarkdownSyntaxNode node);

    void EnsureNewLine();
}
