using Meziantou.Framework.Markdown.Parsing;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;

namespace Meziantou.Framework.Markdown;

/// <summary>What <see cref="MarkdownGreenHtmlRenderer"/> reads once from the green nodes of a document, and keeps for the next renderings.</summary>
/// <remarks>Two threads may both read the same thing: they read the same value, and the last one that is written is kept.</remarks>
internal sealed class MarkdownGreenDocument(MarkdownDocumentSyntax syntax)
{
    private Dictionary<string, MarkdownGreenLinkDefinition>? _linkReferenceDefinitions;
    private Dictionary<string, MarkdownGreenFootnoteDefinition>? _footnoteDefinitions;
    private Dictionary<string, string>? _abbreviations;
    private MarkdownGreenGenericAttributes? _genericAttributes;
    private MarkdownGreenHeading[]? _headings;
    private Dictionary<string, string>? _headingsByLabel;

    public MarkdownDocumentSyntax Syntax => syntax;

    public MarkdownNode? Root { get; } = syntax.Green as MarkdownNode;

    public MarkdownParseOptions Options { get; } = syntax.Options;

    /// <summary>Gets the document of the grid table of a cell, whose definitions the cell can use.</summary>
    public MarkdownGreenDocument? Container => (syntax.SyntaxTree as MarkdownSyntaxTree)?.Container?.GetRoot().GreenDocument;

    /// <summary>Gets or sets the first definition of each normalized label.</summary>
    public Dictionary<string, MarkdownGreenLinkDefinition>? LinkReferenceDefinitions
    {
        get => Volatile.Read(ref _linkReferenceDefinitions);
        set => Volatile.Write(ref _linkReferenceDefinitions, value);
    }

    /// <summary>Gets or sets the first footnote definition of each normalized label.</summary>
    public Dictionary<string, MarkdownGreenFootnoteDefinition>? FootnoteDefinitions
    {
        get => Volatile.Read(ref _footnoteDefinitions);
        set => Volatile.Write(ref _footnoteDefinitions, value);
    }

    /// <summary>Gets or sets the title of each abbreviation: the one of its last definition.</summary>
    public Dictionary<string, string>? Abbreviations
    {
        get => Volatile.Read(ref _abbreviations);
        set => Volatile.Write(ref _abbreviations, value);
    }

    public MarkdownGreenGenericAttributes? GenericAttributes
    {
        get => Volatile.Read(ref _genericAttributes);
        set => Volatile.Write(ref _genericAttributes, value);
    }

    /// <summary>Gets or sets the headings and their identifiers, sorted by position.</summary>
    public MarkdownGreenHeading[]? Headings
    {
        get => Volatile.Read(ref _headings);
        set => Volatile.Write(ref _headings, value);
    }

    /// <summary>Gets or sets the identifier of the last heading of each normalized label.</summary>
    public Dictionary<string, string>? HeadingsByLabel
    {
        get => Volatile.Read(ref _headingsByLabel);
        set => Volatile.Write(ref _headingsByLabel, value);
    }

    /// <summary>The destination and the title of a link reference definition.</summary>
    public readonly record struct MarkdownGreenLinkDefinition(string Destination, string? Title);

    /// <summary>A heading, its position in its document, and its identifier.</summary>
    public readonly record struct MarkdownGreenHeading(GreenNode Node, int Position, string Id);

    /// <summary>A footnote definition, and its position in its document.</summary>
    public readonly record struct MarkdownGreenFootnoteDefinition(GreenNode Node, int Position);

    /// <summary>A green node at a position of a document. The same green node can be at several positions, and a node starts where its first child starts.</summary>
    public readonly record struct MarkdownGreenNodeKey(GreenNode Node, int Position)
    {
        public bool Equals(MarkdownGreenNodeKey other) => Position == other.Position && ReferenceEquals(Node, other.Node);

        public override int GetHashCode() => (Position * 397) ^ Node.RawKind;
    }

    /// <summary>Generic attributes, and the element that they are for.</summary>
    public readonly record struct MarkdownGreenAttributes(MarkdownGreenNodeKey Target, ParsedAttributes Attributes, bool IsBlockLine);

    /// <summary>The generic attributes of a document, in the order that they are applied, and its paragraphs whose attributes are for the next block.</summary>
    public sealed record MarkdownGreenGenericAttributes(MarkdownGreenAttributes[] Items, MarkdownGreenNodeKey[] AttributesParagraphs);
}
