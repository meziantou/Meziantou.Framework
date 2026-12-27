namespace Meziantou.Framework.SnapshotTesting;

/// <summary>
/// Splits the name of a snapshot file into its name and its extension. The file is shared with the approval tool, so
/// the engine and the tool always agree on which file is a verified file and which one is its actual file.
/// </summary>
/// <remarks>
/// <para>
/// A verified file is named <c>Name.verified.ext</c> and its actual file <c>Name.actual.ext</c>. The extension may
/// contain dots (<c>g.cs</c>, <c>d.ts</c>), so the marker is what separates the two parts, not the last dot.
/// </para>
/// <para>
/// The default naming never puts a marker in the name part, but files named by an earlier version, or by a custom
/// strategy, may have one: a test called <c>Parse.actual.value</c> had the verified file
/// <c>Parse.actual.value.verified.txt</c>. So a file containing <c>.verified.</c> is always a verified file, never an
/// actual one, and both kinds are split at their last marker: an extension containing a marker is far less likely
/// than a name containing one.
/// </para>
/// <para>
/// The diff file of an actual file is named <c>Name.diff.ext</c>, or <c>Name.diff.ext.diffext</c> when the diff has another
/// format than the snapshot, so <c>Name.verified.jpg</c> and <c>Name.verified.png</c> have different diff files. A file
/// that contains one of the other markers is never a diff file.
/// </para>
/// </remarks>
internal static class SnapshotFileName
{
    public const string VerifiedMarker = ".verified.";
    public const string ActualMarker = ".actual.";
    public const string DiffMarker = ".diff.";

    /// <summary>Splits the name of a verified file, <c>Name.verified.ext</c>, into <c>Name</c> and <c>ext</c>.</summary>
    public static bool TryParseVerified(ReadOnlySpan<char> fileName, out ReadOnlySpan<char> name, out ReadOnlySpan<char> extension)
    {
        return TrySplit(fileName, VerifiedMarker, out name, out extension);
    }

    /// <summary>Splits the name of an actual file, <c>Name.actual.ext</c>, into <c>Name</c> and <c>ext</c>.</summary>
    public static bool TryParseActual(ReadOnlySpan<char> fileName, out ReadOnlySpan<char> name, out ReadOnlySpan<char> extension)
    {
        if (fileName.Contains(VerifiedMarker, StringComparison.Ordinal))
        {
            name = default;
            extension = default;
            return false;
        }

        return TrySplit(fileName, ActualMarker, out name, out extension);
    }

    /// <summary>Returns the name of the actual file of a verified file, or <see langword="null" /> when the name is not the one of a verified file.</summary>
    public static string? GetActualFileName(string verifiedFileName)
    {
        if (!TryParseVerified(verifiedFileName, out var name, out var extension))
            return null;

        return string.Concat(name, ActualMarker, extension);
    }

    /// <summary>Returns the name of the verified file of an actual file, or <see langword="null" /> when the name is not the one of an actual file.</summary>
    public static string? GetVerifiedFileName(string actualFileName)
    {
        if (!TryParseActual(actualFileName, out var name, out var extension))
            return null;

        return string.Concat(name, VerifiedMarker, extension);
    }

    /// <summary>
    /// Returns the name of the diff file of an actual file, or <see langword="null" /> when the name is not the one of an
    /// actual file, or when the extension cannot be part of the name of a diff file.
    /// </summary>
    public static string? GetDiffFileName(string actualFileName, string? diffExtension)
    {
        if (!TryParseActual(actualFileName, out var name, out var extension))
            return null;

        diffExtension = diffExtension?.TrimStart('.');
        if (string.IsNullOrEmpty(diffExtension))
        {
            diffExtension = "bin";
        }

        if (diffExtension.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        var diffFileName = string.Concat(name, DiffMarker, extension);
        if (!extension.Equals(diffExtension, StringComparison.OrdinalIgnoreCase))
        {
            diffFileName += "." + diffExtension;
        }

        return IsDiffFileOf(diffFileName, actualFileName) ? diffFileName : null;
    }

    /// <summary>Indicates whether a file may be a diff file: it has the marker of a diff file, and none of the other ones.</summary>
    public static bool IsDiffFile(ReadOnlySpan<char> fileName)
    {
        return fileName.Contains(DiffMarker, StringComparison.Ordinal) &&
               !fileName.Contains(VerifiedMarker, StringComparison.Ordinal) &&
               !fileName.Contains(ActualMarker, StringComparison.Ordinal);
    }

    /// <summary>Indicates whether a file is the diff file of an actual file, whatever the format of the diff.</summary>
    public static bool IsDiffFileOf(ReadOnlySpan<char> fileName, ReadOnlySpan<char> actualFileName)
    {
        if (!IsDiffFile(fileName) || !TryParseActual(actualFileName, out var name, out var extension))
            return false;

        if (!fileName.StartsWith(name, StringComparison.Ordinal))
            return false;

        var remaining = fileName[name.Length..];
        if (!remaining.StartsWith(DiffMarker, StringComparison.Ordinal))
            return false;

        remaining = remaining[DiffMarker.Length..];
        return remaining.StartsWith(extension, StringComparison.Ordinal) && (remaining.Length == extension.Length || remaining[extension.Length] is '.');
    }

    private static bool TrySplit(ReadOnlySpan<char> fileName, string marker, out ReadOnlySpan<char> name, out ReadOnlySpan<char> extension)
    {
        var index = fileName.LastIndexOf(marker, StringComparison.Ordinal);
        if (index <= 0 || index + marker.Length >= fileName.Length)
        {
            name = default;
            extension = default;
            return false;
        }

        name = fileName[..index];
        extension = fileName[(index + marker.Length)..];
        return true;
    }
}
