using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Versioning;

/// <summary>Implements Semantic Version 2.0.0.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Versioning.Tests/SemanticVersionTests.cs" ref:region="SemanticVersion_Example" ref:dedent="true">
/// // Parse a semantic version string
/// var version = SemanticVersion.Parse("1.2.3-alpha.1+build");
/// Assert.Equal(1, version.Major);
/// Assert.Equal(2, version.Minor);
/// Assert.Equal(3, version.Patch);
/// Assert.True(version.IsPrerelease);
/// Assert.Equal(["alpha", "1"], version.PrereleaseLabels);
/// Assert.True(version.HasMetadata);
/// Assert.Equal(["build"], version.Metadata);
///
/// // Create and compare versions (prerelease versions have lower precedence)
/// var v1 = new SemanticVersion(1, 0, 0, "alpha");
/// var v2 = new SemanticVersion(1, 0, 0);
/// Assert.True(v1 &lt; v2);
///
/// // Get the next version
/// Assert.Equal("1.0.1", v2.NextPatchVersion().ToString());
/// Assert.Equal("1.1.0", v2.NextMinorVersion().ToString());
/// Assert.Equal("2.0.0", v2.NextMajorVersion().ToString());
/// </code>
/// </example>
// https://github.com/semver/semver/blob/master/semver.md
// https://github.com/semver/semver/blob/master/semver.svg
[Meziantou.Analyzer.Annotations.CultureInsensitiveType]
public sealed class SemanticVersion : IFormattable, IComparable, IComparable<SemanticVersion>, IEquatable<SemanticVersion>, IParsable<SemanticVersion>, ISpanParsable<SemanticVersion>
{
    private static readonly IReadOnlyList<string> EmptyArray = Array.Empty<string>();

    /// <summary>Creates a new semantic version with the specified major, minor, and patch numbers.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="major"/>, <paramref name="minor"/> or <paramref name="patch"/> is negative.</exception>
    public SemanticVersion(int major, int minor, int patch)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(major);
        ArgumentOutOfRangeException.ThrowIfNegative(minor);
        ArgumentOutOfRangeException.ThrowIfNegative(patch);

        Major = major;
        Minor = minor;
        Patch = patch;
    }

    // Internal constructor used by the parser. The labels are already validated and frozen,
    // so this bypasses the per-label validation and list rebuilding done by the public constructors.
    private SemanticVersion(int major, int minor, int patch, IReadOnlyList<string> prereleaseLabels, IReadOnlyList<string> metadata)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PrereleaseLabels = prereleaseLabels;
        Metadata = metadata;
    }

    /// <summary>Creates a new semantic version with the specified major, minor, patch numbers and prerelease label.</summary>
    public SemanticVersion(int major, int minor, int patch, string? prereleaseLabel)
        : this(major, minor, patch, prereleaseLabel, metadata: null)
    {
    }

    /// <summary>Creates a new semantic version with the specified major, minor, patch numbers, prerelease label, and metadata.</summary>
    public SemanticVersion(int major, int minor, int patch, string? prereleaseLabel, string? metadata)
        : this(major, minor, patch)
    {
        if (prereleaseLabel is not null)
        {
            var index = 0;
            if (!TryReadPrereleaseIdentifiers(prereleaseLabel.AsSpan(), ref index, out var labels) || index != prereleaseLabel.Length)
                throw new ArgumentException("Value is not valid", nameof(prereleaseLabel));

            PrereleaseLabels = labels;
        }

        if (metadata is not null)
        {
            var index = 0;
            if (!TryReadMetadataIdentifiers(metadata.AsSpan(), ref index, out var labels) || index != metadata.Length)
                throw new ArgumentException("Value is not valid", nameof(metadata));

            Metadata = labels;
        }
    }

    /// <summary>Creates a new semantic version with the specified major, minor, patch numbers, prerelease labels, and metadata.</summary>
    public SemanticVersion(int major, int minor, int patch, IEnumerable<string>? prereleaseLabel, IEnumerable<string>? metadata)
        : this(major, minor, patch)
    {
        if (prereleaseLabel is not null)
        {
            ReadOnlyList<string>? labels = null;
            foreach (var label in prereleaseLabel)
            {
                if (label is null || !IsPrereleaseIdentifier(label.AsSpan()))
                    throw new ArgumentException($"Label '{label}' is not valid", nameof(prereleaseLabel));

                labels ??= prereleaseLabel.TryGetNonEnumeratedCount(out var count) ? new ReadOnlyList<string>(count) : [];
                labels.Add(label);
            }

            if (labels is not null)
            {
                labels.Freeze();
                PrereleaseLabels = labels;
            }
        }

        if (metadata is not null)
        {
            ReadOnlyList<string>? labels = null;
            foreach (var label in metadata)
            {
                if (label is null || !IsMetadataIdentifier(label.AsSpan()))
                    throw new ArgumentException($"Label '{label}' is not valid", nameof(metadata));

                labels ??= metadata.TryGetNonEnumeratedCount(out var count) ? new ReadOnlyList<string>(count) : [];
                labels.Add(label);
            }

            if (labels is not null)
            {
                labels.Freeze();
                Metadata = labels;
            }
        }
    }

    /// <summary>Gets the major version number.</summary>
    public int Major { get; }

    /// <summary>Gets the minor version number.</summary>
    public int Minor { get; }

    /// <summary>Gets the patch version number.</summary>
    public int Patch { get; }

    /// <summary>Gets the prerelease labels (e.g., alpha, beta, rc.1).</summary>
    public IReadOnlyList<string> PrereleaseLabels { get; } = EmptyArray;

    /// <summary>Gets a value indicating whether this version is a prerelease version.</summary>
    public bool IsPrerelease => PrereleaseLabels != EmptyArray;

    /// <summary>Gets the build metadata labels.</summary>
    public IReadOnlyList<string> Metadata { get; } = EmptyArray;

    /// <summary>Gets a value indicating whether this version has build metadata.</summary>
    public bool HasMetadata => Metadata != EmptyArray;

    /// <summary>Formats the semantic version as a string.</summary>
    /// <param name="format">The format to use. Only the general format (<see langword="null"/>, an empty string, or <c>"G"</c>) is supported.</param>
    /// <param name="formatProvider">Ignored. A semantic version has no culture-sensitive representation.</param>
    /// <exception cref="FormatException"><paramref name="format"/> is not a supported format.</exception>
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        if (!string.IsNullOrEmpty(format) && !format.Equals("G", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"The '{format}' format specifier is not supported");

        var handler = new DefaultInterpolatedStringHandler(literalLength: 2, formattedCount: 3, CultureInfo.InvariantCulture, stackalloc char[128]);
        handler.AppendFormatted(Major);
        handler.AppendLiteral(".");
        handler.AppendFormatted(Minor);
        handler.AppendLiteral(".");
        handler.AppendFormatted(Patch);
        if (IsPrerelease)
        {
            handler.AppendLiteral("-");
            var labels = PrereleaseLabels;
            for (var i = 0; i < labels.Count; i++)
            {
                if (i != 0)
                {
                    handler.AppendLiteral(".");
                }

                handler.AppendLiteral(labels[i]);
            }
        }

        if (HasMetadata)
        {
            handler.AppendLiteral("+");
            var labels = Metadata;
            for (var i = 0; i < labels.Count; i++)
            {
                if (i != 0)
                {
                    handler.AppendLiteral(".");
                }

                handler.AppendLiteral(labels[i]);
            }
        }

        return handler.ToStringAndClear();
    }

    public override string ToString()
    {
        return ToString(format: null, formatProvider: null);
    }

    public override int GetHashCode() => SemanticVersionComparer.Instance.GetHashCode(this);

    public override bool Equals([NotNullWhen(true)] object? obj)
    {
        if (obj is SemanticVersion semver)
        {
            return Equals(semver);
        }

        return false;
    }

    /// <summary>Determines whether the specified semantic version is equal to the current version.</summary>
    public bool Equals([NotNullWhen(true)] SemanticVersion? other)
    {
        return SemanticVersionComparer.Instance.Equals(this, other);
    }

    /// <summary>Compares the current version to a specified object and returns an integer that indicates their relative position in the sort order.</summary>
    /// <returns>A positive value if <paramref name="obj"/> is <see langword="null"/>, as every instance is greater than <see langword="null"/>; otherwise the result of comparing the two versions.</returns>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is neither <see langword="null"/> nor a <see cref="SemanticVersion"/>.</exception>
    public int CompareTo(object? obj)
    {
        return obj switch
        {
            null => 1,
            SemanticVersion semver => CompareTo(semver),
            _ => throw new ArgumentException("Argument must be an instance of " + nameof(SemanticVersion), nameof(obj)),
        };
    }

    /// <summary>Compares the current version to a specified semantic version and returns an integer that indicates their relative position in the sort order.</summary>
    public int CompareTo(SemanticVersion? other)
    {
        return SemanticVersionComparer.Instance.Compare(this, other);
    }

    static SemanticVersion IParsable<SemanticVersion>.Parse(string versionsString, IFormatProvider? provider) => Parse(versionsString);
    static bool IParsable<SemanticVersion>.TryParse(string? versionsString, IFormatProvider? provider, [NotNullWhen(true)] out SemanticVersion? result) => TryParse(versionsString, out result);

    static SemanticVersion ISpanParsable<SemanticVersion>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);
    static bool ISpanParsable<SemanticVersion>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, [NotNullWhen(true)] out SemanticVersion? result) => TryParse(s, out result);

    /// <summary>Converts the string representation of a semantic version to its <see cref="SemanticVersion"/> equivalent.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="versionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="versionString"/> is not a valid semantic version.</exception>
    public static SemanticVersion Parse(string versionString)
    {
        ArgumentNullException.ThrowIfNull(versionString);

        if (TryParse(versionString, out var result))
            return result;

        throw new ArgumentException("The value is not a valid semantic version", nameof(versionString));
    }

    /// <summary>Converts the span representation of a semantic version to its <see cref="SemanticVersion"/> equivalent.</summary>
    /// <exception cref="ArgumentException"><paramref name="versionString"/> is not a valid semantic version.</exception>
    public static SemanticVersion Parse(ReadOnlySpan<char> versionString)
    {
        if (TryParse(versionString, out var result))
            return result;

        throw new ArgumentException("The value is not a valid semantic version", nameof(versionString));
    }

    /// <summary>Tries to convert the span representation of a semantic version to its <see cref="SemanticVersion"/> equivalent. A return value indicates whether the conversion succeeded.</summary>
    public static bool TryParse(ReadOnlySpan<char> versionString, [NotNullWhen(returnValue: true)] out SemanticVersion? version)
    {
        // 1.2.3
        // v1.2.3
        // 1.2.3-alpha
        // 1.2.3-alpha.1
        // 1.2.3-apha.1+build
        // 1.2.3-apha.1+build.1.2
        // 1.2.3+build
        // 1.2.3+build.1.2

        version = default;
        if (versionString.IsEmpty)
            return false;

        var index = versionString[0] is 'v' or 'V' ? 1 : 0;
        if (!TryReadNumber(versionString, ref index, out var major))
            return false;

        if (!TryReadDot(versionString, ref index))
            return false;

        if (!TryReadNumber(versionString, ref index, out var minor))
            return false;

        if (!TryReadDot(versionString, ref index))
            return false;

        if (!TryReadNumber(versionString, ref index, out var patch))
            return false;

        IReadOnlyList<string>? prereleaseLabels = null;
        if (index < versionString.Length && versionString[index] == '-')
        {
            index++;
            if (!TryReadPrereleaseIdentifiers(versionString, ref index, out prereleaseLabels))
                return false;
        }

        IReadOnlyList<string>? metadata = null;
        if (index < versionString.Length && versionString[index] == '+')
        {
            index++;
            if (!TryReadMetadataIdentifiers(versionString, ref index, out metadata))
                return false;
        }

        // Should be at the end of the string
        if (index != versionString.Length)
            return false;

        version = new SemanticVersion(major, minor, patch, prereleaseLabels ?? EmptyArray, metadata ?? EmptyArray);
        return true;
    }

    /// <summary>Tries to convert the string representation of a semantic version to its <see cref="SemanticVersion"/> equivalent. A return value indicates whether the conversion succeeded.</summary>
    public static bool TryParse([NotNullWhen(returnValue: true)] string? versionString, [NotNullWhen(returnValue: true)] out SemanticVersion? version)
    {
        if (versionString is null)
        {
            version = null;
            return false;
        }

        return TryParse(versionString.AsSpan(), out version);
    }

    private static bool TryReadDot(ReadOnlySpan<char> versionString, ref int index)
    {
        if (index < versionString.Length && versionString[index] == '.')
        {
            index++;
            return true;
        }

        return false;
    }

    // A prerelease or metadata section is one or more dot-separated identifiers, and every one of
    // them must be non-empty. Returns false on an empty section ("1.2.3-") or an empty identifier
    // ("1.2.3-alpha." / "1.2.3-alpha..beta") rather than silently skipping it.
    private static bool TryReadPrereleaseIdentifiers(ReadOnlySpan<char> versionString, ref int index, [NotNullWhen(returnValue: true)] out IReadOnlyList<string>? labels)
    {
        ReadOnlyList<string>? result = null;
        while (true)
        {
            if (!TryReadPrereleaseIdentifier(versionString, ref index, out var label))
            {
                labels = null;
                return false;
            }

            result ??= [];
            result.Add(label);

            if (!TryReadDot(versionString, ref index))
                break;
        }

        result.Freeze();
        labels = result;
        return true;
    }

    private static bool TryReadMetadataIdentifiers(ReadOnlySpan<char> versionString, ref int index, [NotNullWhen(returnValue: true)] out IReadOnlyList<string>? labels)
    {
        ReadOnlyList<string>? result = null;
        while (true)
        {
            if (!TryReadMetadataIdentifier(versionString, ref index, out var label))
            {
                labels = null;
                return false;
            }

            result ??= [];
            result.Add(label);

            if (!TryReadDot(versionString, ref index))
                break;
        }

        result.Freeze();
        labels = result;
        return true;
    }

    private static bool IsPrereleaseIdentifier(ReadOnlySpan<char> label)
    {
        var index = 0;
        return TryReadPrereleaseIdentifier(label, ref index, out _) && index == label.Length;
    }

    private static bool IsMetadataIdentifier(ReadOnlySpan<char> label)
    {
        var index = 0;
        return TryReadMetadataIdentifier(label, ref index, out _) && index == label.Length;
    }

    private static bool TryReadPrereleaseIdentifier(ReadOnlySpan<char> versionString, ref int index, [NotNullWhen(returnValue: true)] out string? value)
    {
        var last = index;
        while (last < versionString.Length && IsValidLabelCharacter(versionString[last]))
        {
            last++;
        }

        if (last > index)
        {
            var span = versionString[index..last];

            // A numeric identifier must not have a leading zero, but "0" itself is valid ("1.0.0-0.3.7").
            // Identifiers that contain at least one non-digit, or that do not start with '0', are always valid.
            if (span[0] != '0' || span.Length == 1 || ContainsNonDigit(span))
            {
                value = span.ToString();
                index = last;
                return true;
            }
        }

        value = default;
        return false;

        static bool ContainsNonDigit(ReadOnlySpan<char> span)
        {
            foreach (var c in span)
            {
                if (!IsDigit(c))
                    return true;
            }

            return false;
        }
    }

    private static bool IsValidLabelCharacter(char c)
    {
        return IsLetter(c) || IsDigit(c) || IsDash(c);
    }

    private static bool TryReadMetadataIdentifier(ReadOnlySpan<char> versionString, ref int index, [NotNullWhen(returnValue: true)] out string? value)
    {
        var last = index;
        while (last < versionString.Length && IsValidLabelCharacter(versionString[last]))
        {
            last++;
        }

        if (last > index)
        {
            value = versionString[index..last].ToString();
            index = last;
            return true;
        }

        value = default;
        return false;
    }

    private static bool TryReadNumber(ReadOnlySpan<char> versionString, ref int index, out int value)
    {
        var last = index;
        while (last < versionString.Length && IsDigit(versionString[last]))
        {
            last++;
        }

        if (last > index)
        {
            var str = versionString[index..last];
            if (str.Length == 1 && str[0] == '0')
            {
                value = 0;
                index = last;
                return true;
            }

            if (str[0] != '0' && int.TryParse(str, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                value = n;
                index = last;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool IsDigit(char c)
    {
        return c is >= '0' and <= '9';
    }

    private static bool IsLetter(char c)
    {
        return c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');
    }

    private static bool IsDash(char c)
    {
        return c == '-';
    }

    /// <summary>Determines whether two semantic versions are equal.</summary>
    public static bool operator ==(SemanticVersion? left, SemanticVersion? right) => Equals(left, right);

    /// <summary>Determines whether two semantic versions are not equal.</summary>
    public static bool operator !=(SemanticVersion? left, SemanticVersion? right) => !(left == right);

    /// <summary>Determines whether one semantic version is less than another.</summary>
    public static bool operator <(SemanticVersion? left, SemanticVersion? right) => SemanticVersionComparer.Instance.Compare(left, right) < 0;

    /// <summary>Determines whether one semantic version is less than or equal to another.</summary>
    public static bool operator <=(SemanticVersion? left, SemanticVersion? right) => SemanticVersionComparer.Instance.Compare(left, right) <= 0;

    /// <summary>Determines whether one semantic version is greater than another.</summary>
    public static bool operator >(SemanticVersion? left, SemanticVersion? right) => SemanticVersionComparer.Instance.Compare(left, right) > 0;

    /// <summary>Determines whether one semantic version is greater than or equal to another.</summary>
    public static bool operator >=(SemanticVersion? left, SemanticVersion? right) => SemanticVersionComparer.Instance.Compare(left, right) >= 0;
}
