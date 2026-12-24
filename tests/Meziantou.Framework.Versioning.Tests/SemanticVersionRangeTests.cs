namespace Meziantou.Framework.Versioning.Tests;

public class SemanticVersionRangeTests
{
    [Fact]
    public void Documentation_NuGet()
    {
        #region SemanticVersionRange_NuGet
        var range = SemanticVersionRange.ParseNuGet("[1.0.0, 2.0.0)");
        Assert.True(range.Satisfies(SemanticVersion.Parse("1.0.0")));
        Assert.True(range.Satisfies(SemanticVersion.Parse("1.9.3")));
        Assert.False(range.Satisfies(SemanticVersion.Parse("2.0.0")));

        // A version alone is a minimum version
        Assert.Equal("[1.0.0, )", SemanticVersionRange.ParseNuGet("1.0.0").ToString());

        Assert.Equal("[1.0.0]", SemanticVersionRange.ParseNuGet("[1.0.0]").ToString());
        Assert.Equal("(, 2.0.0]", SemanticVersionRange.ParseNuGet("(,2.0.0]").ToString());
        Assert.False(SemanticVersionRange.TryParseNuGet("[1.0.0, 2.0.0", out _));

        // The missing numbers of a version are zeros
        Assert.Equal(range, SemanticVersionRange.ParseNuGet("[1.0, 2.0)"));
        Assert.Equal("[1.0.0, )", SemanticVersionRange.ParseNuGet("1").ToString());

        // The range without bounds is written as "*", which can be parsed back
        Assert.Equal("*", SemanticVersionRange.ParseNuGet("(,)").ToString());
        Assert.Equal(SemanticVersionRange.All, SemanticVersionRange.ParseNuGet("*"));
        #endregion
    }

    [Fact]
    public void Documentation_Npm()
    {
        #region SemanticVersionRange_Npm
        var caret = SemanticVersionRange.ParseNpm("^1.2.3");
        Assert.Equal("[1.2.3, 2.0.0)", caret.ToString());
        Assert.True(caret.Satisfies(SemanticVersion.Parse("1.9.0")));
        Assert.False(caret.Satisfies(SemanticVersion.Parse("2.0.0")));

        Assert.Equal("[0.2.3, 0.3.0)", SemanticVersionRange.ParseNpm("^0.2.3").ToString());
        Assert.Equal("[1.2.3, 1.3.0)", SemanticVersionRange.ParseNpm("~1.2.3").ToString());
        Assert.Equal("[1.2.3, 1.3.0)", SemanticVersionRange.ParseNpm("~>1.2.3").ToString());
        Assert.Equal("[1.2.0, 1.3.0)", SemanticVersionRange.ParseNpm("1.2.x").ToString());
        Assert.Equal("[1.2.0, 1.3.0)", SemanticVersionRange.ParseNpm("1.2").ToString());
        Assert.Equal("[1.3.0, )", SemanticVersionRange.ParseNpm("> 1.2").ToString());
        Assert.Equal("[1.0.0, 2.0.0]", SemanticVersionRange.ParseNpm("1.0.0 - 2.0.0").ToString());
        Assert.Equal("[1.0.0, 2.0.0)", SemanticVersionRange.ParseNpm(">=1.0.0 <2.0.0").ToString());
        Assert.Equal("[1.0.0]", SemanticVersionRange.ParseNpm("1.0.0").ToString());
        Assert.Equal("*", SemanticVersionRange.ParseNpm("*").ToString());

        // A range is a single interval, so a union of ranges is rejected
        Assert.False(SemanticVersionRange.TryParseNpm("^1.0.0 || ^2.0.0", out _));
        #endregion
    }

    [Fact]
    public void Documentation_Create()
    {
        #region SemanticVersionRange_Create
        var v1 = SemanticVersion.Parse("1.0.0");
        var v2 = SemanticVersion.Parse("2.0.0");

        var range = new SemanticVersionRange(v1, v2, isMinInclusive: true, isMaxInclusive: false);
        Assert.Equal(SemanticVersionRange.ParseNuGet("[1.0.0, 2.0.0)"), range);

        Assert.Equal("(1.0.0, )", SemanticVersionRange.GreaterThan(v1).ToString());
        Assert.Equal("(, 2.0.0)", SemanticVersionRange.LessThan(v2).ToString());
        Assert.True(SemanticVersionRange.All.Satisfies(SemanticVersion.Parse("0.0.1-alpha")));
        #endregion
    }

    [Fact]
    public void Documentation_Prerelease()
    {
        #region SemanticVersionRange_Prerelease
        // Bounds are compared with the Semantic Versioning precedence, so a prerelease
        // of the upper bound is lower than the upper bound
        var range = SemanticVersionRange.ParseNpm("^1.2.3");
        Assert.True(range.Satisfies(SemanticVersion.Parse("1.5.0-beta")));
        Assert.True(range.Satisfies(SemanticVersion.Parse("2.0.0-beta")));
        #endregion
    }

    [Fact]
    public void DocumentationExample()
    {
        #region SemanticVersionRange_Example
        // NuGet format examples
        var range1 = SemanticVersionRange.ParseNuGet("[1.0.0, 2.0.0)"); // >=1.0.0 and <2.0.0
        var range2 = SemanticVersionRange.ParseNuGet("1.0.0");          // >=1.0.0
        var range3 = SemanticVersionRange.ParseNuGet("[1.0.0]");        // ==1.0.0
        Assert.Equal(SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0")), range2);
        Assert.Equal(SemanticVersionRange.Exact(SemanticVersion.Parse("1.0.0")), range3);

        // npm format examples
        var range4 = SemanticVersionRange.ParseNpm(">=1.0.0 <2.0.0");  // >=1.0.0 and <2.0.0
        var range5 = SemanticVersionRange.ParseNpm("<=2.0.0");         // <=2.0.0
        Assert.Equal(range1, range4);
        Assert.Equal(SemanticVersionRange.LessThanOrEqual(SemanticVersion.Parse("2.0.0")), range5);

        // Check if a version satisfies the range
        var version = SemanticVersion.Parse("1.5.0");
        Assert.True(range1.Satisfies(version));
        #endregion
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("1.5.0", true)]
    [InlineData("2.0.0", true)]
    [InlineData("0.9.0", false)]
    public void Satisfies_GreaterThanOrEqual(string versionStr, bool expected)
    {
        var range = SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0"));
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("1.0.0", false)]
    [InlineData("1.0.1", true)]
    [InlineData("2.0.0", true)]
    [InlineData("0.9.0", false)]
    public void Satisfies_GreaterThan(string versionStr, bool expected)
    {
        var range = SemanticVersionRange.GreaterThan(SemanticVersion.Parse("1.0.0"));
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("0.5.0", true)]
    [InlineData("1.0.1", false)]
    public void Satisfies_LessThanOrEqual(string versionStr, bool expected)
    {
        var range = SemanticVersionRange.LessThanOrEqual(SemanticVersion.Parse("1.0.0"));
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("1.0.0", false)]
    [InlineData("0.5.0", true)]
    [InlineData("0.9.9", true)]
    public void Satisfies_LessThan(string versionStr, bool expected)
    {
        var range = SemanticVersionRange.LessThan(SemanticVersion.Parse("1.0.0"));
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("0.9.9", false)]
    [InlineData("1.0.1", false)]
    public void Satisfies_Exact(string versionStr, bool expected)
    {
        var range = SemanticVersionRange.Exact(SemanticVersion.Parse("1.0.0"));
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("0.9.0", false)]
    [InlineData("1.0.0", true)]
    [InlineData("1.5.0", true)]
    [InlineData("2.0.0", false)]
    [InlineData("2.0.1", false)]
    public void Satisfies_RangeInclusiveExclusive(string versionStr, bool expected)
    {
        var range = new SemanticVersionRange(
            SemanticVersion.Parse("1.0.0"),
            SemanticVersion.Parse("2.0.0"),
            isMinInclusive: true,
            isMaxInclusive: false);
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Fact]
    public void Satisfies_All_MatchesAnyVersion()
    {
        var range = SemanticVersionRange.All;
        Assert.True(range.Satisfies(SemanticVersion.Parse("0.0.1")));
        Assert.True(range.Satisfies(SemanticVersion.Parse("100.200.300")));
    }

    [Theory]
    [MemberData(nameof(ParseNuGet_ValidData))]
    public void ParseNuGet_ValidFormats(string input, SemanticVersionRange expected)
    {
        var result = SemanticVersionRange.ParseNuGet(input);
        Assert.Equal(expected, result);
    }

    public static TheoryData<string, SemanticVersionRange> ParseNuGet_ValidData()
    {
        return new TheoryData<string, SemanticVersionRange>
        {
            { "1.0.0", SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0")) },
            { "[1.0.0]", SemanticVersionRange.Exact(SemanticVersion.Parse("1.0.0")) },
            { "(1.0.0,)", SemanticVersionRange.GreaterThan(SemanticVersion.Parse("1.0.0")) },
            { "[1.0.0,)", SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0")) },
            { "(,1.0.0]", SemanticVersionRange.LessThanOrEqual(SemanticVersion.Parse("1.0.0")) },
            { "(,1.0.0)", SemanticVersionRange.LessThan(SemanticVersion.Parse("1.0.0")) },
            {
                "[1.0.0,2.0.0]",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: true)
            },
            {
                "[1.0.0,2.0.0)",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "(1.0.0,2.0.0)",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: false,
                    isMaxInclusive: false)
            },
        };
    }

    [Theory]
    [InlineData("")]
    [InlineData("[")]
    [InlineData("]")]
    [InlineData("[1.0.0")]
    [InlineData("1.0.0]")]
    [InlineData("[invalid]")]
    [InlineData("[1.0.0)")] // A single version needs two inclusive bounds
    [InlineData("(1.0.0]")]
    [InlineData("(1.0.0)")]
    [InlineData("[2.0.0,1.0.0]")] // Inverted bounds
    [InlineData("(2.0.0,1.0.0)")]
    [InlineData("[1.0.1,1.0.0]")]
    [InlineData("[1.0.0,1.0.0)")] // One inclusive and one exclusive bound on a single version
    [InlineData("(1.0.0,1.0.0]")]
    public void ParseNuGet_InvalidFormats_ThrowsFormatException(string input)
    {
        Assert.Throws<FormatException>(() => SemanticVersionRange.ParseNuGet(input));
    }

    // The strings below are fed to both this library and NuGet's own range parser. NuGet.Versioning
    // is the reference implementation of this syntax, so any disagreement is either a bug here or a
    // deliberate difference that belongs in ParseNuGet_KnownDivergencesFromNuGetVersioning.
    public static TheoryData<string> NuGetRangeSyntax()
    {
        return
        [
            // Valid forms
            "1.0.0",
            "[1.0.0]",
            "[1.0.0,)",
            "(1.0.0,)",
            "(,1.0.0]",
            "(,1.0.0)",
            "[1.0.0,2.0.0]",
            "[1.0.0,2.0.0)",
            "(1.0.0,2.0.0)",
            "(1.0.0,2.0.0]",
            "[1.0.0-alpha,2.0.0)",
            "[1.0.0+build]",
            "[1.0.0,1.0.0]",
            "(1.0.0,1.0.0)",
            // The missing numbers of a version are zeros
            "1",
            "1.0",
            "0",
            "0.0",
            "[1]",
            "[1.0]",
            "[1.0,)",
            "(1.0,)",
            "(,2]",
            "[1.0,2.0)",
            "[1,2)",
            "[1.0,1.0.0]",
            "[1.0, 1.5.0]",
            "1-beta",
            "1.0-beta.2",
            "1+build",
            "1.0-beta+build.1.2",
            "[1.0-beta,2.0-rc.1)",
            "2147483647",
            "[1.0)",
            "[1.0,1.0.0)",
            "[2.0,1]",
            // A single version cannot carry one inclusive and one exclusive bound
            "[1.0.0)",
            "(1.0.0]",
            "(1.0.0)",
            "[1.0.0,1.0.0)",
            "(1.0.0,1.0.0]",
            // Inverted bounds
            "[2.0.0,1.0.0]",
            "(2.0.0,1.0.0)",
            "[1.0.1,1.0.0]",
            // Malformed
            "",
            "[",
            "]",
            "[1.0.0",
            "1.0.0]",
            "[invalid]",
            "[1.0.0,2.0.0",
            "1.",
            "1.0.",
            ".1",
            "1..0",
            "1.0-",
            "1.0+",
            "-1",
            "+1",
            "1.-1",
            "2147483648",
            "1.2147483648",
            "1.x",
            "1\0",
            "1.0\0",
        ];
    }

    [Theory]
    [MemberData(nameof(NuGetRangeSyntax))]
    public void ParseNuGet_AcceptsTheSameStringsAsNuGetVersioning(string input)
    {
        var mine = SemanticVersionRange.TryParseNuGet(input, out _);
        var reference = NuGet.Versioning.VersionRange.TryParse(input, out _);

        Assert.Equal(reference, mine);
    }

    [Theory]
    [MemberData(nameof(NuGetRangeSyntax))]
    public void ParseNuGet_ProducesTheSameBoundsAsNuGetVersioning(string input)
    {
        if (!NuGet.Versioning.VersionRange.TryParse(input, out var reference))
        {
            return;
        }

        var range = SemanticVersionRange.ParseNuGet(input);

        Assert.Equal(reference.MinVersion?.ToFullString(), range.MinVersion?.ToString());
        Assert.Equal(reference.MaxVersion?.ToFullString(), range.MaxVersion?.ToString());
        Assert.Equal(reference.IsMinInclusive, range.IsMinInclusive);
        Assert.Equal(reference.IsMaxInclusive, range.IsMaxInclusive);
    }

    [Theory]
    [MemberData(nameof(NuGetRangeSyntax))]
    public void ParseNuGet_SatisfiesTheSameVersionsAsNuGetVersioning(string input)
    {
        if (!NuGet.Versioning.VersionRange.TryParse(input, out var reference))
        {
            return;
        }

        var range = SemanticVersionRange.ParseNuGet(input);
        string[] versions =
        [
            "0.9.0", "1.0.0", "1.0.0-alpha", "1.0.0-beta.2", "1.0.0+build",
            "1.0.1", "1.5.0", "1.9.9", "2.0.0-rc.1", "2.0.0", "2.0.1", "10.0.0",
        ];

        // Comparing the two sets of matched versions rather than asserting one version at a time
        // means a failure names every version the two parsers disagree about.
        var expected = versions.Where(version => reference.Satisfies(NuGet.Versioning.NuGetVersion.Parse(version))).ToArray();
        var actual = versions.Where(version => range.Satisfies(SemanticVersion.Parse(version))).ToArray();

        Assert.Equal(expected, actual);
    }

    [Theory]
    // NuGet accepts versions that a semantic version cannot represent, or that are not valid ones
    [InlineData("1.0.0.0")] // Four-part version
    [InlineData("1.0.0.5")]
    [InlineData("[1.0.0.0,)")]
    [InlineData("1.02")] // Leading zero
    [InlineData("1.02.0")]
    [InlineData("1.*")]
    // The "v" prefix is part of the versions this library reads, but NuGet rejects it
    [InlineData("v1.0")]
    [InlineData("v1.0.0")]
    // NuGet's parser wants whitespace around an omitted bound; this one does not care.
    [InlineData("(,)")]
    [InlineData("(,]")]
    public void ParseNuGet_KnownDivergencesFromNuGetVersioning(string input)
    {
        var mine = SemanticVersionRange.TryParseNuGet(input, out _);
        var reference = NuGet.Versioning.VersionRange.TryParse(input, out _);

        Assert.NotEqual(reference, mine);
    }

    [Theory]
    [InlineData("*")]
    [InlineData(" * ")]
    [InlineData("(,)")]
    [InlineData("1.0.0")]
    [InlineData("[1.0.0]")]
    [InlineData("(1.0.0,)")]
    [InlineData("(,1.0.0]")]
    [InlineData("[1.0.0-alpha,2.0.0+build)")]
    [InlineData("[1-alpha,2.0+build)")]
    public void ParseNuGet_ToString_RoundTrips(string input)
    {
        var range = SemanticVersionRange.ParseNuGet(input);

        Assert.Equal(range, SemanticVersionRange.ParseNuGet(range.ToString()));
        Assert.Equal(range, SemanticVersionRange.ParseNuGet(range.ToString().AsSpan()));
    }

    [Theory]
    [InlineData("x")]
    [InlineData("[*]")]
    [InlineData("[*,)")]
    [InlineData("**")]
    [InlineData("*-*")]
    public void TryParseNuGet_OtherWildcards_ReturnsFalse(string input)
    {
        Assert.False(SemanticVersionRange.TryParseNuGet(input, out _));
    }

    [Fact]
    public void TryParseNuGet_Null_ReturnsFalse()
    {
        Assert.False(SemanticVersionRange.TryParseNuGet((string?)null, out _));
    }

    [Theory]
    [MemberData(nameof(ParseNpm_ValidData))]
    public void ParseNpm_ValidFormats(string input, SemanticVersionRange expected)
    {
        var result = SemanticVersionRange.ParseNpm(input);
        Assert.Equal(expected, result);
    }

    public static TheoryData<string, SemanticVersionRange> ParseNpm_ValidData()
    {
        return new TheoryData<string, SemanticVersionRange>
        {
            { "1.0.0", SemanticVersionRange.Exact(SemanticVersion.Parse("1.0.0")) },
            { "=1.0.0", SemanticVersionRange.Exact(SemanticVersion.Parse("1.0.0")) },
            { ">1.0.0", SemanticVersionRange.GreaterThan(SemanticVersion.Parse("1.0.0")) },
            { ">=1.0.0", SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0")) },
            { "<1.0.0", SemanticVersionRange.LessThan(SemanticVersion.Parse("1.0.0")) },
            { "<=1.0.0", SemanticVersionRange.LessThanOrEqual(SemanticVersion.Parse("1.0.0")) },
            // Wildcards
            { "*", SemanticVersionRange.All },
            { "x", SemanticVersionRange.All },
            { "X", SemanticVersionRange.All },

            // Combined ranges
            {
                ">=1.0.0 <2.0.0",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },

            // Tilde ranges: ~1.2.3 := >=1.2.3 <1.3.0
            {
                "~1.2.3",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.2.3"),
                    SemanticVersion.Parse("1.3.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "~1.2",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.2.0"),
                    SemanticVersion.Parse("1.3.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "~1",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "~0.2.3",
                new SemanticVersionRange(
                    SemanticVersion.Parse("0.2.3"),
                    SemanticVersion.Parse("0.3.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },

            // Caret ranges: ^1.2.3 := >=1.2.3 <2.0.0
            {
                "^1.2.3",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.2.3"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "^0.2.3",
                new SemanticVersionRange(
                    SemanticVersion.Parse("0.2.3"),
                    SemanticVersion.Parse("0.3.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "^0.0.3",
                new SemanticVersionRange(
                    SemanticVersion.Parse("0.0.3"),
                    SemanticVersion.Parse("0.0.4"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "^1.2",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.2.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "^0.0",
                new SemanticVersionRange(
                    SemanticVersion.Parse("0.0.0"),
                    SemanticVersion.Parse("0.1.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "^1",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "^0",
                new SemanticVersionRange(
                    SemanticVersion.Parse("0.0.0"),
                    SemanticVersion.Parse("1.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },

            // Hyphen ranges: 1.0.0 - 2.0.0 := >=1.0.0 <=2.0.0
            {
                "1.0.0 - 2.0.0",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: true)
            },
            {
                "1.0.0 - 2.0",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.1.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "1.0.0 - 2",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("3.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },

            // X-ranges: 1.x := >=1.0.0 <2.0.0
            {
                "1.x",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "1.2.x",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.2.0"),
                    SemanticVersion.Parse("1.3.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "1.X",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "1.*",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.0.0"),
                    SemanticVersion.Parse("2.0.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
            {
                "1.2.*",
                new SemanticVersionRange(
                    SemanticVersion.Parse("1.2.0"),
                    SemanticVersion.Parse("1.3.0"),
                    isMinInclusive: true,
                    isMaxInclusive: false)
            },
        };
    }

    [Theory]
    // A prerelease or metadata label may contain 'x', 'X' or '*' without being a wildcard
    [InlineData(">=1.0.0-exp", "[1.0.0-exp, )")]
    [InlineData(">=1.0.0-max", "[1.0.0-max, )")]
    [InlineData(">=1.0.0-rc.x", "[1.0.0-rc.x, )")]
    [InlineData("<2.0.0-beta.x", "(, 2.0.0-beta.x)")]
    [InlineData(">=1.0.0-alpha+x", "[1.0.0-alpha+x, )")]
    [InlineData(">=1.0.0-x.7.z.92", "[1.0.0-x.7.z.92, )")]
    // Tilde, caret and hyphen ranges keep the prerelease on their lower bound
    [InlineData("^1.2.3-beta", "[1.2.3-beta, 2.0.0)")]
    [InlineData("~1.2.3-beta", "[1.2.3-beta, 1.3.0)")]
    [InlineData("^1.2.3+meta", "[1.2.3+meta, 2.0.0)")]
    [InlineData("1.0.0-alpha - 2.0.0", "[1.0.0-alpha, 2.0.0]")]
    [InlineData("1.0.0 - 2.0.0-rc.1", "[1.0.0, 2.0.0-rc.1]")]
    // "~>" is a synonym of "~"
    [InlineData("~>1.2.3", "[1.2.3, 1.3.0)")]
    [InlineData("~>1.2.3-beta", "[1.2.3-beta, 1.3.0)")]
    [InlineData("~> 1.2", "[1.2.0, 1.3.0)")]
    [InlineData("~>1", "[1.0.0, 2.0.0)")]
    [InlineData("~>\t1.x", "[1.0.0, 2.0.0)")]
    [InlineData("~>v0.2.3", "[0.2.3, 0.3.0)")]
    [InlineData("~>1.2.3 <1.2.9", "[1.2.3, 1.2.9)")]
    // A literal zero major is not a wildcard major
    [InlineData("0.x", "[0.0.0, 1.0.0)")]
    [InlineData("0.*", "[0.0.0, 1.0.0)")]
    [InlineData("0.X", "[0.0.0, 1.0.0)")]
    [InlineData("0.0.x", "[0.0.0, 0.1.0)")]
    [InlineData("^0.x", "[0.0.0, 1.0.0)")]
    // Components after a wildcard are wildcards too: npm reads "1.x.2" as "1.x"
    [InlineData("1.x.2", "[1.0.0, 2.0.0)")]
    // A partial version denotes all the versions that start with it
    [InlineData("1", "[1.0.0, 2.0.0)")]
    [InlineData("1.2", "[1.2.0, 1.3.0)")]
    [InlineData("=1.2", "[1.2.0, 1.3.0)")]
    [InlineData("v1.2", "[1.2.0, 1.3.0)")]
    [InlineData("0", "[0.0.0, 1.0.0)")]
    [InlineData(">1", "[2.0.0, )")]
    [InlineData(">1.x", "[2.0.0, )")]
    [InlineData(">1.2", "[1.3.0, )")]
    [InlineData(">1.2.*", "[1.3.0, )")]
    [InlineData(">=1", "[1.0.0, )")]
    [InlineData(">=1.x", "[1.0.0, )")]
    [InlineData(">=1.2.X", "[1.2.0, )")]
    [InlineData("<2", "(, 2.0.0)")]
    [InlineData("<1.2", "(, 1.2.0)")]
    [InlineData("<1.2.x", "(, 1.2.0)")]
    [InlineData("<=1", "(, 2.0.0)")]
    [InlineData("<=1.2", "(, 1.3.0)")]
    [InlineData("<=1.2.x", "(, 1.3.0)")]
    [InlineData(">=1.2 <3", "[1.2.0, 3.0.0)")]
    // A wildcard endpoint of a hyphen range is not a bound
    [InlineData("* - 2.0.0", "(, 2.0.0]")]
    [InlineData("x.x - 2", "(, 3.0.0)")]
    [InlineData("1.0.0 - *", "[1.0.0, )")]
    [InlineData("1.0.0-alpha - x", "[1.0.0-alpha, )")]
    [InlineData("1.x - 2.x", "[1.0.0, 3.0.0)")]
    [InlineData("* - *", "*")]
    // No version is greater than or less than every version
    [InlineData(">*", "(, 0.0.0-0)")]
    [InlineData("<*", "(, 0.0.0-0)")]
    [InlineData("<x.1", "(, 0.0.0-0)")]
    // Whitespace around the comparators
    [InlineData(">= 1.0.0", "[1.0.0, )")]
    [InlineData(">\t1.0.0", "(1.0.0, )")]
    [InlineData("=  1.0.0", "[1.0.0]")]
    [InlineData("<= 1.0.0", "(, 1.0.0]")]
    [InlineData("~ 1.2.3", "[1.2.3, 1.3.0)")]
    [InlineData("^\n1.2.3", "[1.2.3, 2.0.0)")]
    [InlineData(">=1.0.0\t<2.0.0", "[1.0.0, 2.0.0)")]
    [InlineData(">= 1.0.0 \r\n < 2.0.0", "[1.0.0, 2.0.0)")]
    [InlineData(">=1.0.0\uFEFF<2.0.0", "[1.0.0, 2.0.0)")]
    [InlineData("\t>=1.0.0\u00A0", "[1.0.0, )")]
    [InlineData("1.0.0\t-\n2.0.0", "[1.0.0, 2.0.0]")]
    [InlineData("1.0.0  -  2.0.0", "[1.0.0, 2.0.0]")]
    // int.MaxValue is valid in a component that is not incremented
    [InlineData("~1.2.2147483647", "[1.2.2147483647, 1.3.0)")]
    [InlineData("~2147483647.0.0", "[2147483647.0.0, 2147483647.1.0)")]
    [InlineData("~2147483647.1.2", "[2147483647.1.2, 2147483647.2.0)")]
    [InlineData("^1.2147483647.3", "[1.2147483647.3, 2.0.0)")]
    [InlineData("^1.2.2147483647", "[1.2.2147483647, 2.0.0)")]
    [InlineData("^0.1.2147483647", "[0.1.2147483647, 0.2.0)")]
    [InlineData("^0.0.2147483646", "[0.0.2147483646, 0.0.2147483647)")]
    [InlineData("2147483647.1.x", "[2147483647.1.0, 2147483647.2.0)")]
    [InlineData("2147483647.2147483647.2147483647", "[2147483647.2147483647.2147483647]")]
    [InlineData(">=2147483647.x", "[2147483647.0.0, )")]
    [InlineData("<2147483647", "(, 2147483647.0.0)")]
    [InlineData("1.0.0 - 2147483647.1", "[1.0.0, 2147483647.2.0)")]
    public void ParseNpm_ProducesRange(string input, string expected)
    {
        Assert.Equal(expected, SemanticVersionRange.ParseNpm(input).ToString());
    }

    [Theory]
    // Space-separated constraints are ANDed, so the order they are written in cannot matter
    [InlineData(">=1.0.0 >=1.5.0", ">=1.5.0 >=1.0.0")]
    [InlineData("<1.5.0 <2.0.0", "<2.0.0 <1.5.0")]
    [InlineData(">1.0.0 >=1.0.0", ">=1.0.0 >1.0.0")]
    [InlineData("<2.0.0 <=2.0.0", "<=2.0.0 <2.0.0")]
    [InlineData(">=1.5.0 ^1.0.0", "^1.0.0 >=1.5.0")]
    [InlineData(">=1.2.0 1.x", "1.x >=1.2.0")]
    [InlineData(">=2.0.0 x.x", "x.x >=2.0.0")]
    [InlineData("<* >=1.0.0", ">=1.0.0 <*")]
    public void ParseNpm_ConstraintOrder_DoesNotChangeTheRange(string one, string other)
    {
        Assert.Equal(SemanticVersionRange.ParseNpm(one), SemanticVersionRange.ParseNpm(other));
    }

    [Theory]
    [InlineData(">=1.5.0 >=1.0.0", "[1.5.0, )")] // The tighter lower bound wins
    [InlineData("<1.5.0 <2.0.0", "(, 1.5.0)")] // The tighter upper bound wins
    [InlineData(">1.0.0 >=1.0.0", "(1.0.0, )")] // Equal bounds keep the exclusive one
    [InlineData("<2.0.0 <=2.0.0", "(, 2.0.0)")]
    [InlineData(">=2.0.0 x.x", "[2.0.0, )")] // A match-everything constraint narrows nothing
    [InlineData(">=1.0.0 <2.0.0", "[1.0.0, 2.0.0)")]
    public void ParseNpm_MultipleConstraints_AreIntersected(string input, string expected)
    {
        Assert.Equal(expected, SemanticVersionRange.ParseNpm(input).ToString());
    }

    [Fact]
    public void ParseNpm_LooserConstraintLast_DoesNotWidenTheRange()
    {
        var range = SemanticVersionRange.ParseNpm(">=1.5.0 >=1.0.0");

        Assert.False(range.Satisfies(SemanticVersion.Parse("1.2.0")));
        Assert.True(range.Satisfies(SemanticVersion.Parse("1.5.0")));
    }

    [Fact]
    public void ParseNpm_Union_ReportsThatUnionsAreUnsupported()
    {
        var exception = Assert.Throws<FormatException>(() => SemanticVersionRange.ParseNpm("^1.0.0 || ^2.0.0"));

        Assert.Contains("||", exception.Message);
    }

    [Theory]
    [InlineData("x.x")]
    [InlineData("*.*")]
    [InlineData("x")]
    [InlineData("*")]
    [InlineData("")]
    [InlineData(" \t")]
    [InlineData("~*")]
    [InlineData("^*")]
    [InlineData("~ x")]
    [InlineData("~>*")]
    [InlineData("^x.1")]
    [InlineData("=*")]
    [InlineData(">=*")]
    [InlineData("<=*")]
    [InlineData("* x")]
    public void ParseNpm_WildcardMajor_MatchesEveryVersion(string input)
    {
        Assert.Equal(SemanticVersionRange.All, SemanticVersionRange.ParseNpm(input));
    }

    [Fact]
    public void ParseNpm_CaretWithPrerelease_IncludesThatPrerelease()
    {
        var range = SemanticVersionRange.ParseNpm("^1.2.3-beta");

        Assert.True(range.Satisfies(SemanticVersion.Parse("1.2.3-beta")));
        Assert.True(range.Satisfies(SemanticVersion.Parse("1.2.3")));
        Assert.False(range.Satisfies(SemanticVersion.Parse("1.2.3-alpha")));
    }

    [Fact]
    public void ParseNpm_ZeroMajorXRange_DoesNotMatchEveryVersion()
    {
        var range = SemanticVersionRange.ParseNpm("0.x");

        Assert.True(range.Satisfies(SemanticVersion.Parse("0.9.9")));
        Assert.False(range.Satisfies(SemanticVersion.Parse("5.0.0")));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData(">")]
    [InlineData(">=")]
    [InlineData("~1.2.3.4")] // A version has at most three components
    [InlineData("~1.2.3.junk")]
    [InlineData("^1.2.3.4")]
    [InlineData("1.2.3.4")]
    [InlineData("~1.2.")] // Every component must be present
    [InlineData("~1..2")]
    [InlineData("1.2-beta")] // A label needs a complete major.minor.patch
    [InlineData("^1.x-beta")]
    [InlineData("1.x-beta")]
    [InlineData(">=1.2-beta")]
    [InlineData("~")] // An operator needs a version
    [InlineData("^ ")]
    [InlineData("~>")]
    [InlineData("~>>1.2.3")]
    [InlineData("^>1.2.3")]
    [InlineData("1.0.0 - ~>2.0.0")]
    [InlineData(">=1.0.0 <")]
    [InlineData("> >=1.0.0")]
    [InlineData("- 1.0.0")]
    [InlineData("1.0.0 -")]
    [InlineData("1.0.0 - 2.0.0 - 3.0.0")]
    [InlineData("1.0.0 - 2.0.0 <3.0.0")]
    [InlineData("1.0.0 - ")]
    [InlineData(">=1.0.0\u0085<2.0.0")] // Not a whitespace character in JavaScript
    [InlineData("~01.2.3")] // A component cannot have a leading zero
    [InlineData("^1.02")]
    [InlineData("1.02.x")]
    [InlineData("1.x.02")]
    [InlineData("01")]
    [InlineData("00")]
    [InlineData(">=1.00")]
    [InlineData("1.0.0 - 01.2.3")]
    [InlineData("01.0.0 - 1.2.3")]
    // An upper bound of "component + 1" would overflow into a negative version
    [InlineData("^2147483647.0.0")]
    [InlineData("~2147483647")]
    [InlineData("~>2147483647")]
    [InlineData("2147483647.x")]
    [InlineData("^0.0.2147483647")]
    [InlineData("^0.2147483647.0")]
    [InlineData("~1.2147483647.0")]
    [InlineData("1.2147483647")]
    [InlineData(">2147483647")]
    [InlineData("<=2147483647.x")]
    [InlineData("<=1.2147483647")]
    [InlineData("1.0.0 - 2147483647")]
    [InlineData("1\0")]
    [InlineData("1\0.*")]
    [InlineData("1.2\0")]
    [InlineData(">=1.2\0.x")]
    [InlineData("1.0.0 - 2\0")]
    public void ParseNpm_InvalidFormats_ThrowsFormatException(string input)
    {
        Assert.Throws<FormatException>(() => SemanticVersionRange.ParseNpm(input));
    }

    [Fact]
    public void TryParseNpm_Null_ReturnsFalse()
    {
        Assert.False(SemanticVersionRange.TryParseNpm((string?)null, out _));
    }

    [Fact]
    public void ToString_All_ReturnsWildcard()
    {
        Assert.Equal("*", SemanticVersionRange.All.ToString());
    }

    [Fact]
    public void ToString_Exact_ReturnsBracketed()
    {
        var range = SemanticVersionRange.Exact(SemanticVersion.Parse("1.0.0"));
        Assert.Equal("[1.0.0]", range.ToString());
    }

    [Fact]
    public void ToString_Range_ReturnsIntervalNotation()
    {
        var range = new SemanticVersionRange(
            SemanticVersion.Parse("1.0.0"),
            SemanticVersion.Parse("2.0.0"),
            isMinInclusive: true,
            isMaxInclusive: false);
        Assert.Equal("[1.0.0, 2.0.0)", range.ToString());
    }

    [Fact]
    public void Equality_SameRange_AreEqual()
    {
        var range1 = SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0"));
        var range2 = SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0"));
        Assert.Equal(range1, range2);
        Assert.True(range1 == range2);
        Assert.False(range1 != range2);
        Assert.Equal(range1.GetHashCode(), range2.GetHashCode());
    }

    [Theory]
    [InlineData("(,)")]
    [InlineData("[,]")]
    [InlineData("[,)")]
    [InlineData("(,]")]
    public void UnboundedRanges_AreEqualToAll(string input)
    {
        var range = SemanticVersionRange.ParseNuGet(input);

        Assert.Equal(SemanticVersionRange.All, range);
        Assert.Equal(SemanticVersionRange.All.GetHashCode(), range.GetHashCode());
        Assert.False(range.IsMinInclusive);
        Assert.False(range.IsMaxInclusive);
    }

    [Fact]
    public void MissingUpperBound_IsNotInclusive()
    {
        var range = SemanticVersionRange.ParseNuGet("[1.0.0,]");

        Assert.Equal(SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0")), range);
        Assert.True(range.IsMinInclusive);
        Assert.False(range.IsMaxInclusive);
    }

    [Fact]
    public void Equality_DifferentRange_AreNotEqual()
    {
        var range1 = SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0"));
        var range2 = SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("2.0.0"));
        Assert.NotEqual(range1, range2);
        Assert.False(range1 == range2);
        Assert.True(range1 != range2);
    }

    [Fact]
    public void Satisfies_ThrowsOnNullVersion()
    {
        var range = SemanticVersionRange.All;
        Assert.Throws<ArgumentNullException>(() => range.Satisfies(null!));
    }

    [Theory]
    [InlineData("~1.2.3", "1.2.3", true)]
    [InlineData("~1.2.3", "1.2.4", true)]
    [InlineData("~1.2.3", "1.2.99", true)]
    [InlineData("~1.2.3", "1.3.0", false)]
    [InlineData("~1.2.3", "1.2.2", false)]
    [InlineData("~1.2.3", "2.0.0", false)]
    public void ParseNpm_TildeRange_Satisfies(string rangeStr, string versionStr, bool expected)
    {
        var range = SemanticVersionRange.ParseNpm(rangeStr);
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("^1.2.3", "1.2.3", true)]
    [InlineData("^1.2.3", "1.9.9", true)]
    [InlineData("^1.2.3", "1.99.99", true)]
    [InlineData("^1.2.3", "2.0.0", false)]
    [InlineData("^1.2.3", "1.2.2", false)]
    [InlineData("^0.2.3", "0.2.3", true)]
    [InlineData("^0.2.3", "0.2.9", true)]
    [InlineData("^0.2.3", "0.3.0", false)]
    [InlineData("^0.0.3", "0.0.3", true)]
    [InlineData("^0.0.3", "0.0.4", false)]
    [InlineData("^0.0.3", "0.0.2", false)]
    public void ParseNpm_CaretRange_Satisfies(string rangeStr, string versionStr, bool expected)
    {
        var range = SemanticVersionRange.ParseNpm(rangeStr);
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("1.0.0 - 2.0.0", "1.0.0", true)]
    [InlineData("1.0.0 - 2.0.0", "1.5.0", true)]
    [InlineData("1.0.0 - 2.0.0", "2.0.0", true)]
    [InlineData("1.0.0 - 2.0.0", "0.9.9", false)]
    [InlineData("1.0.0 - 2.0.0", "2.0.1", false)]
    public void ParseNpm_HyphenRange_Satisfies(string rangeStr, string versionStr, bool expected)
    {
        var range = SemanticVersionRange.ParseNpm(rangeStr);
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }

    [Theory]
    [InlineData("1.x", "1.0.0", true)]
    [InlineData("1.x", "1.9.9", true)]
    [InlineData("1.x", "2.0.0", false)]
    [InlineData("1.x", "0.9.9", false)]
    [InlineData("1.2.x", "1.2.0", true)]
    [InlineData("1.2.x", "1.2.9", true)]
    [InlineData("1.2.x", "1.3.0", false)]
    [InlineData("1.2.x", "1.1.9", false)]
    public void ParseNpm_XRange_Satisfies(string rangeStr, string versionStr, bool expected)
    {
        var range = SemanticVersionRange.ParseNpm(rangeStr);
        var version = SemanticVersion.Parse(versionStr);
        Assert.Equal(expected, range.Satisfies(version));
    }
}
