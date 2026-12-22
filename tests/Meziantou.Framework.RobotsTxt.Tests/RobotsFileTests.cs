namespace Meziantou.Framework.RobotsTxt.Tests;

public sealed class RobotsFileTests
{
    [Fact]
    public void ReadmeExample_Parse()
    {
        #region RobotsFile_Parse
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /private/
            Allow: /private/public/
            Crawl-delay: 1.5

            Sitemap: https://example.com/sitemap.xml
            """);

        Assert.True(robots.IsAllowed("Googlebot", "/private/public/page"));
        Assert.False(robots.IsAllowed("Googlebot", "/private/secret"));
        Assert.Equal(TimeSpan.FromSeconds(1.5), robots.GetCrawlDelay("Googlebot"));
        Assert.Equal(["https://example.com/sitemap.xml"], robots.Sitemaps);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Wildcards()
    {
        #region RobotsFile_Wildcards
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /*.php$
            Allow: /index.php
            """);

        Assert.True(robots.IsAllowed("AnyBot", "/index.php"));
        Assert.False(robots.IsAllowed("AnyBot", "/admin.php"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_ParseErrors()
    {
        #region RobotsFile_ParseErrors
        var robots = RobotsFile.Parse("""
            User-agent: *
            Host: example.com
            this line has no colon
            """);

        var errors = robots.ParseErrors.Select(error => $"{error.LineNumber}: {error.Kind} => {error.Line}");
        Assert.Equal(["2: UnknownDirective => Host: example.com", "3: MalformedLine => this line has no colon"], errors);
        #endregion
    }

    [Fact]
    public void RobotsFile_Example()
    {
        #region RobotsFile_Example
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /private/
            Allow: /public/

            Sitemap: https://example.com/sitemap.xml
            """);

        Assert.True(robots.IsAllowed("Googlebot", "/public/page"));
        Assert.False(robots.IsAllowed("Googlebot", "/private/page"));
        Assert.Equal(["https://example.com/sitemap.xml"], robots.Sitemaps);

        // Invalid lines are reported instead of throwing
        Assert.Empty(robots.ParseErrors);
        #endregion
    }

#pragma warning disable xUnit1051 // The documentation examples do not pass the test cancellation token
    [Fact]
    public async Task Documentation_ParseStream()
    {
        #region RobotsFile_ParseStream
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            User-agent: *
            Disallow: /admin/
            """));

        var robots = await RobotsFile.ParseAsync(stream);

        Assert.False(robots.IsAllowed("MyCrawler", "/admin/users"));
        #endregion
    }

    [Fact]
    public async Task Documentation_ParseOptions()
    {
        #region RobotsParseOptions_Limits
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            User-agent: *
            Disallow: /admin/
            Disallow: /private/
            """));

        var options = new RobotsParseOptions
        {
            MaxContentLength = 40,
            MaxParseErrors = 10,
        };
        var robots = await RobotsFile.ParseAsync(stream, encoding: null, options);

        // The third line crosses the limit, so it is ignored
        Assert.True(robots.IsTruncated);
        Assert.False(robots.IsAllowed("MyCrawler", "/admin/users"));
        Assert.True(robots.IsAllowed("MyCrawler", "/private/data"));
        #endregion
    }

    [Fact]
    public async Task ParseAsync_DefaultLiteralArguments_AreNotAmbiguous()
    {
        // 'default' could be a CancellationToken or a RobotsParseOptions: these calls must keep compiling
        using var reader = new StringReader("User-agent: *");
        using var stream = new MemoryStream("User-agent: *"u8.ToArray());

        Assert.Single((await RobotsFile.ParseAsync(reader, default)).Groups);
        Assert.Single((await RobotsFile.ParseAsync(stream, null, default)).Groups);
    }
#pragma warning restore xUnit1051

    [Fact]
    public void Documentation_UserAgentGroups()
    {
        #region RobotsFile_UserAgentGroups
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /

            User-agent: MyCrawler
            User-agent: OtherCrawler
            Disallow: /private/
            Crawl-delay: 2
            """);

        // The exact match wins over the catch-all group, case-insensitively
        Assert.True(robots.IsAllowed("mycrawler", "/products"));
        Assert.False(robots.IsAllowed("mycrawler", "/private/data"));
        Assert.Equal(TimeSpan.FromSeconds(2), robots.GetCrawlDelay("OtherCrawler"));

        // Any other agent gets the catch-all group
        Assert.False(robots.IsAllowed("SomeBot", "/products"));
        Assert.Null(robots.GetCrawlDelay("SomeBot"));

        // The user agent is a product token, not a full User-Agent header value
        Assert.False(robots.IsAllowed("MyCrawler/2.1 (+https://example.com/bot)", "/products"));

        var group = robots.GetGroup("MyCrawler");
        Assert.NotNull(group);
        Assert.Equal(["MyCrawler", "OtherCrawler"], group.UserAgents);
        #endregion
    }

    [Fact]
    public void Documentation_NoMatchingGroup()
    {
        #region RobotsFile_NoMatchingGroup
        var robots = RobotsFile.Parse("""
            User-agent: OtherCrawler
            Disallow: /
            """);

        // No group applies to MyCrawler: everything is allowed
        Assert.Null(robots.GetGroup("MyCrawler"));
        Assert.True(robots.IsAllowed("MyCrawler", "/anything"));
        #endregion
    }

    [Fact]
    public void Documentation_MergedGroups()
    {
        #region RobotsFile_MergedGroups
        var robots = RobotsFile.Parse("""
            User-agent: MyCrawler
            Disallow: /a/

            User-agent: MyCrawler
            Disallow: /b/
            """);

        // Both groups name MyCrawler: their rules are merged
        Assert.HasCount(2, robots.Groups);
        var group = robots.GetGroup("MyCrawler");
        Assert.NotNull(group);
        Assert.HasCount(2, group.Rules);
        Assert.False(robots.IsAllowed("MyCrawler", "/a/page"));
        Assert.False(robots.IsAllowed("MyCrawler", "/b/page"));
        #endregion
    }

    [Fact]
    public void Documentation_RulePrecedence()
    {
        #region RobotsGroup_RulePrecedence
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /docs/
            Allow: /docs/public/
            Allow: /shop
            Disallow: /shop
            """);

        // The longest matching rule wins
        Assert.False(robots.IsAllowed("MyCrawler", "/docs/internal"));
        Assert.True(robots.IsAllowed("MyCrawler", "/docs/public/guide"));

        // Allow wins over a Disallow of the same length
        Assert.True(robots.IsAllowed("MyCrawler", "/shop/cart"));

        // A path that no rule matches is allowed
        Assert.True(robots.IsAllowed("MyCrawler", "/about"));
        #endregion
    }

    [Fact]
    public void Documentation_EmptyDisallow()
    {
        #region RobotsGroup_EmptyDisallow
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow:
            """);

        // An empty Disallow allows everything
        Assert.True(robots.IsAllowed("MyCrawler", "/"));
        Assert.True(robots.IsAllowed("MyCrawler", "/any/page"));
        #endregion
    }

    [Fact]
    public void Documentation_PathMatching()
    {
        #region RobotsFile_PathMatching
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /search
            Disallow: /*?sessionid=
            """);

        // A rule is a prefix of the path, compared case-sensitively
        Assert.False(robots.IsAllowed("MyCrawler", "/search"));
        Assert.False(robots.IsAllowed("MyCrawler", "/search-results"));
        Assert.True(robots.IsAllowed("MyCrawler", "/Search"));

        // The query string is part of what the rules match
        Assert.False(robots.IsAllowed("MyCrawler", "/products?sessionid=42"));
        Assert.False(robots.IsAllowed("MyCrawler", new Uri("https://example.com/products?sessionid=42")));
        Assert.True(robots.IsAllowed("MyCrawler", new Uri("https://example.com/products")));
        #endregion
    }

    [Fact]
    public void Documentation_PercentEncoding()
    {
        #region RobotsFile_PercentEncoding
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /café
            Disallow: /foo/bar/baz
            Disallow: /a%2Fb
            """);

        // Non-ASCII characters match their percent-encoded UTF-8 octets
        Assert.False(robots.IsAllowed("MyCrawler", "/caf%C3%A9"));
        Assert.False(robots.IsAllowed("MyCrawler", new Uri("https://example.com/café")));

        // Characters that do not need to be encoded match their encoded form
        Assert.False(robots.IsAllowed("MyCrawler", "/foo/bar/%62%61%7A"));

        // The case of the hexadecimal digits is not significant
        Assert.False(robots.IsAllowed("MyCrawler", "/a%2fb"));

        // An encoded slash is not a path separator
        Assert.True(robots.IsAllowed("MyCrawler", "/a/b"));
        #endregion
    }

    [Fact]
    public void Documentation_InspectRules()
    {
        #region RobotsFile_InspectRules
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /private/
            Allow: /private/public/
            """);

        var rules = robots.Groups[0].Rules.Select(rule => $"{rule.Kind}: {rule.Value}");
        Assert.Equal(["Disallow: /private/", "Allow: /private/public/"], rules);

        var rule = robots.Groups[0].Rules[0];
        Assert.True(rule.Matches("/private/data"));
        #endregion
    }

    [Fact]
    public void Documentation_GroupBoundaries()
    {
        #region RobotsFile_GroupBoundaries
        var robots = RobotsFile.Parse("""
            Disallow: /ignored/

            User-agent: MyCrawler

            # Blank lines and comments do not end the group
            Disallow: /private/

            Disallow: /drafts/
            User-agent: OtherCrawler
            Disallow: /tmp/
            """);

        // The rule before the first User-agent line belongs to no group
        Assert.True(robots.IsAllowed("MyCrawler", "/ignored/page"));

        // A User-agent line after rules starts a new group
        Assert.HasCount(2, robots.Groups);
        Assert.False(robots.IsAllowed("MyCrawler", "/private/page"));
        Assert.False(robots.IsAllowed("MyCrawler", "/drafts/page"));
        Assert.True(robots.IsAllowed("MyCrawler", "/tmp/page"));
        #endregion
    }

    [Fact]
    public void Documentation_InvalidCrawlDelay()
    {
        #region RobotsFile_InvalidCrawlDelay
        var robots = RobotsFile.Parse("""
            User-agent: *
            Crawl-delay: soon
            """);

        Assert.Null(robots.GetCrawlDelay("MyCrawler"));
        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.InvalidCrawlDelay, error.Kind);
        Assert.Equal(2, error.LineNumber);
        #endregion
    }

    // -------------------------------------------------------------------------
    // Parsing
    // -------------------------------------------------------------------------

    [Fact]
    public void Parse_EmptyContent_ReturnsEmptyFile()
    {
        var robots = RobotsFile.Parse("");

        Assert.Empty(robots.Groups);
        Assert.Empty(robots.Sitemaps);
    }

    [Fact]
    public void Parse_CommentsOnly_ReturnsEmptyFile()
    {
        var robots = RobotsFile.Parse("# This is a comment\n# Another comment");

        Assert.Empty(robots.Groups);
    }

    [Fact]
    public void Parse_SingleGroup_BasicStructure()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /private/
            Allow: /public/
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["*"], group.UserAgents);
        Assert.Equal(2, group.Rules.Count);
        Assert.Equal(RobotsRuleKind.Disallow, group.Rules[0].Kind);
        Assert.Equal("/private/", group.Rules[0].Value);
        Assert.Equal(RobotsRuleKind.Allow, group.Rules[1].Kind);
        Assert.Equal("/public/", group.Rules[1].Value);
    }

    [Fact]
    public void Parse_MultipleGroups_SeparatedByBlankLine()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            Allow: /

            User-agent: BadBot
            Disallow: /
            """);

        Assert.Equal(2, robots.Groups.Count);
        Assert.Equal(["Googlebot"], robots.Groups[0].UserAgents);
        Assert.Equal(["BadBot"], robots.Groups[1].UserAgents);
    }

    [Fact]
    public void Parse_MultipleUserAgentsInGroup()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            User-agent: Bingbot
            Disallow: /secret/
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["Googlebot", "Bingbot"], group.UserAgents);
    }

    [Fact]
    public void Parse_CrawlDelay()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /
            Crawl-delay: 10
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(TimeSpan.FromSeconds(10), group.CrawlDelay);
    }

    [Fact]
    public void Parse_CrawlDelayDecimal()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow:
            Crawl-delay: 0.5
            """);

        Assert.Equal(TimeSpan.FromSeconds(0.5), robots.Groups[0].CrawlDelay);
    }

    [Fact]
    public void Parse_Sitemaps()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow:

            Sitemap: https://example.com/sitemap.xml
            Sitemap: https://example.com/sitemap2.xml
            """);

        Assert.Equal(["https://example.com/sitemap.xml", "https://example.com/sitemap2.xml"], robots.Sitemaps);
    }

    [Fact]
    public void Parse_InlineCommentStripped()
    {
        var robots = RobotsFile.Parse("""
            User-agent: * # all bots
            Disallow: /private/ # secret area
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal("*", group.UserAgents[0]);
        Assert.Equal("/private/", group.Rules[0].Value);
    }

    [Fact]
    public void Parse_CommentOnlyLines_DoNotEndTheGroup()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            # Directories
            Disallow: /core/
              # Files
            Disallow: /README.md
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["/core/", "/README.md"], group.Rules.Select(rule => rule.Value));
        Assert.Empty(robots.ParseErrors);
        Assert.False(robots.IsAllowed("Bot", "/core/install.php"));
        Assert.False(robots.IsAllowed("Bot", "/README.md"));
    }

    [Fact]
    public void Parse_CommentOnlyLineBetweenUserAgents_DoesNotSplitTheGroup()
    {
        var robots = RobotsFile.Parse("User-agent: A\n# B is blocked too\nUser-agent: B\nDisallow: /\n");

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["A", "B"], group.UserAgents);
        Assert.False(robots.IsAllowed("A", "/x"));
    }

    [Fact]
    public void Parse_UnknownDirectivesIgnored()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /
            Host: example.com
            UnknownDirective: value
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Single(group.Rules);
        Assert.Equal(2, robots.ParseErrors.Count);
        Assert.All(robots.ParseErrors, e => Assert.Equal(RobotsParseErrorKind.UnknownDirective, e.Kind));
    }

    [Fact]
    public void Parse_MalformedLinesIgnored()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            this line has no colon
            Disallow: /secret/
            """);

        Assert.Single(robots.Groups[0].Rules);
        Assert.Equal("/secret/", robots.Groups[0].Rules[0].Value);
        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.MalformedLine, error.Kind);
        Assert.Equal("this line has no colon", error.Line.Trim());
    }

    [Fact]
    public void Parse_CaseInsensitiveDirectives()
    {
        var robots = RobotsFile.Parse("""
            USER-AGENT: *
            DISALLOW: /
            ALLOW: /public/
            """);

        Assert.Single(robots.Groups);
        Assert.Equal(2, robots.Groups[0].Rules.Count);
    }

    [Fact]
    public void Parse_TrailingGroupWithoutBlankLine()
    {
        // File without trailing newline / blank line should still produce a group.
        var robots = RobotsFile.Parse("User-agent: *\nDisallow: /");

        Assert.Single(robots.Groups);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Parse_BlankLine_DoesNotEndTheGroup(string newLine)
    {
        // RFC 9309 section 2.2: only a User-agent line that follows a rule starts a new group.
        var content = string.Join(newLine, "User-agent: A", "", "User-agent: B", " \t", "Disallow: /a", "", "", "Disallow: /b", "", "Crawl-delay: 5");

        var robots = RobotsFile.Parse(content);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["A", "B"], group.UserAgents);
        Assert.Equal(["/a", "/b"], group.Rules.Select(rule => rule.Value));
        Assert.Equal(TimeSpan.FromSeconds(5), group.CrawlDelay);
        Assert.Empty(robots.ParseErrors);
    }

    [Theory]
    [InlineData("User-agent: *\n\nDisallow: /", "bot", "/private")]
    [InlineData("User-agent: *\nDisallow: /a\n\nDisallow: /b", "bot", "/b")]
    [InlineData("User-agent: a\n\nUser-agent: b\nDisallow: /", "a", "/")]
    public void IsAllowed_RuleAfterABlankLine_IsApplied(string content, string userAgent, string path)
    {
        Assert.False(RobotsFile.Parse(content).IsAllowed(userAgent, path));
    }

    [Fact]
    public void Parse_RulesBeforeTheFirstUserAgent_AreNotPartOfTheNextGroup()
    {
        var robots = RobotsFile.Parse("Disallow: /ignored\nCrawl-delay: 5\n\nUser-agent: *\nDisallow: /private");

        var group = Assert.Single(robots.Groups);
        Assert.Equal("/private", Assert.Single(group.Rules).Value);
        Assert.Null(group.CrawlDelay);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Parse_ConsecutiveBlankLines_DoNotShiftLineNumbers(string newLine)
    {
        var content = string.Join(newLine, "User-agent: *", "", "", "", "Host: example.com");

        var error = Assert.Single(RobotsFile.Parse(content).ParseErrors);

        Assert.Equal(5, error.LineNumber);
    }

    [Fact]
    public async Task Parse_AgreesWithParseAsync_OnIdenticalContent()
    {
        const string Content = "User-agent: A\n\nUser-agent: B\nDisallow: /\n";
        using var reader = new StringReader(Content);

        var synchronous = RobotsFile.Parse(Content);
        var asynchronous = await RobotsFile.ParseAsync(reader, XunitCancellationToken);

        Assert.Equal(synchronous.Groups.Count, asynchronous.Groups.Count);
        Assert.Equal(synchronous.IsAllowed("A", "/x"), asynchronous.IsAllowed("A", "/x"));
        Assert.Equal(synchronous.IsAllowed("B", "/x"), asynchronous.IsAllowed("B", "/x"));
    }

    [Fact]
    public void Parse_MixedLineEndings_ProduceTheSameGroups()
    {
        var robots = RobotsFile.Parse("User-agent: A\r\nDisallow: /a\n\rUser-agent: B\rDisallow: /b\r\n");

        Assert.Equal(2, robots.Groups.Count);
        Assert.Equal(["A"], robots.Groups[0].UserAgents);
        Assert.Equal(["B"], robots.Groups[1].UserAgents);
    }

    [Theory]
    [InlineData("\v")]
    [InlineData("\f")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void Parse_NonStandardLineSeparators_DoNotEndTheLine(string separator)
    {
        // RFC 9309 ends a line at CR, LF or CRLF only. Every other Unicode line break is an
        // ordinary character that belongs to the value it appears in.
        var robots = RobotsFile.Parse($"User-agent: *\nDisallow: /a{separator}b\n");

        var group = Assert.Single(robots.Groups);
        var rule = Assert.Single(group.Rules);
        Assert.Equal($"/a{separator}b", rule.Value);
        Assert.Empty(robots.ParseErrors);
    }

    [Fact]
    public void Parse_LeadingByteOrderMark_IsIgnored()
    {
        var robots = RobotsFile.Parse("\uFEFFUser-agent: *\nDisallow: /\n");

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["*"], group.UserAgents);
        Assert.Empty(robots.ParseErrors);
        Assert.False(robots.IsAllowed("Bot", "/anything"));
    }

    [Fact]
    public void Parse_ByteOrderMarkOnALaterLine_IsNotStripped()
    {
        // Only the very first character of the file can be a BOM. Elsewhere U+FEFF is a
        // zero-width no-break space and must not be silently removed from a directive.
        var robots = RobotsFile.Parse("User-agent: *\n\uFEFFDisallow: /\n");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.UnknownDirective, error.Kind);
        Assert.Equal(2, error.LineNumber);
    }

    [Fact]
    public void Parse_UserAgentAfterCrawlDelay_StartsANewGroup()
    {
        var robots = RobotsFile.Parse("""
            User-agent: A
            Crawl-delay: 5
            User-agent: B
            Disallow: /
            """);

        Assert.Equal(2, robots.Groups.Count);
        Assert.Equal(["A"], robots.Groups[0].UserAgents);
        Assert.Equal(["B"], robots.Groups[1].UserAgents);
        Assert.Equal(TimeSpan.FromSeconds(5), robots.GetCrawlDelay("A"));
        Assert.Null(robots.GetCrawlDelay("B"));
        Assert.True(robots.IsAllowed("A", "/anything"));
        Assert.False(robots.IsAllowed("B", "/anything"));
    }

    [Fact]
    public void Parse_UserAgentAfterInvalidCrawlDelay_StartsANewGroup()
    {
        // Grouping is structural: it must not depend on whether the delay value parses.
        var robots = RobotsFile.Parse("""
            User-agent: A
            Crawl-delay: notanumber
            User-agent: B
            Disallow: /
            """);

        Assert.Equal(2, robots.Groups.Count);
        Assert.True(robots.IsAllowed("A", "/anything"));
        Assert.False(robots.IsAllowed("B", "/anything"));
    }

    [Fact]
    public void Parse_ConsecutiveUserAgents_StillShareOneGroup()
    {
        var robots = RobotsFile.Parse("""
            User-agent: A
            User-agent: B
            Crawl-delay: 5
            Disallow: /
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["A", "B"], group.UserAgents);
        Assert.Equal(TimeSpan.FromSeconds(5), group.CrawlDelay);
    }

    [Fact]
    public void Parse_SitemapInsideAGroup_DoesNotStartANewGroup()
    {
        // Sitemap is a file-level record, not part of a group body.
        var robots = RobotsFile.Parse("""
            User-agent: A
            Sitemap: https://example.com/sitemap.xml
            User-agent: B
            Disallow: /
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["A", "B"], group.UserAgents);
        Assert.Equal(["https://example.com/sitemap.xml"], robots.Sitemaps);
    }

    [Fact]
    public void Parse_UnknownDirectiveBetweenUserAgents_DoesNotStartANewGroup()
    {
        var robots = RobotsFile.Parse("""
            User-agent: A
            Host: example.com
            User-agent: B
            Disallow: /
            """);

        var group = Assert.Single(robots.Groups);
        Assert.Equal(["A", "B"], group.UserAgents);
    }

    // -------------------------------------------------------------------------
    // GetGroup
    // -------------------------------------------------------------------------

    [Fact]
    public void GetGroup_ExactMatchPreferredOverCatchAll()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /all/

            User-agent: Googlebot
            Disallow: /google/
            """);

        var group = robots.GetGroup("Googlebot");
        Assert.NotNull(group);
        Assert.Contains("Googlebot", group.UserAgents);
    }

    [Fact]
    public void GetGroup_FallsBackToCatchAll()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /all/
            """);

        var group = robots.GetGroup("UnknownBot");
        Assert.NotNull(group);
        Assert.Contains("*", group.UserAgents);
    }

    [Fact]
    public void GetGroup_ReturnsNullWhenNoMatch()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            Disallow: /
            """);

        Assert.Null(robots.GetGroup("SomeOtherBot"));
    }

    [Fact]
    public void GetGroup_UserAgentMatchIsCaseInsensitive()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            Disallow: /
            """);

        Assert.NotNull(robots.GetGroup("googlebot"));
        Assert.NotNull(robots.GetGroup("GOOGLEBOT"));
    }

    [Fact]
    public void GetGroup_WithoutDuplicates_ReturnsTheParsedGroupInstance()
    {
        var robots = RobotsFile.Parse("User-agent: *\nDisallow: /\n");

        Assert.Same(robots.Groups[0], robots.GetGroup("Bot"));
    }

    [Fact]
    public void GetGroup_DuplicateNamedGroups_AreMerged()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            Disallow: /a

            User-agent: Googlebot
            Disallow: /b
            """);

        Assert.False(robots.IsAllowed("Googlebot", "/a"));
        Assert.False(robots.IsAllowed("Googlebot", "/b"));
    }

    [Fact]
    public void GetGroup_DuplicateCatchAllGroups_AreMerged()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /x

            User-agent: *
            Disallow: /y
            """);

        Assert.False(robots.IsAllowed("Bot", "/x"));
        Assert.False(robots.IsAllowed("Bot", "/y"));
    }

    [Fact]
    public void GetGroup_DuplicateGroups_KeepTheFirstCrawlDelay()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            Disallow: /a
            Crawl-delay: 5

            User-agent: Googlebot
            Disallow: /b
            Crawl-delay: 20
            """);

        Assert.Equal(TimeSpan.FromSeconds(5), robots.GetCrawlDelay("Googlebot"));
    }

    [Fact]
    public void GetGroup_DuplicateGroups_UnionTheUserAgentTokens()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            User-agent: Bingbot
            Disallow: /a

            User-agent: googlebot
            Disallow: /b
            """);

        var group = robots.GetGroup("Googlebot");

        Assert.NotNull(group);
        Assert.Equal(["Googlebot", "Bingbot"], group.UserAgents);
        Assert.Equal(2, group.Rules.Count);
    }

    [Fact]
    public void GetGroup_DuplicateGroups_AreMergedOnce()
    {
        var robots = RobotsFile.Parse("User-agent: A\nDisallow: /a\nUser-agent: a\nUser-agent: *\nDisallow: /b\nUser-agent: *\nDisallow: /c");

        Assert.NotNull(robots.GetGroup("A"));
        Assert.Same(robots.GetGroup("A"), robots.GetGroup("a"));
        Assert.Same(robots.GetGroup("Bot"), robots.GetGroup("OtherBot"));
        Assert.NotSame(robots.GetGroup("A"), robots.GetGroup("Bot"));
    }

    [Fact]
    public void GetGroup_AgentsOfTheSameGroups_ShareTheMergedGroup()
    {
        var robots = RobotsFile.Parse("User-agent: A\nUser-agent: B\nUser-agent: C\nDisallow: /a\nUser-agent: B\nUser-agent: A\nDisallow: /b\nUser-agent: C\nDisallow: /c");

        Assert.NotNull(robots.GetGroup("A"));
        Assert.Same(robots.GetGroup("A"), robots.GetGroup("B"));
        Assert.NotSame(robots.GetGroup("A"), robots.GetGroup("C"));
        Assert.False(robots.IsAllowed("C", "/c"));
        Assert.True(robots.IsAllowed("A", "/c"));
    }

    [Fact]
    public void GetGroup_AgentRepeatedInOneGroup_ReturnsTheParsedGroupInstance()
    {
        var robots = RobotsFile.Parse("User-agent: A\nUser-agent: B\nUser-agent: a\nDisallow: /");

        Assert.Same(robots.Groups[0], robots.GetGroup("A"));
    }

    [Fact]
    public void GetGroup_ExactMatchWinsOverADuplicatedCatchAll()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /all

            User-agent: Googlebot
            Disallow: /google

            User-agent: *
            Disallow: /everything
            """);

        Assert.True(robots.IsAllowed("Googlebot", "/all"));
        Assert.True(robots.IsAllowed("Googlebot", "/everything"));
        Assert.False(robots.IsAllowed("Googlebot", "/google"));
        Assert.False(robots.IsAllowed("OtherBot", "/all"));
        Assert.False(robots.IsAllowed("OtherBot", "/everything"));
    }

    // -------------------------------------------------------------------------
    // IsAllowed
    // -------------------------------------------------------------------------

    [Fact]
    public void IsAllowed_NoMatchingGroup_AllowsByDefault()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            Disallow: /
            """);

        Assert.True(robots.IsAllowed("SomeOtherBot", "/anything"));
    }

    [Fact]
    public void IsAllowed_EmptyDisallow_AllowsAll()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow:
            """);

        Assert.True(robots.IsAllowed("AnyBot", "/private/page"));
    }

    [Fact]
    public void IsAllowed_DisallowAll_DisallowsEverything()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /
            """);

        Assert.False(robots.IsAllowed("AnyBot", "/any/path"));
    }

    [Fact]
    public void IsAllowed_MoreSpecificRuleWins()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /secret/
            Allow: /secret/public/
            """);

        Assert.False(robots.IsAllowed("Bot", "/secret/private"));
        Assert.True(robots.IsAllowed("Bot", "/secret/public/page"));
    }

    [Fact]
    public void IsAllowed_AllowWinsOnTie()
    {
        // Same-length Allow and Disallow — Allow should win.
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /page
            Allow: /page
            """);

        Assert.True(robots.IsAllowed("Bot", "/page"));
    }

    [Fact]
    public void IsAllowed_Uri_UsesPathAndQuery()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /private/
            """);

        Assert.False(robots.IsAllowed("Bot", new Uri("https://example.com/private/secret")));
        Assert.True(robots.IsAllowed("Bot", new Uri("https://example.com/public/page")));
    }

    [Theory]
    [InlineData("/private$", "/private#top", false)]
    [InlineData("/private$", "/private?a=1#top", true)]
    [InlineData("/private$", "/private", false)]
    [InlineData("/*top", "/private#top", true)]
    public void IsAllowed_Uri_IgnoresTheFragment(string pattern, string uri, bool expected)
    {
        var robots = RobotsFile.Parse($"User-agent: *\nDisallow: {pattern}");

        Assert.Equal(expected, robots.IsAllowed("Bot", new Uri(uri, UriKind.Relative)));
        Assert.Equal(expected, robots.IsAllowed("Bot", new Uri("https://example.com" + uri)));
    }

    [Fact]
    public void IsAllowed_RobotsTxt_IsAlwaysAllowed()
    {
        var robots = RobotsFile.Parse("User-agent: *\nDisallow: /\nDisallow: /robots.txt");

        Assert.True(robots.IsAllowed("Bot", "/robots.txt"));
        Assert.True(robots.IsAllowed("Bot", "/robots%2Etxt"));
        Assert.True(robots.IsAllowed("Bot", new Uri("https://example.com/robots.txt")));
        Assert.True(robots.IsAllowed("Bot", new Uri("/robots.txt#top", UriKind.Relative)));

        Assert.False(robots.IsAllowed("Bot", "/robots.txt.bak"));
        Assert.False(robots.IsAllowed("Bot", "/robots.txt?a=1"));
        Assert.False(robots.IsAllowed("Bot", "/Robots.txt"));
        Assert.False(robots.IsAllowed("Bot", "/dir/robots.txt"));
    }

    // -------------------------------------------------------------------------
    // GetCrawlDelay
    // -------------------------------------------------------------------------

    [Fact]
    public void GetCrawlDelay_ReturnsValueForMatchingGroup()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow:
            Crawl-delay: 5
            """);

        Assert.Equal(TimeSpan.FromSeconds(5), robots.GetCrawlDelay("AnyBot"));
    }

    [Fact]
    public void GetCrawlDelay_ReturnsNullWhenNoCrawlDelay()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow:
            """);

        Assert.Null(robots.GetCrawlDelay("AnyBot"));
    }

    [Fact]
    public void GetCrawlDelay_ReturnsNullWhenNoMatchingGroup()
    {
        var robots = RobotsFile.Parse("""
            User-agent: Googlebot
            Crawl-delay: 3
            """);

        Assert.Null(robots.GetCrawlDelay("UnknownBot"));
    }

    // -------------------------------------------------------------------------
    // ParseErrors
    // -------------------------------------------------------------------------

    [Fact]
    public void ParseErrors_EmptyForValidFile()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            Disallow: /private/
            Allow: /public/
            Crawl-delay: 1

            Sitemap: https://example.com/sitemap.xml
            """);

        Assert.Empty(robots.ParseErrors);
    }

    [Fact]
    public void ParseErrors_MalformedLine_RecordsLineNumberAndContent()
    {
        var robots = RobotsFile.Parse("User-agent: *\nthis has no colon\nDisallow: /");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.MalformedLine, error.Kind);
        Assert.Equal(2, error.LineNumber);
        Assert.Equal("this has no colon", error.Line);
    }

    [Fact]
    public void ParseErrors_UnknownDirective_RecordsError()
    {
        var robots = RobotsFile.Parse("User-agent: *\nHost: example.com\nDisallow: /");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.UnknownDirective, error.Kind);
        Assert.Equal(2, error.LineNumber);
        Assert.Equal("Host: example.com", error.Line);
    }

    [Fact]
    public void ParseErrors_InvalidCrawlDelay_RecordsError()
    {
        var robots = RobotsFile.Parse("User-agent: *\nCrawl-delay: notanumber\nDisallow: /");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.InvalidCrawlDelay, error.Kind);
        Assert.Equal(2, error.LineNumber);
    }

    [Fact]
    public void ParseErrors_InvalidCrawlDelay_NegativeValue()
    {
        var robots = RobotsFile.Parse("User-agent: *\nCrawl-delay: -5\nDisallow: /");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.InvalidCrawlDelay, error.Kind);
    }

    [Theory]
    [InlineData("1e300")]
    [InlineData("1E20")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("NaN")]
    [InlineData("922337203686")]
    public void ParseErrors_CrawlDelayOutOfRange_RecordsErrorInsteadOfThrowing(string value)
    {
        var robots = RobotsFile.Parse($"User-agent: *\nCrawl-delay: {value}\nDisallow: /");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.InvalidCrawlDelay, error.Kind);
        Assert.Null(robots.GetCrawlDelay("Bot"));
    }

    [Fact]
    public void Parse_CrawlDelayAtTheUpperBound_IsAccepted()
    {
        var robots = RobotsFile.Parse("User-agent: *\nCrawl-delay: 922337203685\nDisallow: /");

        Assert.Empty(robots.ParseErrors);
        Assert.Equal(TimeSpan.FromSeconds(922_337_203_685d), robots.GetCrawlDelay("Bot"));
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("(5)")]
    [InlineData("$5")]
    public void ParseErrors_CrawlDelayIsNotANumericLiteral_RecordsError(string value)
    {
        // NumberStyles.Any used to read these as durations: "1,000" became 1000 seconds.
        var robots = RobotsFile.Parse($"User-agent: *\nCrawl-delay: {value}\nDisallow: /");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal(RobotsParseErrorKind.InvalidCrawlDelay, error.Kind);
    }

    [Fact]
    public async Task ParseAsync_CrawlDelayOutOfRange_DoesNotFaultTheTask()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("User-agent: *\nCrawl-delay: 1e300\nDisallow: /\n"));

        var robots = await RobotsFile.ParseAsync(stream, cancellationToken: XunitCancellationToken);

        Assert.Equal(RobotsParseErrorKind.InvalidCrawlDelay, Assert.Single(robots.ParseErrors).Kind);
    }

    [Fact]
    public void ParseErrors_MultipleErrors_AllRecorded()
    {
        var robots = RobotsFile.Parse("""
            User-agent: *
            bad line one
            Host: example.com
            bad line two
            Disallow: /
            """);

        Assert.Equal(3, robots.ParseErrors.Count);
        Assert.Equal(RobotsParseErrorKind.MalformedLine, robots.ParseErrors[0].Kind);
        Assert.Equal(2, robots.ParseErrors[0].LineNumber);
        Assert.Equal(RobotsParseErrorKind.UnknownDirective, robots.ParseErrors[1].Kind);
        Assert.Equal(3, robots.ParseErrors[1].LineNumber);
        Assert.Equal(RobotsParseErrorKind.MalformedLine, robots.ParseErrors[2].Kind);
        Assert.Equal(4, robots.ParseErrors[2].LineNumber);
    }

    [Fact]
    public void ParseErrors_RawLinePreservedBeforeCommentStripping()
    {
        // The raw line (including inline comment) should be stored, not the stripped version.
        var robots = RobotsFile.Parse("User-agent: *\nHost: example.com # inline comment\nDisallow: /");

        var error = Assert.Single(robots.ParseErrors);
        Assert.Equal("Host: example.com # inline comment", error.Line);
    }

    [Fact]
    public void ParseErrors_ToString_ContainsLineNumberAndKind()
    {
        var error = new RobotsParseError(5, "bad line", RobotsParseErrorKind.MalformedLine);
        var s = error.ToString();
        Assert.Contains("5", s);
        Assert.Contains("MalformedLine", s);
        Assert.Contains("bad line", s);
    }

    // -------------------------------------------------------------------------
    // RobotsRule.Matches — wildcard patterns
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("/private/", "/private/page", true)]
    [InlineData("/private/", "/public/page", false)]
    [InlineData("/private/", "/private/", true)]
    [InlineData("/", "/anything", true)]
    [InlineData("", "/anything", true)]        // empty pattern prefix-matches everything; semantic (allow-all) is handled in IsAllowed
    [InlineData("/fish", "/fish", true)]
    [InlineData("/fish", "/fish.html", true)]  // prefix match
    [InlineData("/fish", "/fishing", true)]
    [InlineData("/fish", "/Fish.asp", false)]  // case-sensitive
    public void RobotsRule_Matches_PrefixPatterns(string pattern, string path, bool expected)
    {
        var rule = new RobotsRule(RobotsRuleKind.Disallow, pattern);
        Assert.Equal(expected, rule.Matches(path));
    }

    [Theory]
    [InlineData("/fish*", "/fish", true)]
    [InlineData("/fish*", "/fishing/resource", true)]
    [InlineData("/fish*", "/Fish.html", false)]
    [InlineData("/*.php", "/index.php", true)]
    [InlineData("/*.php", "/index.php?q=1", true)]
    [InlineData("/*.php", "/index.aspx", false)]
    [InlineData("/private*page", "/private-some-page", true)]
    [InlineData("/private*page", "/private-other", false)]
    [InlineData("*", "", true)]
    [InlineData("**a**b", "/a/b", true)]
    [InlineData("/a*a", "/a", false)]
    [InlineData("/*ab*ab", "/ab", false)]
    [InlineData("/*ab*ab", "/aabab", true)]
    public void RobotsRule_Matches_WildcardStar(string pattern, string path, bool expected)
    {
        var rule = new RobotsRule(RobotsRuleKind.Disallow, pattern);
        Assert.Equal(expected, rule.Matches(path));
    }

    [Theory]
    [InlineData("/fish$", "/fish", true)]
    [InlineData("/fish$", "/fish.html", false)]   // $ anchors → no extension allowed
    [InlineData("/fish$", "/fish/", false)]
    [InlineData("/*.php$", "/index.php", true)]
    [InlineData("/*.php$", "/index.php?q=1", false)] // query string breaks $ anchor
    [InlineData("/a*$", "/a/b", true)]
    [InlineData("/ab*b$", "/ab", false)]           // the texts do not overlap
    [InlineData("/*a*a$", "/a", false)]
    [InlineData("/*a*b$", "/ab/a", false)]
    [InlineData("/*a*b$", "/ab/ab", true)]
    [InlineData("$", "", true)]
    [InlineData("$", "/", false)]
    public void RobotsRule_Matches_EndAnchor(string pattern, string path, bool expected)
    {
        var rule = new RobotsRule(RobotsRuleKind.Disallow, pattern);
        Assert.Equal(expected, rule.Matches(path));
    }

    [Theory]
    // RFC 9309 section 2.2.2
    [InlineData("/foo/bar?baz=quz", "/foo/bar?baz=quz", true)]
    [InlineData("/foo/bar?baz=https://foo.bar", "/foo/bar?baz=https%3A%2F%2Ffoo.bar", true)]
    [InlineData("/foo/bar?baz=https%3A%2F%2Ffoo.bar", "/foo/bar?baz=https://foo.bar", true)]
    [InlineData("/foo/bar/ツ", "/foo/bar/%E3%83%84", true)]
    [InlineData("/foo/bar/%E3%83%84", "/foo/bar/ツ", true)]
    [InlineData("/foo/bar/%e3%83%84", "/foo/bar/%E3%83%84", true)]
    [InlineData("/foo/bar/baz", "/foo/bar/%62%61%7A", true)]
    [InlineData("/foo/bar/%62%61%7A", "/foo/bar/baz", true)]
    [InlineData("/😀$", "/%F0%9F%98%80", true)]
    [InlineData("/é", "/%C3%A8", false)]
    // RFC 9309 section 2.2.3
    [InlineData("/path/file-with-a-%2A.html", "/path/file-with-a-*.html", true)]
    [InlineData("/path/file-with-a-%2A.html", "/path/file-with-a-b.html", false)]
    [InlineData("/path/foo-%24", "/path/foo-$", true)]
    [InlineData("/path/foo-%24", "/path/foo-", false)]
    [InlineData("/path/foo-%24", "/path/foo-$bar", true)]
    [InlineData("/*.php$", "/index%2Ephp", true)]
    // The URL delimiters are significant
    [InlineData("/a/b", "/a%2Fb", false)]
    [InlineData("/a%2Fb", "/a/b", false)]
    [InlineData("/a?b", "/a%3Fb", false)]
    [InlineData("/a%3Fb", "/a?b", false)]
    [InlineData("/a?b=c&d=e", "/a?b=c%26d%3De", false)]
    [InlineData("/*https://", "/redirect?url=https%3A%2F%2Fexample.com", true)]
    [InlineData("/*https://", "/redirect?url=https://example.com", true)]
    [InlineData("/a?b?c", "/a?b%3Fc", true)]
    // A text after a wildcard that is before, at, and after the start of the query
    [InlineData("/*a%2Fb", "/xa%2Fb?c", true)]
    [InlineData("/*a%2Fb", "/xa/b?c", false)]
    [InlineData("/*a%2Fb", "/xa/b?a/b", true)]
    [InlineData("/*a%2Fb?c%2Fd", "/xa%2Fb?c/d", true)]
    [InlineData("/*a%2Fb?c%2Fd", "/xa/b?c/d", false)]
    [InlineData("/*?c%2Fd", "/a?b?c/d", true)]
    [InlineData("/*?c%2Fd", "/a?c", false)]
    [InlineData("/*%3Fc$", "/a?b%3Fc", true)]
    [InlineData("/*%3Fc$", "/a?c", false)]
    [InlineData("/*%2F*b$", "/a?b", false)]
    // Spaces, invalid escapes, and text that must be decoded only once
    [InlineData("/a b", "/a%20b", true)]
    [InlineData("/100%", "/100%25", true)]
    [InlineData("/a%zz", "/a%25zz", true)]
    [InlineData("/%2562", "/%62", false)]
    [InlineData("/%2562", "/%2562", true)]
    [InlineData("/%", "/%41", false)]
    [InlineData("/%4", "/%41", false)]
    public void RobotsRule_Matches_PercentEncoding(string pattern, string path, bool expected)
    {
        var rule = new RobotsRule(RobotsRuleKind.Disallow, pattern);
        Assert.Equal(expected, rule.Matches(path));
        Assert.Equal(expected, rule.Matches(path.AsSpan()));
    }

    [Theory]
    [InlineData("/café", "/caf%C3%A9")]
    [InlineData("/baz", "/%62%61%7A")]
    [InlineData("/caf%C3%A9", "/café")]
    public void IsAllowed_EquivalentEncodings_AllowWins(string allow, string disallow)
    {
        var robots = RobotsFile.Parse($"User-agent: *\nDisallow: {disallow}\nAllow: {allow}");

        Assert.Equal(disallow, robots.Groups[0].Rules[0].Value);
        Assert.True(robots.IsAllowed("Bot", allow));
        Assert.True(robots.IsAllowed("Bot", disallow));
    }

    // -------------------------------------------------------------------------
    // Async parsing
    // -------------------------------------------------------------------------

    [Fact]
    public async Task ParseAsync_Stream_Works()
    {
        const string Content = "User-agent: *\nDisallow: /\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Content));

        var robots = await RobotsFile.ParseAsync(stream, cancellationToken: XunitCancellationToken);

        Assert.Single(robots.Groups);
        Assert.False(robots.IsAllowed("Bot", "/anything"));
    }

    [Fact]
    public async Task ParseAsync_Utf8StreamWithByteOrderMark_IsIgnored()
    {
        using var stream = new MemoryStream();
        stream.Write(Encoding.UTF8.GetPreamble());
        stream.Write(Encoding.UTF8.GetBytes("User-agent: *\nDisallow: /\n"));
        stream.Position = 0;

        var robots = await RobotsFile.ParseAsync(stream, cancellationToken: XunitCancellationToken);

        Assert.Single(robots.Groups);
        Assert.Empty(robots.ParseErrors);
        Assert.False(robots.IsAllowed("Bot", "/anything"));
    }

    [Fact]
    public async Task ParseAsync_TextReaderWithByteOrderMark_IsIgnored()
    {
        using var reader = new StringReader("\uFEFFUser-agent: *\nDisallow: /\n");

        var robots = await RobotsFile.ParseAsync(reader, XunitCancellationToken);

        Assert.Single(robots.Groups);
        Assert.Empty(robots.ParseErrors);
        Assert.False(robots.IsAllowed("Bot", "/anything"));
    }

    [Fact]
    public async Task ParseAsync_TextReader_Works()
    {
        const string Content = "User-agent: *\nDisallow: /secret/\n";
        using var reader = new StringReader(Content);

        var robots = await RobotsFile.ParseAsync(reader, XunitCancellationToken);

        Assert.False(robots.IsAllowed("Bot", "/secret/page"));
        Assert.True(robots.IsAllowed("Bot", "/public/page"));
    }

    // -------------------------------------------------------------------------
    // Limits
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(13, 0, true)]
    [InlineData(25, 0, true)] // In the middle of the first rule: "Disallow: /" is not applied
    [InlineData(27, 1, true)] // The first rule is complete, without its line break
    [InlineData(28, 1, true)]
    [InlineData(40, 1, true)]
    [InlineData(41, 2, false)]
    [InlineData(int.MaxValue, 2, false)]
    public async Task Parse_MaxContentLength_IgnoresTheIncompleteLine(int maxContentLength, int expectedRuleCount, bool expectedIsTruncated)
    {
        const string Content = "User-agent: *\nDisallow: /ab\nDisallow: /cd";
        var options = new RobotsParseOptions { MaxContentLength = maxContentLength };
        using var reader = new StringReader(Content);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Content));

        Check(RobotsFile.Parse(Content, options));
        Check(RobotsFile.Parse(Content.AsSpan(), options));
        Check(await RobotsFile.ParseAsync(reader, options, XunitCancellationToken));
        Check(await RobotsFile.ParseAsync(stream, encoding: null, options, XunitCancellationToken));

        void Check(RobotsFile robots)
        {
            Assert.Equal(expectedRuleCount, robots.Groups.Sum(group => group.Rules.Count));
            Assert.Equal(expectedIsTruncated, robots.IsTruncated);
        }
    }

    [Theory]
    [InlineData("a\n")]
    [InlineData("a")]
    public async Task ParseAsync_EndlessStream_StopsAtTheDefaultLimits(string repeatedText)
    {
        using var stream = new EndlessStream(Encoding.UTF8.GetBytes(repeatedText));

        var robots = await RobotsFile.ParseAsync(stream, cancellationToken: XunitCancellationToken);

        Assert.True(robots.IsTruncated);
        Assert.True(robots.ParseErrors.Count <= new RobotsParseOptions().MaxParseErrors);
        Assert.InRange(stream.ReadCount, 500 * 1024, 600 * 1024);
    }

    [Fact]
    public void Parse_DefaultLimit_Reads500KiB()
    {
        // RFC 9309 section 2.5: the parsing limit is at least 500 KiB
        const string Rule = "\nDisallow: /last";
        var content = "User-agent: *".PadRight((500 * 1024) - Rule.Length) + Rule;

        var robots = RobotsFile.Parse(content);
        Assert.False(robots.IsTruncated);
        Assert.False(robots.IsAllowed("Bot", "/last"));

        Assert.True(RobotsFile.Parse(content + "\n").IsTruncated);
    }

    [Fact]
    public void Parse_MaxParseErrors_KeepsTheFirstErrors()
    {
        var robots = RobotsFile.Parse("a\nb\nc\nUser-agent: *\nDisallow: /", new RobotsParseOptions { MaxParseErrors = 2 });

        Assert.Equal(["a", "b"], robots.ParseErrors.Select(error => error.Line));
        Assert.False(robots.IsTruncated);
        Assert.False(robots.IsAllowed("Bot", "/"));

        Assert.Empty(RobotsFile.Parse("a", new RobotsParseOptions { MaxParseErrors = 0 }).ParseErrors);
    }

    [Fact]
    public void RobotsParseOptions_NegativeValues_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RobotsParseOptions { MaxContentLength = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RobotsParseOptions { MaxParseErrors = -1 });
    }

    private sealed class EndlessStream(byte[] content) : Stream
    {
        public long ReadCount { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            for (var i = 0; i < count; i++)
            {
                buffer[offset + i] = content[ReadCount++ % content.Length];
            }

            return count;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
