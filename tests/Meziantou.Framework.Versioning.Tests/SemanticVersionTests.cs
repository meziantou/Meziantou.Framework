namespace Meziantou.Framework.Versioning.Tests;

public class SemanticVersionTests
{
    [Fact]
    public void Documentation_ParseAndFormat()
    {
        #region SemanticVersion_ParseAndFormat
        // A leading "v" is accepted, and not written back
        var version = SemanticVersion.Parse("v2.1.0-rc.1+build.42");
        Assert.Equal("2.1.0-rc.1+build.42", version.ToString());

        // Versions that do not follow Semantic Versioning 2.0.0 are rejected
        Assert.False(SemanticVersion.TryParse("1.0", out _));       // Three numbers are required
        Assert.False(SemanticVersion.TryParse("1.02.0", out _));    // No leading zero
        Assert.False(SemanticVersion.TryParse("1.0.0-beta.01", out _));
        Assert.Throws<ArgumentException>(() => SemanticVersion.Parse("1.0.0.0"));

        // Create a version from its parts
        var prerelease = new SemanticVersion(1, 4, 0, prereleaseLabel: "beta.2", metadata: "sha.5114f85");
        Assert.Equal("1.4.0-beta.2+sha.5114f85", prerelease.ToString());
        Assert.Equal(["beta", "2"], prerelease.PrereleaseLabels);
        Assert.Equal(["sha", "5114f85"], prerelease.Metadata);
        #endregion
    }

    [Fact]
    public void Documentation_Compare()
    {
        #region SemanticVersion_Compare
        var versions = new[] { "1.0.0", "1.0.0-rc.1", "1.0.0-beta.11", "1.0.0-beta.2", "1.0.0-alpha", "0.9.0" }
            .Select(SemanticVersion.Parse)
            .Order()
            .Select(version => version.ToString());

        Assert.Equal(["0.9.0", "1.0.0-alpha", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0"], versions);

        // Build metadata does not take part in comparisons and equality
        Assert.True(SemanticVersion.Parse("1.0.0+linux") == SemanticVersion.Parse("1.0.0+windows"));
        #endregion
    }

    [Fact]
    public void Documentation_NextVersions()
    {
        #region SemanticVersion_NextVersions
        var stable = SemanticVersion.Parse("1.2.3");
        Assert.Equal("1.2.4", stable.NextPatchVersion().ToString());
        Assert.Equal("1.3.0", stable.NextMinorVersion().ToString());
        Assert.Equal("2.0.0", stable.NextMajorVersion().ToString());

        // A prerelease is followed by the smallest stable version that is greater
        var beta = SemanticVersion.Parse("1.2.3-beta");
        Assert.Equal("1.2.3", beta.NextPatchVersion().ToString());
        Assert.Equal("1.3.0", beta.NextMinorVersion().ToString());
        Assert.Equal("2.0.0", beta.NextMajorVersion().ToString());

        var rc = SemanticVersion.Parse("2.0.0-rc.1");
        Assert.Equal("2.0.0", rc.NextPatchVersion().ToString());
        Assert.Equal("2.0.0", rc.NextMinorVersion().ToString());
        Assert.Equal("2.0.0", rc.NextMajorVersion().ToString());
        #endregion
    }

    [Fact]
    public void DocumentationExample()
    {
        #region SemanticVersion_Example
        // Parse a semantic version string
        var version = SemanticVersion.Parse("1.2.3-alpha.1+build");
        Assert.Equal(1, version.Major);
        Assert.Equal(2, version.Minor);
        Assert.Equal(3, version.Patch);
        Assert.True(version.IsPrerelease);
        Assert.Equal(["alpha", "1"], version.PrereleaseLabels);
        Assert.True(version.HasMetadata);
        Assert.Equal(["build"], version.Metadata);

        // Create and compare versions (prerelease versions have lower precedence)
        var v1 = new SemanticVersion(1, 0, 0, "alpha");
        var v2 = new SemanticVersion(1, 0, 0);
        Assert.True(v1 < v2);

        // Get the next version
        Assert.Equal("1.0.1", v2.NextPatchVersion().ToString());
        Assert.Equal("1.1.0", v2.NextMinorVersion().ToString());
        Assert.Equal("2.0.0", v2.NextMajorVersion().ToString());
        #endregion
    }

    [Theory]
    [MemberData(nameof(TryParse_ShouldParseVersion_Data))]
    public void TryParse_ShouldParseVersion(string version, SemanticVersion expected)
    {
        Assert.True(SemanticVersion.TryParse(version, out var actual));
        Assert.Equal(expected, actual);
    }

    public static TheoryData<string, SemanticVersion> TryParse_ShouldParseVersion_Data()
    {
        return new()
        {
            { "1.0.0", new SemanticVersion(1, 0, 0) },
            { "v1.2.3", new SemanticVersion(1, 2, 3) },
            { "1.0.0-alpha", new SemanticVersion(1, 0, 0, "alpha") },
            { "1.0.0-alpha.1", new SemanticVersion(1, 0, 0, ["alpha", "1"], []) },
            { "1.0.0-0123alpha", new SemanticVersion(1, 0, 0, "0123alpha") },
            { "1.0.0-0", new SemanticVersion(1, 0, 0, "0") }, // A zero numeric identifier has no leading zero
            { "1.0.0-0.3.7", new SemanticVersion(1, 0, 0, ["0", "3", "7"], []) },
            { "1.0.0-alpha.0", new SemanticVersion(1, 0, 0, ["alpha", "0"], []) },
            { "1.1.2-alpha.1+label", new SemanticVersion(1, 1, 2, ["alpha", "1"], ["label"]) },
        };
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")] // Must contain 3 parameters
    [InlineData("1.2")] // Must contain 3 parameters
    [InlineData("1.2.3.4")] // Must contain 3 parameters
    [InlineData("01.2.3")] // No leading 0
    [InlineData("1.02.3")] // No leading 0
    [InlineData("1.2.03")] // No leading 0
    [InlineData("1.0.0-01")] // No leading 0
    [InlineData("1.0.0-beta.01")] // No leading 0
    [InlineData("1.0.0+é")] // Invalid character
    [InlineData("1.2.3-")] // Prerelease section must contain at least one identifier
    [InlineData("1.2.3-.")] // Prerelease identifiers must not be empty
    [InlineData("1.2.3-alpha.")] // Trailing dot leaves an empty identifier
    [InlineData("1.2.3-alpha..beta")] // Empty identifier between two dots
    [InlineData("1.2.3+")] // Metadata section must contain at least one identifier
    [InlineData("1.2.3+build.")] // Trailing dot leaves an empty identifier
    [InlineData("1.2.3+a..b")] // Empty identifier between two dots
    [InlineData("1.2.3+.-")] // Metadata identifiers must not be empty
    [InlineData("1.2.3-alpha.+build")] // Empty prerelease identifier before the metadata section
    public void TryParse_ShouldNotParseVersion(string version)
    {
        Assert.False(SemanticVersion.TryParse(version, out _));
        Assert.Throws<ArgumentException>(() => SemanticVersion.Parse(version));
        Assert.False(SemanticVersion.TryParse(version.AsSpan(), out _));
        Assert.Throws<ArgumentException>(() => SemanticVersion.Parse(version.AsSpan()));
    }

    [Fact]
    public void TryParse_ShouldNotParseNullVersion()
    {
        Assert.False(SemanticVersion.TryParse((string?)null, out _));
    }

    [Fact]
    public void Parse_ShouldNotParseNullVersion()
    {
        Assert.Throws<ArgumentNullException>(() => SemanticVersion.Parse((string)null!));
    }

    [Fact]
    public void CompareTo_Object_Null_ReturnsPositive()
    {
        var version = SemanticVersion.Parse("1.0.0");

        Assert.True(version.CompareTo(obj: null) > 0);
    }

    [Fact]
    public void CompareTo_Object_UnrelatedType_ShouldThrowException()
    {
        var version = SemanticVersion.Parse("1.0.0");

        Assert.Throws<ArgumentException>(() => version.CompareTo(obj: "1.0.0"));
    }

    [Fact]
    public void PropertiesAreSet()
    {
        var version = SemanticVersion.Parse("1.2.3-beta.1+label");
        Assert.Equal(1, version.Major);
        Assert.Equal(2, version.Minor);
        Assert.Equal(3, version.Patch);
        Assert.True(version.IsPrerelease);
        Assert.Equal(["beta", "1"], version.PrereleaseLabels);
        Assert.True(version.HasMetadata);
        Assert.Equal(["label"], version.Metadata);
    }

    [Theory]
    [MemberData(nameof(Operator_Data))]
    public void Operator_DifferentValues(SemanticVersion left, SemanticVersion right)
    {
        Assert.Equal(left.GetHashCode(), left.GetHashCode());
        Assert.Equal(right.GetHashCode(), right.GetHashCode());
        Assert.Equal(left, left);
        Assert.Equal(right, right);

        Assert.NotEqual(left, right);
        Assert.False(left == right);
        Assert.True(left != right);
        Assert.True(left < right);
        Assert.True(left <= right);
        Assert.False(left > right);
        Assert.False(left >= right);
    }

    public static TheoryData<SemanticVersion, SemanticVersion> Operator_Data()
    {
        var orderedVersions = new[]
        {
            new SemanticVersion(1, 0, 0, "alpha"),
            new SemanticVersion(1, 0, 0, "alpha.1"),
            new SemanticVersion(1, 0, 0, "alpha.beta"),
            new SemanticVersion(1, 0, 0, "beta"),
            new SemanticVersion(1, 0, 0, "beta.2"),
            new SemanticVersion(1, 0, 0, "beta.11"),
            new SemanticVersion(1, 0, 0, "beta.rc.1"),
            new SemanticVersion(1, 0, 0),
        };

        var data = new TheoryData<SemanticVersion, SemanticVersion>();
        for (var i = 0; i < orderedVersions.Length - 1; i++)
        {
            data.Add(orderedVersions[i], orderedVersions[i + 1]);
        }

        return data;
    }

    [Theory]
    // Numeric identifiers compare numerically, whatever their magnitude
    [InlineData("1.0.0-0", "1.0.0-1")]
    [InlineData("1.0.0-2", "1.0.0-10")]
    [InlineData("1.0.0-99999999999", "1.0.0-100000000000")]
    [InlineData("1.0.0-2147483647", "1.0.0-2147483648")] // Straddles int.MaxValue
    [InlineData("1.0.0-9999999999999999999999", "1.0.0-10000000000000000000000")]
    [InlineData("1.0.0-alpha.9", "1.0.0-alpha.100000000000")]
    // A numeric identifier always has lower precedence than an alphanumeric one
    [InlineData("1.0.0-100000000000", "1.0.0-alpha")]
    [InlineData("1.0.0-100000000000", "1.0.0-Alpha")]
    public void Operator_NumericPrereleaseIdentifiers_CompareByValue(string lowerString, string greaterString)
    {
        var lower = SemanticVersion.Parse(lowerString);
        var greater = SemanticVersion.Parse(greaterString);

        Assert.True(lower < greater);
        Assert.True(greater > lower);
        Assert.NotEqual(lower, greater);
    }

    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.0.0+left", "1.0.0+right")]
    [InlineData("1.0.0-alpha+left", "1.0.0-alpha+right")]
    [InlineData("1.0.0-alpha.1+left", "1.0.0-alpha.1+right")]
    public void Operator_SameValues(string leftString, string rightString)
    {
        var left = SemanticVersion.Parse(leftString);
        var right = SemanticVersion.Parse(rightString);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.Equal(left, right);
        Assert.True(left == right);
        Assert.False(left != right);
        Assert.False(left < right);
        Assert.True(left <= right);
        Assert.False(left > right);
        Assert.True(left >= right);
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("1.0.0+ci1")]
    [InlineData("1.0.0-alpha+label1.2")]
    [InlineData("1.0.0-alpha.1+label1")]
    [InlineData("1.0.0-alpha.1")]
    public void Test_ToString(string version)
    {
        var semanticVersion = SemanticVersion.Parse(version);
        Assert.Equal(version, semanticVersion.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("G")]
    [InlineData("g")]
    public void ToString_SupportedFormats_ReturnTheGeneralFormat(string? format)
    {
        var version = SemanticVersion.Parse("1.0.0-alpha.1+build");

        Assert.Equal("1.0.0-alpha.1+build", version.ToString(format, formatProvider: null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("G")]
    public void ToString_Formats_AllVersionShapes(string? format)
    {
        Assert.Equal("1.2.3", new SemanticVersion(1, 2, 3).ToString(format, formatProvider: null));
        Assert.Equal("1.2.3-alpha.1", new SemanticVersion(1, 2, 3, ["alpha", "1"], metadata: null).ToString(format, formatProvider: null));
        Assert.Equal("1.2.3+build.5", new SemanticVersion(1, 2, 3, prereleaseLabel: null, ["build", "5"]).ToString(format, formatProvider: null));
        Assert.Equal("1.2.3-beta.2+build.5", new SemanticVersion(1, 2, 3, ["beta", "2"], ["build", "5"]).ToString(format, formatProvider: null));
        Assert.Equal("0.0.0", new SemanticVersion(0, 0, 0).ToString(format, formatProvider: null));
        Assert.Equal("2147483647.2147483647.2147483647-rc+meta", new SemanticVersion(int.MaxValue, int.MaxValue, int.MaxValue, "rc", "meta").ToString(format, formatProvider: null));
    }

    [Fact]
    public void ToString_LabelsLongerThanStackBuffer()
    {
        var prerelease = Enumerable.Range(0, 40).Select(i => "alpha" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var metadata = Enumerable.Range(0, 40).Select(i => "build-" + new string('x', i)).ToArray();
        var version = new SemanticVersion(int.MaxValue, 0, 12, prerelease, metadata);

        var expected = "2147483647.0.12-" + string.Join('.', prerelease) + "+" + string.Join('.', metadata);
        Assert.Equal(expected, version.ToString());
        Assert.Equal(expected, version.ToString("G", CultureInfo.InvariantCulture));
        Assert.Equal(version, SemanticVersion.Parse(expected));

        var longLabel = new string('a', 200);
        Assert.Equal("1.0.0-" + longLabel, new SemanticVersion(1, 0, 0, longLabel).ToString());
        Assert.Equal("1.0.0+" + longLabel, new SemanticVersion(1, 0, 0, prereleaseLabel: null, longLabel).ToString());
    }

    [Theory]
    [InlineData("X")]
    [InlineData("zzz")]
    [InlineData(" ")]
    public void ToString_UnsupportedFormat_ShouldThrowFormatException(string format)
    {
        var version = SemanticVersion.Parse("1.0.0");

        Assert.Throws<FormatException>(() => version.ToString(format, formatProvider: null));
    }

    [Fact]
    public void Constructor_WithInvalidPrerelease_ShouldThrowException()
    {
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 2, 3, prereleaseLabel: ["01"], metadata: null));
    }

    [Fact]
    public void Constructor_WithEmptyPrerelease_ShouldThrowException()
    {
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 2, 3, prereleaseLabel: [""], metadata: null));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("alpha.")]
    [InlineData("alpha..beta")]
    public void Constructor_WithInvalidPrereleaseString_ShouldThrowException(string prereleaseLabel)
    {
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 2, 3, prereleaseLabel));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("build.")]
    [InlineData("a..b")]
    [InlineData("label./")]
    public void Constructor_WithInvalidMetadataString_ShouldThrowException(string metadata)
    {
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 2, 3, prereleaseLabel: null, metadata));
    }

    [Fact]
    public void Constructor_WithEmptyMetadata_ShouldThrowException()
    {
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 2, 3, prereleaseLabel: null, metadata: [""]));
    }

    [Fact]
    public void Constructor_WithInvalidMetadata_ShouldThrowException()
    {
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 2, 3, prereleaseLabel: null, metadata: ["/"]));
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(int.MinValue, int.MinValue, int.MinValue)]
    public void Constructor_WithNegativeComponent_ShouldThrowException(int major, int minor, int patch)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticVersion(major, minor, patch));
    }

    [Fact]
    public void NextVersion_AtMaxValue_ShouldThrowOverflowException()
    {
        var version = new SemanticVersion(int.MaxValue, int.MaxValue, int.MaxValue);

        Assert.Throws<OverflowException>(() => version.NextMajorVersion());
        Assert.Throws<OverflowException>(() => version.NextMinorVersion());
        Assert.Throws<OverflowException>(() => version.NextPatchVersion());
    }

    [Fact]
    public void NextPatchVersion_ShouldRemovePrereleaseTag()
    {
        var version = new SemanticVersion(1, 0, 0, "test");
        Assert.Equal(new SemanticVersion(1, 0, 0), version.NextPatchVersion());
    }

    [Fact]
    public void NextPatchVersion_ShouldIncreasePatch()
    {
        var version = new SemanticVersion(1, 0, 1);
        Assert.Equal(new SemanticVersion(1, 0, 2), version.NextPatchVersion());
    }

    [Fact]
    public void NextMinorVersion_ShouldRemovePrereleaseTag()
    {
        var version = new SemanticVersion(1, 0, 0, "test");
        Assert.Equal(new SemanticVersion(1, 0, 0), version.NextMinorVersion());
    }

    [Fact]
    public void NextMinorVersion_ShouldIncreaseMinor()
    {
        var version = new SemanticVersion(1, 0, 1);
        Assert.Equal(new SemanticVersion(1, 1, 0), version.NextMinorVersion());
    }

    [Fact]
    public void NextMajorVersion_ShouldRemovePrereleaseTag()
    {
        var version = new SemanticVersion(1, 0, 0, "test");
        Assert.Equal(new SemanticVersion(1, 0, 0), version.NextMajorVersion());
    }

    [Fact]
    public void NextMajorVersion_ShouldIncreaseMajor()
    {
        var version = new SemanticVersion(1, 2, 3);
        Assert.Equal(new SemanticVersion(2, 0, 0), version.NextMajorVersion());
    }

    [Theory]
    [InlineData("1.2.3-beta", "1.2.3", "1.3.0", "2.0.0")]
    [InlineData("1.2.0-beta", "1.2.0", "1.2.0", "2.0.0")]
    [InlineData("1.0.3-beta", "1.0.3", "1.1.0", "2.0.0")]
    [InlineData("2.0.0-beta", "2.0.0", "2.0.0", "2.0.0")]
    [InlineData("0.0.1-beta", "0.0.1", "0.1.0", "1.0.0")]
    public void NextVersions_OfPrerelease_AreGreaterThanTheVersion(string version, string expectedPatch, string expectedMinor, string expectedMajor)
    {
        var semanticVersion = SemanticVersion.Parse(version);

        Assert.Equal(SemanticVersion.Parse(expectedPatch), semanticVersion.NextPatchVersion());
        Assert.Equal(SemanticVersion.Parse(expectedMinor), semanticVersion.NextMinorVersion());
        Assert.Equal(SemanticVersion.Parse(expectedMajor), semanticVersion.NextMajorVersion());
        Assert.True(semanticVersion.NextPatchVersion() > semanticVersion);
        Assert.True(semanticVersion.NextMinorVersion() > semanticVersion);
        Assert.True(semanticVersion.NextMajorVersion() > semanticVersion);
    }

    [Fact]
    public void GetHashCode_DependsOnPrereleaseLabels()
    {
        var hashCodes = Enumerable.Range(0, 100)
            .Select(i => SemanticVersion.Parse(string.Create(CultureInfo.InvariantCulture, $"1.0.0-alpha{i}")).GetHashCode())
            .Distinct()
            .Count();

        // Two hash codes can collide by chance, but not most of them
        Assert.True(hashCodes > 90);
    }

    [Fact]
    public void GetHashCode_EqualVersions_IgnoresMetadata()
    {
        var parsed = SemanticVersion.Parse("1.0.0-alpha.1+linux");
        var created = new SemanticVersion(1, 0, 0, ["alpha", "1"], ["windows"]);

        Assert.Equal(parsed, created);
        Assert.Equal(parsed.GetHashCode(), created.GetHashCode());
    }
}
