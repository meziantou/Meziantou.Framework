using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>The file an archive opened from a path is written to: the archive is written to a temporary file next to it, which replaces it.</summary>
internal sealed class SevenZipFileTarget : IDisposable
{
    private readonly bool _created;
    private string? _temporaryPath;
    private bool _written;

    /// <param name="path">The path of the archive.</param>
    /// <param name="file">The current file, opened to lock it until it is replaced, or <see langword="null"/> when it does not exist.</param>
    /// <param name="created">Whether opening the archive created the file: it is deleted when the archive is not written.</param>
    public SevenZipFileTarget(string path, FileStream? file, bool created)
    {
        Path = path;
        File = file;
        _created = created;
    }

    public string Path { get; }

    public FileStream? File { get; }

    /// <summary>Gets the name of the temporary file.</summary>
    public string? TemporaryFileName => System.IO.Path.GetFileName(_temporaryPath);

    public FileStream CreateTemporary()
    {
        var stream = AtomicFile.CreateTemporary(Path);
        _temporaryPath = stream.Name;
        return stream;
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
