using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>The mutable state shared by the copies of a <see cref="ScanFileContext"/>: the content stream, opened on first access, the locations reported by the scanners, and whether a callback failed.</summary>
internal sealed class ScanFileState
{
    private readonly IFileSystem _fileSystem;
    private readonly string _fullPath;
    private Stream? _content;
    private ExceptionDispatchInfo? _openException;
    private LocationGroup? _locations;

    public ScanFileState(IFileSystem fileSystem, string fullPath)
    {
        _fileSystem = fileSystem;
        _fullPath = fullPath;
    }

    /// <summary>Gets whether a callback of the caller threw, in which case the scan must stop rather than skip the file.</summary>
    public bool CallbackFailed { get; set; }

    /// <summary>Gets or sets whether the file was reported as not valid, so that the scanners that read the same file report it once.</summary>
    public bool InvalidFileReported { get; set; }

    /// <summary>Gets the locations reported by the scanners of the file.</summary>
    public LocationGroup Locations => _locations ??= new LocationGroup();

    public Stream GetContent()
    {
        if (_content is not null)
            return _content;

        _openException?.Throw();

        try
        {
            _content = OpenSeekableStream();
            return _content;
        }
        catch (Exception ex)
        {
            _openException = ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    private Stream OpenSeekableStream()
    {
        var stream = ReferenceEquals(_fileSystem, FileSystem.Instance) ? ScannedFileStream.Open(_fullPath) : _fileSystem.OpenRead(_fullPath);
        if (stream.CanSeek)
            return stream;

        // Scanners read the content several times from its start, so a stream that cannot seek is read into memory
        try
        {
            var memoryStream = new MemoryStream();
            stream.CopyTo(memoryStream);
            memoryStream.Position = 0;
            return memoryStream;
        }
        finally
        {
            stream.Dispose();
        }
    }

    public void ResetContent()
    {
        _content?.Seek(0, SeekOrigin.Begin);
    }

    public ValueTask DisposeAsync()
    {
        return _content?.DisposeAsync() ?? default;
    }
}
