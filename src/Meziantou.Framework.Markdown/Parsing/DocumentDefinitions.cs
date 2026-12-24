namespace Meziantou.Framework.Markdown.Parsing;

/// <summary>
/// The definitions of a document that a part of its text is parsed with, so that the part reads the references to them as the
/// document reads them: the labels of the link reference definitions, of the footnotes and of the headings that a reference
/// link can link to, and the abbreviations with the length of what they stand for.
/// </summary>
internal sealed record DocumentDefinitions(SharedLabels References, SharedLabels Footnotes, IReadOnlyDictionary<string, int> Abbreviations, SharedLabels HeadingLabels)
{
    private AbbreviationMatcher? _abbreviationMatcher;

    /// <summary>Gets the matcher of the abbreviations, which the parts that define no other abbreviation share.</summary>
    public AbbreviationMatcher AbbreviationMatcher => _abbreviationMatcher ??= new AbbreviationMatcher(Abbreviations.Keys);
}
