namespace Meziantou.Framework.SnapshotTesting;

/// <summary>
/// Follows the verified files that are symbolic links. The file is shared with the approval tool: both replace a verified
/// file with another one, and must replace the file the link points to rather than the link.
/// </summary>
internal static class SnapshotFileLink
{
    /// <summary>Returns the file a symbolic link points to, or <paramref name="path" /> when it is not a link or does not exist.</summary>
    /// <exception cref="IOException">The link cannot be followed, for instance because it points to itself.</exception>
    public static string ResolveTarget(string path)
    {
        var file = new FileInfo(path);

        // A link has a target even when the target does not exist
        if (file.LinkTarget is null)
            return path;

        return file.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
    }
}
