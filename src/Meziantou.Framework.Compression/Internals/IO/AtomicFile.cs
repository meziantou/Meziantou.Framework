namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>
/// Replaces a file by a temporary file written next to it, so that the file is always either the previous one or the complete
/// new one. When the path is a symbolic link, its final target is replaced.
/// </summary>
internal static class AtomicFile
{
    /// <summary>
    /// Creates a file in the directory of <paramref name="path"/>. On Unix, it is not readable by more users than the file it
    /// replaces. The caller deletes it when it does not call <see cref="Replace"/>.
    /// </summary>
    public static FileStream CreateTemporary(string path, bool async = false)
    {
        var target = ResolveTarget(path);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = async ? FileOptions.Asynchronous : FileOptions.None,
        };

        if (!OperatingSystem.IsWindows() && File.Exists(target))
        {
            options.UnixCreateMode = File.GetUnixFileMode(target);
        }

        var temporaryPath = Path.Combine(Path.GetDirectoryName(target) ?? "", ".mfc-" + Guid.NewGuid().ToString("N") + ".tmp");
        return new FileStream(temporaryPath, options);
    }

    /// <summary>
    /// Moves a closed temporary file over <paramref name="path"/>, which can be missing. The permissions of the replaced file
    /// are kept. When the replacement fails, the previous file is kept and the temporary file is deleted.
    /// </summary>
    public static void Replace(string temporaryPath, string path)
    {
        var target = ResolveTarget(path);
        try
        {
            if (!File.Exists(target))
            {
                File.Move(temporaryPath, target, overwrite: true);
                return;
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporaryPath, File.GetUnixFileMode(target));
                File.Move(temporaryPath, target, overwrite: true);
                return;
            }

            try
            {
                // Keeps the access control list, the attributes and the creation time of the replaced file
                File.Replace(temporaryPath, target, destinationBackupFileName: null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException && File.Exists(temporaryPath))
            {
                // Some file systems do not support it
                File.Move(temporaryPath, target, overwrite: true);
            }
        }
        catch (Exception ex) when (File.Exists(temporaryPath))
        {
            // Windows can remove the replaced file, then fail to rename the temporary one, which is then the only copy
            if (!File.Exists(target))
                throw new IOException($"The file '{target}' could not be written. Its content is in the temporary file '{temporaryPath}'.", ex);

            File.Delete(temporaryPath);
            throw;
        }
    }

    /// <summary>Gets the path of the file that is replaced: the final target of <paramref name="path"/> when it is a symbolic link.</summary>
    public static string ResolveTarget(string path)
    {
        var info = new FileInfo(Path.GetFullPath(path));
        return info.LinkTarget is null ? info.FullName : info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName;
    }
}
