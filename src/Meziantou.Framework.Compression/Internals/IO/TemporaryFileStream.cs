namespace Meziantou.Framework.Compression.Internals.IO;

internal static class TemporaryFileStream
{
    /// <summary>Creates a read-write file in the temporary directory, that only the current user can read, deleted when the stream is disposed.</summary>
    public static FileStream Create()
    {
        var path = Path.Combine(Path.GetTempPath(), "Meziantou.Framework.Compression-" + Guid.NewGuid().ToString("N") + ".tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = FileOptions.DeleteOnClose,
        };

        if (!OperatingSystem.IsWindows())
        {
            // The temporary directory is often shared by all the users
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }
}
