namespace Meziantou.FileReferencer;

/// <summary>Finds the references of a file, delimited by a start marker and an end marker.</summary>
internal sealed class Parser
{
    // The end marker of a reference can use any syntax of the group of its start marker
    private static readonly MarkerSyntax[] CStyleGroup = [MarkerSyntax.DoubleSlash, MarkerSyntax.SlashStar];

    private static readonly Parser DoubleSlashParser = new([MarkerSyntax.DoubleSlash]);
    private static readonly Parser SlashStarParser = new([MarkerSyntax.SlashStar]);
    private static readonly Parser SqlParser = new([MarkerSyntax.SqlComment]);
    private static readonly Parser SemicolonParser = new([MarkerSyntax.Semicolon]);
    private static readonly Parser SharpParser = new([MarkerSyntax.Sharp]);
    private static readonly Parser XmlParser = new([MarkerSyntax.HtmlComment]);
    private static readonly Parser CStyleCommentParser = new(CStyleGroup);
    private static readonly Parser CSharpParser = new([MarkerSyntax.CSharpRegion], [MarkerSyntax.DoubleSlash], [MarkerSyntax.SlashStar]) { SupportsRegions = true };
    private static readonly Parser GenericParser = new(CStyleGroup, [MarkerSyntax.Sharp], [MarkerSyntax.HtmlComment]);

    private static readonly Dictionary<string, Parser> ParserByExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".editorconfig"] = SharpParser,
        [".cs"] = CSharpParser,
        [".css"] = SlashStarParser,
        [".htm"] = XmlParser,
        [".html"] = XmlParser,
        [".ini"] = SemicolonParser,
        [".json"] = DoubleSlashParser,
        [".json5"] = DoubleSlashParser,
        [".js"] = CStyleCommentParser,
        [".less"] = CStyleCommentParser,
        [".md"] = XmlParser,
        [".scss"] = CStyleCommentParser,
        [".sh"] = SharpParser,
        [".sql"] = SqlParser,
        [".ts"] = CStyleCommentParser,
        [".xml"] = XmlParser,
        [".yaml"] = SharpParser,
        [".yml"] = SharpParser,
    };

    private readonly MarkerSyntax[][] _groups;

    private Parser(params MarkerSyntax[][] groups)
    {
        _groups = groups;
    }

    private bool SupportsRegions { get; init; }

    public static Parser Get(string path)
    {
        if (ParserByExtensions.TryGetValue(Path.GetExtension(path), out var parser))
            return parser;

        if (string.Equals(Path.GetFileName(path), "dockerfile", StringComparison.OrdinalIgnoreCase))
            return SharpParser;

        return GenericParser;
    }

    public ReferenceMatch? MatchStart(string line) => MatchStart(line, out _);

    private ReferenceMatch? MatchStart(string line, out MarkerSyntax[] group)
    {
        foreach (var item in _groups)
        {
            foreach (var syntax in item)
            {
                var match = syntax.MatchStart(line);
                if (match is not null)
                {
                    group = item;
                    return match;
                }
            }
        }

        group = [];
        return null;
    }

    /// <summary>
    /// Finds the start markers and their end markers. A start marker has no end marker when another start marker comes first, so
    /// a comment that looks like a start marker cannot take the end marker of the next reference. The regions of a C# file can be
    /// nested, so a region ends with its own <c>#endregion</c>.
    /// </summary>
    public List<Marker> FindMarkers(string content)
    {
        var markers = new List<Marker>();
        Marker? openComment = null;
        MarkerSyntax[] openCommentGroup = [];

        // Contains null for the regions that are not references
        var openRegions = new Stack<Marker?>();
        var lineIndex = -1;
        foreach (var (line, _) in content.SplitLines())
        {
            lineIndex++;
            var match = MatchStart(line, out var group);
            if (match is not null)
            {
                var marker = new Marker(match, lineIndex);
                markers.Add(marker);
                if (group is [var syntax] && syntax == MarkerSyntax.CSharpRegion)
                {
                    openComment = null;
                    openRegions.Push(marker);
                }
                else
                {
                    openComment = marker;
                    openCommentGroup = group;
                    openRegions.Clear();
                }
            }
            else if (openComment is not null && Array.Exists(openCommentGroup, syntax => syntax.IsEnd(line)))
            {
                openComment.EndLine = lineIndex;
                openComment = null;
            }
            else if (SupportsRegions)
            {
                if (MarkerSyntax.IsRegionStart(line))
                {
                    openRegions.Push(null);
                }
                else if (MarkerSyntax.IsRegionEnd(line) && openRegions.TryPop(out var region) && region is not null)
                {
                    region.EndLine = lineIndex;
                }
            }
        }

        return markers;
    }

    /// <summary>A start marker. The lines are 0-based.</summary>
    internal sealed class Marker(ReferenceMatch match, int startLine)
    {
        public ReferenceMatch Match { get; } = match;
        public int StartLine { get; } = startLine;
        public int? EndLine { get; set; }
    }
}
