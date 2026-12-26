using Meziantou.Framework.Markdown.Mathematics;

namespace Meziantou.Framework.Markdown;

/// <summary>
/// What a document can add to its HTML, so that a short text cannot render as a huge one. The limits are for the whole document:
/// the writers of the cells of its grid tables share them.
/// </summary>
/// <param name="sourceLength">The length of the text of the document.</param>
internal sealed class MarkdownRenderingLimits(int sourceLength)
{
    // The empty cells that complete the short rows of the tables
    private const long MaximumAutocompletedCells = 0x80000;

    // The characters that the references, and the abbreviations, copy from their definitions
    private readonly long _maximumCopiedLength = Math.Max(100_000, sourceLength);
    private readonly Dictionary<SyntaxNode, int> _definitionLengths = [];
    private long _referenceLength;
    private long _abbreviationLength;
    private long _autocompletedCells;

    /// <summary>Gets the macro expansions of the formulas.</summary>
    public LatexMacroBudget Macros { get; } = new();

    /// <summary>
    /// Counts what a link or an image copies, and returns whether it is within the limit: the destination and the title of the
    /// definition of a reference, or the identifier of the heading that it links to. An inline link copies nothing.
    /// </summary>
    public bool TryAddReference(MarkdownLinkSyntax link)
    {
        var target = link.Definition ?? (MarkdownBlockSyntax?)link.Heading;
        if (target is null)
        {
            return true;
        }

        // The length is read once: reading it for each reference would build the strings that the limit avoids
        if (!_definitionLengths.TryGetValue(target, out var length))
        {
            length = target switch
            {
                MarkdownLinkReferenceDefinitionSyntax definition => definition.Destination.Length + (definition.Title?.Length ?? 0),
                MarkdownHeadingSyntax heading => heading.Identifier?.Length ?? 0,
                _ => 0,
            };
            _definitionLengths.Add(target, length);
        }

        return TryAdd(ref _referenceLength, length);
    }

    /// <summary>Counts the title of an abbreviation, and returns whether it is within the limit.</summary>
    public bool TryAddReference(int length) => TryAdd(ref _referenceLength, length);

    public bool TryAddAbbreviation(string title) => TryAdd(ref _abbreviationLength, title.Length);

    /// <summary>Counts the empty cells that complete the short rows of a pipe table. The rows of a table that would exceed the limit are not completed.</summary>
    public bool TryCompletePipeTable(long missingCells)
    {
        if (missingCells > MaximumAutocompletedCells - _autocompletedCells)
        {
            return false;
        }

        _autocompletedCells += missingCells;
        return true;
    }

    /// <summary>
    /// Counts the empty cells that complete the short rows of a table of GFM. The parser limits the ones of a table, as GitHub
    /// does: the rows of the next tables are not completed once the document has as many.
    /// </summary>
    public bool TryCompleteTable(long missingCells)
    {
        if (missingCells > 0 && _autocompletedCells >= MaximumAutocompletedCells)
        {
            return false;
        }

        _autocompletedCells += missingCells;
        return true;
    }

    // A length that does not fit is not counted: a shorter one can still fit after it
    private bool TryAdd(ref long total, int length)
    {
        if (length > _maximumCopiedLength - total)
        {
            return false;
        }

        total += length;
        return true;
    }
}
