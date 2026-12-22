namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>
/// Replaces a file with a new one written next to it: the file has its previous content or its new content, never a part of
/// it, whatever fails while the new content is written.
/// </summary>
internal static class AtomicFile
{
    /// <summary>
    /// Creates a new file in the directory of a file (the directory of its target when it is a symbolic link), to replace it
    /// with <see cref="Replace"/>. On Unix, the new file is not readable by more users than the file it replaces.
    /// </summary>
    /// <param name="path">The path of the file to replace, which may not exist.</param>
    /// <returns>The new file, open for reading and writing. The caller deletes it when it does not replace the file.</returns>
    public static FileStream CreateTemporary(string path)
    {
        var target = GetFinalPath(path);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
        };

        if (!OperatingSystem.IsWindows() && File.Exists(target))
        {
            options.UnixCreateMode = File.GetUnixFileMode(target);
        }

        return new FileStream(Path.Combine(Path.GetDirectoryName(target)!, "." + Guid.NewGuid().ToString("N") + ".tmp"), options);
    }

    /// <summary>
    /// Replaces a file with a file created by <see cref="CreateTemporary"/>, which must be closed. The new file has the Unix
    /// mode (on Windows, the attributes and the access control list) of the file it replaces. A symbolic link is kept: its
    /// target is replaced.
    /// </summary>
    /// <param name="temporaryPath">The path of the new file.</param>
    /// <param name="path">The path of the file to replace, which may not exist.</param>
    public static void Replace(string temporaryPath, string path)
    {
        var target = GetFinalPath(path);
        if (File.Exists(target))
        {
            if (OperatingSystem.IsWindows())
            {
                File.Replace(temporaryPath, target, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }

            // The mode given at the creation of a file is masked by the umask of the process
            File.SetUnixFileMode(temporaryPath, File.GetUnixFileMode(target));
        }

        File.Move(temporaryPath, target, overwrite: true);
    }

    private static string GetFinalPath(string path)
    {
        var file = new FileInfo(path);
        return file.LinkTarget is null ? file.FullName : file.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
    }
}
