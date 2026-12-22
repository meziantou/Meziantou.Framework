namespace Meziantou.Framework.Compression.Internals.IO;

internal static class TemporaryFileStream
{
    /// <summary>Creates a read-write file in the temporary directory, that only the current user can read.</summary>
    /// <param name="deleteOnClose">Whether the file is deleted when the stream is disposed.</param>
    public static FileStream Create(bool deleteOnClose = true)
    {
        var path = Path.Combine(Path.GetTempPath(), "Meziantou.Framework.Compression-" + Guid.NewGuid().ToString("N") + ".tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = deleteOnClose ? FileOptions.DeleteOnClose : FileOptions.None,
        };

        if (!OperatingSystem.IsWindows())
        {
            // The temporary directory is often shared by all the users
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }
}
