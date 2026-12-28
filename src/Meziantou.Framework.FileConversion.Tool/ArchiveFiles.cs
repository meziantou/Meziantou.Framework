using Meziantou.Framework.Compression;

namespace Meziantou.Framework.FileConversionTool;

/// <summary>Opens the archives (zip, 7z, RAR, tar...) and reads their entries with limits on the size of what they contain.</summary>
internal static class ArchiveFiles
{
    /// <summary>Opens an archive, whatever its format. The other volumes of a multi-volume archive are found next to it.</summary>
    /// <exception cref="InvalidDataException">The file is not an archive of a supported format, or it is corrupted.</exception>
    public static Archive Open(FullPath path, ConversionSettings settings)
    {
        return ArchiveFile.Open(path, new ArchiveReaderOptions { Password = settings.ArchivePassword });
    }

    /// <summary>Reads the decompressed content of an entry.</summary>
    /// <exception cref="InvalidDataException">The entry is larger than <paramref name="maxLength"/>, or its data is not valid.</exception>
    public static byte[] ReadEntry(ArchiveEntry entry, int maxLength = ZipFiles.MaxEntryLength)
    {
        using var stream = entry.Open();
        return TryReadBounded(stream, entry.Length, maxLength) ?? throw CreateTooLargeException(entry.FullName, maxLength);
    }

    /// <summary>Creates the exception of an entry that is larger than a limit.</summary>
    public static InvalidDataException CreateTooLargeException(string name, int maxLength) => new($"The entry '{name}' of the archive is larger than {maxLength.ToString(CultureInfo.InvariantCulture)} bytes");

    /// <summary>Reads a stream up to a limit, or returns null when the stream is longer: the length an archive declares is not trusted.</summary>
    public static byte[]? TryReadBounded(Stream stream, long declaredLength, int maxLength)
    {
        using var buffer = new MemoryStream(capacity: (int)Math.Clamp(declaredLength, 0, 1024 * 1024));
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > maxLength)
                return null;

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// Writes a file through a new temporary file next to it, so that a failed conversion does not leave a partial file.
    /// The file replaces the output path: an existing link at this path is replaced, not followed, so the file it points
    /// to is not changed. On Unix, the replaced file keeps its permissions.
    /// </summary>
    /// <exception cref="OperationCanceledException">The conversion is canceled: the output path is not changed.</exception>
    public static void WriteAtomically(FullPath path, Action<Stream> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The permissions of the file that is replaced: the content is written to a file only its owner can read, then the
        // file gets these permissions, so that a private output does not become readable by other users
        UnixFileMode? existingMode = null;
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            existingMode = File.GetUnixFileMode(path);
        }

        // A short unique name, so that it fits in the length limit of a file name, created exclusively: an existing file is
        // never truncated, and parallel conversions do not collide
        FullPath temporaryPath;
        FileStream stream;
        while (true)
        {
            temporaryPath = path.Parent / ("." + Guid.NewGuid().ToString("N")[..16] + ".tmp");
            try
            {
                // (Delete: the file can be deleted while it is written, when the process is forced to end)
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.Delete };
                if (existingMode is not null && !OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                stream = TemporaryFiles.Create(temporaryPath, () => new FileStream(temporaryPath, options));
                break;
            }
            catch (IOException) when (File.Exists(temporaryPath))
            {
            }
        }

        var moved = false;
        try
        {
            using (stream)
            {
                using var cancellationStream = new CancellationStream(stream, cancellationToken);
                write(cancellationStream);
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (existingMode is { } mode && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporaryPath, mode);
            }

            File.Move(temporaryPath, path, overwrite: true);
            moved = true;
        }
        finally
        {
            // Only the file this call created
            if (!moved)
            {
                File.Delete(temporaryPath);
            }

            TemporaryFiles.Remove(temporaryPath);
        }
    }
}
