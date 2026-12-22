namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>The file an archive opened from a path is written to: the archive is written to a temporary file next to it, which replaces it.</summary>
internal sealed class ArchiveFileTarget : IDisposable
{
    private readonly bool _created;
    private readonly bool _async;
    private string? _temporaryPath;
    private bool _written;

    /// <param name="path">The path of the archive.</param>
    /// <param name="file">The current file, opened to lock it until it is replaced, or <see langword="null"/> when it does not exist.</param>
    /// <param name="created">Whether opening the archive created the file: it is deleted when the archive is not written.</param>
    /// <param name="async">Whether the files are opened for asynchronous I/O.</param>
    private ArchiveFileTarget(string path, FileStream? file, bool created, bool async)
    {
        Path = path;
        File = file;
        _created = created;
        _async = async;
    }

    /// <summary>
    /// Opens the file of a new archive, which is written to <paramref name="stream"/>: a temporary file, or the file itself
    /// when it is a device or when its directory is not writable.
    /// </summary>
    public static ArchiveFileTarget OpenCreate(string archiveFileName, bool async, out FileStream stream)
    {
        // The current file stays open, so that it cannot change until it is replaced. Opening a directory throws
        var path = System.IO.Path.GetFullPath(archiveFileName);
        var isDevice = IsDevice(path);
        var file = isDevice || System.IO.Path.Exists(path) ? OpenFile(path, FileMode.Open, async) : null;
        var target = new ArchiveFileTarget(path, file, created: false, async);
        try
        {
            if (!isDevice)
            {
                try
                {
                    stream = target.CreateTemporary();
                    return target;
                }
                catch (UnauthorizedAccessException) when (file is not null)
                {
                    // The file can be written, but not its directory
                }
            }

            stream = file!;
            if (stream.Length > 0)
            {
                stream.SetLength(0);
            }

            return target;
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    /// <summary>Opens the file of an archive to update it, or creates it. <see cref="File"/> is not <see langword="null"/>.</summary>
    public static ArchiveFileTarget OpenUpdate(string archiveFileName, bool async)
    {
        var path = System.IO.Path.GetFullPath(archiveFileName);
        var created = !System.IO.File.Exists(path);
        return new ArchiveFileTarget(path, OpenFile(path, FileMode.OpenOrCreate, async), created, async);
    }

    private static FileStream OpenFile(string path, FileMode mode, bool async)
    {
        return new FileStream(path, mode, FileAccess.ReadWrite, FileShare.None, bufferSize: 4096, useAsync: async);
    }

    /// <summary>Gets a value indicating whether a path is a device, such as <c>/dev/null</c> or <c>NUL</c>, which must not be replaced by a file.</summary>
    private static bool IsDevice(string fullPath)
    {
        return fullPath.StartsWith(OperatingSystem.IsWindows() ? @"\\.\" : "/dev/", StringComparison.Ordinal);
    }

    public string Path { get; }

    public FileStream? File { get; }

    /// <summary>Gets the name of the temporary file.</summary>
    public string? TemporaryFileName => System.IO.Path.GetFileName(_temporaryPath);

    private FileStream CreateTemporary()
    {
        var stream = AtomicFile.CreateTemporary(Path, _async);
        _temporaryPath = stream.Name;
        return stream;
    }

    /// <summary>
    /// Removes the archive that is replaced from the files to archive, which are listed before the archive is opened: it is
    /// not added to itself. A file whose name only differs by its case is another file when the file system says so.
    /// </summary>
    public void RemoveFrom(List<(FileSystemInfo Info, string EntryName)> entries)
    {
        // The files that are listed do not include an archive that did not exist
        if (File is null)
            return;

        // The archive can be a link to the file that is replaced
        var destinations = new[] { Path, AtomicFile.ResolveTarget(Path) };
        var paths = new HashSet<string>(entries.Select(entry => entry.Info.FullName), StringComparer.Ordinal);
        entries.RemoveAll(entry => entry.Info is FileInfo && Array.Exists(destinations, destination => IsSameFile(entry.Info.FullName, destination)));

        bool IsSameFile(string path, string destination)
        {
            if (string.Equals(path, destination, StringComparison.Ordinal))
                return true;

            var destinationName = System.IO.Path.GetFileName(destination);
            var name = System.IO.Path.GetFileName(path);
            if (!string.Equals(name, destinationName, StringComparison.OrdinalIgnoreCase))
                return false;

            // The paths of the same file can differ: a link to a directory, or the case. The temporary file is next to the archive
            var directory = System.IO.Path.GetDirectoryName(path)!;
            if (TemporaryFileName is not { } temporaryFileName || !System.IO.File.Exists(System.IO.Path.Combine(directory, temporaryFileName)))
                return false;

            // Both names are listed when the file system is case-sensitive, because the archive exists
            return string.Equals(name, destinationName, StringComparison.Ordinal) || !paths.Contains(System.IO.Path.Combine(directory, destinationName));
        }
    }

    /// <summary>Creates the temporary file.</summary>
    /// <returns>The temporary file, or <see langword="null"/> when the file can be written, but not its directory.</returns>
    public FileStream? TryCreateTemporary()
    {
        try
        {
            return CreateTemporary();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Replaces the file by the temporary file, which is closed.</summary>
    public async ValueTask CommitAsync(FileStream temporary, bool async)
    {
        if (async)
        {
            await temporary.FlushAsync().ConfigureAwait(false);
        }

        // The content must be on the disk before it replaces the file: otherwise, a power failure could leave neither of them
        temporary.Flush(flushToDisk: File is not null);
        if (async)
        {
            await temporary.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            temporary.Dispose();
        }

        File?.Dispose();
        var temporaryPath = _temporaryPath!;
        _temporaryPath = null;
        AtomicFile.Replace(temporaryPath, Path);
        _written = true;
    }

    /// <summary>Records that the archive is written directly to <see cref="File"/>.</summary>
    public void SetWritten() => _written = true;

    public void Dispose()
    {
        File?.Dispose();
        if (_temporaryPath is not null)
        {
            System.IO.File.Delete(_temporaryPath);
            _temporaryPath = null;
        }

        if (_created && !_written)
        {
            System.IO.File.Delete(Path);
        }
    }
}
