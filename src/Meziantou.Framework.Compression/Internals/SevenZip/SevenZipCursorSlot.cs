using Meziantou.Framework.Compression.Internals.Ppmd;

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

    /// <summary>Gets the pool that keeps the memory of the PPMd model between the folders.</summary>
    public PpmdMemoryPool PpmdMemoryPool { get; init; } = new();

    /// <summary>Gets the memory that the dictionaries of a folder can use, when other threads decode folders.</summary>
    public long MaxDictionaryMemory { get; init; } = long.MaxValue;

    /// <summary>Gets the token that stops the synchronous reads.</summary>
    public CancellationToken CancellationToken { get; init; }

    public void Dispose()
    {
        Cursor?.Dispose();
        Cursor = null;
    }
}
