namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// The decoder kept between the entries that are opened one after the other: the one of the archive, or the one of a folder
/// that a thread of <see cref="SevenZipParallelExtractor"/> extracts.
/// </summary>
internal sealed class SevenZipCursorSlot : IDisposable
{
    public SevenZipFolderCursor? Cursor { get; set; }

    /// <summary>Gets the lock to hold to read the archive, or <see langword="null"/> when no other thread reads it.</summary>
    public Lock? SourceLock { get; init; }

    /// <summary>Gets the PPMd model kept between the folders.</summary>
    public SevenZipPpmdModelCache ModelCache { get; init; } = new();

    /// <summary>Gets the token that stops the synchronous reads.</summary>
    public CancellationToken CancellationToken { get; init; }

    public void Dispose()
    {
        Cursor?.Dispose();
        Cursor = null;
    }
}
