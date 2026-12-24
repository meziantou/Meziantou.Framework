using System.Runtime.InteropServices;

namespace Meziantou.Framework.Versioning;

/// <summary>
/// Represents a range of semantic versions with optional lower and upper bounds.
/// Each bound can be inclusive or exclusive.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Versioning.Tests/SemanticVersionRangeTests.cs" ref:region="SemanticVersionRange_Example" ref:dedent="true">
/// // NuGet format examples
/// var range1 = SemanticVersionRange.ParseNuGet("[1.0.0, 2.0.0)"); // &gt;=1.0.0 and &lt;2.0.0
/// var range2 = SemanticVersionRange.ParseNuGet("1.0.0");          // &gt;=1.0.0
/// var range3 = SemanticVersionRange.ParseNuGet("[1.0.0]");        // ==1.0.0
/// Assert.Equal(SemanticVersionRange.GreaterThanOrEqual(SemanticVersion.Parse("1.0.0")), range2);
/// Assert.Equal(SemanticVersionRange.Exact(SemanticVersion.Parse("1.0.0")), range3);
///
/// // npm format examples
/// var range4 = SemanticVersionRange.ParseNpm("&gt;=1.0.0 &lt;2.0.0");  // &gt;=1.0.0 and &lt;2.0.0
/// var range5 = SemanticVersionRange.ParseNpm("&lt;=2.0.0");         // &lt;=2.0.0
/// Assert.Equal(range1, range4);
/// Assert.Equal(SemanticVersionRange.LessThanOrEqual(SemanticVersion.Parse("2.0.0")), range5);
///
/// // Check if a version satisfies the range
/// var version = SemanticVersion.Parse("1.5.0");
/// Assert.True(range1.Satisfies(version));
/// </code>
/// </example>
[Meziantou.Analyzer.Annotations.CultureInsensitiveType]
public sealed class SemanticVersionRange : IEquatable<SemanticVersionRange>
{
    /// <summary>Gets a range that matches all versions.</summary>
    public static SemanticVersionRange All { get; } = new(minVersion: null, maxVersion: null, isMinInclusive: false, isMaxInclusive: false);

    /// <summary>Creates a new semantic version range with the specified bounds.</summary>
    /// <param name="minVersion">The minimum version bound, or null for no lower bound.</param>
    /// <param name="maxVersion">The maximum version bound, or null for no upper bound.</param>
    /// <param name="isMinInclusive">Whether the minimum bound is inclusive.</param>
    /// <param name="isMaxInclusive">Whether the maximum bound is inclusive.</param>
    public SemanticVersionRange(SemanticVersion? minVersion, SemanticVersion? maxVersion, bool isMinInclusive, bool isMaxInclusive)
    {
        MinVersion = minVersion;
        MaxVersion = maxVersion;

        // A bound that is not there cannot be inclusive or exclusive. Normalising the flag keeps
        // ranges that accept exactly the same versions equal to one another and hashing alike,
        // e.g. NuGet's "[,]" and "(,)" both describing All.
        IsMinInclusive = minVersion is not null && isMinInclusive;
        IsMaxInclusive = maxVersion is not null && isMaxInclusive;
    }

    /// <summary>Gets the minimum version bound, or null if there is no lower bound.</summary>
    public SemanticVersion? MinVersion { get; }

    /// <summary>Gets the maximum version bound, or null if there is no upper bound.</summary>
    public SemanticVersion? MaxVersion { get; }

    /// <summary>Gets a value indicating whether the minimum bound is inclusive.</summary>
    public bool IsMinInclusive { get; }

    /// <summary>Gets a value indicating whether the maximum bound is inclusive.</summary>
    public bool IsMaxInclusive { get; }

    /// <summary>Determines whether the specified version satisfies this range.</summary>
    /// <param name="version">The version to check.</param>
    /// <returns>true if the version satisfies the range; otherwise, false.</returns>
    public bool Satisfies(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        if (MinVersion is not null)
        {
            var comparison = version.CompareTo(MinVersion);
            if (IsMinInclusive)
            {
                if (comparison < 0)
                {
                    return false;
                }
            }
            else
            {
                if (comparison <= 0)
                {
                    return false;
                }
            }
        }

        if (MaxVersion is not null)
        {
            var comparison = version.CompareTo(MaxVersion);
            if (IsMaxInclusive)
            {
                if (comparison > 0)
                {
                    return false;
                }
            }
            else
            {
                if (comparison >= 0)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Creates a range that matches only the exact specified version.</summary>
    /// <param name="version">The exact version to match.</param>
    /// <returns>A range that matches only the specified version.</returns>
    public static SemanticVersionRange Exact(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new SemanticVersionRange(version, version, isMinInclusive: true, isMaxInclusive: true);
    }

    /// <summary>Creates a range that matches versions greater than or equal to the specified version.</summary>
    /// <param name="version">The minimum version (inclusive).</param>
    /// <returns>A range that matches versions >= the specified version.</returns>
    public static SemanticVersionRange GreaterThanOrEqual(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new SemanticVersionRange(version, maxVersion: null, isMinInclusive: true, isMaxInclusive: false);
    }

    /// <summary>Creates a range that matches versions greater than the specified version.</summary>
    /// <param name="version">The minimum version (exclusive).</param>
    /// <returns>A range that matches versions > the specified version.</returns>
    public static SemanticVersionRange GreaterThan(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new SemanticVersionRange(version, maxVersion: null, isMinInclusive: false, isMaxInclusive: false);
    }

    /// <summary>Creates a range that matches versions less than or equal to the specified version.</summary>
    /// <param name="version">The maximum version (inclusive).</param>
    /// <returns>A range that matches versions &lt;= the specified version.</returns>
    public static SemanticVersionRange LessThanOrEqual(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new SemanticVersionRange(minVersion: null, version, isMinInclusive: false, isMaxInclusive: true);
    }

    /// <summary>Creates a range that matches versions less than the specified version.</summary>
    /// <param name="version">The maximum version (exclusive).</param>
    /// <returns>A range that matches versions &lt; the specified version.</returns>
    public static SemanticVersionRange LessThan(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new SemanticVersionRange(minVersion: null, version, isMinInclusive: false, isMaxInclusive: false);
    }

    public override string ToString()
    {
        if (MinVersion is null && MaxVersion is null)
        {
            return "*";
        }

        if (MinVersion is not null && MaxVersion is not null && MinVersion.Equals(MaxVersion) && IsMinInclusive && IsMaxInclusive)
        {
            return $"[{MinVersion}]";
        }

        var minBracket = IsMinInclusive ? "[" : "(";
        var maxBracket = IsMaxInclusive ? "]" : ")";
        var minStr = MinVersion?.ToString() ?? "";
        var maxStr = MaxVersion?.ToString() ?? "";

        return $"{minBracket}{minStr}, {maxStr}{maxBracket}";
    }

    public override bool Equals([NotNullWhen(true)] object? obj)
    {
        return obj is SemanticVersionRange other && Equals(other);
    }

    public bool Equals([NotNullWhen(true)] SemanticVersionRange? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Equals(MinVersion, other.MinVersion)
            && Equals(MaxVersion, other.MaxVersion)
            && IsMinInclusive == other.IsMinInclusive
            && IsMaxInclusive == other.IsMaxInclusive;
    }

    public override int GetHashCode() => HashCode.Combine(MinVersion, MaxVersion, IsMinInclusive, IsMaxInclusive);

    public static bool operator ==(SemanticVersionRange? left, SemanticVersionRange? right)
    {
        if (left is null)
        {
            return right is null;
        }

        return left.Equals(right);
    }

    public static bool operator !=(SemanticVersionRange? left, SemanticVersionRange? right)
    {
        return !(left == right);
    }

    /// <summary>Parses a version range in NuGet format.</summary>
    /// <remarks>
    /// Supported formats:
    /// <list type="bullet">
    /// <item><description><c>1.0.0</c> - Minimum version inclusive (>=1.0.0)</description></item>
    /// <item><description><c>[1.0.0]</c> - Exact version (==1.0.0)</description></item>
    /// <item><description><c>(1.0.0,)</c> - Greater than (>1.0.0)</description></item>
    /// <item><description><c>[1.0.0,)</c> - Greater than or equal (>=1.0.0)</description></item>
    /// <item><description><c>(,1.0.0]</c> - Less than or equal (&lt;=1.0.0)</description></item>
    /// <item><description><c>(,1.0.0)</c> - Less than (&lt;1.0.0)</description></item>
    /// <item><description><c>[1.0.0,2.0.0]</c> - Range inclusive on both ends</description></item>
    /// <item><description><c>[1.0.0,2.0.0)</c> - Range inclusive on min, exclusive on max</description></item>
    /// <item><description><c>(1.0.0,2.0.0)</c> - Range exclusive on both ends</description></item>
    /// <item><description><c>(,)</c>, <c>*</c> - Any version</description></item>
    /// </list>
    /// The missing numbers of a version are zeros: <c>1.0</c> and <c>1</c> are the same as <c>1.0.0</c>, and <c>[1.0,2.0)</c> is
    /// the same as <c>[1.0.0,2.0.0)</c>. Versions with four numbers, such as <c>1.0.0.0</c>, are not supported.
    /// </remarks>
    /// <param name="value">The string to parse.</param>
    /// <returns>The parsed version range.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="FormatException">The value is not a valid NuGet version range.</exception>
    public static SemanticVersionRange ParseNuGet(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (TryParseNuGet(value, out var result))
        {
            return result;
        }

        throw new FormatException($"The value '{value}' is not a valid NuGet version range.");
    }

    /// <summary>Parses a version range in NuGet format.</summary>
    /// <param name="value">The span to parse.</param>
    /// <returns>The parsed version range.</returns>
    /// <exception cref="FormatException">The value is not a valid NuGet version range.</exception>
    public static SemanticVersionRange ParseNuGet(ReadOnlySpan<char> value)
    {
        if (TryParseNuGet(value, out var result))
        {
            return result;
        }

        throw new FormatException($"The value '{value}' is not a valid NuGet version range.");
    }

    /// <summary>Attempts to parse a version range in NuGet format.</summary>
    /// <param name="value">The string to parse.</param>
    /// <param name="result">When this method returns, contains the parsed version range if the parse succeeded.</param>
    /// <returns>true if the parse succeeded; otherwise, false.</returns>
    public static bool TryParseNuGet(string? value, [NotNullWhen(true)] out SemanticVersionRange? result)
    {
        if (value is null)
        {
            result = null;
            return false;
        }

        return TryParseNuGet(value.AsSpan(), out result);
    }

    /// <summary>Attempts to parse a version range in NuGet format.</summary>
    /// <param name="value">The span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed version range if the parse succeeded.</param>
    /// <returns>true if the parse succeeded; otherwise, false.</returns>
    public static bool TryParseNuGet(ReadOnlySpan<char> value, [NotNullWhen(true)] out SemanticVersionRange? result)
    {
        result = null;
        value = value.Trim();

        if (value.IsEmpty)
        {
            return false;
        }

        // ToString writes All as "*", so it has to be readable for every NuGet-style range to round-trip
        if (value is "*")
        {
            result = All;
            return true;
        }

        // Check for bracket notation
        var hasOpenBracket = value[0] is '[' or '(';
        var hasCloseBracket = value[^1] is ']' or ')';

        if (hasOpenBracket != hasCloseBracket)
        {
            return false;
        }

        if (!hasOpenBracket)
        {
            // Simple version: 1.0.0 means >=1.0.0
            if (!TryParseNuGetVersion(value, out var minVersion))
            {
                return false;
            }

            result = GreaterThanOrEqual(minVersion);
            return true;
        }

        // Bracket notation
        var isMinInclusive = value[0] == '[';
        var isMaxInclusive = value[^1] == ']';

        // Remove brackets
        var inner = value[1..^1];
        var commaIndex = inner.IndexOf(',');

        if (commaIndex < 0)
        {
            // Exact version: [1.0.0]. Both bounds have to be inclusive: "[1.0.0)", "(1.0.0]" and
            // "(1.0.0)" describe a range no version can satisfy, so they are typos rather than
            // ranges and are rejected instead of silently matching nothing.
            if (!isMinInclusive || !isMaxInclusive)
            {
                return false;
            }

            if (!TryParseNuGetVersion(inner.Trim(), out var exactVersion))
            {
                return false;
            }

            result = new SemanticVersionRange(exactVersion, exactVersion, isMinInclusive, isMaxInclusive);
            return true;
        }

        // Range with comma
        var minPart = inner[..commaIndex].Trim();
        var maxPart = inner[(commaIndex + 1)..].Trim();

        SemanticVersion? minVersion2 = null;
        SemanticVersion? maxVersion = null;

        if (!minPart.IsEmpty)
        {
            if (!TryParseNuGetVersion(minPart, out minVersion2))
            {
                return false;
            }
        }

        if (!maxPart.IsEmpty)
        {
            if (!TryParseNuGetVersion(maxPart, out maxVersion))
            {
                return false;
            }
        }

        if (minVersion2 is not null && maxVersion is not null)
        {
            var comparison = minVersion2.CompareTo(maxVersion);

            // An inverted range such as "[2.0.0,1.0.0]" matches nothing; reject it rather than
            // hand back a range that silently never matches.
            if (comparison > 0)
            {
                return false;
            }

            // Bounding a single version once inclusively and once exclusively contradicts itself.
            // NuGet rejects "[1.0.0,1.0.0)" and "(1.0.0,1.0.0]" for the same reason, while
            // accepting "(1.0.0,1.0.0)" and "[1.0.0,1.0.0]", so this matches its rule exactly.
            if (comparison is 0 && isMinInclusive != isMaxInclusive)
            {
                return false;
            }
        }

        result = new SemanticVersionRange(minVersion2, maxVersion, isMinInclusive, isMaxInclusive);
        return true;
    }

    // NuGet reads the missing numbers of a version as zeros: "1", "1.0" and "1.0.0" are the same version, and so are
    // "1.0-beta" and "1.0.0-beta".
    private static bool TryParseNuGetVersion(ReadOnlySpan<char> value, [NotNullWhen(true)] out SemanticVersion? version)
    {
        var core = GetVersionCore(value);
        var missingNumbers = core.Count('.') switch
        {
            0 => ".0.0",
            1 => ".0",
            _ => null,
        };

        if (missingNumbers is null)
        {
            return SemanticVersion.TryParse(value, out version);
        }

        return SemanticVersion.TryParse(string.Concat(core, missingNumbers, value[core.Length..]), out version);
    }

    /// <summary>Parses a version range in npm format.</summary>
    /// <remarks>
    /// Supported formats:
    /// <list type="bullet">
    /// <item><description><c>1.0.0</c> - Exact version</description></item>
    /// <item><description><c>=1.0.0</c> - Exact version</description></item>
    /// <item><description><c>&gt;1.0.0</c> - Greater than</description></item>
    /// <item><description><c>&gt;=1.0.0</c> - Greater than or equal</description></item>
    /// <item><description><c>&lt;1.0.0</c> - Less than</description></item>
    /// <item><description><c>&lt;=1.0.0</c> - Less than or equal</description></item>
    /// <item><description><c>&gt;=1.0.0 &lt;2.0.0</c> - Range with multiple constraints (separated by whitespace)</description></item>
    /// <item><description><c>~1.2.3</c> - Tilde range: allows patch-level changes (&gt;=1.2.3 &lt;1.3.0)</description></item>
    /// <item><description><c>~1.2</c> - Tilde range (&gt;=1.2.0 &lt;1.3.0)</description></item>
    /// <item><description><c>~1</c> - Tilde range (&gt;=1.0.0 &lt;2.0.0)</description></item>
    /// <item><description><c>~&gt;1.2.3</c> - Synonym of <c>~1.2.3</c></description></item>
    /// <item><description><c>^1.2.3</c> - Caret range: allows changes that don't modify left-most non-zero (&gt;=1.2.3 &lt;2.0.0)</description></item>
    /// <item><description><c>^0.2.3</c> - Caret range (&gt;=0.2.3 &lt;0.3.0)</description></item>
    /// <item><description><c>^0.0.3</c> - Caret range (&gt;=0.0.3 &lt;0.0.4)</description></item>
    /// <item><description><c>1.0.0 - 2.0.0</c> - Hyphen range (&gt;=1.0.0 &lt;=2.0.0)</description></item>
    /// <item><description><c>1.0.0 - *</c>, <c>* - 2.0.0</c> - Hyphen range without an upper or a lower bound (&gt;=1.0.0, &lt;=2.0.0)</description></item>
    /// <item><description><c>*</c>, <c>~*</c>, <c>^*</c>, or an empty string - Any version</description></item>
    /// <item><description><c>1.x</c>, <c>1</c> - X-range: any minor/patch (&gt;=1.0.0 &lt;2.0.0)</description></item>
    /// <item><description><c>1.2.x</c>, <c>1.2</c> - X-range: any patch (&gt;=1.2.0 &lt;1.3.0)</description></item>
    /// <item><description><c>&gt;1.2</c> - Greater than every version of the X-range (&gt;=1.3.0)</description></item>
    /// <item><description><c>&gt;=1.2</c> - Greater than or equal to the first version of the X-range (&gt;=1.2.0)</description></item>
    /// <item><description><c>&lt;1.2</c> - Less than every version of the X-range (&lt;1.2.0)</description></item>
    /// <item><description><c>&lt;=1.2</c> - Less than or in the X-range (&lt;1.3.0)</description></item>
    /// <item><description><c>&gt;*</c>, <c>&lt;*</c> - No version</description></item>
    /// </list>
    /// Whitespace is allowed between an operator and its version.
    /// </remarks>
    /// <param name="value">The string to parse.</param>
    /// <returns>The parsed version range.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="FormatException">The value is not a valid npm version range.</exception>
    public static SemanticVersionRange ParseNpm(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (TryParseNpm(value, out var result))
        {
            return result;
        }

        throw new FormatException(GetNpmFormatErrorMessage(value));
    }

    /// <summary>Parses a version range in npm format.</summary>
    /// <param name="value">The span to parse.</param>
    /// <returns>The parsed version range.</returns>
    /// <exception cref="FormatException">The value is not a valid npm version range.</exception>
    /// <seealso cref="ParseNpm(string)"/>
    public static SemanticVersionRange ParseNpm(ReadOnlySpan<char> value)
    {
        if (TryParseNpm(value, out var result))
        {
            return result;
        }

        throw new FormatException(GetNpmFormatErrorMessage(value));
    }

    private static string GetNpmFormatErrorMessage(ReadOnlySpan<char> value)
    {
        // A union is valid npm syntax that this type cannot represent, since it models a single
        // interval. Saying so beats letting the caller hunt for a syntax error that is not there.
        if (value.Contains("||".AsSpan(), StringComparison.Ordinal))
            return $"The value '{value}' is not a valid npm version range: a union of ranges ('||') cannot be represented by a single {nameof(SemanticVersionRange)}.";

        return $"The value '{value}' is not a valid npm version range.";
    }

    /// <summary>Attempts to parse a version range in npm format.</summary>
    /// <param name="value">The string to parse.</param>
    /// <param name="result">When this method returns, contains the parsed version range if the parse succeeded.</param>
    /// <returns>true if the parse succeeded; otherwise, false.</returns>
    /// <seealso cref="ParseNpm(string)"/>
    public static bool TryParseNpm(string? value, [NotNullWhen(true)] out SemanticVersionRange? result)
    {
        if (value is null)
        {
            result = null;
            return false;
        }

        return TryParseNpm(value.AsSpan(), out result);
    }

    /// <summary>Attempts to parse a version range in npm format.</summary>
    /// <param name="value">The span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed version range if the parse succeeded.</param>
    /// <returns>true if the parse succeeded; otherwise, false.</returns>
    /// <seealso cref="ParseNpm(string)"/>
    public static bool TryParseNpm(ReadOnlySpan<char> value, [NotNullWhen(true)] out SemanticVersionRange? result)
    {
        result = null;
        value = TrimNpmWhiteSpace(value);

        // Check for hyphen range: "1.0.0 - 2.0.0"
        var hyphenIndex = IndexOfHyphenSeparator(value);
        if (hyphenIndex >= 0)
        {
            return TryParseHyphenRange(value, hyphenIndex, out result);
        }

        SemanticVersion? minVersion = null;
        SemanticVersion? maxVersion = null;
        var isMinInclusive = false;
        var isMaxInclusive = false;

        // Whitespace separates the constraints, and may also separate an operator from its version.
        // An empty value has no constraint: like npm, it matches every version.
        while (!value.IsEmpty)
        {
            var op = ReadNpmOperator(ref value);
            value = value[CountLeadingNpmWhiteSpace(value)..];

            var length = IndexOfNpmWhiteSpace(value);
            var versionPart = length < 0 ? value : value[..length];
            value = value[versionPart.Length..];
            value = value[CountLeadingNpmWhiteSpace(value)..];

            if (!TryParseNpmConstraint(op, versionPart, ref minVersion, ref maxVersion, ref isMinInclusive, ref isMaxInclusive))
            {
                return false;
            }
        }

        result = new SemanticVersionRange(minVersion, maxVersion, isMinInclusive, isMaxInclusive);
        return true;
    }

    // The index of the '-' of a hyphen range, which has whitespace on both sides. The '-' of a
    // prerelease label never does.
    private static int IndexOfHyphenSeparator(ReadOnlySpan<char> value)
    {
        for (var i = 1; i < value.Length - 1; i++)
        {
            if (value[i] is '-' && IsNpmWhiteSpace(value[i - 1]) && IsNpmWhiteSpace(value[i + 1]))
            {
                return i;
            }
        }

        return -1;
    }

    // npm splits ranges on the whitespace of JavaScript regular expressions (\s), which differs from
    // char.IsWhiteSpace on two characters.
    private static bool IsNpmWhiteSpace(char c) => c is '\uFEFF' || (c is not '\u0085' && char.IsWhiteSpace(c));

    private static int IndexOfNpmWhiteSpace(ReadOnlySpan<char> value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (IsNpmWhiteSpace(value[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static int CountLeadingNpmWhiteSpace(ReadOnlySpan<char> value)
    {
        var count = 0;
        while (count < value.Length && IsNpmWhiteSpace(value[count]))
        {
            count++;
        }

        return count;
    }

    private static ReadOnlySpan<char> TrimNpmWhiteSpace(ReadOnlySpan<char> value)
    {
        value = value[CountLeadingNpmWhiteSpace(value)..];
        while (!value.IsEmpty && IsNpmWhiteSpace(value[^1]))
        {
            value = value[..^1];
        }

        return value;
    }

    private static bool TryParseHyphenRange(ReadOnlySpan<char> value, int hyphenIndex, [NotNullWhen(true)] out SemanticVersionRange? result)
    {
        result = null;

        var leftPart = TrimNpmWhiteSpace(value[..hyphenIndex]);
        var rightPart = TrimNpmWhiteSpace(value[(hyphenIndex + 1)..]);

        if (!TryParseNpmPartialVersion(leftPart, out var left) || !TryParseNpmPartialVersion(rightPart, out var right))
        {
            return false;
        }

        SemanticVersion? minVersion = null;
        SemanticVersion? maxVersion = null;
        var isMinInclusive = false;
        var isMaxInclusive = false;

        if (!TryApplyComparison(NpmOperator.GreaterThanOrEqual, left, ref minVersion, ref maxVersion, ref isMinInclusive, ref isMaxInclusive) ||
            !TryApplyComparison(NpmOperator.LessThanOrEqual, right, ref minVersion, ref maxVersion, ref isMinInclusive, ref isMaxInclusive))
        {
            return false;
        }

        result = new SemanticVersionRange(minVersion, maxVersion, isMinInclusive, isMaxInclusive);
        return true;
    }

    // Reads the operator at the start of the value, if any, and moves the value past it.
    private static NpmOperator ReadNpmOperator(ref ReadOnlySpan<char> value)
    {
        var (op, length) = value switch
        {
            ['>', '=', ..] => (NpmOperator.GreaterThanOrEqual, 2),
            ['<', '=', ..] => (NpmOperator.LessThanOrEqual, 2),
            ['>', ..] => (NpmOperator.GreaterThan, 1),
            ['<', ..] => (NpmOperator.LessThan, 1),
            ['=', ..] => (NpmOperator.Exact, 1),
            ['~', '>', ..] => (NpmOperator.Tilde, 2),
            ['~', ..] => (NpmOperator.Tilde, 1),
            ['^', ..] => (NpmOperator.Caret, 1),
            _ => (NpmOperator.Exact, 0),
        };

        value = value[length..];
        return op;
    }

    private static bool TryParseNpmConstraint(
        NpmOperator op,
        ReadOnlySpan<char> versionPart,
        ref SemanticVersion? minVersion,
        ref SemanticVersion? maxVersion,
        ref bool isMinInclusive,
        ref bool isMaxInclusive)
    {
        return TryParseNpmPartialVersion(versionPart, out var version)
            && TryApplyComparison(op, version, ref minVersion, ref maxVersion, ref isMinInclusive, ref isMaxInclusive);
    }

    // Narrows the range to the versions the comparison accepts. Returns false when a bound of the
    // comparison cannot be represented, because the component to increment is int.MaxValue.
    private static bool TryApplyComparison(
        NpmOperator op,
        NpmPartialVersion version,
        ref SemanticVersion? minVersion,
        ref SemanticVersion? maxVersion,
        ref bool isMinInclusive,
        ref bool isMaxInclusive)
    {
        // The version is a wildcard ("*", "x.x"): every version matches, so the range is left
        // untouched, except that no version is greater or less than all of them.
        if (version.Major is null)
        {
            if (op is NpmOperator.GreaterThan or NpmOperator.LessThan)
            {
                // 0.0.0-0 is the lowest version, so nothing is less than it
                IntersectMax(ref maxVersion, ref isMaxInclusive, new SemanticVersion(0, 0, 0, "0"), inclusive: false);
            }

            return true;
        }

        // A partial version denotes all the versions that start with it, from LowerBound to the
        // version after the last one, whereas a complete version denotes itself.
        var isPartial = version.Patch is null;
        SemanticVersion? upperBound = null;
        if (op is NpmOperator.Caret)
        {
            if (!TryGetCaretUpperBound(version, out upperBound))
            {
                return false;
            }
        }
        else if (op is NpmOperator.Tilde || (isPartial && op is NpmOperator.Exact or NpmOperator.GreaterThan or NpmOperator.LessThanOrEqual))
        {
            if (!TryGetUpperBound(version, out upperBound))
            {
                return false;
            }
        }

        switch (op)
        {
            case NpmOperator.Exact:
            case NpmOperator.Tilde:
            case NpmOperator.Caret:
                IntersectMin(ref minVersion, ref isMinInclusive, version.LowerBound, inclusive: true);
                IntersectMax(ref maxVersion, ref isMaxInclusive, upperBound ?? version.LowerBound, inclusive: upperBound is null);
                break;
            case NpmOperator.GreaterThan:
                IntersectMin(ref minVersion, ref isMinInclusive, upperBound ?? version.LowerBound, inclusive: upperBound is not null);
                break;
            case NpmOperator.GreaterThanOrEqual:
                IntersectMin(ref minVersion, ref isMinInclusive, version.LowerBound, inclusive: true);
                break;
            case NpmOperator.LessThan:
                IntersectMax(ref maxVersion, ref isMaxInclusive, version.LowerBound, inclusive: false);
                break;
            case NpmOperator.LessThanOrEqual:
                IntersectMax(ref maxVersion, ref isMaxInclusive, upperBound ?? version.LowerBound, inclusive: upperBound is null);
                break;
        }

        return true;
    }

    // Space-separated npm constraints are ANDed together, so each one narrows the range rather
    // than replacing it. Assigning instead would make the result depend on the order the
    // constraints happen to be written in, and ">=1.5.0 >=1.0.0" would widen back out to >=1.0.0.
    private static void IntersectMin(ref SemanticVersion? minVersion, ref bool isMinInclusive, SemanticVersion version, bool inclusive)
    {
        if (minVersion is null)
        {
            minVersion = version;
            isMinInclusive = inclusive;
            return;
        }

        var comparison = version.CompareTo(minVersion);
        if (comparison > 0)
        {
            minVersion = version;
            isMinInclusive = inclusive;
        }
        else if (comparison is 0)
        {
            // Of two equal lower bounds the exclusive one is tighter: ">1.0.0 >=1.0.0" is >1.0.0.
            isMinInclusive &= inclusive;
        }
    }

    private static void IntersectMax(ref SemanticVersion? maxVersion, ref bool isMaxInclusive, SemanticVersion version, bool inclusive)
    {
        if (maxVersion is null)
        {
            maxVersion = version;
            isMaxInclusive = inclusive;
            return;
        }

        var comparison = version.CompareTo(maxVersion);
        if (comparison < 0)
        {
            maxVersion = version;
            isMaxInclusive = inclusive;
        }
        else if (comparison is 0)
        {
            isMaxInclusive &= inclusive;
        }
    }

    private enum NpmOperator
    {
        Exact,
        GreaterThan,
        GreaterThanOrEqual,
        LessThan,
        LessThanOrEqual,
        Tilde,
        Caret,
    }

    // The version after the last one that has the same major and minor (or the same major, when the
    // minor is not specified):
    // 1.2.3 or 1.2 -> 1.3.0
    // 1 or 1.x     -> 2.0.0
    private static bool TryGetUpperBound(NpmPartialVersion version, [NotNullWhen(true)] out SemanticVersion? upperBound)
    {
        upperBound = (version.Major, version.Minor) switch
        {
            ({ } major, { } minor and < int.MaxValue) => new SemanticVersion(major, minor + 1, 0),
            ({ } major and < int.MaxValue, null) => new SemanticVersion(major + 1, 0, 0),
            _ => null,
        };

        return upperBound is not null;
    }

    // The version after the last one that has the same left-most non-zero component:
    // ^1.2.3, ^1.2.x or ^1.x -> 2.0.0
    // ^0.2.3 -> 0.3.0
    // ^0.0.3 -> 0.0.4
    // ^0.0.x or ^0.0 -> 0.1.0
    // ^0.x or ^0 -> 1.0.0
    private static bool TryGetCaretUpperBound(NpmPartialVersion version, [NotNullWhen(true)] out SemanticVersion? upperBound)
    {
        upperBound = (version.Major, version.Minor, version.Patch) switch
        {
            ({ } major and > 0 and < int.MaxValue, _, _) => new SemanticVersion(major + 1, 0, 0),
            (0, { } minor and > 0 and < int.MaxValue, _) => new SemanticVersion(0, minor + 1, 0),
            (0, 0, { } patch and < int.MaxValue) => new SemanticVersion(0, 0, patch + 1),
            (0, 0, null) => new SemanticVersion(0, 1, 0),
            (0, null, _) => new SemanticVersion(1, 0, 0),
            _ => null,
        };

        return upperBound is not null;
    }

    // The numeric "major.minor.patch" part, without the prerelease or metadata labels.
    private static ReadOnlySpan<char> GetVersionCore(ReadOnlySpan<char> version)
    {
        var labelIndex = version.IndexOfAny('-', '+');
        return labelIndex < 0 ? version : version[..labelIndex];
    }

    // A version with optional trailing components, as npm range syntax allows: "1", "1.2", "1.2.3",
    // "1.x" and "1.2.3-beta.1" are all accepted. A null component is one that was absent or was a
    // wildcard.
    [StructLayout(LayoutKind.Auto)]
    private readonly struct NpmPartialVersion(int? major, int? minor, int? patch, SemanticVersion lowerBound)
    {
        public int? Major { get; } = major;
        public int? Minor { get; } = minor;
        public int? Patch { get; } = patch;

        /// <summary>The lowest version the partial version denotes, keeping any prerelease and metadata labels.</summary>
        public SemanticVersion LowerBound { get; } = lowerBound;
    }

    private static bool TryParseNpmPartialVersion(ReadOnlySpan<char> value, out NpmPartialVersion result)
    {
        result = default;

        if (value.IsEmpty)
        {
            return false;
        }

        // Skip 'v' or 'V' prefix if present
        if (value[0] is 'v' or 'V')
        {
            value = value[1..];
        }

        // The prerelease and metadata labels are kept aside rather than discarded, so that the
        // lower bound of "^1.2.3-beta" is 1.2.3-beta and not 1.2.3.
        var core = GetVersionCore(value);
        var labels = value[core.Length..];

        // The component enumerator does not yield a trailing empty component, so "1.2." has to be
        // rejected here; an empty component anywhere else is caught in the loop below.
        if (core.IsEmpty || core[^1] is '.')
        {
            return false;
        }

        int? major = null;
        int? minor = null;
        int? patch = null;
        var hasWildcard = false;
        var partIndex = 0;

        foreach (var component in new PartEnumerable(core))
        {
            // A version has at most three components, and every one of them must be present.
            if (partIndex > 2 || component.IsEmpty)
            {
                return false;
            }

            if (component is "x" or "X" or "*")
            {
                hasWildcard = true;
            }
            else if (!TryParseInt(component, out var number))
            {
                return false;
            }
            else if (!hasWildcard)
            {
                // Everything after the first wildcard is a wildcard too: npm reads "1.x.2" as "1.x".
                switch (partIndex)
                {
                    case 0:
                        major = number;
                        break;
                    case 1:
                        minor = number;
                        break;
                    default:
                        patch = number;
                        break;
                }
            }

            partIndex++;
        }

        if (partIndex is 0)
        {
            return false;
        }

        SemanticVersion lowerBound;
        if (labels.IsEmpty)
        {
            lowerBound = new SemanticVersion(major ?? 0, minor ?? 0, patch ?? 0);
        }
        else if (patch is null || !SemanticVersion.TryParse(value, out lowerBound!))
        {
            // Labels only attach to a complete "major.minor.patch", and the whole thing has to be a
            // valid semantic version. Delegating that check keeps one definition of what is valid.
            return false;
        }

        result = new NpmPartialVersion(major, minor, patch, lowerBound);
        return true;
    }

    private static bool TryParseInt(ReadOnlySpan<char> value, out int result)
    {
        // Like the components of a semantic version, those of a partial version cannot have a leading zero
        // int.TryParse ignores the null characters at the end of the text
        if (value is ['0', _, ..] || value.ContainsAnyExceptInRange('0', '9'))
        {
            result = 0;
            return false;
        }

        return int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out result);
    }

    [StructLayout(LayoutKind.Auto)]
    private ref struct PartEnumerable
    {
        private ReadOnlySpan<char> _remaining;

        public PartEnumerable(ReadOnlySpan<char> value)
        {
            _remaining = value;
        }

        public readonly PartEnumerable GetEnumerator() => this;

        public ReadOnlySpan<char> Current { get; private set; }

        public bool MoveNext()
        {
            if (_remaining.IsEmpty)
            {
                return false;
            }

            var dotIndex = _remaining.IndexOf('.');
            if (dotIndex < 0)
            {
                Current = _remaining;
                _remaining = [];
            }
            else
            {
                Current = _remaining[..dotIndex];
                _remaining = _remaining[(dotIndex + 1)..];
            }

            return true;
        }
    }
}
