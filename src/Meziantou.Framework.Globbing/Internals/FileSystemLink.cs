namespace Meziantou.Framework.Globbing.Internals;

internal static class FileSystemLink
{
    /// <summary>Determines whether the entry is a symbolic link or a junction.</summary>
    /// <param name="path">The full path of the entry.</param>
    /// <param name="attributes">The attributes of the entry.</param>
    public static bool IsLink(string path, FileAttributes attributes)
    {
        if (!attributes.HasFlag(FileAttributes.ReparsePoint))
            return false;

        // On Windows, the files of a cloud storage provider or of a deduplicated volume are reparse points too, but they
        // are not links
        if (!OperatingSystem.IsWindows())
            return true;

        try
        {
            return new DirectoryInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
