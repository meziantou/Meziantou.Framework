using System.Runtime.InteropServices;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class DockerVersioningStrategy : VersioningStrategy
{
    private const int MaxNumbers = 3;

    public static DockerVersioningStrategy Instance { get; } = new();

    private DockerVersioningStrategy()
    {
    }

    public override bool IsSupportedVersion(string? version)
    {
        return TryParseTag(version, out _);
    }

    public override int CompareVersions(string? x, string? y)
    {
        if (!TryParseTag(x, out var left))
            throw new ArgumentException($"Version '{x}' is not a valid docker version", nameof(x));

        if (!TryParseTag(y, out var right))
            throw new ArgumentException($"Version '{y}' is not a valid docker version", nameof(y));

        return Compare(left, right);
    }

    public override bool IsCompatibleVersion(string? currentVersion, string candidateVersion)
    {
        if (!TryParseTag(currentVersion, out var current))
            return false;

        if (!TryParseTag(candidateVersion, out var candidate))
            return false;

        if (!string.Equals(current.Prefix, candidate.Prefix, StringComparison.Ordinal))
            return false;

        if (!string.Equals(current.Suffix, candidate.Suffix, StringComparison.Ordinal))
            return false;

        // The candidate is written back verbatim as the image tag, so it must have the same shape as the
        // current tag: '8.0' must not be replaced by '8.1.2', which pins the image far more tightly.
        if (current.Numbers.Length != candidate.Numbers.Length)
            return false;

        if (CalendarDate.IsChangeToDate(current.Numbers[0], candidate.Numbers[0]))
            return false;

        return Compare(candidate, current) > 0;
    }

    private static int Compare(Tag left, Tag right)
    {
        for (var i = 0; i < MaxNumbers; i++)
        {
            var result = left.Numbers.ElementAtOrDefault(i).CompareTo(right.Numbers.ElementAtOrDefault(i));
            if (result is not 0)
                return result;
        }

        return 0;
    }

    /// <summary>Parses a tag such as <c>8.0-alpine</c> or <c>v2.10</c>. A tag is not a semantic version: the numbers can have a leading zero, as in <c>22.04</c>.</summary>
    private static bool TryParseTag(string? value, out Tag tag)
    {
        tag = default;
        if (string.IsNullOrEmpty(value))
            return false;

        string? suffix = null;
        var hyphenIndex = value.IndexOf('-', StringComparison.Ordinal);
        if (hyphenIndex >= 0)
        {
            suffix = value[(hyphenIndex + 1)..];
            value = value[..hyphenIndex];
        }

        var prefix = "";
        if (value is ['v' or 'V', ..])
        {
            prefix = value[..1];
            value = value[1..];
        }

        var parts = value.Split('.');
        if (parts.Length > MaxNumbers)
            return false;

        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        }

        tag = new Tag(prefix, numbers, suffix);
        return true;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Tag(string Prefix, int[] Numbers, string? Suffix);
}
