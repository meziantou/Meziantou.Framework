using System.Text.RegularExpressions;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// An occurrence of a text found on a page (<see cref="PdfPage.FindText(string, PdfTextSearchOptions?)"/>): its text, its
/// glyphs and where they are.
/// </summary>
/// <remarks>
/// The coordinates are in the default user space of the page: points, from the origin of its media box, with the y axis
/// upward, before the rotation of the page (<see cref="PdfPage.Rotation"/>). A match that spans several lines has one
/// rectangle and one quadrilateral for the part of each line.
/// </remarks>
public sealed class PdfTextMatch
{
    private readonly TextSearchIndex _index;

    internal PdfTextMatch(TextSearchIndex index, int start, int length, Match? regexMatch, IReadOnlyList<PdfTextGlyph> glyphs, IReadOnlyList<PdfTextGlyph[]> segments, IReadOnlyList<PdfRectangle> bounds, IReadOnlyList<PdfQuadrilateral> quadrilaterals)
    {
        _index = index;
        Start = start;
        Length = length;
        RegexMatch = regexMatch;
        Glyphs = glyphs;
        Segments = segments;
        Bounds = bounds;
        Quadrilaterals = quadrilaterals;
    }

    /// <summary>Gets the page of the match.</summary>
    public PdfPage Page => _index.Page;

    /// <summary>Gets the index of the page of the match in <see cref="PdfDocument.Pages"/>, from 0, as it was when the page was searched.</summary>
    public int PageIndex => _index.PageIndex;

    /// <summary>
    /// Gets the text that matched, as it was searched: the white space of the page is one space, and the hyphens of the
    /// words joined across lines and the diacritics ignored (<see cref="PdfTextSearchOptions"/>) are left out.
    /// </summary>
    public string Text => _index.Text.Substring(Start, Length);

    /// <summary>Gets the glyphs of the match, in the order of the text, from the first to the last, the spaces and the hyphens of the joined words included.</summary>
    public IReadOnlyList<PdfTextGlyph> Glyphs { get; }

    /// <summary>
    /// Gets the smallest rectangles that contain the boxes of the glyphs of the match (<see cref="PdfTextGlyph.Bounds"/>),
    /// one for the part of each line, without the spaces at its ends. Give them to
    /// <see cref="PdfAnnotationCollection.AddTextMarkup(PdfTextMarkupKind, IEnumerable{PdfRectangle}, PdfColor?, string?)"/>
    /// to highlight the match. For rotated text, a rectangle is larger than the text: <see cref="Quadrilaterals"/> follow it.
    /// </summary>
    public IReadOnlyList<PdfRectangle> Bounds { get; }

    /// <summary>
    /// Gets the boxes of the parts of the match on each line, in the order of <see cref="Bounds"/>: along the writing
    /// direction from the start of the first glyph to the end of the last one, across it from the lowest descent to the
    /// highest ascent of the fonts. They follow rotated text exactly.
    /// </summary>
    public IReadOnlyList<PdfQuadrilateral> Quadrilaterals { get; }

    /// <summary>
    /// Gets the match of the regular expression, or <see langword="null"/> when a string was searched. Its groups give
    /// their values; their positions are those of the text searched, not of <see cref="PdfPage.ExtractText()"/>:
    /// <see cref="GetGroup(int)"/> gives their glyphs.
    /// </summary>
    public Match? RegexMatch { get; }

    /// <summary>Gets the text of the page the match was found in.</summary>
    internal TextSearchIndex Index => _index;

    /// <summary>Gets the position of the match in the text searched.</summary>
    internal int Start { get; }

    /// <summary>Gets the length of the match in the text searched.</summary>
    internal int Length { get; }

    /// <summary>Gets the glyphs of the part of the match on each line, without the spaces at its ends.</summary>
    internal IReadOnlyList<PdfTextGlyph[]> Segments { get; }

    /// <summary>Gets a group of the regular expression as a match of its own, with its glyphs and its boxes.</summary>
    /// <param name="groupNumber">The number of the group; 0 is the whole match.</param>
    /// <returns>The group, or <see langword="null"/> when the group did not match, matched an empty text or white space only, or when a string was searched.</returns>
    public PdfTextMatch? GetGroup(int groupNumber)
    {
        if (RegexMatch is null)
            return null;

        return GetGroup(RegexMatch.Groups[groupNumber]);
    }

    /// <summary>Gets a named group of the regular expression as a match of its own, with its glyphs and its boxes.</summary>
    /// <param name="groupName">The name of the group.</param>
    /// <returns>The group, or <see langword="null"/> when the group does not exist, did not match, matched an empty text or white space only, or when a string was searched.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="groupName"/> is <see langword="null"/>.</exception>
    public PdfTextMatch? GetGroup(string groupName)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        if (RegexMatch is null)
            return null;

        return GetGroup(RegexMatch.Groups[groupName]);
    }

    /// <inheritdoc/>
    public override string ToString() => Text;

    private PdfTextMatch? GetGroup(Group group)
    {
        if (!group.Success || group.Length == 0)
            return null;

        return _index.CreateMatch(group.Index, group.Length, RegexMatch);
    }
}
