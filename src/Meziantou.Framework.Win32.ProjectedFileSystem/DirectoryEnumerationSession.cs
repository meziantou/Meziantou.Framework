namespace Meziantou.Framework.Win32.ProjectedFileSystem;

[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
internal sealed class DirectoryEnumerationSession : IDisposable
{
    private IEnumerator<ProjectedFileSystemEntry>? _enumerator;
    private ProjectedFileSystemEntry? _current;

    public DirectoryEnumerationSession(IEnumerable<ProjectedFileSystemEntry> entries)
    {
        // ProjFS requires entries to be sorted using PrjFileNameCompare order
        // Failure to sort causes duplicate entries when merging with on-disk items
        Entries = entries.OrderBy(e => e.Name, FileNameComparer.Instance);
    }

    public ProjectedFileSystemEntry? GetNextEntry()
    {
        if (_current is not null)
        {
            var current = _current;
            _current = null;
            return current;
        }

        _enumerator ??= Entries.GetEnumerator();
        try
        {
            if (_enumerator.MoveNext())
            {
                return _enumerator.Current;
            }
        }
        catch
        {
            // The provider can compute its entries lazily and throw here. An iterator that threw then ends without returning
            // anything, which would look like an empty directory if the application asks again.
            Reset();
            throw;
        }

        return null;
    }

    public void Reenqueue()
    {
        if (_enumerator is null)
            throw new InvalidOperationException("No item dequeued");

        _current = _enumerator.Current;
    }

    public IEnumerable<ProjectedFileSystemEntry> Entries { get; }

    public void Dispose()
    {
        Reset();
    }

    internal void Reset()
    {
        // Clear the field so the next GetNextEntry call creates a fresh enumerator.
        // A disposed iterator keeps returning false from MoveNext, which would make
        // every entry disappear after a restart scan.
        _current = null;
        _enumerator?.Dispose();
        _enumerator = null;
    }
}
