using Meziantou.Framework.SyntaxHighlighting.Engine;

namespace Meziantou.Framework.SyntaxHighlighting.Languages;

internal static class Markdown
{
    public static CompiledMode Instance { get; } = Compiler.Compile(CreateMode());

    private static Mode CreateMode()
    {
        var root = new Mode { };
        var section = new Mode { Scope = "section" };
        var atxHeader = new Mode { Begin = "^#{1,6}", End = "$" };
        var htmlTag = new Mode { Begin = "<\\/?[A-Za-z_]", End = ">", SubLanguage = "xml" };
        var link = new Mode { ReturnBegin = true };
        var emptyLinkText = new Mode { Match = "\\[(?=\\])" };
        var linkText = new Mode { Scope = "string", Begin = "\\[", End = "\\]", ExcludeBegin = true, ReturnEnd = true };
        var linkUrl = new Mode { Scope = "link", Begin = "\\]\\(", End = "\\)", ExcludeBegin = true, ExcludeEnd = true };
        var linkRef = new Mode { Scope = "symbol", Begin = "\\]\\[", End = "\\]", ExcludeBegin = true, ExcludeEnd = true };
        // For each of these links, if the first `]` + `[`/`(` (with its scheme) after a `[` is not followed
        // by the closing bracket on the same line, no later one is. So the atomic groups stop at the
        // first candidate, and only the first `[` of a line (or after the scan start) may start a match:
        // if it fails, every later `[` of the line fails too.
        const string FirstBracketOfLine = "\\[(?<=(?:\\G|^)[^\\[\\n]*\\[)";

        // highlight.js's `.+?\]X` (or `.*?\]X`) in an atomic group: the text of the line up to the first `]` followed by X.
        // The lazy loop tries `\]X` after each character; the regex interpreter runs these loops over the characters
        // other than `]` much faster (25 to 35%). Likewise, `.*?\]` and `.*?\)` become `[^\]\n]*\]` and `[^)\n]*\)`.
        static string UpToFirstBracketFollowedBy(string x, bool allowEmpty = false) =>
            "(?>" + (allowEmpty ? "" : ".") + "[^\\]\\n]*(?:\\](?!" + x + ")[^\\]\\n]*)*\\]" + x + ")";

        var referenceLink = new Mode { Begin = FirstBracketOfLine + UpToFirstBracketFollowedBy("\\[") + "[^\\]\\n]*\\]" };
        var safeUrlLink = new Mode { Begin = FirstBracketOfLine + UpToFirstBracketFollowedBy("\\((?:(?:data|javascript|mailto):|(?:http|ftp)s?:\\/\\/)") + "[^)\\n]*\\)" };
        var schemeUrlLink = new Mode { Begin = FirstBracketOfLine + UpToFirstBracketFollowedBy("\\([A-Za-z][A-Za-z0-9+.-]*:\\/\\/") + "[^)\\n]*\\)" };
        var relativeUrlLink = new Mode { Begin = FirstBracketOfLine + UpToFirstBracketFollowedBy("\\([./?&#]") + "[^)\\n]*\\)" };
        var anyUrlLink = new Mode { Begin = FirstBracketOfLine + UpToFirstBracketFollowedBy("\\(", allowEmpty: true) + "[^)\\n]*\\)" };
        var strong = new Mode { Scope = "strong" };
        var strongInner = new Mode { Scope = "emphasis" };

        // Deviations from highlight.js, which starts an emphasis at almost each `*` or `_` and ends it at the next one: the
        // delimiters follow the rules of CommonMark (`*.cs`, `f(**kwargs)` and `snake_case` have no emphasis), and an
        // emphasis only starts when it is closed in its paragraph. Two emphases can still overlap (`*a **b* c**`): the inner
        // one ends with the outer one, and both end with the paragraph.
        const string OrParagraphEnd = "|" + MarkdownEmphasisIndex.ParagraphEnd;
        var emphasisStar = new Mode { Begin = MarkdownEmphasisIndex.StarOpening, End = MarkdownEmphasisIndex.StarClosing + OrParagraphEnd, BeginGuard = "markdownEmphasis" };
        var emphasisUnderscore = new Mode { Begin = MarkdownEmphasisIndex.UnderscoreOpening, End = MarkdownEmphasisIndex.UnderscoreClosing + OrParagraphEnd, BeginGuard = "markdownEmphasis" };
        var strongUnderscore = new Mode { Begin = MarkdownEmphasisIndex.StrongUnderscoreOpening, End = MarkdownEmphasisIndex.StrongUnderscoreClosing + OrParagraphEnd, BeginGuard = "markdownEmphasis" };
        var strongStar = new Mode { Begin = MarkdownEmphasisIndex.StrongStarOpening, End = MarkdownEmphasisIndex.StrongStarClosing + OrParagraphEnd, BeginGuard = "markdownEmphasis" };
        var innerEmphasisStar = new Mode(emphasisStar) { End = emphasisStar.End + "|(?=" + MarkdownEmphasisIndex.StrongStarClosing + ")" };
        var innerEmphasisUnderscore = new Mode(emphasisUnderscore) { End = emphasisUnderscore.End + "|(?=" + MarkdownEmphasisIndex.StrongUnderscoreClosing + ")" };
        var innerStrongUnderscore = new Mode(strongUnderscore) { End = strongUnderscore.End + "|(?=" + MarkdownEmphasisIndex.UnderscoreClosing + ")" };
        var innerStrongStar = new Mode(strongStar) { End = strongStar.End + "|(?=" + MarkdownEmphasisIndex.StarClosing + ")" };

        // Deviation from highlight.js: an escaped character (`\*`) is plain text.
        var escape = new Mode { Begin = MarkdownEmphasisIndex.Escape };
        var emphasis = new Mode { Scope = "emphasis" };
        var emphasisInner = new Mode { Scope = "strong" };
        var setextHeader = new Mode { Begin = "(?=^.+?\\n[=-]{2,}$)" };
        var setextUnderline = new Mode { Begin = "^[=-]*$" };
        var setextLine = new Mode { Begin = "^", End = "\\n" };
        var listBullet = new Mode { Scope = "bullet", Begin = "^[ \t]*([*+-]|(\\d+\\.))(?=\\s+)", End = "\\s+", ExcludeEnd = true };
        var blockquote = new Mode { Scope = "quote", Begin = "^>\\s+", End = "$" };
        var code = new Mode { Scope = "code" };
        // A fence is limited to 64 characters: from each position of a longer run, the opening fence would
        // rescan the rest of the run. Only the first character of a run may start a closing fence: the
        // later ones would end at the same place.
        var fencedCodeBacktick = new Mode { Begin = "((?>`{3,64}))[^`](.|\\n)*?\\1`*[ ]*" };
        var fencedCodeTilde = new Mode { Begin = "((?>~{3,64}))[^~](.|\\n)*?\\1~*[ ]*" };
        var fencedCodeBacktickAlt = new Mode { Begin = "```", End = "(?:\\G|(?<!`))```+[ ]*$" };
        var fencedCodeTildeAlt = new Mode { Begin = "~~~", End = "(?:\\G|(?<!~))~~~+[ ]*$" };
        // Deviation from highlight.js: a code span ends at a run of as many backticks as the one that starts it.
        var inlineCode = new Mode { Begin = "(?<!`)((?>`+)).+?(?<!`)\\1(?!`)" };
        var indentedCode = new Mode { Begin = "(?=^( {4}|\\t))" };
        var indentedCodeBlock = new Mode { Begin = "^( {4}|\\t)", End = "(\\n)$" };
        // Deviation from highlight.js, which tries it after the strong text and the lists, so it never matched `***` or
        // `* * *`, and does not know `___`.
        var horizontalRule = new Mode { Begin = "^ {0,3}(?>(?:-[ \\t]*){3,}|(?:\\*[ \\t]*){3,}|(?:_[ \\t]*){3,})$" };
        var linkDefinition = new Mode { Begin = "^\\[[^\\n]+\\]:", ReturnBegin = true };
        var linkDefSymbol = new Mode { Scope = "symbol", Begin = "\\[", End = "\\]", ExcludeBegin = true, ExcludeEnd = true };
        var linkDefUrl = new Mode { Scope = "link", Begin = ":\\s*", End = "$", ExcludeBegin = true };
        var htmlEntity = new Mode { Scope = "literal", Match = "&([a-zA-Z0-9]+|#[0-9]{1,7}|#[Xx][0-9a-fA-F]{1,6});" };

        root.Contains = [horizontalRule, escape, section, htmlTag, listBullet, strong, emphasis, blockquote, code, link, linkDefinition, htmlEntity];
        section.Variants = [atxHeader, setextHeader];
        atxHeader.Contains = [escape, htmlTag, link, strong, emphasis];
        link.Contains = [emptyLinkText, linkText, linkUrl, linkRef];
        link.Variants = [referenceLink, safeUrlLink, schemeUrlLink, relativeUrlLink, anyUrlLink];
        strong.Contains = [escape, strongInner, htmlTag, link];
        strong.Variants = [strongUnderscore, strongStar];
        strongInner.Contains = [escape, htmlTag, link];
        strongInner.Variants = [innerEmphasisStar, innerEmphasisUnderscore];
        emphasis.Contains = [escape, emphasisInner, htmlTag, link];
        emphasis.Variants = [emphasisStar, emphasisUnderscore];
        emphasisInner.Contains = [escape, htmlTag, link];
        emphasisInner.Variants = [innerStrongUnderscore, innerStrongStar];
        setextHeader.Contains = [setextUnderline, setextLine];
        setextLine.Contains = [escape, htmlTag, link, strong, emphasis];
        blockquote.Contains = [escape, htmlTag, link, strong, emphasis];
        code.Variants = [fencedCodeBacktick, fencedCodeTilde, fencedCodeBacktickAlt, fencedCodeTildeAlt, inlineCode, indentedCode];
        indentedCode.Contains = [indentedCodeBlock];
        linkDefinition.Contains = [linkDefSymbol, linkDefUrl];

        return root;
    }
}
